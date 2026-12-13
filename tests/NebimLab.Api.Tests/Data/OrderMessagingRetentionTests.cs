using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NebimLab.Api.Data;
using NebimLab.Api.Infrastructure.Messaging;
using NebimLab.Api.Infrastructure.Orders;
using NebimLab.Api.Models;
using NebimLab.Api.Tests.Infrastructure;
using NebimLab.Application.Orders;

namespace NebimLab.Api.Tests.Data;

public sealed class OrderMessagingRetentionTests
{
    [SqlServerFact]
    public async Task RequiresAConfirmedDeliveryAndPreservesDeduplicationAfterPruning()
    {
        await using var schema = new SqlServerTestSchema(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)!);
        await schema.InitializeAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>();
        schema.Configure(options);
        await using var context = new AppDbContext(options.Options);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var clock = new SweepClock();
        var now = clock.UtcNow.UtcDateTime;
        var oldEvent = now.AddDays(-120);
        var outboxCutoff = now.AddDays(-30);
        var receiptCutoff = now.AddDays(-90);
        var product = new Product { Name = "Retention test product", Barcode = "RETENTION", StockQuantity = 10, Price = 1m };
        context.Products.Add(product);
        await context.SaveChangesAsync(token);

        clock.UtcNow = oldEvent;
        var messaging = Options.Create(new OrderMessagingOptions { Enabled = true });
        var service = new OrderService(new EfOrderStore(context, messaging: messaging), clock);
        var expired = await SeedAsync(outboxCutoff, receiptCutoff);
        var recentPublish = await SeedAsync(outboxCutoff.AddSeconds(1), receiptCutoff);
        var noReceipt = await SeedAsync(outboxCutoff, null);
        var pendingWithReceipt = await SeedAsync(null, receiptCutoff);
        var mismatched = await SeedAsync(outboxCutoff, receiptCutoff, mismatchedReceipt: true);
        var recentReceipt = await SeedAsync(outboxCutoff, receiptCutoff.AddSeconds(1));
        var delayedFirstDelivery = await SeedAsync(null, null);
        var orphanReceipt = new OrderReservedEvent(Guid.NewGuid(), expired.OrderId, oldEvent);
        await SeedReceiptAsync(orphanReceipt, receiptCutoff);
        context.ChangeTracker.Clear();
        clock.UtcNow = now;

        var retention = new OrderMessagingRetention(context, clock);
        Assert.Equal((2, 2), await retention.PruneAsync(token));
        Assert.Equal((0, 0), await retention.PruneAsync(token));
        var remaining = await context.OrderOutboxMessages.Select(row => row.Id).ToListAsync(token);
        Assert.True(remaining.ToHashSet().SetEquals(new[]
        {
            recentPublish.EventId, noReceipt.EventId, pendingWithReceipt.EventId, mismatched.EventId, delayedFirstDelivery.EventId
        }));
        var receipts = await context.ProcessedOrderReservations.Select(row => row.EventId).ToListAsync(token);
        Assert.True(receipts.ToHashSet().SetEquals(new[]
        {
            recentPublish.EventId, pendingWithReceipt.EventId, mismatched.EventId, recentReceipt.EventId
        }));

        var inbox = new OrderReservationInbox(context, clock);
        Assert.False(await inbox.AcceptAsync(expired, token));
        Assert.False(await inbox.AcceptAsync(orphanReceipt, token));
        Assert.True(await inbox.AcceptAsync(recentReceipt, token));
        Assert.False(await inbox.AcceptAsync(delayedFirstDelivery with { OrderId = long.MaxValue }, token));
        Assert.True(await inbox.AcceptAsync(delayedFirstDelivery, token));
        Assert.Equal(5, await context.ProcessedOrderReservations.CountAsync(token));
        Assert.Equal((0, 0), await retention.PruneAsync(token));

        async Task<OrderReservedEvent> SeedAsync(DateTime? publishedAt, DateTime? receivedAt, bool mismatchedReceipt = false)
        {
            var order = await service.CreateAsync(Guid.NewGuid(), [new(product.Id, 1)], token);
            var row = await context.OrderOutboxMessages.AsNoTracking().SingleAsync(item => item.OrderId == order.Order.Id, token);
            var message = new OrderReservedEvent(row.Id, row.OrderId, oldEvent);
            if (publishedAt.HasValue)
            {
                await context.OrderOutboxMessages.Where(item => item.Id == row.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.PublishedAtUtc, publishedAt), token);
            }
            if (receivedAt is DateTime received)
            {
                await SeedReceiptAsync(mismatchedReceipt ? message with { OrderId = long.MaxValue } : message, received);
            }
            return message;
        }

        async Task SeedReceiptAsync(OrderReservedEvent message, DateTime receivedAt) =>
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO [ProcessedOrderReservations] ([EventId], [OrderId], [ReservedAtUtc], [ReceivedAtUtc])
                VALUES ({message.EventId}, {message.OrderId}, {message.OccurredAtUtc.UtcDateTime}, {receivedAt});
                """, token);
    }

    [SqlServerFact]
    public async Task DeletesAtMostOneBatchOfExpiredReceiptsPerRun()
    {
        await using var schema = new SqlServerTestSchema(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)!);
        await schema.InitializeAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>();
        schema.Configure(options);
        await using var context = new AppDbContext(options.Options);
        var clock = new SweepClock();
        var old = clock.UtcNow.UtcDateTime.AddDays(-91);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            WITH Digit AS (SELECT n FROM (VALUES (0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) AS d(n))
            INSERT [ProcessedOrderReservations] ([EventId], [OrderId], [ReservedAtUtc], [ReceivedAtUtc])
            SELECT TOP (501) NEWID(), 1, {old}, {old} FROM Digit a CROSS JOIN Digit b CROSS JOIN Digit c;
            """, token);
        var retention = new OrderMessagingRetention(context, clock);
        Assert.Equal((0, 500), await retention.PruneAsync(token));
        Assert.Equal((0, 1), await retention.PruneAsync(token));
        Assert.Empty(await context.ProcessedOrderReservations.ToListAsync(token));
    }

    private sealed class SqlServerFactAttribute : FactAttribute
    {
        public SqlServerFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)))
            {
                Skip = $"Set {SqlServerTestSchema.ConnectionSetting} to an isolated SQL Server tempdb connection.";
            }
        }
    }
}
