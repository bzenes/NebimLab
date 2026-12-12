using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Models;
using System.Linq.Expressions;

namespace NebimLab.Api.Mapping;

public static class ProductMappingExtensions
{
    internal static Expression<Func<Product, ProductResponseDto>> ResponseProjection { get; } =
        product => new ProductResponseDto
        {
            Id = product.Id,
            Name = product.Name,
            Barcode = product.Barcode,
            Price = product.Price,
            StockQuantity = product.StockQuantity,
            CategoryId = product.CategoryId
        };

    private static readonly Func<Product, ProductResponseDto> MapResponse = ResponseProjection.Compile();

    public static ProductResponseDto ToResponseDto(this Product product) => MapResponse(product);

    public static Product ToEntity(this CreateProductDto dto)
    {
        return new Product
        {
            Name = dto.Name!,
            Barcode = dto.Barcode!,
            Price = dto.Price,
            StockQuantity = dto.StockQuantity,
            CategoryId = dto.CategoryId
        };
    }

    public static Product ToEntity(this UpdateProductDto dto)
    {
        return new Product
        {
            Name = dto.Name!,
            Barcode = dto.Barcode!,
            Price = dto.Price,
            StockQuantity = dto.StockQuantity
                ?? throw new InvalidOperationException("Stock quantity must be validated before mapping."),
            CategoryId = dto.CategoryId
        };
    }
}
