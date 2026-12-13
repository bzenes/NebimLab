using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NebimLab.Api.Data;
using NebimLab.Api.Models;
using NebimLab.Api.Services;
using NebimLab.Api.Tests.Infrastructure;

namespace NebimLab.Api.Tests.Http;

public class SupplierCatalogTests
{
    private const string ImportPath = "/api/integrations/supplier-catalog/import";
    private const string Feed = """
        {"items":[
            {"name":"Supplier version","barcode":"EXISTING","price":11.50},
            {"name":"Desk lamp","barcode":"SUP-001","price":12.34},
            {"name":"Desk lamp","barcode":"SUP-001","price":12.34}
        ]}
        """;

    [Fact]
    public async Task Import_RetriesTransientResponseAndDoesNotOverwriteExistingProducts()
    {
        var attempts = 0;
        using var handler = new SupplierHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://supplier.example/catalog/products.json", request.RequestUri?.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            var response = ++attempts == 1
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : Json(Feed);
            return Task.FromResult(response);
        });
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var baseFactory = new ProductApiFactory(connection);
        await using var factory = UseSupplier(baseFactory, handler);
        using var client = CreateClient(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await database.Database.EnsureCreatedAsync();
        database.Products.Add(new Product { Name = "Local version", Barcode = "EXISTING", Price = 1m, StockQuantity = 4 });
        await database.SaveChangesAsync();

        using var first = await client.PostAsync(ImportPath, null);
        using var second = await client.PostAsync(ImportPath, null);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(new SupplierCatalogImportResult(1, 2), await first.Content.ReadFromJsonAsync<SupplierCatalogImportResult>());
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(new SupplierCatalogImportResult(0, 3), await second.Content.ReadFromJsonAsync<SupplierCatalogImportResult>());
        Assert.Equal(3, attempts);
        var products = await database.Products.AsNoTracking().OrderBy(p => p.Barcode).ToListAsync();
        Assert.Collection(products, existing =>
        {
            Assert.Equal("Local version", existing.Name);
            Assert.Equal(1m, existing.Price);
            Assert.Equal(4, existing.StockQuantity);
        }, imported =>
        {
            Assert.Equal("SUP-001", imported.Barcode);
            Assert.Equal(12.34m, imported.Price);
            Assert.Equal(0, imported.StockQuantity);
        });
    }

    [Theory]
    [InlineData(200, "{malformed PRIVATE_PROVIDER_MESSAGE")]
    [InlineData(200, """
        {"items":[{"name":"Valid","barcode":"SUP-001","price":1},
                  {"name":"PRIVATE_PROVIDER_MESSAGE","barcode":"SUP-002","price":1.234}]}
        """)]
    [InlineData(401, "PRIVATE_PROVIDER_MESSAGE")]
    [InlineData(302, "PRIVATE_PROVIDER_MESSAGE")]
    public async Task Import_RejectsInvalidFeedOrPermanentStatusWithoutRetryOrWrites(int status, string body)
    {
        var attempts = 0;
        using var handler = new SupplierHandler((_, _) =>
        {
            attempts++;
            var response = Json(body);
            response.StatusCode = (HttpStatusCode)status;
            return Task.FromResult(response);
        });
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var baseFactory = new ProductApiFactory(connection);
        await using var factory = UseSupplier(baseFactory, handler);
        using var client = CreateClient(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await database.Database.EnsureCreatedAsync();

        using var response = await client.PostAsync(ImportPath, null);

        await AssertProblem(response, HttpStatusCode.BadGateway);
        Assert.DoesNotContain("PRIVATE_PROVIDER_MESSAGE", await response.Content.ReadAsStringAsync());
        Assert.Equal(1, attempts);
        Assert.Empty(await database.Products.ToListAsync());
    }

    [Fact]
    public async Task Import_RollsBackEarlierInsertsWhenALaterWriteFails()
    {
        using var handler = new SupplierHandler((_, _) => Task.FromResult(Json(Feed)));
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var baseFactory = new ProductApiFactory(connection);
        await using var factory = UseSupplier(baseFactory, handler);
        using var client = CreateClient(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await database.Database.EnsureCreatedAsync();
        await database.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER RejectSupplierProduct BEFORE INSERT ON Products
            WHEN NEW.Barcode = 'SUP-001'
            BEGIN
                SELECT RAISE(ABORT, 'Synthetic write failure');
            END;
            """);

        using var response = await client.PostAsync(ImportPath, null);

        await AssertProblem(response, HttpStatusCode.InternalServerError);
        Assert.Empty(await database.Products.ToListAsync());
    }

    [Fact]
    public async Task Import_CancelsASlowProviderAndReturnsGatewayTimeout()
    {
        var attempts = 0;
        using var handler = new SupplierHandler(async (_, cancellationToken) =>
        {
            attempts++;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return Json(Feed);
        });
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var baseFactory = new ProductApiFactory(connection);
        await using var factory = UseSupplier(baseFactory, handler, timeoutSeconds: "1");
        using var client = CreateClient(factory);

        using var response = await client.PostAsync(ImportPath, null);

        await AssertProblem(response, HttpStatusCode.GatewayTimeout);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task Import_StopsRetryingAfterThreeAttempts()
    {
        var attempts = 0;
        using var handler = new SupplierHandler((_, _) =>
        {
            attempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        });
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var baseFactory = new ProductApiFactory(connection);
        await using var factory = UseSupplier(baseFactory, handler);
        using var client = CreateClient(factory);

        using var response = await client.PostAsync(ImportPath, null);

        await AssertProblem(response, HttpStatusCode.BadGateway);
        Assert.Equal(3, attempts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Import_RejectsFeedsThatExceedTheSizeOrItemLimit(bool exceedByteLimit)
    {
        var body = exceedByteLimit
            ? "{\"items\":[]}" + new string(' ', 257 * 1024)
            : "{\"items\":[" + string.Join(",", Enumerable.Repeat("{\"name\":\"Lamp\",\"barcode\":\"SUP\",\"price\":1}", 101)) + "]}";
        using var handler = new SupplierHandler((_, _) => Task.FromResult(Json(body)));
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var baseFactory = new ProductApiFactory(connection);
        await using var factory = UseSupplier(baseFactory, handler);
        using var client = CreateClient(factory);

        using var response = await client.PostAsync(ImportPath, null);

        await AssertProblem(response, HttpStatusCode.BadGateway);
    }

    [Fact]
    public async Task Import_PropagatesCallerCancellationToProvider()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new SupplierHandler(async (_, cancellationToken) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return Json(Feed);
            }
            finally
            {
                canceled.TrySetResult();
            }
        });
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var baseFactory = new ProductApiFactory(connection);
        await using var factory = UseSupplier(baseFactory, handler, timeoutSeconds: "30");
        using var client = CreateClient(factory);
        using var cancellation = new CancellationTokenSource();
        var request = client.PostAsync(ImportPath, null, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await request);
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(null, "5")]
    [InlineData("http://supplier.example", "5")]
    [InlineData("https://user:password@supplier.example", "5")]
    [InlineData("https://supplier.example", "not-a-number")]
    public async Task Import_RejectsMissingOrUnsafeConfiguration(string? address, string timeoutSeconds)
    {
        using var handler = new SupplierHandler((_, _) => throw new InvalidOperationException("Unexpected supplier call."));
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var baseFactory = new ProductApiFactory(connection);
        await using var factory = UseSupplier(baseFactory, handler, address, timeoutSeconds);
        using var client = CreateClient(factory);

        using var response = await client.PostAsync(ImportPath, null);

        await AssertProblem(response, HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Import_RequiresCatalogWriteRole()
    {
        using var handler = new SupplierHandler((_, _) => throw new InvalidOperationException("Unexpected supplier call."));
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var baseFactory = new ProductApiFactory(connection);
        await using var factory = UseSupplier(baseFactory, handler);
        using var client = CreateClient(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create("ReadOnly"));

        using var response = await client.PostAsync(ImportPath, null);

        await AssertProblem(response, HttpStatusCode.Forbidden);
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode statusCode)
    {
        Assert.Equal(statusCode, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal((int)statusCode, problem.Status);
        Assert.Equal(Assert.Single(response.Headers.GetValues("X-Trace-Id")), problem.Extensions["traceId"]?.ToString());
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    private static WebApplicationFactory<Program> UseSupplier(ProductApiFactory factory, SupplierHandler handler,
        string? address = "https://supplier.example/catalog/", string timeoutSeconds = "5") =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SupplierCatalog:BaseAddress"] = address,
                ["SupplierCatalog:TimeoutSeconds"] = timeoutSeconds
            }));
            builder.ConfigureTestServices(services => services.AddHttpClient("SupplierCatalog")
                .ConfigurePrimaryHttpMessageHandler(() => handler));
        });

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed class SupplierHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
