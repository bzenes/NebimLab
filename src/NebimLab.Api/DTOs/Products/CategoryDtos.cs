using System.ComponentModel.DataAnnotations;
using NebimLab.Api.Models;

namespace NebimLab.Api.DTOs.Products;

public sealed class CreateCategoryDto
{
    [Required]
    [StringLength(Category.NameMaxLength)]
    public string Name { get; set; } = string.Empty;
}

public sealed record CategoryDto(int Id, string Name);
