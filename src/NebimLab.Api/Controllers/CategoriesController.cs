using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Models;
using NebimLab.Api.Security;

namespace NebimLab.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class CategoriesController(AppDbContext context) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = ApiSecurity.CatalogRead)]
    public async Task<ActionResult<IReadOnlyList<CategoryDto>>> GetAll(CancellationToken cancellationToken)
    {
        var categories = await context.Categories.AsNoTracking()
            .OrderBy(item => item.Name).ThenBy(item => item.Id)
            .Select(item => new CategoryDto(item.Id, item.Name))
            .ToListAsync(cancellationToken);
        return Ok(categories);
    }

    [HttpGet("{id:int}")]
    [Authorize(Policy = ApiSecurity.CatalogRead)]
    public async Task<ActionResult<CategoryDto>> GetById(int id, CancellationToken cancellationToken)
    {
        var category = await context.Categories.AsNoTracking()
            .Where(item => item.Id == id).Select(item => new CategoryDto(item.Id, item.Name))
            .SingleOrDefaultAsync(cancellationToken);

        if (category is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: "Kategori bulunamadı.");
        }

        return Ok(category);
    }

    [HttpPost]
    [Authorize(Policy = ApiSecurity.CatalogWrite)]
    public async Task<ActionResult<CategoryDto>> Create(CreateCategoryDto request, CancellationToken cancellationToken)
    {
        var category = new Category { Name = request.Name.Trim() };
        context.Categories.Add(category);
        await context.SaveChangesAsync(cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = category.Id }, new CategoryDto(category.Id, category.Name));
    }
}
