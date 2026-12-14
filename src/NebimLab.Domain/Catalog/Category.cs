// Keep the existing EF model identity for migration compatibility.
namespace NebimLab.Api.Models;

public sealed class Category
{
    public const int NameMaxLength = 100;

    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}
