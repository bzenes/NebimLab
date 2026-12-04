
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

        return Ok(products);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var product = await _productService.GetByIdAsync(id);

        if (product == null)
        {
            return NotFound("Ürün bulunamadı.");
        }

        return Ok(product);
    }

    [HttpPost]
    public async Task<IActionResult> Create(Product product)
    {
        var createdProduct = await _productService.CreateAsync(product);

        return CreatedAtAction(
            nameof(GetById),
            new { id = createdProduct.Id },
            createdProduct
        );
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, Product product)
    {
        var updatedProduct = await _productService.UpdateAsync(id, product);

        if (updatedProduct == null)
        {
            return NotFound("Güncellenecek ürün bulunamadı.");
        }

        return Ok(updatedProduct);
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
