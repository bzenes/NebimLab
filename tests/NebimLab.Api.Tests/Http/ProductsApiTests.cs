using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Models;
using NebimLab.Api.Tests.Infrastructure;

namespace NebimLab.Api.Tests.Http;

public class ProductsApiTests : IAsyncLifetime
{
    private const string ProductsPath = "/api/products";
    private readonly SqliteConnection _connection = new("Data Source=:memory:;Pooling=False");
    private ProductApiFactory? _factory;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _factory = new ProductApiFactory(_connection);

        await using var scope = _factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(context.Database.IsSqlite());
        await context.Database.EnsureCreatedAsync();

        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
    }

    [Fact]
    public async Task CategoryRemovalProtectsActiveAndArchivedProducts()
    {
        const string path = "/api/categories";
        var created = await _client.PostAsJsonAsync(path, new { name = "Office" });
        var category = (await created.Content.ReadFromJsonAsync<CategoryDto>())!;
        var url = $"{path}/{category.Id}";
        var rename = await _client.PutAsJsonAsync(url, new { name = " Lamps " });
        Assert.Equal("Lamps", (await rename.Content.ReadFromJsonAsync<CategoryDto>())!.Name);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync(url, new { name = "  " })).StatusCode);
        var response = await _client.PostAsJsonAsync(ProductsPath, new
        {
            name = "Test", barcode = "0011", price = 3, categoryId = category.Id
        });
        var product = (await response.Content.ReadFromJsonAsync<ProductResponseDto>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await _client.DeleteAsync(url)).StatusCode);
        (await _client.DeleteAsync($"{ProductsPath}/{product.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await _client.DeleteAsync(url)).StatusCode);
        var spare = (await _client.PostAsJsonAsync(path, new { name = "Empty" })).Headers.Location!;
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync(spare)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync(spare)).StatusCode);
    }

    public async Task DisposeAsync()
    {
        try
        {
            _client?.Dispose();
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
    public async Task ProductCrud_ReturnsExpectedResponsesAndPersistsChanges()
    {
        Assert.Empty(await GetProductsAsync());

        var request = new ProductPayload("Desk lamp", "TEST-001", 149.90m, 12);
        using var created = await _client.PostAsJsonAsync(ProductsPath, request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var product = await created.Content.ReadFromJsonAsync<ProductResponseDto>();
        Assert.NotNull(product);
        Assert.True(product.Id > 0);
        AssertProduct(request, product.Id, product);

        var location = created.Headers.Location;
        Assert.NotNull(location);
        var locationUri = new Uri(_client.BaseAddress!, location);
        Assert.Equal($"{ProductsPath}/{product.Id}", locationUri.AbsolutePath, ignoreCase: true);
        var retrieved = await _client.GetFromJsonAsync<ProductResponseDto>(locationUri);
        AssertProduct(request, product.Id, retrieved);
        AssertProduct(request, product.Id, Assert.Single(await GetProductsAsync()));

        var changed = new ProductPayload("Floor lamp", "TEST-002", 249.50m, 0);
        var updateBody = new
        {
            id = product.Id + 100,
            changed.Name,
            changed.Barcode,
            changed.Price,
            changed.StockQuantity
        };
        using var updated = await _client.PutAsJsonAsync(locationUri, updateBody);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        AssertProduct(changed, product.Id, await updated.Content.ReadFromJsonAsync<ProductResponseDto>());
        AssertProduct(changed, product.Id, await _client.GetFromJsonAsync<ProductResponseDto>(locationUri));

        using var deleted = await _client.DeleteAsync(locationUri);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var afterDelete = await _client.GetAsync(locationUri);
        Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
        Assert.Empty(await GetProductsAsync());
    }

    [Fact]
    public async Task List_CombinesNameBarcodeAndStockFilters()
    {
        var match = new ProductPayload("Desk lamp", "LIGHT-001", 19.90m, 5);
        var matchId = await CreateProductAsync(match);
        var outOfStock = match with { Barcode = "LIGHT-002", StockQuantity = 0 };
        var outOfStockId = await CreateProductAsync(outOfStock);
        await CreateProductAsync(match with { Name = "Desk fan", Barcode = "LIGHT-003" });
        await CreateProductAsync(match with { Barcode = "OTHER-LIGHT-004" });

        using var available = await _client.GetAsync(
            $"{ProductsPath}?name=%20lamp%20&barcode=LIGHT-&inStock=true");
        AssertPageHeaders(available, 1, 20, 1);
        var availableItems = await available.Content.ReadFromJsonAsync<List<ProductResponseDto>>();
        Assert.NotNull(availableItems);
        AssertProduct(match, matchId, Assert.Single(availableItems));

        using var unavailable = await _client.GetAsync($"{ProductsPath}?barcode=LIGHT-&inStock=false");
        AssertPageHeaders(unavailable, 1, 20, 1);
        var unavailableItems = await unavailable.Content.ReadFromJsonAsync<List<ProductResponseDto>>();
        Assert.NotNull(unavailableItems);
        AssertProduct(outOfStock, outOfStockId, Assert.Single(unavailableItems));
    }

    [Fact]
    public async Task List_SortsNumericallyAndUsesIdToKeepPagesStable()
    {
        var sample = new ProductPayload("Desk lamp", "LIGHT-001", 9m, 5);
        var first = await CreateProductAsync(sample);
        var second = await CreateProductAsync(sample with { Barcode = "LIGHT-002", Price = 10m });
        var third = await CreateProductAsync(sample with { Barcode = "LIGHT-003", Price = 10m });

        var path = $"{ProductsPath}?sortBy=price&sortDirection=desc&pageSize=1&page=";
        for (var i = 1; i <= 4; i++)
        {
            using var response = await _client.GetAsync(path + i);
            AssertPageHeaders(response, i, 1, 3);
            var items = await response.Content.ReadFromJsonAsync<List<ProductResponseDto>>();
            Assert.NotNull(items);
            int[] order = [second, third, first];
            Assert.Equal(order.Skip(i - 1).Take(1), items.Select(product => product.Id));
        }
    }

    [Fact]
    public async Task List_DefaultPageIsBoundedAndReturnsTotalCount()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        context.Products.AddRange(Enumerable.Range(1, 21).Select(index => new Product
        {
            Name = "Sample product", Barcode = $"TEST-{index}", Price = 10m
        }));
        await context.SaveChangesAsync();

        using var response = await _client.GetAsync(ProductsPath);
        AssertPageHeaders(response, 1, 20, 21);
        var items = await response.Content.ReadFromJsonAsync<List<ProductResponseDto>>();
        Assert.NotNull(items);
        Assert.Equal(Enumerable.Range(1, 20), items.Select(product => product.Id));
    }

    [Theory]
    [InlineData("page=0", "page")]
    [InlineData("pageSize=101", "pageSize")]
    [InlineData("page=2147483647&pageSize=100", "page")]
    [InlineData("sortBy=unknown", "sortBy")]
    [InlineData("sortDirection=sideways", "sortDirection")]
    [InlineData("inStock=invalid", "inStock")]
    public async Task List_InvalidQueryReturnsProblemDetails(string query, string errorField)
    {
        using var response = await _client.GetAsync($"{ProductsPath}?{query}");

        var problem = await ReadValidationProblemAsync(response);
        Assert.Contains(problem.Errors.Keys, field => field.Equals(errorField, StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertPageHeaders(HttpResponseMessage response, int page, int pageSize, int total)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(page.ToString(CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues("X-Page")));
        Assert.Equal(pageSize.ToString(CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues("X-Page-Size")));
        Assert.Equal(total.ToString(CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues("X-Total-Count")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Post_InvalidInput_ReturnsFieldErrorsWithoutCreatingProduct(bool exceedLimits)
    {
        using var response = await _client.PostAsJsonAsync(ProductsPath, InvalidPayload(exceedLimits));

        await AssertValidationErrorsAsync(response);
        Assert.Empty(await GetProductsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Put_InvalidInput_ReturnsFieldErrorsWithoutUpdatingProduct(bool exceedLimits)
    {
        var original = new ProductPayload("Desk lamp", "TEST-001", 149.90m, 12);
        using var created = await _client.PostAsJsonAsync(ProductsPath, original);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var stored = Assert.Single(await GetProductsAsync());

        using var response = await _client.PutAsJsonAsync(
            $"{ProductsPath}/{stored.Id}", InvalidPayload(exceedLimits));

        await AssertValidationErrorsAsync(response);
        AssertProduct(original, stored.Id, Assert.Single(await GetProductsAsync()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Put_RequiresStockQuantityAndAcceptsExplicitZero(bool sendNull)
    {
        var original = new ProductPayload("Desk lamp", "TEST-001", 149.90m, 12);
        var id = await CreateProductAsync(original);
        var path = $"{ProductsPath}/{id}";
        var updated = original with { Name = "Updated desk lamp", StockQuantity = 0 };

        object missingStock = sendNull
            ? new { updated.Name, updated.Barcode, updated.Price, StockQuantity = (int?)null }
            : new { updated.Name, updated.Barcode, updated.Price };

        using var invalid = await _client.PutAsJsonAsync(path, missingStock);
        Assert.Equal("StockQuantity", Assert.Single((await ReadValidationProblemAsync(invalid)).Errors).Key);
        AssertProduct(original, id, Assert.Single(await GetProductsAsync()));

        using var valid = await _client.PutAsJsonAsync(path, updated);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        AssertProduct(updated, id, Assert.Single(await GetProductsAsync()));
    }

    [Theory]
    [InlineData("149.9")]
    [InlineData("149.99")]
    public async Task PostAndPut_AcceptPricesWithOneOrTwoDecimalPlaces(string rawPrice)
    {
        var price = decimal.Parse(rawPrice, CultureInfo.InvariantCulture);
        var original = new ProductPayload("Desk lamp", "TEST-001", price, 12);
        var id = await CreateProductAsync(original);
        AssertProduct(original, id, Assert.Single(await GetProductsAsync()));

        var updated = original with { Name = "Updated desk lamp", Price = price + 10m };
        using var response = await _client.PutAsJsonAsync($"{ProductsPath}/{id}", updated);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertProduct(updated, id, Assert.Single(await GetProductsAsync()));
    }

    [Theory]
    [InlineData("149.901")]
    [InlineData("149.9000")]
    public async Task PostAndPut_RejectExtraDecimalPlacesWithoutChangingData(string rawPrice)
    {
        var original = new ProductPayload("Desk lamp", "TEST-001", 149.90m, 12);
        var id = await CreateProductAsync(original);
        var invalidPrice = decimal.Parse(rawPrice, CultureInfo.InvariantCulture);

        using var invalidCreate = await _client.PostAsJsonAsync(ProductsPath,
            original with { Barcode = "TEST-002", Price = invalidPrice });
        Assert.Equal("Price", Assert.Single((await ReadValidationProblemAsync(invalidCreate)).Errors).Key);

        using var invalidUpdate = await _client.PutAsJsonAsync($"{ProductsPath}/{id}",
            original with { Name = "Changed", Price = invalidPrice, StockQuantity = 0 });
        Assert.Equal("Price", Assert.Single((await ReadValidationProblemAsync(invalidUpdate)).Errors).Key);
        AssertProduct(original, id, Assert.Single(await GetProductsAsync()));
    }

    [Fact]
    public async Task Put_RejectsMalformedPriceWithoutChangingData()
    {
        var original = new ProductPayload("Desk lamp", "TEST-001", 149.90m, 12);
        var id = await CreateProductAsync(original);

        using var response = await _client.PutAsJsonAsync($"{ProductsPath}/{id}", new
        {
            Name = "Changed",
            original.Barcode,
            Price = "not-a-price",
            StockQuantity = 0
        });

        var validation = await ReadValidationProblemAsync(response);
        Assert.Contains(validation.Errors.Keys, key => key.EndsWith(".price", StringComparison.OrdinalIgnoreCase));
        AssertProduct(original, id, Assert.Single(await GetProductsAsync()));
    }

    [Fact]
    public async Task PostAndPut_DuplicateBarcodeReturnsConflictWithoutChangingData()
    {
        var first = new ProductPayload("Desk lamp", "TEST-001", 149.90m, 12);
        var second = new ProductPayload("Floor lamp", "TEST-002", 249.50m, 5);
        var firstId = await CreateProductAsync(first);
        var secondId = await CreateProductAsync(second);

        using var duplicateCreate = await _client.PostAsJsonAsync(ProductsPath,
            second with { Name = "Duplicate create", Barcode = first.Barcode });
        await AssertBarcodeConflictAsync(duplicateCreate);

        using var duplicateUpdate = await _client.PutAsJsonAsync($"{ProductsPath}/{secondId}",
            second with { Name = "Duplicate update", Barcode = first.Barcode, StockQuantity = 0 });
        await AssertBarcodeConflictAsync(duplicateUpdate);

        var stored = await GetProductsAsync();
        Assert.Equal(2, stored.Count);
        AssertProduct(first, firstId, Assert.Single(stored, product => product.Id == firstId));
        AssertProduct(second, secondId, Assert.Single(stored, product => product.Id == secondId));
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task MissingProduct_ReturnsNotFound(string method)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), $"{ProductsPath}/999");
        if (request.Method == HttpMethod.Put)
        {
            request.Content = JsonContent.Create(new ProductPayload("Desk lamp", "TEST-001", 149.90m, 12));
        }

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(404, problem.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Detail));
        AssertTraceId(problem);
        Assert.Empty(await GetProductsAsync());
    }

    private async Task<List<ProductResponseDto>> GetProductsAsync()
    {
        var products = await _client.GetFromJsonAsync<List<ProductResponseDto>>(ProductsPath);
        Assert.NotNull(products);
        return products;
    }

    [Fact]
    public async Task Category_CanBeAssignedAndUsedToFilterProducts()
    {
        using var createdCategory = await _client.PostAsJsonAsync("/api/categories", new { Name = "Lighting" });
        Assert.Equal(HttpStatusCode.Created, createdCategory.StatusCode);
        var category = await createdCategory.Content.ReadFromJsonAsync<CategoryDto>();
        Assert.NotNull(category);
        Assert.Equal(category, await _client.GetFromJsonAsync<CategoryDto>(createdCategory.Headers.Location));

        using var createdProduct = await _client.PostAsJsonAsync(ProductsPath, new
        {
            Name = "Desk lamp", Barcode = "CAT-1", Price = 10m, StockQuantity = 0, CategoryId = category.Id
        });
        Assert.Equal(HttpStatusCode.Created, createdProduct.StatusCode);
        var product = await createdProduct.Content.ReadFromJsonAsync<ProductResponseDto>();
        Assert.NotNull(product);
        Assert.Equal(category.Id, product.CategoryId);
        await CreateProductAsync(new ProductPayload("Uncategorized", "CAT-2", 15m, 0));

        var matching = await _client.GetFromJsonAsync<List<ProductResponseDto>>(
            $"{ProductsPath}?categoryId={category.Id}");
        Assert.NotNull(matching);
        Assert.Equal(product.Id, Assert.Single(matching).Id);

        using var missingCategory = await _client.PutAsJsonAsync($"{ProductsPath}/{product.Id}", new
        {
            Name = "Changed", Barcode = "CAT-1", Price = 10m, StockQuantity = 0, CategoryId = category.Id + 100
        });
        Assert.Equal(HttpStatusCode.NotFound, missingCategory.StatusCode);
        var unchanged = await _client.GetFromJsonAsync<ProductResponseDto>($"{ProductsPath}/{product.Id}");
        Assert.NotNull(unchanged);
        Assert.Equal("Desk lamp", unchanged.Name);
        Assert.Equal(category.Id, unchanged.CategoryId);
    }

    [Fact]
    public async Task CategoriesAreListedByNameThenId()
    {
        using var first = await _client.PostAsJsonAsync("/api/categories", new { name = "Lighting" });
        using var second = await _client.PostAsJsonAsync("/api/categories", new { name = "Accessories" });
        using var third = await _client.PostAsJsonAsync("/api/categories", new { name = "Lighting" });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.Created, third.StatusCode);

        var categories = await _client.GetFromJsonAsync<List<CategoryDto>>("/api/categories");

        Assert.NotNull(categories);
        Assert.Equal(new[] { "Accessories", "Lighting", "Lighting" }, categories.Select(item => item.Name));
        Assert.True(categories[1].Id < categories[2].Id);
    }

    [Fact]
    public async Task StockHistory_RecordsAllChangesAndSurvivesArchive()
    {
        var product = new ProductPayload("Desk lamp", "STOCK-1", 10m, 5);
        var id = await CreateProductAsync(product);
        var productPath = $"{ProductsPath}/{id}";
        var historyPath = $"{productPath}/stock-movements";

        using var metadataUpdate = await _client.PutAsJsonAsync(productPath, product with { Name = "Lamp" });
        Assert.Equal(HttpStatusCode.OK, metadataUpdate.StatusCode);
        using var adjustment = await _client.PutAsJsonAsync(productPath, product with { StockQuantity = 7 });
        Assert.Equal(HttpStatusCode.OK, adjustment.StatusCode);
        using var withdrawal = await _client.PostAsJsonAsync(historyPath, new { QuantityDelta = -3 });
        Assert.Equal(HttpStatusCode.OK, withdrawal.StatusCode);
        var movement = await withdrawal.Content.ReadFromJsonAsync<StockMovementDto>();
        Assert.NotNull(movement);
        Assert.Equal(4, movement.BalanceAfter);
        Assert.Equal(DateTimeKind.Utc, movement.OccurredAtUtc.Kind);

        using var invalid = await _client.PostAsJsonAsync(historyPath, new { QuantityDelta = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var belowZero = await _client.PostAsJsonAsync(historyPath, new { QuantityDelta = -5 });
        Assert.Equal(HttpStatusCode.Conflict, belowZero.StatusCode);
        using var overflow = await _client.PostAsJsonAsync(historyPath, new { QuantityDelta = int.MaxValue });
        Assert.Equal(HttpStatusCode.Conflict, overflow.StatusCode);
        var updated = await _client.GetFromJsonAsync<ProductResponseDto>(productPath);
        Assert.NotNull(updated);
        Assert.Equal(4, updated.StockQuantity);

        using var delete = await _client.DeleteAsync(productPath);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using var deleted = await _client.GetAsync(productPath);
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        using var archivedWrite = await _client.PostAsJsonAsync(historyPath, new { QuantityDelta = 1 });
        Assert.Equal(HttpStatusCode.NotFound, archivedWrite.StatusCode);
        await CreateProductAsync(product with { StockQuantity = 0 });

        var recent = await _client.GetFromJsonAsync<List<StockMovementDto>>($"{historyPath}?pageSize=1");
        Assert.NotNull(recent);
        Assert.Equal(movement.Id, Assert.Single(recent).Id);
        var older = await _client.GetFromJsonAsync<List<StockMovementDto>>($"{historyPath}?beforeId={movement.Id}");
        Assert.NotNull(older);
        Assert.Collection(older,
            item => Assert.Equal((2, 7, StockMovementSource.ProductUpdate),
                (item.QuantityDelta, item.BalanceAfter, item.Source)),
            item => Assert.Equal((5, 5, StockMovementSource.OpeningBalance),
                (item.QuantityDelta, item.BalanceAfter, item.Source)));
    }

    private async Task<int> CreateProductAsync(ProductPayload payload)
    {
        using var response = await _client.PostAsJsonAsync(ProductsPath, payload);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var product = await response.Content.ReadFromJsonAsync<ProductResponseDto>();
        Assert.NotNull(product);
        return product.Id;
    }

    private static ProductPayload InvalidPayload(bool exceedLimits) => exceedLimits
        ? new ProductPayload(new string('a', 151), new string('b', 51), 1_000_000_000m, -1)
        : new ProductPayload("", "", 0m, -1);

    private static async Task AssertValidationErrorsAsync(HttpResponseMessage response)
    {
        var problem = await ReadValidationProblemAsync(response);
        Assert.Equal(
            ["Barcode", "Name", "Price", "StockQuantity"],
            problem.Errors.Keys.OrderBy(key => key, StringComparer.Ordinal));
    }

    private static async Task<ValidationProblemDetails> ReadValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(400, problem.Status);
        AssertTraceId(problem);
        return problem;
    }

    private static async Task AssertBarcodeConflictAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(409, problem.Status);
        Assert.Equal("Bu barkod başka bir üründe kullanılıyor.", problem.Detail);
        AssertTraceId(problem);
    }

    private static void AssertTraceId(ProblemDetails problem)
    {
        Assert.True(problem.Extensions.TryGetValue("traceId", out var traceId));
        Assert.False(string.IsNullOrWhiteSpace(traceId?.ToString()));
    }

    private static void AssertProduct(ProductPayload expected, int id, ProductResponseDto? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(id, actual.Id);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Barcode, actual.Barcode);
        Assert.Equal(expected.Price, actual.Price);
        Assert.Equal(expected.StockQuantity, actual.StockQuantity);
    }

    private sealed record ProductPayload(string Name, string Barcode, decimal Price, int StockQuantity);
}
