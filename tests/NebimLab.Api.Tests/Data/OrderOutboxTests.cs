using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NebimLab.Api.Data;
using NebimLab.Api.Infrastructure.Messaging;
using NebimLab.Api.Infrastructure.Orders;
using NebimLab.Api.Models;
using NebimLab.Application.Orders;

namespace NebimLab.Api.Tests.Data;

public sealed class OrderOutboxTests
{
    private static readonly IOptions<OrderMessagingOptions> Messaging =
        Options.Create(new OrderMessagingOptions { Enabled = true });

    [Fact]
    public async Task OutboxInsertRollsBackTheOrderAndStockAndReplayAddsNoEvent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var productId = await AddProductAsync(context);
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER RejectOutbox BEFORE INSERT ON OrderOutboxMessages
            BEGIN
                SELECT RAISE(ABORT, 'Synthetic outbox write failure');
            END;
            """);
        var orders = new OrderService(new EfOrderStore(context, messaging: Messaging), TimeProvider.System);
        var key = Guid.NewGuid();
        OrderLine[] lines = [new(productId, 2)];

        await Assert.ThrowsAsync<OrderWriteException>(() => orders.CreateAsync(key, lines, CancellationToken.None));
        Assert.Empty(await context.Orders.AsNoTracking().ToListAsync());
        Assert.Empty(await context.StockMovements.AsNoTracking().ToListAsync());
        Assert.Empty(await context.OrderOutboxMessages.AsNoTracking().ToListAsync());
        var product = await context.Products.AsNoTracking().SingleAsync();
        Assert.Equal((5, 0), (product.StockQuantity, product.ReservedQuantity));

        await context.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectOutbox");
        var created = await orders.CreateAsync(key, lines, CancellationToken.None);
        var replay = await orders.CreateAsync(key, lines, CancellationToken.None);
        Assert.True(created.Created);
        Assert.False(replay.Created);
        Assert.Equal(created.Order.Id, replay.Order.Id);
        var pending = await context.OrderOutboxMessages.AsNoTracking().SingleAsync();
        Assert.Equal(created.Order.Id, pending.OrderId);
        Assert.Null(pending.PublishedAtUtc);
    }

    [Fact]
    public async Task DispatcherClaimsOnceAndRetriesTheSameEventAfterBrokerFailure()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var productId = await AddProductAsync(context);
        var clock = new AdjustableClock();
        await new OrderService(new EfOrderStore(context, messaging: Messaging), clock)
            .CreateAsync(Guid.NewGuid(), [new(productId, 2)], CancellationToken.None);

        var publisher = new ControlledPublisher();
        var first = new OrderOutboxDispatcher(context, publisher, clock, NullLogger<OrderOutboxDispatcher>.Instance);
        var dispatch = first.DispatchAsync(CancellationToken.None);
        await publisher.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));

        await using var secondContext = new AppDbContext(options);
        var second = new OrderOutboxDispatcher(secondContext, publisher, clock, NullLogger<OrderOutboxDispatcher>.Instance);
        await second.DispatchAsync(CancellationToken.None);
        var leased = await secondContext.OrderOutboxMessages.AsNoTracking().SingleAsync();
        Assert.Equal(1, leased.Attempts);
        Assert.Null(leased.PublishedAtUtc);
        Assert.Single(publisher.Published);

        publisher.AllowFailure.TrySetResult();
        await dispatch;
        await second.DispatchAsync(CancellationToken.None);
        Assert.Single(publisher.Published);

        clock.UtcNow = clock.UtcNow.AddSeconds(2);
        await second.DispatchAsync(CancellationToken.None);
        var sent = await secondContext.OrderOutboxMessages.AsNoTracking().SingleAsync();
        Assert.Equal(2, sent.Attempts);
        Assert.NotNull(sent.PublishedAtUtc);
        Assert.Equal(2, publisher.Published.Count);
        Assert.Equal(publisher.Published[0], publisher.Published[1]);

        var inbox = new OrderReservationInbox(secondContext, clock);
        Assert.True(await inbox.AcceptAsync(publisher.Published[0], CancellationToken.None));
        Assert.True(await inbox.AcceptAsync(publisher.Published[1], CancellationToken.None));
        Assert.False(await inbox.AcceptAsync(publisher.Published[0] with { OrderId = 99 }, CancellationToken.None));
        Assert.Single(await secondContext.ProcessedOrderReservations.AsNoTracking().ToListAsync());
    }

    private static async Task<int> AddProductAsync(AppDbContext context)
    {
        var product = new Product { Name = "Desk lamp", Barcode = "ORDER-OUTBOX", Price = 2m, StockQuantity = 5 };
        context.Products.Add(product);
        await context.SaveChangesAsync();
        return product.Id;
    }

    private sealed class AdjustableClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class ControlledPublisher : IOrderEventPublisher
    {
        public List<OrderReservedEvent> Published { get; } = [];
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowFailure { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task PublishAsync(OrderReservedEvent message, CancellationToken cancellationToken)
        {
            Published.Add(message);
            if (Published.Count == 1)
            {
                Started.TrySetResult();
                await AllowFailure.Task.WaitAsync(cancellationToken);
                throw new IOException("Synthetic broker failure.");
            }
        }
    }
}
