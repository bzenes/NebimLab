using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Models;
using NebimLab.Api.Security;
using NebimLab.Application.Catalog;

namespace NebimLab.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class CategoriesController(CategoryService categories) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = ApiSecurity.CatalogRead)]
    public async Task<ActionResult<IReadOnlyList<CategoryDto>>> GetAll(CancellationToken token) =>
        Ok((await categories.ListAsync(token)).Select(Map));

    [HttpGet("{id:int}")]
    [Authorize(Policy = ApiSecurity.CatalogRead)]
    public async Task<ActionResult<CategoryDto>> GetById(int id, CancellationToken token) =>
        await categories.FindAsync(id, token) is { } category ? Ok(Map(category)) : Missing();

    [HttpPost]
    [Authorize(Policy = ApiSecurity.CatalogWrite)]
    public async Task<ActionResult<CategoryDto>> Create(CreateCategoryDto request, CancellationToken token)
    {
        var category = await categories.CreateAsync(request.Name, token);
        return CreatedAtAction(nameof(GetById), new { id = category.Id }, Map(category));
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = ApiSecurity.CatalogWrite)]
    public async Task<ActionResult<CategoryDto>> Rename(int id, CreateCategoryDto request, CancellationToken token) =>
        await categories.RenameAsync(id, request.Name, token) is { } category ? Ok(Map(category)) : Missing();

    [HttpDelete("{id:int}")]
    [Authorize(Policy = ApiSecurity.CatalogWrite)]
    public async Task<IActionResult> Delete(int id, CancellationToken token) =>
        await categories.RemoveAsync(id, token) switch
        {
            CategoryRemoval.Deleted => NoContent(),
            CategoryRemoval.InUse => Problem(statusCode: 409, detail: "Bu kategori aktif veya arşivlenmiş bir ürüne bağlı."),
            _ => Missing()
        };

    private ObjectResult Missing() => Problem(statusCode: 404, detail: "Kategori bulunamadı.");
    private static CategoryDto Map(Category category) => new(category.Id, category.Name);
}
