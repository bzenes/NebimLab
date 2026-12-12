namespace NebimLab.Api.DTOs.Products;

public sealed class ProductListQuery
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public string? Name { get; set; }
    public string? Barcode { get; set; }
    public bool? InStock { get; set; }
    public int? CategoryId { get; set; }
    public ProductSortField SortBy { get; set; } = ProductSortField.Id;
    public SortDirection SortDirection { get; set; } = SortDirection.Asc;
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = DefaultPageSize;
}

public enum ProductSortField
{
    Id,
    Name,
    Barcode,
    Price,
    StockQuantity
}

public enum SortDirection
{
    Asc,
    Desc
}
