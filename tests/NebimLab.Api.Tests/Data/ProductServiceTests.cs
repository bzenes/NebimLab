using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Interfaces;
using NebimLab.Api.Models;
using NebimLab.Api.Services;

namespace NebimLab.Api.Tests.Data;

public class ProductServiceTests
{
    [Fact]
    public async Task CancelledProductWritesLeaveTheDatabaseUntouched()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var service = new ProductService(db);
        var product = await service.CreateAsync(new Product { Name = "Original", Barcode = "ABC", Price = 1 });
        var token = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreateAsync(new Product(), token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.UpdateAsync(product.Id, new Product(), token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DeleteAsync(product.Id, token));
        Assert.Equal("Original", (await db.Products.AsNoTracking().SingleAsync()).Name);
    }

    [Fact]
    public async Task StockMovement_StaleBalanceRejectsChangeAndRollsBackHistory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var first = new AppDbContext(options);
        await first.Database.EnsureCreatedAsync();
        var product = await new ProductService(first).CreateAsync(new Product
        {
            Name = "Desk lamp", Barcode = "CONCURRENT-1", Price = 9m, StockQuantity = 5
        });
        await using var stale = new AppDbContext(options);
        await stale.Products.LoadAsync();

        await new ProductService(first).AddStockMovementAsync(product.Id, -3, CancellationToken.None);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            new ProductService(stale).AddStockMovementAsync(product.Id, -3, CancellationToken.None));

        await using var read = new AppDbContext(options);
        Assert.Equal(2, (await read.Products.SingleAsync()).StockQuantity);
        Assert.Equal(2, await read.StockMovements.CountAsync());
    }

    [Fact]
    public async Task Database_RejectsOrphanedCategoryAndInvalidStock()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var product = new Product { Name = "Desk lamp", Barcode = "CONSTRAINT-1", Price = 9m, CategoryId = 999 };
        context.Products.Add(product);
        var foreignKey = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal(787, Assert.IsType<SqliteException>(foreignKey.InnerException).SqliteExtendedErrorCode);
        product.CategoryId = null;
        product.StockQuantity = -1;
        var check = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal(275, Assert.IsType<SqliteException>(check.InnerException).SqliteExtendedErrorCode);
    }

    [Fact]
    public async Task GetPageAsync_ExecutesFilteredCountAndProjectedPageInSqlWithCancellation()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var capture = new QueryCapture();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection).AddInterceptors(capture).Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Products.AddRange(
            new Product { Name = "Desk lamp", Barcode = "LIGHT-001", Price = 10m, StockQuantity = 1 },
            new Product { Name = "Desk lamp", Barcode = "LIGHT-002", Price = 12m, StockQuantity = 3 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        capture.Commands.Clear();
        using var cancellation = new CancellationTokenSource();

        var page = await new ProductService(context).GetPageAsync(new ProductListQuery
        {
            Name = "lamp", Barcode = "LIGHT-", InStock = true,
            SortBy = ProductSortField.Name, Page = 2, PageSize = 1
        }, cancellation.Token);

        Assert.Equal(2, page.TotalCount);
        Assert.Equal("LIGHT-002", Assert.Single(page.Items).Barcode);
        Assert.Empty(context.ChangeTracker.Entries<Product>());
        Assert.Collection(capture.Commands,
            count =>
            {
                Assert.Contains("COUNT(", count.Sql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("WHERE", count.Sql, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(cancellation.Token, count.Token);
            },
            items =>
            {
                Assert.Contains("WHERE", items.Sql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("ORDER BY", items.Sql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("LIMIT", items.Sql, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("OFFSET", items.Sql, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(cancellation.Token, items.Token);
            });
    }

    private sealed class QueryCapture : DbCommandInterceptor
    {
        public List<(string Sql, CancellationToken Token)> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add((command.CommandText, cancellationToken));
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task DatabaseUniqueIndex_RejectsDuplicateBarcodeAcrossContextsWithoutServiceCheck()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using (var firstWriter = new AppDbContext(options))
        {
            await firstWriter.Database.EnsureCreatedAsync();
            firstWriter.Products.Add(new Product { Name = "Desk lamp", Barcode = "TEST-001", Price = 149.90m });
            await firstWriter.SaveChangesAsync();
        }

        await using var secondWriter = new AppDbContext(options);
        secondWriter.Products.Add(new Product { Name = "Floor lamp", Barcode = "TEST-001", Price = 249.50m });

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => secondWriter.SaveChangesAsync());

        var sqliteError = Assert.IsType<SqliteException>(error.InnerException);
        Assert.Equal(2067, sqliteError.SqliteExtendedErrorCode);
        Assert.Equal("Desk lamp", (await secondWriter.Products.AsNoTracking().SingleAsync()).Name);
    }

    [Fact]
    public async Task UpdateAsync_PersistsChangesWithOriginalIdAcrossContexts()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        int productId;

        await using (var context = new AppDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            IProductService service = new ProductService(context);
            var created = await service.CreateAsync(new Product
            {
                Name = "Desk lamp",
                Barcode = "TEST-001",
                Price = 149.90m,
                StockQuantity = 12
            });
            productId = created.Id;
            Assert.True(productId > 0);
        }

        await using (var context = new AppDbContext(options))
        {
            IProductService service = new ProductService(context);
            var updated = await service.UpdateAsync(productId, new Product
            {
                Id = productId + 100,
                Name = "Floor lamp",
                Barcode = "TEST-002",
                Price = 249.50m,
                StockQuantity = 4
            });

            Assert.NotNull(updated);
            Assert.Equal(productId, updated.Id);
        }

        await using var readContext = new AppDbContext(options);
        IProductService reader = new ProductService(readContext);
        var stored = await reader.GetByIdAsync(productId);

        Assert.NotNull(stored);
        Assert.Equal(productId, stored.Id);
        Assert.Equal("Floor lamp", stored.Name);
        Assert.Equal("TEST-002", stored.Barcode);
        Assert.Equal(249.50m, stored.Price);
        Assert.Equal(4, stored.StockQuantity);
        Assert.Empty(readContext.ChangeTracker.Entries<Product>());
    }
}
