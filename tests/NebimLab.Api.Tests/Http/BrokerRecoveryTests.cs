using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NebimLab.Api.Data;
using NebimLab.Api.Infrastructure.Messaging;
using NebimLab.Api.Models;
using NebimLab.Api.Tests.Infrastructure;
using NebimLab.Application.Orders;
using RabbitMQ.Client;

namespace NebimLab.Api.Tests.Http;

public sealed partial class OrderMessagingTests
{
    [StorageLossFact]
    public async Task EmptyBrokerRecoversOnlyUnconsumedConfirmedEventsFromSqlServer()
    {
        var source = Environment.GetEnvironmentVariable("NebimLab_LostBroker")!;
        var destination = Environment.GetEnvironmentVariable(RabbitTestSetting)!;
        var signal = Environment.GetEnvironmentVariable("NebimLab_LossSignal")!;
        Assert.NotEqual(new Uri(source).Port, new Uri(destination).Port);
        Assert.True(new Uri(source).IsLoopback && new Uri(destination).IsLoopback);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = timeout.Token;
        var prefix = "nebimlab-loss-" + Guid.NewGuid().ToString("N");
        var queue = $"{prefix}.{OrderReservedEvent.EventType}";
        await using var schema = new SqlServerTestSchema(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)!);
        await schema.InitializeAsync();
        await using var factory = new ProductApiFactory(schema.Configure);
        Dictionary<Guid, long> expected;
        await using (var original = ConfigureRabbitHost(factory, source, prefix, "Api"))
        {
            await using var scope = original.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.OpenConnectionAsync(token);
            var product = new Product { Name = "Recovery", Barcode = "TEST-REC", StockQuantity = 12, Price = 1 };
            db.Products.Add(product);
            await db.SaveChangesAsync(token);
            var orders = scope.ServiceProvider.GetRequiredService<OrderService>();
            for (var i = 0; i < 12; i++) await orders.CreateAsync(Guid.NewGuid(), [new(product.Id, 1)], token);
            await scope.ServiceProvider.GetRequiredService<OrderOutboxDispatcher>().DispatchAsync(token);
            expected = await db.OrderOutboxMessages.Where(r => r.PublishedAtUtc != null)
                .ToDictionaryAsync(r => r.Id, r => r.OrderId, token);
            Assert.Equal(12, expected.Count);
            await using var connection = await new ConnectionFactory { Uri = new Uri(source) }.CreateConnectionAsync(token);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: token);
            var inbox = scope.ServiceProvider.GetRequiredService<OrderReservationInbox>();
            for (var i = 0; i < 4; i++)
            {
                var delivery = await WaitForAsync(() => channel.BasicGetAsync(queue, false, token), token);
                var message = JsonSerializer.Deserialize<OrderReservedEvent>(delivery.Body.Span, JsonOptions)!;
                Assert.True(await inbox.AcceptAsync(message, token));
                await channel.BasicAckAsync(delivery.DeliveryTag, false, token);
            }
            Assert.Equal(8u, await channel.MessageCountAsync(queue, token));
        }

        // The harness retires only its disposable source process. Its storage is never mounted again.
        using (File.Open(signal, FileMode.CreateNew)) { }
        while (!File.Exists(signal + ".offline"))
        {
            Assert.False(File.Exists(signal + ".failed"), "Source exited before the planned outage.");
            await Task.Delay(100, token);
        }
        // The process tree can outlive the launcher briefly. Require connection refusal before recovery.
        var originalAddress = new Uri(source);
        while (true)
        {
            using var probeSocket = new System.Net.Sockets.TcpClient();
            try
            {
                await probeSocket.ConnectAsync(originalAddress.Host, originalAddress.Port, token);
            }
            catch (System.Net.Sockets.SocketException error)
                when (error.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused)
            {
                break;
            }
            await Task.Delay(200, token);
        }

        await using var replacement = ConfigureRabbitHost(factory, destination, prefix, "Api");
        await using var services = replacement.Services.CreateAsyncScope();
        var recovery = services.ServiceProvider.GetRequiredService<OrderOutboxRecovery>();
        var context = services.ServiceProvider.GetRequiredService<AppDbContext>();
        await context.Database.OpenConnectionAsync(token);
        Assert.Equal(8, await recovery.ReplayMissingAsync(expected.Keys, token));
        await using var client = await new ConnectionFactory { Uri = new Uri(destination) }.CreateConnectionAsync(token);
        await using var probe = await client.CreateChannelAsync(cancellationToken: token);
        var consumer = services.ServiceProvider.GetRequiredService<OrderReservationInbox>();
        for (var i = 0; i < 8; i++)
        {
            var delivery = await WaitForAsync(() => probe.BasicGetAsync(queue, false, token), token);
            var message = JsonSerializer.Deserialize<OrderReservedEvent>(delivery.Body.Span, JsonOptions)!;
            Assert.True(await consumer.AcceptAsync(message, token));
            await probe.BasicAckAsync(delivery.DeliveryTag, false, token);
        }
        Assert.Equal(0, await recovery.ReplayMissingAsync(expected.Keys, token));
        var receipts = await context.ProcessedOrderReservations.ToDictionaryAsync(r => r.EventId, r => r.OrderId, token);
        Assert.Equal(expected.OrderBy(r => r.Key), receipts.OrderBy(r => r.Key));
        Assert.Equal(0u, await probe.MessageCountAsync(queue, token));
        Assert.Equal(0u, await probe.MessageCountAsync(queue + ".dead", token));
        Assert.Equal(0, (await context.Products.AsNoTracking().SingleAsync(token)).StockQuantity);
    }

    private sealed class StorageLossFactAttribute : FactAttribute
    {
        public StorageLossFactAttribute()
        {
            string[] settings = ["NebimLab_LossSignal", "NebimLab_LostBroker", RabbitTestSetting, SqlServerTestSchema.ConnectionSetting];
            if (settings.Any(key => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key))))
                Skip = "Use the disposable dual-broker verification script.";
        }
    }
}
