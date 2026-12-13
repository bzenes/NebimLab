using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text.Json;
using NebimLab.Api.DTOs.Products;
using StackExchange.Redis;

namespace NebimLab.Api.Infrastructure.Caching;

public sealed class ProductDetailCache : IAsyncDisposable
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FillLifetime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RedisBudget = TimeSpan.FromMilliseconds(150);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Lazy<Task<ConnectionMultiplexer>>? _connection;
    private readonly string? _prefix;
    private readonly Counter<long> _lookups;
    private readonly Counter<long> _errors;
    private readonly ILogger<ProductDetailCache> _logger;

    public ProductDetailCache(IConfiguration configuration, IMeterFactory meterFactory, ILogger<ProductDetailCache> logger)
    {
        _logger = logger;
        var meter = meterFactory.Create("NebimLab.ProductCache");
        _lookups = meter.CreateCounter<long>("nebimlab.product_cache.lookups");
        _errors = meter.CreateCounter<long>("nebimlab.product_cache.errors");
        var endpoint = configuration.GetConnectionString("Redis");
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return;
        }

        _prefix = configuration["ProductCache:KeyPrefix"];
        if (string.IsNullOrWhiteSpace(_prefix) || _prefix.Length > 60 ||
            _prefix.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
        {
            logger.LogWarning("Product cache is disabled because its key prefix is missing or invalid.");
            return;
        }

        try
        {
            var options = ConfigurationOptions.Parse(endpoint);
            if (options.EndPoints.Count == 0)
            {
                throw new ArgumentException("A Redis endpoint is required.");
            }
            options.AbortOnConnectFail = false;
            options.ConnectRetry = 0;
            options.ConnectTimeout = 500;
            options.AsyncTimeout = 500;
            options.BacklogPolicy = BacklogPolicy.FailFast;
            _connection = new Lazy<Task<ConnectionMultiplexer>>(() => ConnectionMultiplexer.ConnectAsync(options));
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            logger.LogWarning("Product cache is disabled because its connection configuration is invalid.");
        }
    }

    internal bool IsEnabled => _connection is not null;

    internal async Task<ProductResponseDto?> GetOrLoadAsync(int id,
        Func<CancellationToken, Task<ProductResponseDto?>> load, CancellationToken cancellationToken)
    {
        if (_connection is null)
        {
            return await load(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var key = Key(id);
        var marker = "#" + Guid.NewGuid().ToString("N");
        IDatabase? database = null;
        var ownsFill = false;
        var outcome = "miss";
        using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            budget.CancelAfter(RedisBudget);
            try
            {
                database = (await _connection.Value.WaitAsync(budget.Token)).GetDatabase();
                var value = (string?)await database.StringGetAsync(key).WaitAsync(budget.Token);
                if (value is not null && !value.StartsWith('#'))
                {
                    var cached = JsonSerializer.Deserialize<ProductResponseDto>(value, JsonOptions);
                    if (cached?.Id == id)
                    {
                        _lookups.Add(1, new KeyValuePair<string, object?>("outcome", "hit"));
                        return cached;
                    }
                }

                if (value is null)
                {
                    ownsFill = await database.StringSetAsync(key, marker, FillLifetime, when: When.NotExists)
                        .WaitAsync(budget.Token);
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                exception is RedisException or JsonException or OperationCanceledException)
            {
                outcome = "fallback";
                RecordError("read");
            }
        }

        _lookups.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
        var product = await load(cancellationToken);
        if (product is not null && ownsFill)
        {
            try
            {
                // A committed write may have deleted this marker while the SQL read was in flight.
                await database!.StringSetAsync(key, JsonSerializer.Serialize(product, JsonOptions),
                        CacheLifetime, ValueCondition.Equal(marker))
                    .WaitAsync(RedisBudget, cancellationToken);
            }
            catch (Exception exception) when (exception is RedisException or TimeoutException)
            {
                RecordError("fill");
            }
        }

        return product;
    }

    internal Task InvalidateAsync(int id) => InvalidateAsync([id]);

    internal async Task InvalidateAsync(IReadOnlyCollection<int> ids)
    {
        if (_connection is null || ids.Count == 0)
        {
            return;
        }

        // Invalidation follows the commit, so request cancellation must not skip it.
        using var budget = new CancellationTokenSource(RedisBudget);
        try
        {
            var database = (await _connection.Value.WaitAsync(budget.Token)).GetDatabase();
            await Task.WhenAll(ids.Select(id => database.KeyDeleteAsync(Key(id)))).WaitAsync(budget.Token);
        }
        catch (Exception exception) when (exception is RedisException or OperationCanceledException)
        {
            RecordError("invalidate");
            _logger.LogWarning("Product cache invalidation failed for {ProductCount} products with {ExceptionType}.",
                ids.Count, exception.GetType().Name);
        }
    }

    private RedisKey Key(int id) => $"{_prefix}:product-detail:v1:{id.ToString(CultureInfo.InvariantCulture)}";

    private void RecordError(string operation) =>
        _errors.Add(1, new KeyValuePair<string, object?>("operation", operation));

    public async ValueTask DisposeAsync()
    {
        if (_connection?.IsValueCreated != true)
        {
            return;
        }

        try
        {
            var connection = await _connection.Value;
            await connection.DisposeAsync();
        }
        catch (RedisException)
        {
            // A failed connection has nothing to close.
        }
    }
}
