using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Orders;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Tests.Infrastructure;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.Tests.Http;

public sealed class LocalPanelLoginTests : IDisposable
{
    private const string BrowserScriptSetting = "NebimLab_TestBrowserScript";
    private const string Origin = "http://localhost";
    private const string FormPath = "/api/panel/auth/form";
    private const string SessionPath = "/api/panel/session";
    private const string TestPassword = "Synthetic-password-42";
    private readonly string accountFile = Path.Combine(Path.GetTempPath(), $"nebimlab-accounts-{Guid.NewGuid():N}.json");

    [Fact]
    public async Task FirstSetupLoginAndLogoutUseCookiesAndRejectCrossOriginWrites()
    {
        await using var sqlite = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await sqlite.OpenAsync();
        await using var baseFactory = new ProductApiFactory(sqlite, signInAsAdmin: false);
        await using var factory = Configure(baseFactory, allowSetup: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        }
        using var client = CreateClient(factory);
        using var anonymous = await client.GetAsync(SessionPath);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var first = await ReadFormAsync(client);
        Assert.True(first.GetProperty("needsSetup").GetBoolean());
        var credential = new { userName = "LocalAdmin", password = TestPassword };
        using var blocked = await PostAsync(client, "/api/panel/auth/setup", credential, first, "http://other.local");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.False(File.Exists(accountFile));

        using var setup = await PostAsync(client, "/api/panel/auth/setup", credential, first);
        Assert.Equal(HttpStatusCode.NoContent, setup.StatusCode);
        var cookie = Assert.Single(setup.Headers.GetValues("Set-Cookie"), value => value.StartsWith("NebimLab.Panel="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TestPassword, await File.ReadAllTextAsync(accountFile));
        using var session = await client.GetAsync(SessionPath);
        var access = await session.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(access.GetProperty("canWrite").GetBoolean());
        Assert.Equal("LocalAdmin", access.GetProperty("userName").GetString());

        var authenticated = await ReadFormAsync(client);
        Assert.False(authenticated.GetProperty("needsSetup").GetBoolean());
        using var repeated = await PostAsync(client, "/api/panel/auth/setup", credential, authenticated);
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);

        var product = new { name = "Desk lamp", barcode = "LOGIN-1", price = 10m, stockQuantity = 2 };
        using var withoutCsrf = await client.PostAsJsonAsync("/api/products", product);
        Assert.Equal(HttpStatusCode.Forbidden, withoutCsrf.StatusCode);
        using var wrongIdentityCsrf = await PostAsync(client, "/api/products", product, first);
        Assert.Equal(HttpStatusCode.Forbidden, wrongIdentityCsrf.StatusCode);
        using var created = await PostAsync(client, "/api/products", product, authenticated);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var logout = await PostAsync(client, "/api/panel/auth/logout", null, authenticated);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var ended = await client.GetAsync(SessionPath);
        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        var signedOut = await ReadFormAsync(client);
        using var badLogin = await PostAsync(client, "/api/panel/auth/login",
            new { userName = "LocalAdmin", password = "wrong-password" }, signedOut);
        Assert.Equal(HttpStatusCode.Unauthorized, badLogin.StatusCode);
        using var goodLogin = await PostAsync(client, "/api/panel/auth/login", credential, signedOut);
        Assert.Equal(HttpStatusCode.NoContent, goodLogin.StatusCode);
    }

