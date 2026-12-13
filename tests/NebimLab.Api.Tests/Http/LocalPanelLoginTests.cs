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
using NebimLab.Api.Tests.Infrastructure;

namespace NebimLab.Api.Tests.Http;

public sealed class LocalPanelLoginTests : IDisposable
{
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
        JsonElement form, string origin = Origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        request.Headers.Add("Origin", origin);
        request.Headers.Add("X-NebimLab-CSRF", form.GetProperty("csrfToken").GetString());
        return await client.SendAsync(request);
    }

    public void Dispose() => File.Delete(accountFile);
}
