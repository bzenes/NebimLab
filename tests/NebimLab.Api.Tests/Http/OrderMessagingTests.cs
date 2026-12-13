using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NebimLab.Api.Data;
using NebimLab.Api.Infrastructure.Messaging;
using NebimLab.Api.Models;
using NebimLab.Api.Tests.Infrastructure;
using RabbitMQ.Client;

namespace NebimLab.Api.Tests.Http;

public sealed class OrderMessagingTests
{
    private const string RabbitTestSetting = "NebimLab_TestRabbitMq";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [RabbitFact]
    public async Task RabbitMqConfirmsOutboxAndDeadLettersInvalidAndRepeatedlyFailingDeliveries()
    {
        var endpoint = Environment.GetEnvironmentVariable(RabbitTestSetting)!;
        var prefix = "nebimlab-test-" + Guid.NewGuid().ToString("N");
        var queue = $"{prefix}.{OrderReservedEvent.EventType}";
        var deadQueue = $"{queue}.dead";
        using var unavailableBroker = new TcpListener(IPAddress.Loopback, 0);
        unavailableBroker.Start();
        var offlineEndpoint = $"amqp://127.0.0.1:{((IPEndPoint)unavailableBroker.LocalEndpoint).Port}/";
        var connectionString = $"Data Source={prefix};Mode=Memory;Cache=Shared;Pooling=False;Default Timeout=2";
        await using var sqlite = new SqliteConnection(connectionString);
        await sqlite.OpenAsync();
        var databaseOptions = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options;
        await using var seed = new AppDbContext(databaseOptions);
        await seed.Database.EnsureCreatedAsync();
        var product = new Product { Name = "Desk lamp", Barcode = "RABBIT-1", StockQuantity = 5, Price = 1m };
        seed.Products.Add(product);
        await seed.SaveChangesAsync();
        await seed.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER RejectSyntheticReceipt BEFORE INSERT ON ProcessedOrderReservations
            WHEN NEW.OrderId = 99999
            BEGIN
                SELECT RAISE(ABORT, 'Synthetic consumer write failure');
            END;
            """);

        await using var baseFactory = new ProductApiFactory(sqlite);
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:RabbitMq"] = offlineEndpoint,
                    ["OrderMessaging:Enabled"] = "true",
                    ["OrderMessaging:QueuePrefix"] = prefix
                }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));
            });
        });
        using var client = factory.CreateClient();
        var rabbitFactory = new ConnectionFactory { Uri = new Uri(endpoint), AutomaticRecoveryEnabled = false };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = timeout.Token;
        await using var connection = await rabbitFactory.CreateConnectionAsync(token);
        await using var probe = await connection.CreateChannelAsync(cancellationToken: token);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
            {
                Content = JsonContent.Create(new { items = new[] { new { productId = product.Id, quantity = 2 } } })
            };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
            using var result = await client.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.Created, result.StatusCode);

            var pending = await WaitForAsync(async () =>
            {
                await using var context = new AppDbContext(databaseOptions);
                var row = await context.OrderOutboxMessages.AsNoTracking().SingleOrDefaultAsync(token);
                // The first failure replaces the 30-second claim with an earlier retry.
                return row is { Attempts: 1 } && row.NextAttemptAtUtc <= DateTime.UtcNow.AddSeconds(3) ? row : null;
            }, token);
            Assert.Null(pending.PublishedAtUtc);
            factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:RabbitMq"] = endpoint;

            var outbox = await WaitForAsync(async () =>
            {
                await using var context = new AppDbContext(databaseOptions);
                return await context.OrderOutboxMessages.AsNoTracking()
                    .SingleOrDefaultAsync(row => row.PublishedAtUtc != null, token);
            }, token);
            var receipt = await WaitForAsync(async () =>
            {
                await using var context = new AppDbContext(databaseOptions);
                return await context.ProcessedOrderReservations.AsNoTracking()
                    .SingleOrDefaultAsync(entry => entry.EventId == outbox.Id, token);
            }, token);
            Assert.Equal(outbox.OrderId, receipt.OrderId);
            Assert.Equal(pending.Id, outbox.Id);
            Assert.Equal(2, outbox.Attempts);

            var duplicate = new OrderReservedEvent(receipt.EventId, receipt.OrderId,
                DateTime.SpecifyKind(receipt.ReservedAtUtc, DateTimeKind.Utc));
            await PublishAsync(probe, queue, duplicate, JsonSerializer.SerializeToUtf8Bytes(duplicate, JsonOptions), token);
            var malformed = duplicate with { EventId = Guid.NewGuid() };
            await PublishAsync(probe, queue, malformed, "{}"u8.ToArray(), token);
            var rejected = await WaitForAsync(() => probe.BasicGetAsync(deadQueue, autoAck: true, token), token);
            Assert.Equal(malformed.EventId.ToString("D"), rejected.BasicProperties.MessageId);

            var failing = duplicate with { EventId = Guid.NewGuid(), OrderId = 99999 };
            await PublishAsync(probe, queue, failing, JsonSerializer.SerializeToUtf8Bytes(failing, JsonOptions), token);
            var exhausted = await WaitForAsync(() => probe.BasicGetAsync(deadQueue, autoAck: true, token), token);
            Assert.Equal(failing.EventId.ToString("D"), exhausted.BasicProperties.MessageId);
            Assert.Equal("delivery_limit",
                System.Text.Encoding.UTF8.GetString(Assert.IsType<byte[]>(exhausted.BasicProperties.Headers!["x-first-death-reason"])));

            await using var verify = new AppDbContext(databaseOptions);
            Assert.Single(await verify.ProcessedOrderReservations.AsNoTracking().ToListAsync(token));
            Assert.Equal(3, (await verify.Products.AsNoTracking().SingleAsync(token)).StockQuantity);
        }
        finally
        {
            await factory.DisposeAsync();
            if (probe.IsOpen)
            {
                await probe.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false);
                await probe.QueueDeleteAsync(deadQueue, ifUnused: false, ifEmpty: false);
            }
        }
    }

    private static async Task<T> WaitForAsync<T>(Func<Task<T?>> read, CancellationToken token) where T : class
    {
        while (true)
        {
            var result = await read();
            if (result is not null)
            {
                return result;
            }

            await Task.Delay(100, token);
        }
    }

    private static ValueTask PublishAsync(IChannel channel, string queue, OrderReservedEvent message, byte[] body,
        CancellationToken token) =>
        channel.BasicPublishAsync("", queue, mandatory: true, new BasicProperties
        {
            Type = OrderReservedEvent.EventType,
            MessageId = message.EventId.ToString("D"),
            Persistent = true,
            ContentType = "application/json"
        }, body, token);

    private sealed class RabbitFactAttribute : FactAttribute
    {
        public RabbitFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RabbitTestSetting)))
            {
                Skip = $"Set {RabbitTestSetting} to an isolated RabbitMQ endpoint.";
            }
        }
    }
}
