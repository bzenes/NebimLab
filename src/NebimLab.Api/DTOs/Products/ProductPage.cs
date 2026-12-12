namespace NebimLab.Api.DTOs.Products;

public sealed record ProductPage(IReadOnlyList<ProductResponseDto> Items, long TotalCount);
