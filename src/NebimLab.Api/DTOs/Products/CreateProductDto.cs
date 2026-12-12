
namespace NebimLab.Api.DTOs.Products;

public class CreateProductDto
{
    public string? Name { get; set; }
    public string? Barcode { get; set; }
    public decimal Price { get; set; }
    public int StockQuantity { get; set; }
    public int? CategoryId { get; set; }
}
