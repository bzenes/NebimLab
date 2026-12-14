using FluentValidation;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Infrastructure.SupplierCatalog;
using NebimLab.Api.Services;

namespace NebimLab.Api.Security;

// Synthetic V3-style feed. No credentials or connection to a real ERP.
internal static class NebimSimulation
{
    internal sealed record Item(string? ItemCode, string? ItemDescription, string? ColorCode,
        string? ItemDim1Code, string? Barcode, decimal SalePrice);

    internal static async Task<IResult> ImportAsync(Item?[]? items, SupplierCatalogImporter importer,
        IValidator<CreateProductDto> validator, CancellationToken token)
    {
        if (items is not { Length: > 0 and <= 100 })
            return Results.Problem(statusCode: 400, detail: "1–100 varyant gönderin.");

        var products = new List<SupplierProduct>();
        var variants = new HashSet<(string, string, string)>();
        var barcodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.ItemCode) ||
                string.IsNullOrWhiteSpace(item.ItemDescription) || string.IsNullOrWhiteSpace(item.Barcode))
                return Invalid();
            var key = (item.ItemCode.Trim().ToUpperInvariant(), item.ColorCode?.Trim().ToUpperInvariant() ?? "",
                item.ItemDim1Code?.Trim().ToUpperInvariant() ?? "");
            var name = string.Join(" · ", new[] { item.ItemDescription.Trim(), key.Item1, key.Item2, key.Item3 }
                .Where(part => part.Length != 0));
            var dto = new CreateProductDto { Name = name, Barcode = item.Barcode.Trim(), Price = item.SalePrice };
            if (!variants.Add(key) || !barcodes.Add(dto.Barcode) || !(await validator.ValidateAsync(dto, token)).IsValid)
                return Invalid();
            products.Add(new SupplierProduct(name, dto.Barcode, dto.Price));
        }
        return Results.Ok(await importer.ImportItemsAsync(products, token));
    }

    private static IResult Invalid() => Results.Problem(statusCode: 400,
        detail: "Ürün kodu, açıklama, fiyat ve barkodu kontrol edin. Varyant ve barkodlar benzersiz olmalı.");
}
