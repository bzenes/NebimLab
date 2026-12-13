using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using NebimLab.Api.Tests.Infrastructure;

namespace NebimLab.Api.Tests.Http;

public sealed class CatalogPanelTests
{
    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized, false, false, false, false, false)]
    [InlineData("ReadOnly", HttpStatusCode.OK, false, false, false, false, false)]
    [InlineData("Warehouse", HttpStatusCode.OK, false, true, true, false, true)]
    [InlineData("Sales", HttpStatusCode.OK, false, false, true, true, false)]
    [InlineData("Admin", HttpStatusCode.OK, true, true, true, true, true)]
    public async Task CatalogPanelUsesServerPolicyToReportWriteAccess(string? role, HttpStatusCode status,
        bool canWrite, bool canManageStock, bool canReadOrders, bool canPlaceOrders, bool canFulfillOrders)
    {
        await using var sqlite = new SqliteConnection("Data Source=:memory:");
        await using var baseFactory = new ProductApiFactory(sqlite, signInAsAdmin: false);
        await using var factory = baseFactory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        if (role is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(role));
        }

        using var response = await client.GetAsync("/api/panel/session");

        Assert.Equal(status, response.StatusCode);
        if (response.IsSuccessStatusCode)
        {
            var access = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(canWrite, access.GetProperty("canWrite").GetBoolean());
            Assert.Equal(canManageStock, access.GetProperty("canManageStock").GetBoolean());
            Assert.Equal(canReadOrders, access.GetProperty("canReadOrders").GetBoolean());
            Assert.Equal(canPlaceOrders, access.GetProperty("canPlaceOrders").GetBoolean());
            Assert.Equal(canFulfillOrders, access.GetProperty("canFulfillOrders").GetBoolean());
            Assert.Equal(true, response.Headers.CacheControl?.NoStore);
        }
    }

    [Theory]
    [InlineData("Development", "Api", true)]
    [InlineData("Development", "Worker", false)]
    [InlineData("Production", "Api", false)]
    public async Task CatalogPanelIsServedOnlyByTheDevelopmentApi(string environment, string role, bool available)
    {
        await using var sqlite = new SqliteConnection("Data Source=:memory:");
        await using var baseFactory = new ProductApiFactory(sqlite, signInAsAdmin: false);
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Deployment:Role"] = role,
                    ["Deployment:HttpsRedirection"] = "false"
                }));
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        using var page = await client.GetAsync("/panel");

        if (!available)
        {
            Assert.NotEqual(HttpStatusCode.OK, page.StatusCode);
            using var script = await client.GetAsync("/panel/catalog.js");
            Assert.NotEqual(HttpStatusCode.OK, script.StatusCode);
            return;
        }

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("/panel/", page.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Contains("Ürün kataloğu", await page.Content.ReadAsStringAsync());
        Assert.Equal(true, page.Headers.CacheControl?.NoStore);
        Assert.Contains("frame-ancestors 'none'", Assert.Single(page.Headers.GetValues("Content-Security-Policy")));

        using var css = await client.GetAsync("/panel/catalog.css");
        using var js = await client.GetAsync("/panel/catalog.js");
        using var api = await client.GetAsync("/api/products");
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);
    }
}
