using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Tests.Infrastructure;
using NebimLab.Application.Orders;
using StackExchange.Redis;
using Xunit.Abstractions;

namespace NebimLab.Api.Tests.Http;

public sealed class ProductCacheTests(ITestOutputHelper output)
{
    private const string RedisTestSetting = "NebimLab_TestRedis";

    [RedisFact]
    public async Task ProductDetailSkipsSqlOnHitsAndRefreshesAfterEveryVisibleChange()
    {
        var endpoint = Environment.GetEnvironmentVariable(RedisTestSetting)!;
        await using var redis = await ConnectionMultiplexer.ConnectAsync(endpoint);
        var database = redis.GetDatabase();
        await using var sqlite = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await sqlite.OpenAsync();
        await using var baseFactory = new ProductApiFactory(sqlite);
        var clock = new AdjustableClock();
        var prefix = "nebimlab-test-" + Guid.NewGuid().ToString("N");
        var reads = new ProductReads();
        await using var baselineFactory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddDbContext<AppDbContext>(options => options.AddInterceptors(reads))));
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Redis"] = endpoint,
                ["ProductCache:KeyPrefix"] = prefix
            }));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddDbContext<AppDbContext>(options => options.AddInterceptors(reads));
            });
        });
        await InitializeAsync(factory.Services);
        using var client = factory.CreateClient();
        using var baselineClient = baselineFactory.CreateClient();
        var id = await CreateProductAsync(client);
        var path = $"/api/products/{id}";
        var key = $"{prefix}:product-detail:v1:{id}";
        try
        {
            using var warmup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (((string?)await database.StringGetAsync(key))?.StartsWith('{') != true)
            {
                Assert.Equal(6, (await ReadAsync(client, path)).StockQuantity);
                await Task.Delay(25, warmup.Token);
            }
            var ttl = await database.KeyTimeToLiveAsync(key);
            Assert.InRange(ttl.GetValueOrDefault().TotalSeconds, 3, 15);
            _ = await ReadAsync(baselineClient, path);
            reads.Reset();
            var baseline = await MeasureAsync(baselineClient, path);
            Assert.Equal(30, reads.Reset());
            var warm = await MeasureAsync(client, path);
            Assert.Equal(0, reads.Reset());
            output.WriteLine($"30 requests per mode. SQLite-only median {baseline:F2} ms. Redis-hit median {warm:F2} ms.");

            // Invalidate after the read claims the key but before the SQL result can be published.
            await database.KeyDeleteAsync(key);
            reads.BeforeNextRead = () => database.KeyDeleteAsync(key);
            Assert.Equal(6, (await ReadAsync(client, path)).StockQuantity);
            Assert.Equal(1, reads.Reset());
            Assert.False(await database.KeyExistsAsync(key));
            Assert.Equal(6, (await ReadAsync(client, path)).StockQuantity);
            Assert.True(await database.KeyExpireAsync(key, TimeSpan.FromMilliseconds(100)));
            using var expiryTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (await database.KeyExistsAsync(key))
            {
                await Task.Delay(25, expiryTimeout.Token);
            }
            Assert.Equal(6, (await ReadAsync(client, path)).StockQuantity);
            Assert.True(await database.KeyExistsAsync(key));

            using var update = await client.PutAsJsonAsync(path,
                new { name = "Updated lamp", barcode = "CACHE", price = 2m, stockQuantity = 7 });
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            var updated = await ReadAsync(client, path);
            Assert.Equal(("Updated lamp", 2m, 7), (updated.Name, updated.Price, updated.StockQuantity));

            using var adjustment = await client.PostAsJsonAsync($"{path}/stock-movements", new { quantityDelta = 2 });
            Assert.Equal(HttpStatusCode.OK, adjustment.StatusCode);
            Assert.Equal(9, (await ReadAsync(client, path)).StockQuantity);

            long orderId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var orders = scope.ServiceProvider.GetRequiredService<OrderService>();
                var created = await orders.CreateAsync(Guid.NewGuid(), [new(id, 3)], CancellationToken.None);
                orderId = created.Order.Id;
            }
            Assert.Equal(6, (await ReadAsync(client, path)).StockQuantity);

            clock.UtcNow = clock.UtcNow.AddMinutes(15);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var orders = scope.ServiceProvider.GetRequiredService<OrderService>();
                Assert.True(await orders.TryExpireAsync(orderId, CancellationToken.None));
            }
            Assert.Equal(9, (await ReadAsync(client, path)).StockQuantity);

            using var delete = await client.DeleteAsync(path);
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
            using var missing = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally
        {
            await database.KeyDeleteAsync(key);
        }
    }

    [Fact]
    public async Task NonResponsiveCacheFallsBackToSqlAndAllowsWrites()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        await using var sqlite = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await sqlite.OpenAsync();
        await using var baseFactory = new ProductApiFactory(sqlite);
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Redis"] = endpoint,
                ["ProductCache:KeyPrefix"] = "outage-test"
            })));
        await InitializeAsync(factory.Services);
        using var client = factory.CreateClient();
        var id = await CreateProductAsync(client);
        var path = $"/api/products/{id}";

        Assert.Equal(6, (await ReadAsync(client, path)).StockQuantity);
        using var write = await client.PostAsJsonAsync($"{path}/stock-movements", new { quantityDelta = -2 });
        Assert.Equal(HttpStatusCode.OK, write.StatusCode);
        Assert.Equal(4, (await ReadAsync(client, path)).StockQuantity);
    }

    private static async Task InitializeAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
    }

    private static async Task<int> CreateProductAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/products",
            new { name = "Lamp", barcode = "CACHE", price = 1m, stockQuantity = 6 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductResponseDto>())!.Id;
    }

    private static async Task<ProductResponseDto> ReadAsync(HttpClient client, string path) =>
        Assert.IsType<ProductResponseDto>(await client.GetFromJsonAsync<ProductResponseDto>(path));

    private static async Task<double> MeasureAsync(HttpClient client, string path)
    {
        var times = new double[30];
        for (var i = 0; i < times.Length; i++)
        {
            var start = Stopwatch.GetTimestamp();
            Assert.Equal(6, (await ReadAsync(client, path)).StockQuantity);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        Array.Sort(times);
        return (times[14] + times[15]) / 2;
    }

    private sealed class ProductReads : DbCommandInterceptor
    {
        private int _count;
        public Func<Task>? BeforeNextRead { get; set; }

        public int Reset() => Interlocked.Exchange(ref _count, 0);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal) &&
                command.CommandText.Contains("FROM \"Products\"", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _count);
                var callback = BeforeNextRead;
                BeforeNextRead = null;
                if (callback is not null)
                {
                    await callback();
                }
            }
            return result;
        }
    }

    private sealed class AdjustableClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class RedisFactAttribute : FactAttribute
    {
        public RedisFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RedisTestSetting)))
            {
                Skip = $"Set {RedisTestSetting} to an isolated Redis 8.4+ endpoint.";
            }
        }
    }
}
