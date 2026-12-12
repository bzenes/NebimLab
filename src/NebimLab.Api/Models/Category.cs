namespace NebimLab.Api.Models;

public sealed class Category
{
    internal const int NameMaxLength = 100;

    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}
