using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NebimLab.Api.Data;

namespace NebimLab.Api.Tests.Infrastructure;

public sealed class SqlServerTestSchemaSafetyTests
{
    [Theory]
    [InlineData("Server=localhost;Database=NebimLabDb;Integrated Security=True")]
    [InlineData("Server=localhost;Integrated Security=True")]
    [InlineData("Server=localhost;Database=master;Integrated Security=True")]
    [InlineData("Server=tcp:localhost,1433;Database=tempdb;Integrated Security=True")]
    [InlineData("Server=example.invalid;Database=tempdb;Integrated Security=True")]
    [InlineData("Server=localhost;Database=tempdb;Integrated Security=True;Failover Partner=untrusted")]
    [InlineData("Server=localhost;Database=tempdb;Integrated Security=True;AttachDbFilename=test.mdf")]
    [InlineData("Server=localhost;Database=tempdb;User ID=test;Password=synthetic")]
    public void RejectsUnverifiedTargetsBeforeOpeningAConnection(string connectionString) =>
        Assert.Throws<ArgumentException>(() => new SqlServerTestSchema(connectionString));

    [Fact]
    public async Task ApiTestHostRejectsSqlServerWithoutTheIsolatedFixture()
    {
        await using var factory = new ProductApiFactory(options =>
            options.UseSqlServer("Server=example.invalid;Database=NebimLabDb;Integrated Security=True"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => OpenDatabaseAsync(factory));
        Assert.Contains("isolated SQL Server fixture", error.Message);
    }

    [Fact]
    public async Task ApiTestHostRejectsFileBackedSqlite()
    {
        await using var factory = new ProductApiFactory(options => options.UseSqlite("Data Source=unverified.db;Mode=ReadOnly"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => OpenDatabaseAsync(factory));
        Assert.Contains("in-memory SQLite", error.Message);
    }

    private static async Task OpenDatabaseAsync(ProductApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await context.Database.OpenConnectionAsync();
    }
}
