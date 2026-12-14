using NebimLab.Api.DTOs.Products;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using FluentValidation;
using FluentValidation.Results;
using System.Globalization;
using Range = System.ComponentModel.DataAnnotations.RangeAttribute;
using NebimLab.Api.Interfaces;
using NebimLab.Api.Mapping;
using NebimLab.Api.Security;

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
    [Authorize(Policy = ApiSecurity.CatalogRead)]
    public async Task<ActionResult<IReadOnlyList<ProductResponseDto>>> GetAll(
        [FromQuery] ProductListQuery query,
        [FromServices] IValidator<ProductListQuery> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(query, cancellationToken);
        if (!validation.IsValid)
        {
            return InvalidProduct(validation);
        }

        var page = await _productService.GetPageAsync(query, cancellationToken);
        Response.Headers["X-Page"] = query.Page.ToString(CultureInfo.InvariantCulture);
        Response.Headers["X-Page-Size"] = query.PageSize.ToString(CultureInfo.InvariantCulture);
        Response.Headers["X-Total-Count"] = page.TotalCount.ToString(CultureInfo.InvariantCulture);
        return Ok(page.Items);
    }

    [HttpGet("{id}")]
    [Authorize(Policy = ApiSecurity.CatalogRead)]
    public async Task<IActionResult> GetById(int id, CancellationToken cancellationToken)
    {
        var product = await _productService.GetByIdAsync(id, cancellationToken);

        if (product == null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: "Ürün bulunamadı.");
        }

        return Ok(product);
    }

    [HttpPost]
    [Authorize(Policy = ApiSecurity.CatalogWrite)]
    public async Task<IActionResult> Create(CreateProductDto dto, [FromServices] IValidator<CreateProductDto> validator)
    {
        var validation = await validator.ValidateAsync(dto, HttpContext.RequestAborted);
        if (!validation.IsValid)
        {
            return InvalidProduct(validation);
        }

        var createdProduct = await _productService.CreateAsync(dto.ToEntity(), HttpContext.RequestAborted);
        var response = createdProduct.ToResponseDto();

        return CreatedAtAction(
            nameof(GetById),
            new { id = response.Id },
            response
        );
    }

    [HttpPut("{id}")]
    [Authorize(Policy = ApiSecurity.CatalogWrite)]
    public async Task<IActionResult> Update(
        int id, UpdateProductDto dto, [FromServices] IValidator<UpdateProductDto> validator)
    {
        var validation = await validator.ValidateAsync(dto, HttpContext.RequestAborted);
        if (!validation.IsValid)
        {
            return InvalidProduct(validation);
        }

        var updatedProduct = await _productService.UpdateAsync(id, dto.ToEntity(), HttpContext.RequestAborted);

        if (updatedProduct == null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: "Güncellenecek ürün bulunamadı.");
        }

        return Ok(updatedProduct.ToResponseDto());
    }

    [HttpDelete("{id}")]
    [Authorize(Policy = ApiSecurity.CatalogWrite)]
    public async Task<IActionResult> Delete(int id)
    {
        var isDeleted = await _productService.DeleteAsync(id, HttpContext.RequestAborted);

        if (!isDeleted)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: "Silinecek ürün bulunamadı.");
        }

        return NoContent();
    }

    [HttpGet("{id:int}/stock-movements")]
    [Authorize(Policy = ApiSecurity.StockManage)]
    public async Task<ActionResult<IReadOnlyList<StockMovementDto>>> GetStockMovements(
        int id, CancellationToken cancellationToken,
        [Range(typeof(long), "1", "9223372036854775807")] long? beforeId = null,
        [Range(1, ProductListQuery.MaxPageSize)] int pageSize = ProductListQuery.DefaultPageSize)
    {
        var movements = await _productService.GetStockMovementsAsync(id, beforeId, pageSize, cancellationToken);
        if (movements is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: "Ürün bulunamadı.");
        }

        return Ok(movements);
    }

    [HttpPost("{id:int}/stock-movements")]
    [Authorize(Policy = ApiSecurity.StockManage)]
    public async Task<ActionResult<StockMovementDto>> AddStockMovement(
        int id, CreateStockMovementDto request, CancellationToken cancellationToken)
    {
        if (request.QuantityDelta == 0)
        {
            ModelState.AddModelError(nameof(request.QuantityDelta), "Stok hareketi sıfır olamaz.");
            return ValidationProblem(ModelState);
        }

        var movement = await _productService.AddStockMovementAsync(id, request.QuantityDelta, cancellationToken);
        if (movement is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: "Ürün bulunamadı.");
        }

        return Ok(movement);
    }

    private ActionResult InvalidProduct(ValidationResult validation)
    {
        foreach (var error in validation.Errors)
        {
            ModelState.TryAddModelError(error.PropertyName, error.ErrorMessage);
        }

        return ValidationProblem(ModelState);
    }
}
