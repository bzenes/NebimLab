using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;
using NebimLab.Api.Models;
using NebimLab.Application.Catalog;

namespace NebimLab.Api.Infrastructure.Catalog;

internal sealed class EfCategoryStore(AppDbContext db) : ICategoryStore
{
    public async Task<IReadOnlyList<Category>> ListAsync(CancellationToken token) =>
        await db.Categories.AsNoTracking().OrderBy(c => c.Name).ThenBy(c => c.Id).ToListAsync(token);

    public Task<Category?> FindAsync(int id, CancellationToken token) =>
        db.Categories.SingleOrDefaultAsync(c => c.Id == id, token);

    public async Task AddAsync(Category category, CancellationToken token)
    {
        db.Categories.Add(category);
        await SaveAsync(token);
    }

    public Task SaveAsync(CancellationToken token) => db.SaveChangesAsync(token);

    public async Task<CategoryRemoval> RemoveUnusedAsync(int id, CancellationToken token)
    {
        // One guarded statement, including archived products. The FK remains the final safeguard.
        var rows = await db.Categories.Where(c => c.Id == id &&
            !db.Products.IgnoreQueryFilters().Any(p => p.CategoryId == c.Id)).ExecuteDeleteAsync(token);
        if (rows == 1) return CategoryRemoval.Deleted;
        return await db.Categories.AnyAsync(c => c.Id == id, token)
            ? CategoryRemoval.InUse : CategoryRemoval.NotFound;
    }
}
