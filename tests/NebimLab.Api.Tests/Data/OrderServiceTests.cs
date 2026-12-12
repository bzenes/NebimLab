using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;
using NebimLab.Api.Infrastructure.Orders;
using NebimLab.Api.Models;
using NebimLab.Application.Orders;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.Tests.Data;

public sealed class OrderServiceTests
{
    [Fact]
    public async Task StaleOrderRollsBackAllLinesAndMovements()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var current = new AppDbContext(options);
        await current.Database.EnsureCreatedAsync();
        var free = new Product { Name = "First", Barcode = "ORD-1", Price = 9m, StockQuantity = 5 };
        var contested = new Product { Name = "Second", Barcode = "ORD-2", Price = 10m, StockQuantity = 5 };
        current.Products.AddRange(free, contested);
        await current.SaveChangesAsync();
        await using var stale = new AppDbContext(options);
        await stale.Products.LoadAsync();

        await new OrderService(new EfOrderStore(current), TimeProvider.System).CreateAsync(
            Guid.NewGuid(), [new(contested.Id, 4)], CancellationToken.None);

        var conflict = await Assert.ThrowsAsync<OrderWriteException>(() =>
            new OrderService(new EfOrderStore(stale), TimeProvider.System)
            .CreateAsync(Guid.NewGuid(), [new(free.Id, 2), new(contested.Id, 4)],
                CancellationToken.None));
        Assert.True(conflict.IsConcurrencyConflict);
        Assert.IsType<DbUpdateConcurrencyException>(conflict.InnerException);

        await using var read = new AppDbContext(options);
        var products = await read.Products.OrderBy(item => item.Id).ToListAsync();
        Assert.Equal((5, 0), (products[0].StockQuantity, products[0].ReservedQuantity));
        Assert.Equal((1, 4), (products[1].StockQuantity, products[1].ReservedQuantity));
        Assert.Single(await read.Orders.ToListAsync());
        Assert.Single(await read.StockMovements.ToListAsync());
    }

    [Fact]
    public async Task ExpiredReservationCannotBeFulfilledButCanBeReleased()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var product = new Product { Name = "First", Barcode = "EXP-1", Price = 9m, StockQuantity = 5 };
        context.Products.Add(product);
        await context.SaveChangesAsync();
        var clock = new AdjustableClock(new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero));
        var service = new OrderService(new EfOrderStore(context), clock);
        var reservation = await service.CreateAsync(
            Guid.NewGuid(), [new(product.Id, 3)], CancellationToken.None);
        clock.UtcNow = clock.UtcNow.AddMinutes(15);

        var rejection = await Record.ExceptionAsync(() =>
            service.ChangeStatusAsync(reservation.Order.Id, OrderStatus.Fulfilled, CancellationToken.None));
        Assert.Equal("Siparişin mevcut durumu veya rezervasyon süresi bu işleme izin vermiyor.", rejection?.Message);
        Assert.Equal(OrderStatus.Reserved, (await service.GetAsync(reservation.Order.Id, CancellationToken.None))?.Status);
        var cancelled = await service.ChangeStatusAsync(reservation.Order.Id, OrderStatus.Cancelled, CancellationToken.None);

        Assert.NotNull(cancelled);
        Assert.Equal(OrderStatus.Cancelled, cancelled.Status);
        Assert.Equal((5, 0), (product.StockQuantity, product.ReservedQuantity));
    }

    private sealed class AdjustableClock(DateTimeOffset time) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = time;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
