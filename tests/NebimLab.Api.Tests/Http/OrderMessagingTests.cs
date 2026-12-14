using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NebimLab.Api.Data;
using NebimLab.Api.Infrastructure.Messaging;
using NebimLab.Api.Infrastructure.Orders;
using NebimLab.Api.Models;
using NebimLab.Api.Tests.Infrastructure;
using NebimLab.Application.Orders;
using RabbitMQ.Client;

namespace NebimLab.Api.Tests.Http;

public sealed partial class OrderMessagingTests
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

    [SqlServerRabbitFact]
    public async Task ConcurrentSqlServerDispatchersPublishEveryOutboxEventOnce()
    {
        var endpoint = Environment.GetEnvironmentVariable(RabbitTestSetting)!;
        var prefix = "nebimlab-test-" + Guid.NewGuid().ToString("N");
        var queue = $"{prefix}.{OrderReservedEvent.EventType}";
        await using var schema = new SqlServerTestSchema(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)!);
        await schema.InitializeAsync();
        await using var baseFactory = new ProductApiFactory(schema.Configure);
        await using var firstHost = ConfigureRabbitHost(baseFactory, endpoint, prefix, "Api");
        await using var secondHost = ConfigureRabbitHost(baseFactory, endpoint, prefix, "Api");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var rabbit = new ConnectionFactory { Uri = new Uri(endpoint), AutomaticRecoveryEnabled = false };
        await using var connection = await rabbit.CreateConnectionAsync(token);
        await using var probe = await connection.CreateChannelAsync(cancellationToken: token);
        try
        {
            await using var firstScope = firstHost.Services.CreateAsyncScope();
            await using var secondScope = secondHost.Services.CreateAsyncScope();
            var firstContext = firstScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var secondContext = secondScope.ServiceProvider.GetRequiredService<AppDbContext>();
            // Keep each verified session open so setup does not reconnect for every order query.
            await firstContext.Database.OpenConnectionAsync(token);
            await secondContext.Database.OpenConnectionAsync(token);
            var product = new Product { Name = "Outbox test product", Barcode = "OUTBOX-RACE", StockQuantity = 40, Price = 5m };
            firstContext.Products.Add(product);
            await firstContext.SaveChangesAsync(token);
            var service = firstScope.ServiceProvider.GetRequiredService<OrderService>();
            for (var index = 0; index < 40; index++)
            {
                await service.CreateAsync(Guid.NewGuid(), [new(product.Id, 1)], token);
            }
            var expected = await firstContext.OrderOutboxMessages.AsNoTracking().ToDictionaryAsync(row => row.Id, token);
            Assert.Equal(40, expected.Count);

            var firstPublisher = firstScope.ServiceProvider.GetRequiredService<IOrderEventPublisher>();
            var secondPublisher = secondScope.ServiceProvider.GetRequiredService<IOrderEventPublisher>();
            Assert.NotSame(firstPublisher, secondPublisher);
            var overlap = new FirstPublishOverlap();
            var first = new OrderOutboxDispatcher(firstContext, new OverlappingPublisher(firstPublisher, overlap),
                TimeProvider.System, NullLogger<OrderOutboxDispatcher>.Instance);
            var second = new OrderOutboxDispatcher(secondContext, new OverlappingPublisher(secondPublisher, overlap),
                TimeProvider.System, NullLogger<OrderOutboxDispatcher>.Instance);
            await Task.WhenAll(first.DispatchAsync(token), second.DispatchAsync(token));
            Assert.Equal(2, overlap.Arrivals);
            await first.DispatchAsync(token); // Drain the next page after the two overlapping dispatches.

            var sent = await secondContext.OrderOutboxMessages.AsNoTracking().ToListAsync(token);
            Assert.Equal(40, sent.Count);
            Assert.All(sent, item => Assert.Equal((1, true), (item.Attempts, item.PublishedAtUtc.HasValue)));
            var delivered = new HashSet<Guid>();
            for (var index = 0; index < expected.Count; index++)
            {
                var delivery = await WaitForAsync(() => probe.BasicGetAsync(queue, autoAck: false, token), token);
                var message = JsonSerializer.Deserialize<OrderReservedEvent>(delivery.Body.Span, JsonOptions);
                Assert.NotNull(message);
                Assert.Equal(expected[message.EventId].OrderId, message.OrderId);
                Assert.Equal(message.EventId.ToString("D"), delivery.BasicProperties.MessageId);
                Assert.True(delivered.Add(message.EventId));
                await probe.BasicAckAsync(delivery.DeliveryTag, multiple: false, token);
            }
            Assert.True(delivered.SetEquals(expected.Keys));
            Assert.Null(await probe.BasicGetAsync(queue, autoAck: false, token));
        }
        finally
        {
            await firstHost.DisposeAsync();
            await secondHost.DisposeAsync();
            if (probe.IsOpen)
            {
                await probe.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false);
                await probe.QueueDeleteAsync($"{queue}.dead", ifUnused: false, ifEmpty: false);
            }
        }
    }

    [SqlServerRabbitFact]
    public async Task ConfirmedSelectiveDeadLetterReplayIsIdempotentOnSqlServer()
    {
        var endpoint = Environment.GetEnvironmentVariable(RabbitTestSetting)!;
        var prefix = "nebimlab-test-" + Guid.NewGuid().ToString("N");
        var queue = $"{prefix}.{OrderReservedEvent.EventType}";
        var deadQueue = $"{queue}.dead";
        var message = new OrderReservedEvent(Guid.NewGuid(), 1, DateTimeOffset.UtcNow);
        var failure = new BlockReceipt(message.EventId);
        await using var schema = new SqlServerTestSchema(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)!);
        await schema.InitializeAsync();
        await using var baseFactory = new ProductApiFactory(options =>
        {
            schema.Configure(options);
            options.AddInterceptors(failure);
        });
        await using var worker = ConfigureRabbitHost(baseFactory, endpoint, prefix, "Worker");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        var rabbit = new ConnectionFactory { Uri = new Uri(endpoint), AutomaticRecoveryEnabled = false };
        await using var connection = await rabbit.CreateConnectionAsync(token);
        await using var probe = await connection.CreateChannelAsync(new CreateChannelOptions(true, true), token);
        try
        {
            // Publishing a valid shape through the application publisher creates the queues even if the worker starts later.
            await worker.Services.GetRequiredService<IOrderEventPublisher>().PublishAsync(message, token);
            var selected = await WaitForAsync(() => probe.BasicGetAsync(deadQueue, autoAck: false, token), token);
            Assert.Equal(message.EventId.ToString("D"), selected.BasicProperties.MessageId);
            Assert.Equal("delivery_limit", System.Text.Encoding.UTF8.GetString(
                Assert.IsType<byte[]>(selected.BasicProperties.Headers!["x-first-death-reason"])));
            var payload = selected.Body.ToArray();
            Assert.Equal(message, JsonSerializer.Deserialize<OrderReservedEvent>(payload, JsonOptions));
            Assert.Null(await ReadReceiptAsync(message.EventId));

            failure.AllowWrites();
            await PublishAsync(probe, queue, message, payload, token);
            // Simulate a replay process stopping after broker confirmation but before acknowledging the DLQ delivery.
            await probe.BasicNackAsync(selected.DeliveryTag, multiple: false, requeue: true, token);
            var firstReceipt = await WaitForAsync(() => ReadReceiptAsync(message.EventId), token);
            var retry = await WaitForAsync(() => probe.BasicGetAsync(deadQueue, autoAck: false, token), token);
            Assert.Equal(message.EventId.ToString("D"), retry.BasicProperties.MessageId);
            await PublishAsync(probe, queue, message, retry.Body.ToArray(), token);
            await probe.BasicAckAsync(retry.DeliveryTag, multiple: false, token);

            var malformed = message with { EventId = Guid.NewGuid() };
            await PublishAsync(probe, queue, malformed, "{}"u8.ToArray(), token);
            var untouched = await WaitForAsync(() => probe.BasicGetAsync(deadQueue, autoAck: false, token), token);
            Assert.Equal(malformed.EventId.ToString("D"), untouched.BasicProperties.MessageId);
            await probe.BasicNackAsync(untouched.DeliveryTag, multiple: false, requeue: true, token);
            var quarantined = await WaitForAsync(() => probe.BasicGetAsync(deadQueue, autoAck: false, token), token);
            Assert.Equal(malformed.EventId.ToString("D"), quarantined.BasicProperties.MessageId);
            await probe.BasicNackAsync(quarantined.DeliveryTag, multiple: false, requeue: true, token);

            await using var scope = worker.Services.CreateAsyncScope();
            var receipts = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .ProcessedOrderReservations.AsNoTracking().ToListAsync(token);
            var receipt = Assert.Single(receipts);
            Assert.Equal((message.EventId, message.OrderId, firstReceipt.ReceivedAtUtc),
                (receipt.EventId, receipt.OrderId, receipt.ReceivedAtUtc));
        }
        finally
        {
            await worker.DisposeAsync();
            if (probe.IsOpen)
            {
                await probe.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false);
                await probe.QueueDeleteAsync(deadQueue, ifUnused: false, ifEmpty: false);
            }
        }

        async Task<ProcessedOrderReservation?> ReadReceiptAsync(Guid eventId)
        {
            await using var scope = worker.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().ProcessedOrderReservations
                .AsNoTracking().SingleOrDefaultAsync(receipt => receipt.EventId == eventId, token);
        }
    }

    [RabbitFact]
    public async Task MessagingMetricsReportDepthAndOmitTheBrokerSampleDuringAnOutage()
    {
        const string pendingMetric = "nebimlab.order_messaging.outbox.pending";
        const string deadMetric = "nebimlab.order_messaging.dlq.ready";
        var endpoint = Environment.GetEnvironmentVariable(RabbitTestSetting)!;
        var prefix = "nebimlab-test-" + Guid.NewGuid().ToString("N");
        var queue = $"{prefix}.{OrderReservedEvent.EventType}";
        var deadQueue = $"{queue}.dead";
        var connectionString = $"Data Source={prefix};Mode=Memory;Cache=Shared;Pooling=False";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options;
        await using var seed = new AppDbContext(dbOptions);
        await seed.Database.EnsureCreatedAsync();
        var product = new Product { Name = "Metric product", Barcode = "METRIC-RABBIT", StockQuantity = 2, Price = 1m };
        seed.Products.Add(product);
        await seed.SaveChangesAsync();
        var future = new SweepClock { UtcNow = DateTimeOffset.UtcNow.AddHours(1) };
        var service = new OrderService(new EfOrderStore(seed, messaging: Options.Create(
            new OrderMessagingOptions { Enabled = true })), future);
        await service.CreateAsync(Guid.NewGuid(), [new(product.Id, 1)], CancellationToken.None);

        using var offline = new TcpListener(IPAddress.Loopback, 0);
        offline.Start();
        var unavailable = $"amqp://127.0.0.1:{((IPEndPoint)offline.LocalEndpoint).Port}/";
        var metrics = new Dictionary<string, long>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Meter.Name == "NebimLab.OrderMessaging")
            {
                owner.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) => metrics[instrument.Name] = value);
        listener.Start();

        await using var baseFactory = new ProductApiFactory(options => options.UseSqlite(connectionString));
        await using var configured = ConfigureRabbitHost(baseFactory, endpoint, prefix, "Worker");
        await using var worker = configured.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider, MessagingSampleClock>()));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = deadline.Token;
        var rabbit = new ConnectionFactory { Uri = new Uri(endpoint), AutomaticRecoveryEnabled = false };
        await using var connection = await rabbit.CreateConnectionAsync(token);
        await using var probe = await connection.CreateChannelAsync(new CreateChannelOptions(true, true), token);
        try
        {
            var marker = new OrderReservedEvent(Guid.NewGuid(), 1, DateTimeOffset.UtcNow);
            await worker.Services.GetRequiredService<IOrderEventPublisher>().PublishAsync(marker, token);
            await WaitForMetricsAsync(deadLetters: 0);

            await PublishAsync(probe, queue, marker with { EventId = Guid.NewGuid() }, "{}"u8.ToArray(), token);
            await WaitForMetricsAsync(deadLetters: 1);

            var configuration = worker.Services.GetRequiredService<IConfiguration>();
            configuration["ConnectionStrings:RabbitMq"] = unavailable;
            await WaitForMetricsAsync(deadLetters: null);
            configuration["ConnectionStrings:RabbitMq"] = endpoint;
            await WaitForMetricsAsync(deadLetters: 1);
        }
        finally
        {
            await worker.DisposeAsync();
            if (probe.IsOpen)
            {
                await probe.QueueDeleteAsync(queue, ifUnused: false, ifEmpty: false);
                await probe.QueueDeleteAsync(deadQueue, ifUnused: false, ifEmpty: false);
            }
        }

        async Task WaitForMetricsAsync(long? deadLetters)
        {
            await WaitForAsync(() =>
            {
                metrics.Clear();
                listener.RecordObservableInstruments();
                var matches = metrics.TryGetValue(pendingMetric, out var pending) && pending == 1 &&
                    (metrics.TryGetValue(deadMetric, out var ready) ? ready == deadLetters : deadLetters is null);
                return Task.FromResult(matches ? metrics : null);
            }, token);
        }
    }

    private sealed class MessagingSampleClock : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime == TimeSpan.FromSeconds(30) ? TimeSpan.FromMilliseconds(100) : dueTime, period);
    }

    private static WebApplicationFactory<Program> ConfigureRabbitHost(ProductApiFactory factory, string endpoint,
        string prefix, string role) => factory.WithWebHostBuilder(builder =>
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:RabbitMq"] = endpoint,
                ["OrderMessaging:Enabled"] = "true",
                ["OrderMessaging:QueuePrefix"] = prefix,
                ["Deployment:Role"] = role
            })));

    private sealed class FirstPublishOverlap
    {
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;
        public int Arrivals => Volatile.Read(ref _arrivals);

        public Task JoinAsync(CancellationToken token)
        {
            if (Interlocked.Increment(ref _arrivals) == 2)
            {
                _ready.SetResult();
            }
            return _ready.Task.WaitAsync(token);
        }
    }

    private sealed class OverlappingPublisher(IOrderEventPublisher publisher, FirstPublishOverlap overlap) : IOrderEventPublisher
    {
        private bool _started;

        public async Task PublishAsync(OrderReservedEvent message, CancellationToken cancellationToken)
        {
            if (!_started)
            {
                _started = true;
                await overlap.JoinAsync(cancellationToken);
            }
            await publisher.PublishAsync(message, cancellationToken);
        }
    }

    private sealed class BlockReceipt(Guid eventId) : SaveChangesInterceptor
    {
        private int _blocked = 1;

        public void AllowWrites() => Volatile.Write(ref _blocked, 0);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _blocked) == 1 && eventData.Context!.ChangeTracker.Entries<ProcessedOrderReservation>()
                .Any(entry => entry.State == EntityState.Added && entry.Entity.EventId == eventId))
            {
                throw new InvalidOperationException("Synthetic temporary receipt failure.");
            }
            return ValueTask.FromResult(result);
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

    private sealed class SqlServerRabbitFactAttribute : FactAttribute
    {
        public SqlServerRabbitFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RabbitTestSetting)) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)))
            {
                Skip = $"Set {RabbitTestSetting} and {SqlServerTestSchema.ConnectionSetting} to isolated endpoints.";
            }
        }
    }
}
