using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Orders;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Models;
using NebimLab.Api.Tests.Infrastructure;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.Tests.Http;

public sealed class OrdersApiTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:;Pooling=False");
    private ProductApiFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _factory = new ProductApiFactory(_connection);
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        try
        {
            if (_factory is not null)
            {
                await _factory.DisposeAsync();
            }
        }
        finally
        {
            await _connection.DisposeAsync();
        }
    }

    [Fact]
    public async Task OrderReservesOnceAndCancellationReleasesOnce()
    {
        var first = await CreateProductAsync("ORD-1", 5);
        var second = await CreateProductAsync("ORD-2", 6);
        var key = Guid.NewGuid();
        CreateOrderItemDto[] lines = [new(first, 3), new(second, 2)];
        using var created = await PostOrderAsync(key, lines);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var order = await created.Content.ReadFromJsonAsync<OrderDto>();
        Assert.NotNull(order);
        Assert.NotNull(created.Headers.Location);
        Assert.Equal(order.Id, (await _client.GetFromJsonAsync<OrderDto>(created.Headers.Location))?.Id);

        using var replay = await PostOrderAsync(key, lines.Reverse().ToArray());
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(order.Id, (await replay.Content.ReadFromJsonAsync<OrderDto>())?.Id);
        using var keyConflict = await PostOrderAsync(key, [new(first, 2)]);
        await AssertProblemAsync(keyConflict, HttpStatusCode.Conflict);
        Assert.Equal(2, await GetStockAsync(first));
        Assert.Equal(4, await GetStockAsync(second));

        using var archive = await _client.DeleteAsync($"/api/products/{first}");
        await AssertProblemAsync(archive, HttpStatusCode.Conflict);
        using var cancelled = await _client.PostAsync($"/api/orders/{order.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(OrderStatus.Cancelled, (await cancelled.Content.ReadFromJsonAsync<OrderDto>())?.Status);
        using var repeatedCancel = await _client.PostAsync($"/api/orders/{order.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, repeatedCancel.StatusCode);
        using var invalidFulfill = await _client.PostAsync($"/api/orders/{order.Id}/fulfill", null);
        await AssertProblemAsync(invalidFulfill, HttpStatusCode.Conflict);
        Assert.Equal(5, await GetStockAsync(first));
        Assert.Equal(6, await GetStockAsync(second));

        var history = await _client.GetFromJsonAsync<List<StockMovementDto>>($"/api/products/{first}/stock-movements");
        Assert.NotNull(history);
        Assert.Collection(history,
            item => Assert.Equal((3, order.Id, StockMovementSource.OrderCancellation),
                (item.QuantityDelta, item.OrderId, item.Source)),
            item => Assert.Equal((-3, order.Id, StockMovementSource.OrderReservation),
                (item.QuantityDelta, item.OrderId, item.Source)));
    }

    [Fact]
    public async Task InsufficientLineLeavesOtherStockAndOrderHistoryUnchanged()
    {
        var first = await CreateProductAsync("ORD-3", 5);
        var second = await CreateProductAsync("ORD-4", 1);
        var key = Guid.NewGuid();
        using var denied = await PostOrderAsync(key, [new(first, 3), new(second, 2)]);
        await AssertProblemAsync(denied, HttpStatusCode.Conflict);
        Assert.Equal(5, await GetStockAsync(first));
        Assert.Equal(1, await GetStockAsync(second));

        using var valid = await PostOrderAsync(key, [new(first, 3), new(second, 1)]);
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
        var order = await valid.Content.ReadFromJsonAsync<OrderDto>();
        Assert.NotNull(order);
        using var fulfilled = await _client.PostAsync($"/api/orders/{order.Id}/fulfill", null);
        Assert.Equal(HttpStatusCode.OK, fulfilled.StatusCode);
        Assert.Equal(OrderStatus.Fulfilled, (await fulfilled.Content.ReadFromJsonAsync<OrderDto>())?.Status);
        using var invalidCancel = await _client.PostAsync($"/api/orders/{order.Id}/cancel", null);
        await AssertProblemAsync(invalidCancel, HttpStatusCode.Conflict);
        Assert.Equal(2, await GetStockAsync(first));
        Assert.Equal(0, await GetStockAsync(second));
    }

    [Fact]
    public async Task RecentOrdersCanBeFilteredAndPagedById()
    {
        var product = await CreateProductAsync("ORDER-LIST", 5);
        using var first = await PostOrderAsync(Guid.NewGuid(), [new(product, 1)]);
        using var second = await PostOrderAsync(Guid.NewGuid(), [new(product, 2)]);
        first.EnsureSuccessStatusCode();
        second.EnsureSuccessStatusCode();
        var oldest = (await first.Content.ReadFromJsonAsync<OrderDto>())!;
        var newest = (await second.Content.ReadFromJsonAsync<OrderDto>())!;
        using var cancel = await _client.PostAsync($"/api/orders/{oldest.Id}/cancel", null);
        cancel.EnsureSuccessStatusCode();

        var recent = await _client.GetFromJsonAsync<List<OrderSummaryDto>>("/api/orders?pageSize=1");
        var latest = Assert.Single(recent!);
        Assert.Equal((newest.Id, OrderStatus.Reserved, 1), (latest.Id, latest.Status, latest.ItemCount));
        var older = await _client.GetFromJsonAsync<List<OrderSummaryDto>>($"/api/orders?beforeId={latest.Id}&status=Cancelled");
        Assert.Equal(oldest.Id, Assert.Single(older!).Id);
        using var invalid = await _client.GetAsync("/api/orders?pageSize=51");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task MissingKeyAndDuplicateLinesAreRejected()
    {
        using var missingKey = await PostOrderAsync(null, [new(1, 1)]);
        await AssertProblemAsync(missingKey, HttpStatusCode.BadRequest);
        using var duplicateLines = await PostOrderAsync(Guid.NewGuid(), [new(1, 1), new(1, 2)]);
        await AssertProblemAsync(duplicateLines, HttpStatusCode.BadRequest);
        using var missingProduct = await PostOrderAsync(Guid.NewGuid(), [new(999, 1)]);
        await AssertProblemAsync(missingProduct, HttpStatusCode.NotFound);
    }

    private async Task<int> CreateProductAsync(string barcode, int quantity)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var product = new Product { Name = barcode, Barcode = barcode, Price = 10m, StockQuantity = quantity };
        context.Products.Add(product);
        await context.SaveChangesAsync();
        return product.Id;
    }

    private async Task<int> GetStockAsync(int id)
    {
        var product = await _client.GetFromJsonAsync<ProductResponseDto>($"/api/products/{id}");
        Assert.NotNull(product);
        return product.StockQuantity;
    }

    private async Task<HttpResponseMessage> PostOrderAsync(Guid? key, CreateOrderItemDto[] lines)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new { Items = lines })
        };
        if (key.HasValue)
        {
            request.Headers.Add("Idempotency-Key", key.ToString());
        }

        return await _client.SendAsync(request);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.True(problem.Extensions.ContainsKey("traceId"));
    }
}
