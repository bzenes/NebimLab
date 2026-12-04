using NebimLab.Api.DTOs.Products;
using Microsoft.AspNetCore.Mvc;
using NebimLab.Api.Interfaces;
using NebimLab.Api.Models;

namespace NebimLab.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ProductsController : ControllerBase
{
    private readonly IProductService _productService;

    public ProductsController(IProductService productService)
    {
        _productService = productService;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var products = await _productService.GetAllAsync();

        var response = products.Select(p => new ProductResponseDto
        {
            Id = p.Id,
            Name = p.Name,
            Barcode = p.Barcode,
            Price = p.Price,
            StockQuantity = p.StockQuantity
        }).ToList();

        return Ok(response);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var product = await _productService.GetByIdAsync(id);

        if (product == null)
        {
            return NotFound("Ürün bulunamadı.");
        }

        var response = new ProductResponseDto
        {
            Id = product.Id,
            Name = product.Name,
            Barcode = product.Barcode,
            Price = product.Price,
            StockQuantity = product.StockQuantity
        };

        return Ok(response);
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateProductDto dto)
    {
        var product = new Product
        {
            Name = dto.Name,
            Barcode = dto.Barcode,
            Price = dto.Price,
            StockQuantity = dto.StockQuantity
        };

        var createdProduct = await _productService.CreateAsync(product);

        var response = new ProductResponseDto
        {
            Id = createdProduct.Id,
            Name = createdProduct.Name,
            Barcode = createdProduct.Barcode,
            Price = createdProduct.Price,
            StockQuantity = createdProduct.StockQuantity
        };

        return CreatedAtAction(
            nameof(GetById),
            new { id = response.Id },
            response
        );
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, UpdateProductDto dto)
    {
        var product = new Product
        {
            Name = dto.Name,
            Barcode = dto.Barcode,
            Price = dto.Price,
            StockQuantity = dto.StockQuantity
        };

        var updatedProduct = await _productService.UpdateAsync(id, product);

        if (updatedProduct == null)
        {
            return NotFound("Güncellenecek ürün bulunamadı.");
        }

        var response = new ProductResponseDto
        {
            Id = updatedProduct.Id,
            Name = updatedProduct.Name,
            Barcode = updatedProduct.Barcode,
            Price = updatedProduct.Price,
            StockQuantity = updatedProduct.StockQuantity
        };

        return Ok(response);
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var isDeleted = await _productService.DeleteAsync(id);

        if (!isDeleted)
        {
            return NotFound("Silinecek ürün bulunamadı.");
        }

        return NoContent();
    }
}
