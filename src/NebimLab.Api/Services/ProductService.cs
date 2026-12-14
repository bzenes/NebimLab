
using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Interfaces;
using NebimLab.Api.Infrastructure.Caching;
using NebimLab.Api.Mapping;
using NebimLab.Api.Models;

namespace NebimLab.Api.Services;

public class ProductService : IProductService
{
    private readonly AppDbContext _context;
    private readonly ProductDetailCache? _cache;

    public ProductService(AppDbContext context, ProductDetailCache? cache = null)
    {
        _context = context;
        _cache = cache;
    }

    public async Task<ProductPage> GetPageAsync(ProductListQuery query, CancellationToken cancellationToken)
    {
        var products = _context.Products.AsNoTracking();

        if (query.Name?.Trim() is { Length: > 0 } name)
        {
            products = products.Where(product => product.Name.Contains(name));
        }

        if (query.Barcode?.Trim() is { Length: > 0 } barcode)
        {
            products = products.Where(product => product.Barcode.StartsWith(barcode));
        }

        if (query.InStock is bool inStock)
        {
            products = inStock
                ? products.Where(product => product.StockQuantity > 0)
                : products.Where(product => product.StockQuantity == 0);
        }

        if (query.CategoryId is int categoryId)
        {
            products = products.Where(product => product.CategoryId == categoryId);
        }

        var totalCount = await products.LongCountAsync(cancellationToken);
        var offset = checked((query.Page - 1) * query.PageSize);
        if (offset >= totalCount)
        {
            return new ProductPage([], totalCount);
        }

        var items = await OrderProducts(products, query.SortBy, query.SortDirection)
            .Skip(offset)
            .Take(query.PageSize)
            .Select(ProductMappingExtensions.ResponseProjection)
            .ToListAsync(cancellationToken);

        return new ProductPage(items, totalCount);
    }

    private static IOrderedQueryable<Product> OrderProducts(
        IQueryable<Product> products, ProductSortField field, SortDirection direction)
    {
        var descending = direction == SortDirection.Desc;
        return field switch
        {
            ProductSortField.Name => OrderBy(products, product => product.Name, descending),
            ProductSortField.Barcode => OrderBy(products, product => product.Barcode, descending),
            ProductSortField.Price => OrderBy(products, product => product.Price, descending),
            ProductSortField.StockQuantity => OrderBy(products, product => product.StockQuantity, descending),
            _ => descending ? products.OrderByDescending(product => product.Id) : products.OrderBy(product => product.Id)
        };
    }

    private static IOrderedQueryable<Product> OrderBy<TKey>(
        IQueryable<Product> products,
        System.Linq.Expressions.Expression<Func<Product, TKey>> keySelector,
        bool descending) =>
        (descending ? products.OrderByDescending(keySelector) : products.OrderBy(keySelector))
            .ThenBy(product => product.Id);

    public Task<ProductResponseDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        Task<ProductResponseDto?> LoadAsync(CancellationToken token) => _context.Products.AsNoTracking()
            .Where(product => product.Id == id)
            .Select(ProductMappingExtensions.ResponseProjection)
            .SingleOrDefaultAsync(token);

        return _cache is null
            ? LoadAsync(cancellationToken)
            : _cache.GetOrLoadAsync(id, LoadAsync, cancellationToken);
    }

    public async Task<Product> CreateAsync(Product product, CancellationToken cancellationToken = default)
    {
        await EnsureCategoryExistsAsync(product.CategoryId, cancellationToken);
        await EnsureBarcodeAvailableAsync(product.Barcode, cancellationToken);
        product.RecordOpeningBalance();
        await _context.Products.AddAsync(product, cancellationToken);
        await SaveProductChangesAsync(cancellationToken);

        return product;
    }

    public async Task<Product?> UpdateAsync(int id, Product product, CancellationToken cancellationToken = default)
    {
        var existingProduct = await _context.Products.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

        if (existingProduct == null)
        {
            return null;
        }

        await EnsureCategoryExistsAsync(product.CategoryId, cancellationToken);
        await EnsureBarcodeAvailableAsync(product.Barcode, cancellationToken, id);
        existingProduct.UpdateDetails(product);

        await SaveProductChangesAsync(cancellationToken);

        await InvalidateDetailAsync(id);
        return existingProduct;
    }

    public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var product = await _context.Products.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

        if (product == null)
        {
            return false;
        }

        product.Archive();

        await _context.SaveChangesAsync(cancellationToken);

        await InvalidateDetailAsync(id);
        return true;
    }

    public async Task<StockMovementDto?> AddStockMovementAsync(
        int id, int quantityDelta, CancellationToken cancellationToken)
    {
        if (quantityDelta == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantityDelta));
        }

        var product = await _context.Products.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (product is null)
        {
            return null;
        }

        var movement = product.AdjustStock(quantityDelta);
        await _context.SaveChangesAsync(cancellationToken);
        await InvalidateDetailAsync(id);
        return new StockMovementDto(
            movement.Id, id, movement.QuantityDelta, movement.BalanceAfter, movement.OccurredAtUtc, movement.Source);
    }

    public async Task<IReadOnlyList<StockMovementDto>?> GetStockMovementsAsync(
        int id, long? beforeId, int pageSize, CancellationToken cancellationToken)
    {
        var exists = await _context.Products.IgnoreQueryFilters()
            .AnyAsync(product => product.Id == id, cancellationToken);
        if (!exists)
        {
            return null;
        }

        var movements = _context.StockMovements.AsNoTracking().Where(item => item.ProductId == id);
        if (beforeId is long cursor)
        {
            movements = movements.Where(item => item.Id < cursor);
        }

        return await movements.OrderByDescending(item => item.Id).Take(pageSize)
            .Select(item => new StockMovementDto(item.Id, item.ProductId, item.QuantityDelta,
                item.BalanceAfter, item.OccurredAtUtc, item.Source, item.OrderId))
            .ToListAsync(cancellationToken);
    }

    private Task InvalidateDetailAsync(int id) => _cache?.InvalidateAsync(id) ?? Task.CompletedTask;

    private async Task EnsureCategoryExistsAsync(int? categoryId, CancellationToken cancellationToken)
    {
        if (categoryId is int id && !await _context.Categories.AnyAsync(category => category.Id == id, cancellationToken))
        {
            throw new CategoryNotFoundException();
        }
    }

    private async Task EnsureBarcodeAvailableAsync(string barcode, CancellationToken cancellationToken, int? excludedProductId = null)
    {
        var inUse = await _context.Products.AnyAsync(
            product => product.Barcode == barcode && product.Id != excludedProductId, cancellationToken);
        if (inUse)
        {
            throw new DuplicateProductBarcodeException();
        }
    }

    private async Task SaveProductChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DuplicateProductBarcodeException.Matches(exception))
        {
            throw new DuplicateProductBarcodeException(exception);
        }
    }
}
