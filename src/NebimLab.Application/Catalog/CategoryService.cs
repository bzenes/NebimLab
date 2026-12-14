using NebimLab.Api.Models;

namespace NebimLab.Application.Catalog;

public interface ICategoryStore
{
    Task<IReadOnlyList<Category>> ListAsync(CancellationToken token);
    Task<Category?> FindAsync(int id, CancellationToken token);
    Task AddAsync(Category category, CancellationToken token);
    Task SaveAsync(CancellationToken token);
    Task<CategoryRemoval> RemoveUnusedAsync(int id, CancellationToken token);
}

public enum CategoryRemoval { Deleted, NotFound, InUse }

public sealed class CategoryService(ICategoryStore store)
{
    public Task<IReadOnlyList<Category>> ListAsync(CancellationToken token) => store.ListAsync(token);
    public Task<Category?> FindAsync(int id, CancellationToken token) => store.FindAsync(id, token);

    public async Task<Category> CreateAsync(string name, CancellationToken token)
    {
        var category = new Category { Name = Normalize(name) };
        await store.AddAsync(category, token);
        return category;
    }

    public async Task<Category?> RenameAsync(int id, string name, CancellationToken token)
    {
        var category = await store.FindAsync(id, token);
        if (category is null) return null;
        category.Name = Normalize(name);
        await store.SaveAsync(token);
        return category;
    }

    public Task<CategoryRemoval> RemoveAsync(int id, CancellationToken token) =>
        store.RemoveUnusedAsync(id, token);

    private static string Normalize(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return name.Trim();
    }
}
