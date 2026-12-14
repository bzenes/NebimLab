using FluentValidation;
using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Infrastructure.SupplierCatalog;
using NebimLab.Api.Mapping;

namespace NebimLab.Api.Services;

public sealed record SupplierCatalogImportResult(int Created, int Skipped);

public sealed class SupplierCatalogImporter(
    SupplierCatalogClient client, IValidator<CreateProductDto> validator, AppDbContext context)
{
    public async Task<SupplierCatalogImportResult> ImportAsync(CancellationToken cancellationToken)
    {
        return await ImportItemsAsync(await client.ReadAsync(cancellationToken), cancellationToken);
    }

    internal async Task<SupplierCatalogImportResult> ImportItemsAsync(
        IReadOnlyList<SupplierProduct?> items, CancellationToken cancellationToken)
    {
        var products = new List<CreateProductDto>(items.Count);
        foreach (var item in items)
        {
            if (item is null)
            {
                throw SupplierCatalogException.InvalidResponse();
            }

            var dto = new CreateProductDto { Name = item.Name, Barcode = item.Barcode, Price = item.Price };
            if (!(await validator.ValidateAsync(dto, cancellationToken)).IsValid)
            {
                throw SupplierCatalogException.InvalidResponse();
            }

            products.Add(dto);
        }

        if (products.Count == 0)
        {
            return new SupplierCatalogImportResult(0, 0);
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var created = 0;
        foreach (var dto in products.OrderBy(product => product.Barcode, StringComparer.Ordinal))
        {
            // Use the database comparison rules and include earlier inserts from this transaction.
            if (await context.Products.AnyAsync(product => product.Barcode == dto.Barcode, cancellationToken))
            {
                continue;
            }

            context.Products.Add(dto.ToEntity());
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DuplicateProductBarcodeException.Matches(exception))
            {
                throw new DuplicateProductBarcodeException(exception);
            }
            created++;
        }

        await transaction.CommitAsync(cancellationToken);
        return new SupplierCatalogImportResult(created, products.Count - created);
    }
}
