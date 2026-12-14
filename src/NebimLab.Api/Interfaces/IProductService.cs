
using NebimLab.Api.Models;
using NebimLab.Api.DTOs.Products;

namespace NebimLab.Api.Interfaces;

public interface IProductService
{
    Task<ProductPage> GetPageAsync(ProductListQuery query, CancellationToken cancellationToken);

    Task<ProductResponseDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default);

    Task<Product> CreateAsync(Product product, CancellationToken cancellationToken = default);

    Task<Product?> UpdateAsync(int id, Product product, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default);

    Task<StockMovementDto?> AddStockMovementAsync(int id, int quantityDelta, CancellationToken cancellationToken);

    Task<IReadOnlyList<StockMovementDto>?> GetStockMovementsAsync(
        int id, long? beforeId, int pageSize, CancellationToken cancellationToken);
}
