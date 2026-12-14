using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Services;
using NebimLab.Api.Tests.Infrastructure;
using Xunit.Abstractions;

namespace NebimLab.Api.Tests.Data;

[CollectionDefinition("Catalog measurements", DisableParallelization = true)]
public sealed class CatalogMeasurements;

[Collection("Catalog measurements")]
public sealed class CatalogScaleTests(ITestOutputHelper output)
{
    [SqlServerFact]
    public async Task HighOffsetSearchAndKeysetAgreeOnVerifiedSqlServer()
    {
        await using var schema = new SqlServerTestSchema(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)!);
        await schema.InitializeAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>();
        schema.Configure(options);
        await using var db = new AppDbContext(options.Options);
        await db.Database.OpenConnectionAsync();
        for (var batch = 0; batch < 100; batch++)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH digits(n) AS (SELECT n FROM (VALUES(0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) v(n)),
                seq(n) AS (SELECT {batch * 1000} + 1 + a.n + b.n*10 + c.n*100 FROM digits a
                  CROSS JOIN digits b CROSS JOIN digits c)
                INSERT INTO Products (Name, Barcode, Price, StockQuantity, ReservedQuantity, StockVersion, IsArchived)
                SELECT CONCAT(N'Item ', n, CASE WHEN n%100=0 THEN N' Lamp' ELSE N' Desk' END),
                  CONCAT('SKU-', 100000+n), 12.34, n%50, 0, NEWID(), 0 FROM seq;
                """);
        }
        async Task<long> LogicalReads()
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT logical_reads FROM sys.dm_exec_sessions WHERE session_id = @@SPID";
            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }
        var service = new ProductService(db);
        async Task<T> Measure<T>(string operation, Func<Task<T>> run)
        {
            var before = await LogicalReads();
            var started = Stopwatch.GetTimestamp();
            var value = await run();
            var elapsed = Stopwatch.GetElapsedTime(started);
            output.WriteLine($"{operation}: {elapsed.TotalMilliseconds:F2} ms, {await LogicalReads() - before} session reads");
            return value;
        }

        await service.GetPageAsync(new(), default);
        Assert.Equal(100000, await Measure("Count", () => db.Products.LongCountAsync()));
        var first = await Measure("First", () => service.GetPageAsync(new(), default));
        var last = await Measure("Offset", () => service.GetPageAsync(new() { Page = 5000 }, default));
        var byName = await Measure("Name", () => service.GetPageAsync(new() { Name = "Lamp" }, default));
        var byCode = await Measure("Barcode", () => service.GetPageAsync(new() { Barcode = "SKU-1000" }, default));
        Assert.Equal(100000, first.TotalCount);
        Assert.Equal(1000, byName.TotalCount);
        Assert.Equal(99, byCode.TotalCount);
        Assert.Equal(12.34m, first.Items[0].Price);
        Assert.Equal(20, last.Items.Count);
        var cursor = last.Items[0].Id - 1;
        var after = await Measure("Keyset", () => db.Products.AsNoTracking().Where(p => p.Id > cursor)
            .OrderBy(p => p.Id).Take(20).Select(NebimLab.Api.Mapping.ProductMappingExtensions.ResponseProjection)
            .ToListAsync());
        Assert.Equal(last.Items.Select(p => p.Id), after.Select(p => p.Id));
    }
}
