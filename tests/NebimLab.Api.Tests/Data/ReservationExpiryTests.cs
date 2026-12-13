using System.Data.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NebimLab.Api.Data;
using NebimLab.Api.Infrastructure.Orders;
using NebimLab.Api.Models;
using NebimLab.Api.Tests.Infrastructure;
using NebimLab.Application.Orders;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.Tests.Data;

public sealed class ReservationExpiryTests
{
    [Fact]
    public async Task EnabledWorkerProcessesBothPagesAndSkipsFailedAndUnexpiredOrders()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var clock = new SweepClock();
        await using var seed = new AppDbContext(options);
        await seed.Database.EnsureCreatedAsync();
        var product = await AddProductAsync(seed, 110);
        var orders = new OrderService(new EfOrderStore(seed), clock);
        for (var i = 0; i < 101; i++)
        {
            await orders.CreateAsync(Guid.NewGuid(), [new(product.Id, 1)], CancellationToken.None);
        }

        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        var pending = await orders.CreateAsync(Guid.NewGuid(), [new(product.Id, 1)], CancellationToken.None);
        await seed.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER RejectFirstExpiry BEFORE UPDATE ON Orders
            WHEN OLD.Id = 1
            BEGIN
                SELECT RAISE(ABORT, 'Synthetic expiry failure');
            END;
            """);
        clock.UtcNow = clock.UtcNow.AddMinutes(14);

        await using var baseFactory = new ProductApiFactory(connection);
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Deployment:Role"] = "Worker",
                    ["ReservationExpiry:Enabled"] = "true"
                }));
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock));
        });
        using var client = factory.CreateClient();
        Assert.Single(factory.Services.GetServices<IHostedService>().OfType<ReservationExpiryWorker>());
        await clock.SweepFinished.Task.WaitAsync(TimeSpan.FromSeconds(15));

        await using var read = new AppDbContext(options);
        var remaining = await read.Orders.Where(order => order.Status == OrderStatus.Reserved)
            .OrderBy(order => order.Id).Select(order => order.Id).ToListAsync();
        Assert.Equal(new long[] { 1, pending.Order.Id }, remaining);
        var balance = await read.Products.SingleAsync();
        Assert.Equal((108, 2), (balance.StockQuantity, balance.ReservedQuantity));
        Assert.Equal(100, await read.StockMovements.CountAsync(item => item.Source == StockMovementSource.OrderCancellation));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContendingExpiryOrManualCancellationReleasesStockOnlyOnce(bool manualWinner)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var current = new AppDbContext(options);
        await current.Database.EnsureCreatedAsync();
        var product = await AddProductAsync(current, 5);
        var clock = new SweepClock();
        var service = new OrderService(new EfOrderStore(current), clock);
        var reservation = await service.CreateAsync(Guid.NewGuid(), [new(product.Id, 3)], CancellationToken.None);
        var id = reservation.Order.Id;
        Assert.False(await service.TryExpireAsync(id, CancellationToken.None));

        await using var stale = new AppDbContext(options);
        await stale.Orders.Include(order => order.Items).LoadAsync();
        await stale.Products.LoadAsync();
        clock.UtcNow = clock.UtcNow.AddMinutes(15);
        if (manualWinner)
        {
            await service.ChangeStatusAsync(id, OrderStatus.Cancelled, CancellationToken.None);
        }
        else
        {
            Assert.True(await service.TryExpireAsync(id, CancellationToken.None));
        }

        var conflict = await Assert.ThrowsAsync<OrderWriteException>(() =>
            new OrderService(new EfOrderStore(stale), clock).TryExpireAsync(id, CancellationToken.None));
        Assert.True(conflict.IsConcurrencyConflict);

        await using var read = new AppDbContext(options);
        Assert.False(await new OrderService(new EfOrderStore(read), clock).TryExpireAsync(id, CancellationToken.None));
        Assert.Equal(OrderStatus.Cancelled, (await read.Orders.SingleAsync()).Status);
        var balance = await read.Products.SingleAsync();
        Assert.Equal((5, 0), (balance.StockQuantity, balance.ReservedQuantity));
        var release = await read.StockMovements.SingleAsync(item => item.Source == StockMovementSource.OrderCancellation);
        Assert.Equal((id, 3, 5), (release.OrderId, release.QuantityDelta, release.BalanceAfter));
    }

    [Fact]
    public async Task StopCancelsTheActiveDatabaseQuery()
    {
        var query = new BlockingQuery();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(options =>
            options.UseSqlite("Data Source=:memory:;Pooling=False").AddInterceptors(query));
        services.AddScoped<IOrderStore, EfOrderStore>();
        await using var provider = services.BuildServiceProvider();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ReservationExpiry:Enabled"] = "true" }).Build();
        using var worker = new ReservationExpiryWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System, configuration, NullLogger<ReservationExpiryWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        await query.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await worker.StopAsync(stopTimeout.Token);

        Assert.True(query.Cancelled.Task.IsCompletedSuccessfully);
        Assert.True(worker.ExecuteTask is { IsCompletedSuccessfully: true });
    }

    private static async Task<Product> AddProductAsync(AppDbContext context, int stock)
    {
        var product = new Product { Name = "Test product", Barcode = "EXP-WORKER", Price = 5m, StockQuantity = stock };
        context.Products.Add(product);
        await context.SaveChangesAsync();
        return product;
    }

    private sealed class SweepClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        public TaskCompletionSource SweepFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override DateTimeOffset GetUtcNow() => UtcNow;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            SweepFinished.TrySetResult();
            return timer;
        }
    }

    private sealed class BlockingQuery : DbCommandInterceptor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Cancelled.TrySetResult();
                throw;
            }
            return result;
        }
    }
}