    [Fact]
    public async Task ReadOnlyCookieCannotWriteAndSetupAndOffHostRequestsAreBlocked()
    {
        var user = new object();
        var passwordHash = new PasswordHasher<object>().HashPassword(user, TestPassword);
        await File.WriteAllTextAsync(accountFile,
            JsonSerializer.Serialize(new[] { new { UserName = "Viewer", Role = "ReadOnly", PasswordHash = passwordHash } }));
        await using var sqlite = new SqliteConnection("Data Source=:memory:");
        await using var baseFactory = new ProductApiFactory(sqlite, signInAsAdmin: false);
        await using var factory = Configure(baseFactory, allowSetup: false);
        using var client = CreateClient(factory);
        using var offHost = await client.GetAsync("http://remote.example/api/panel/auth/form");
        Assert.Equal(HttpStatusCode.NotFound, offHost.StatusCode);
        var form = await ReadFormAsync(client);
        Assert.False(form.GetProperty("setupEnabled").GetBoolean());
        using var setup = await PostAsync(client, "/api/panel/auth/setup", new { userName = "Admin", password = TestPassword }, form);
        Assert.Equal(HttpStatusCode.Forbidden, setup.StatusCode);
        using var login = await PostAsync(client, "/api/panel/auth/login", new { userName = "viewer", password = TestPassword }, form);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var access = await client.GetFromJsonAsync<JsonElement>(SessionPath);
        Assert.False(access.GetProperty("canWrite").GetBoolean());
        var loggedIn = await ReadFormAsync(client);
        using var forbidden = await PostAsync(client, "/api/products",
            new { name = "Lamp", barcode = "PANEL-2", price = 1m }, loggedIn);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task FreshLocalPanelSessionCanRunCatalogStockAndOrderWorkflow()
    {
        await using var sqlite = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await sqlite.OpenAsync();
        await using var baseFactory = new ProductApiFactory(sqlite, signInAsAdmin: false);
        await using var factory = Configure(baseFactory, allowSetup: true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        }

        using var client = CreateClient(factory);
        var credentials = new { userName = "WorkflowAdmin", password = TestPassword };
        var setupForm = await ReadFormAsync(client);
        Assert.True(setupForm.GetProperty("needsSetup").GetBoolean());
        using var setup = await PostAsync(client, "/api/panel/auth/setup", credentials, setupForm);
        Assert.Equal(HttpStatusCode.NoContent, setup.StatusCode);
        using var firstLogout = await PostAsync(client, "/api/panel/auth/logout", null, await ReadFormAsync(client));
        Assert.Equal(HttpStatusCode.NoContent, firstLogout.StatusCode);
        using var login = await PostAsync(client, "/api/panel/auth/login", credentials, await ReadFormAsync(client));
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var form = await ReadFormAsync(client);

        using var category = await PostAsync(client, "/api/categories", new { name = "Lighting" }, form);
        Assert.Equal(HttpStatusCode.Created, category.StatusCode);
        var categoryId = (await category.Content.ReadFromJsonAsync<CategoryDto>())!.Id;
        using var product = await PostAsync(client, "/api/products", new
        {
            name = "Desk lamp", barcode = "PANEL-WORKFLOW", price = 10.25m, stockQuantity = 0, categoryId
        }, form);
        Assert.Equal(HttpStatusCode.Created, product.StatusCode);
        var productId = (await product.Content.ReadFromJsonAsync<ProductResponseDto>())!.Id;
        var stockPath = $"/api/products/{productId}/stock-movements";
        var catalogPath = $"/api/products?categoryId={categoryId}";
        using var receipt = await PostAsync(client, stockPath, new { quantityDelta = 10 }, form);
        Assert.Equal(HttpStatusCode.OK, receipt.StatusCode);
        await AssertCatalogStockAsync(10);

        var firstKey = Guid.NewGuid();
        var firstRequest = new CreateOrderDto([new(productId, 4)]);
        using var first = await PostAsync(client, "/api/orders", firstRequest, form, idempotencyKey: firstKey);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstOrder = (await first.Content.ReadFromJsonAsync<OrderDto>())!;
        Assert.Equal(OrderStatus.Reserved, firstOrder.Status);
        using var replay = await PostAsync(client, "/api/orders", firstRequest, form, idempotencyKey: firstKey);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(firstOrder.Id, (await replay.Content.ReadFromJsonAsync<OrderDto>())!.Id);
        await AssertCatalogStockAsync(6);

        using var cancelled = await PostAsync(client, $"/api/orders/{firstOrder.Id}/cancel", null, form);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(OrderStatus.Cancelled, (await cancelled.Content.ReadFromJsonAsync<OrderDto>())!.Status);
        await AssertCatalogStockAsync(10);

        var secondRequest = new CreateOrderDto([new(productId, 6)]);
        using var second = await PostAsync(client, "/api/orders", secondRequest, form, idempotencyKey: Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var secondOrder = (await second.Content.ReadFromJsonAsync<OrderDto>())!;
        using var fulfilled = await PostAsync(client, $"/api/orders/{secondOrder.Id}/fulfill", null, form);
        Assert.Equal(HttpStatusCode.OK, fulfilled.StatusCode);
        Assert.Equal(OrderStatus.Fulfilled, (await fulfilled.Content.ReadFromJsonAsync<OrderDto>())!.Status);
        await AssertCatalogStockAsync(4);
        var movements = await client.GetFromJsonAsync<List<StockMovementDto>>(stockPath);
        Assert.NotNull(movements);
        Assert.Equal(new[] { (-6, 4), (4, 10), (-4, 6), (10, 10) },
            movements.Select(movement => (movement.QuantityDelta, movement.BalanceAfter)));

        using var logout = await PostAsync(client, "/api/panel/auth/logout", null, form);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var signedOut = await client.GetAsync("/api/orders");
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);

        async Task AssertCatalogStockAsync(int stock)
        {
            var products = await client.GetFromJsonAsync<List<ProductResponseDto>>(catalogPath);
            Assert.NotNull(products);
            var listed = Assert.Single(products);
            Assert.Equal((productId, (int?)categoryId, stock), (listed.Id, listed.CategoryId, listed.StockQuantity));
        }
    }

    [BrowserFact]
    public async Task ChromiumCompletesTheLocalPanelWorkflow()
    {
        await using var sqlite = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await sqlite.OpenAsync();
        await using var baseFactory = new ProductApiFactory(sqlite, signInAsAdmin: false);
        await using var factory = Configure(baseFactory, allowSetup: true);
        factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var client = factory.CreateClient();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        }

        var script = Environment.GetEnvironmentVariable(BrowserScriptSetting)!;
        Assert.True(File.Exists(script), $"Browser workflow script not found: {script}");
        var start = new ProcessStartInfo("node")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(Path.GetFullPath(script));
        start.ArgumentList.Add(client.BaseAddress!.GetLeftPart(UriPartial.Authority));

        using var browser = Process.Start(start)!;
        var output = browser.StandardOutput.ReadToEndAsync();
        var errors = browser.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await browser.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!browser.HasExited)
            {
                browser.Kill(entireProcessTree: true);
            }
            throw new TimeoutException("The local Chromium workflow did not finish within 90 seconds.");
        }

        Assert.True(browser.ExitCode == 0, $"Chromium workflow failed.{Environment.NewLine}{await output}{await errors}");
    }

    private WebApplicationFactory<Program> Configure(ProductApiFactory factory, bool allowSetup) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LocalPanel:AccountsFile"] = accountFile,
                ["LocalPanel:AllowSetup"] = allowSetup.ToString(),
                ["Deployment:HttpsRedirection"] = "false"
            }));
        });

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Origin), AllowAutoRedirect = false });

    private static Task<JsonElement> ReadFormAsync(HttpClient client) => client.GetFromJsonAsync<JsonElement>(FormPath);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object? body,
        JsonElement form, string origin = Origin, Guid? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        request.Headers.Add("Origin", origin);
        request.Headers.Add("X-NebimLab-CSRF", form.GetProperty("csrfToken").GetString());
        if (idempotencyKey is Guid key)
        {
            request.Headers.Add("Idempotency-Key", key.ToString());
        }
        return await client.SendAsync(request);
    }

    public void Dispose() => File.Delete(accountFile);

    private sealed class BrowserFactAttribute : FactAttribute
    {
        public BrowserFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(BrowserScriptSetting)))
            {
                Skip = $"Set {BrowserScriptSetting} to the local panel workflow script.";
            }
        }
    }
}
