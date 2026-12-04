
using System.ComponentModel.DataAnnotations;

namespace NebimLab.Api.DTOs.Products;

public class CreateProductDto
{
    [Required(ErrorMessage = "Ürün adı zorunludur.")]
    [MaxLength(150, ErrorMessage = "Ürün adı en fazla 150 karakter olabilir.")]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = "Barkod zorunludur.")]
    [MaxLength(50, ErrorMessage = "Barkod en fazla 50 karakter olabilir.")]
    public string Barcode { get; set; } = string.Empty;

    [Range(0.01, 999999999, ErrorMessage = "Fiyat sıfırdan büyük olmalıdır.")]
    public decimal Price { get; set; }

    [Range(0, int.MaxValue, ErrorMessage = "Stok miktarı negatif olamaz.")]
    public int StockQuantity { get; set; }
}
