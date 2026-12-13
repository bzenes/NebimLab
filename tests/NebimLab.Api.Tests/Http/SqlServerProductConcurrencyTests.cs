using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Models;
using NebimLab.Api.Tests.Infrastructure;

namespace NebimLab.Api.Tests.Http;

public sealed class SqlServerProductConcurrencyTests
{
    [SqlServerFact]
    public async Task ConcurrentCreatesWithTheSameBarcodePersistOneProductAndReturnOneConflict()
    {
        var connection = Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)!;
        await using var schema = new SqlServerTestSchema(connection);
        await schema.InitializeAsync();
        var gate = new ConcurrentWriteGate<Product>(EntityState.Added, 2);
        await using var factory = new ProductApiFactory(options =>
        {
            schema.Configure(options);
            options.AddInterceptors(gate);
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        const string barcode = "TEST-BARCODE-RACE";
        var first = new CreateProductDto { Name = "First request", Barcode = barcode, Price = 10.25m, StockQuantity = 3 };
        var second = new CreateProductDto { Name = "Second request", Barcode = barcode, Price = 20.50m, StockQuantity = 7 };
        var responses = await Task.WhenAll(
            client.PostAsJsonAsync("/api/products", first, timeout.Token),
            client.PostAsJsonAsync("/api/products", second, timeout.Token));
        using var firstResponse = responses[0];
        using var secondResponse = responses[1];

        var created = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        var winner = ReferenceEquals(created, firstResponse) ? first : second;
        var product = await created.Content.ReadFromJsonAsync<ProductResponseDto>();
        Assert.NotNull(product);
        Assert.NotNull(created.Headers.Location);
        Assert.Equal($"/api/products/{product.Id}", new Uri(client.BaseAddress!, created.Headers.Location).AbsolutePath,
            ignoreCase: true);

        var rejected = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
        var problem = await rejected.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(409, problem.Status);
        Assert.Equal("Bu barkod başka bir üründe kullanılıyor.", problem.Detail);
        Assert.True(problem.Extensions.TryGetValue("traceId", out var traceId));
        Assert.False(string.IsNullOrWhiteSpace(traceId?.ToString()));

        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await database.Products.IgnoreQueryFilters().SingleAsync(timeout.Token);
        Assert.Equal((product.Id, winner.Name, barcode, winner.Price, winner.StockQuantity),
            (stored.Id, stored.Name, stored.Barcode, stored.Price, stored.StockQuantity));
        var opening = await database.StockMovements.SingleAsync(timeout.Token);
        Assert.Equal((stored.Id, winner.StockQuantity, winner.StockQuantity, StockMovementSource.OpeningBalance),
            (opening.ProductId, opening.QuantityDelta, opening.BalanceAfter, opening.Source));
    }

    private sealed class SqlServerFactAttribute : FactAttribute
    {
        public SqlServerFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)))
            {
                Skip = $"Set {SqlServerTestSchema.ConnectionSetting} to a SQL Server tempdb connection.";
            }
        }
    }
}
