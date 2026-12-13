using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NebimLab.Api.Data;
using NebimLab.Api.Infrastructure.Orders;
using NebimLab.Api.Tests.Infrastructure;

namespace NebimLab.Api.Tests.Http;

public sealed class DeploymentRoleTests
{
    [Theory]
    [InlineData("Api", HttpStatusCode.Unauthorized)]
    [InlineData("Worker", HttpStatusCode.NotFound)]
    public async Task RolesExposeHealthAndOnlyApiRoleMapsControllers(string role, HttpStatusCode expected)
    {
        await using var sqlite = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await sqlite.OpenAsync();
        await using var baseFactory = new ProductApiFactory(sqlite, signInAsAdmin: false);
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Deployment:Role"] = role,
                    ["Deployment:HttpsRedirection"] = "false",
                    ["ReservationExpiry:Enabled"] = role == "Api" ? "true" : "false"
                })));
        using var client = factory.CreateClient();
        if (role == "Api")
        {
            var expiry = factory.Services.GetServices<IHostedService>().OfType<ReservationExpiryWorker>().Single();
            await expiry.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        }

        using var live = await client.GetAsync("/health/live");
        using var ready = await client.GetAsync("/health/ready");
        using var products = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal(expected, products.StatusCode);
    }
}
