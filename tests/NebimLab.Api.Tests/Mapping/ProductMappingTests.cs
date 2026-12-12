using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Mapping;
using NebimLab.Api.Models;

namespace NebimLab.Api.Tests.Mapping;

public class ProductMappingTests
{
    [Fact]
    public void ToResponseDto_CopiesIdAndProductFields()
    {
        var product = new Product
        {
            Id = 42,
            Name = "Desk lamp",
            Barcode = "TEST-001",
            Price = 149.90m,
            StockQuantity = 12
        };

        var result = product.ToResponseDto();

        Assert.Equal(product.Id, result.Id);
        Assert.Equal(product.Name, result.Name);
        Assert.Equal(product.Barcode, result.Barcode);
        Assert.Equal(product.Price, result.Price);
        Assert.Equal(product.StockQuantity, result.StockQuantity);
    }

    [Fact]
    public void CreateToEntity_CopiesProductFieldsAndLeavesIdAtDefault()
    {
        var request = new CreateProductDto
        {
            Name = "Desk lamp",
            Barcode = "TEST-001",
            Price = 149.90m,
            StockQuantity = 12
        };

        var result = request.ToEntity();

        Assert.Equal(0, result.Id);
        Assert.Equal(request.Name, result.Name);
        Assert.Equal(request.Barcode, result.Barcode);
        Assert.Equal(request.Price, result.Price);
        Assert.Equal(request.StockQuantity, result.StockQuantity);
    }

    [Fact]
    public void UpdateToEntity_CopiesProductFieldsAndLeavesIdAtDefault()
    {
        var request = new UpdateProductDto
        {
            Name = "Floor lamp",
            Barcode = "TEST-002",
            Price = 249.50m,
            StockQuantity = 0
        };

        var result = request.ToEntity();

        Assert.Equal(0, result.Id);
        Assert.Equal(request.Name, result.Name);
        Assert.Equal(request.Barcode, result.Barcode);
        Assert.Equal(request.Price, result.Price);
        Assert.Equal(request.StockQuantity, result.StockQuantity);
    }
}
