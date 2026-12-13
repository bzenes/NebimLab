using System.Net;
using System.Text.Json;

namespace NebimLab.Api.Infrastructure.SupplierCatalog;

internal sealed record SupplierProduct(string? Name, string? Barcode, decimal Price);

internal sealed class SupplierCatalogException(int statusCode, string detail) : Exception(detail)
{
    public int StatusCode { get; } = statusCode;

    internal static SupplierCatalogException InvalidResponse() =>
        new(StatusCodes.Status502BadGateway, "Tedarikçi kataloğundan geçerli bir yanıt alınamadı.");
}

public sealed class SupplierCatalogClient(
    HttpClient httpClient, IConfiguration configuration, IWebHostEnvironment environment, TimeProvider clock)
{
    internal const string ClientName = "SupplierCatalog";
    private const int MaxAttempts = 3;
    private const int MaxItems = 100;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict
    };

    internal async Task<IReadOnlyList<SupplierProduct?>> ReadAsync(CancellationToken cancellationToken)
    {
        var address = GetFeedAddress();
        var configuredTimeout = configuration["SupplierCatalog:TimeoutSeconds"] ?? "5";
        if (!int.TryParse(configuredTimeout, out var seconds) || seconds is < 1 or > 30)
        {
            throw InvalidConfiguration();
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds), clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var token = deadline.Token;

        try
        {
            using var response = await GetWithRetryAsync(address, token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw SupplierCatalogException.InvalidResponse();
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token);
            var feed = await JsonSerializer.DeserializeAsync<CatalogFeed>(stream, JsonOptions, token);
            return feed?.Items is { Count: <= MaxItems } items ? items : throw SupplierCatalogException.InvalidResponse();
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new SupplierCatalogException(StatusCodes.Status504GatewayTimeout,
                "Tedarikçi kataloğu zamanında yanıt vermedi.");
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            throw SupplierCatalogException.InvalidResponse();
        }
    }

    private Uri GetFeedAddress()
    {
        if (!Uri.TryCreate(configuration["SupplierCatalog:BaseAddress"], UriKind.Absolute, out var address) ||
            (address.Scheme != Uri.UriSchemeHttps &&
                !(environment.IsDevelopment() && address.IsLoopback && address.Scheme == Uri.UriSchemeHttp)) ||
            address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
        {
            throw InvalidConfiguration();
        }

        return new Uri(address.AbsoluteUri.TrimEnd('/') + "/products.json");
    }

    private async Task<HttpResponseMessage> GetWithRetryAsync(Uri address, CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            var delay = TimeSpan.FromMilliseconds(100 * attempt);
            try
            {
                // Buffering enforces MaxResponseContentBufferSize before JSON deserialization.
                var response = await httpClient.GetAsync(address, HttpCompletionOption.ResponseContentRead, token);
                if (attempt == MaxAttempts || !IsTransient(response.StatusCode))
                {
                    return response;
                }

                using (response)
                {
                    var retryAfter = response.Headers.RetryAfter;
                    var requestedDelay = retryAfter?.Delta ?? retryAfter?.Date - clock.GetUtcNow();
                    if (requestedDelay > delay)
                    {
                        delay = requestedDelay.Value;
                    }
                }
            }
            catch (HttpRequestException exception) when (attempt < MaxAttempts &&
                exception.HttpRequestError is HttpRequestError.ConnectionError or
                    HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded)
            {
                // The request is a read-only GET and can be sent again.
            }

            // Larger Retry-After values can wait for the shared deadline without overflowing Task.Delay.
            await Task.Delay(delay > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : delay, clock, token);
        }
    }

    private static bool IsTransient(HttpStatusCode status) => status is
        HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or
        HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private static SupplierCatalogException InvalidConfiguration() =>
        new(StatusCodes.Status503ServiceUnavailable, "Tedarikçi kataloğu bağlantı ayarları geçersiz veya eksik.");

    private sealed record CatalogFeed(List<SupplierProduct?>? Items);
}
