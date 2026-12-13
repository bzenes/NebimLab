using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NebimLab.Api.Data;

namespace NebimLab.Api.Tests.Infrastructure;

internal sealed class SqlServerTestSchema : DbConnectionInterceptor, IAsyncDisposable
{
    public const string ConnectionSetting = "NebimLab_TestSqlServer";
    private const string VerifyDatabase = """
        IF DB_ID() <> 2 OR DB_NAME() <> N'tempdb'
            OR ISNULL(CONVERT(nvarchar(20), CONNECTIONPROPERTY('net_transport')), N'') <> N'Shared memory'
            THROW 51000, 'Expected local SQL Server tempdb over shared memory.', 1;
        """;
    private readonly string _schema = $"NebimLabTest_{Guid.NewGuid():N}";
    private readonly Guid _owner = Guid.NewGuid();
    private readonly string _localDataSource;
    private readonly string _connectionString;
    private bool _ownsSchema;

    public SqlServerTestSchema(string connectionString)
    {
        var settings = new SqlConnectionStringBuilder(connectionString);
        var server = settings.DataSource;
        var localName = server.StartsWith("lpc:", StringComparison.OrdinalIgnoreCase) ? server[4..] : server;
        if (!settings.InitialCatalog.Equals("tempdb", StringComparison.OrdinalIgnoreCase) ||
            !settings.IntegratedSecurity || settings.UserInstance ||
            !string.IsNullOrEmpty(settings.UserID) || !string.IsNullOrEmpty(settings.Password) ||
            !string.IsNullOrEmpty(settings.AttachDBFilename) || !string.IsNullOrEmpty(settings.FailoverPartner) ||
            !Regex.IsMatch(localName, @"\A(?:localhost|\(local\)|\.)(?:\\[A-Za-z0-9_]+)?\z", RegexOptions.IgnoreCase))
        {
            throw new ArgumentException($"{ConnectionSetting} must target local SQL Server tempdb with Windows authentication.");
        }
        _localDataSource = $"lpc:{localName}";
        _connectionString = new SqlConnectionStringBuilder
        {
            DataSource = _localDataSource,
            InitialCatalog = "tempdb",
            IntegratedSecurity = true,
            Pooling = false,
            Enlist = false,
            ConnectTimeout = settings.ConnectTimeout,
            TrustServerCertificate = settings.TrustServerCertificate,
            Encrypt = settings.Encrypt
        }.ConnectionString;
    }

    public void Configure(DbContextOptionsBuilder options) => options.UseSqlServer(_connectionString).AddInterceptors(this);

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        Configure(options);
        await using var context = new AppDbContext(options.Options);
        var batches = Regex.Split(context.Database.GenerateCreateScript(), @"^GO\s*$", RegexOptions.Multiline);

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"""
            {VerifyDatabase}
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            EXEC(N'CREATE SCHEMA [{_schema}] AUTHORIZATION dbo');
            CREATE USER [{_schema}] WITHOUT LOGIN WITH DEFAULT_SCHEMA = [{_schema}];
            EXEC(N'CREATE TABLE [{_schema}].[TestSchemaOwner] (Token uniqueidentifier NOT NULL PRIMARY KEY);
                INSERT [{_schema}].[TestSchemaOwner] VALUES (''{_owner:D}'');');
            GRANT CREATE TABLE TO [{_schema}];
            GRANT ALTER, REFERENCES, SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[{_schema}] TO [{_schema}];
            COMMIT TRANSACTION;
            """);
        _ownsSchema = true;

        await UseSchemaAsync(connection);
        foreach (var batch in batches.Where(batch => !string.IsNullOrWhiteSpace(batch)))
        {
            await ExecuteAsync(connection, batch);
        }
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
        ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (connection is not SqlConnection)
        {
            throw new InvalidOperationException("The SQL Server test fixture requires a SQL Server connection.");
        }
        var actual = new SqlConnectionStringBuilder(connection.ConnectionString);
        if (!actual.DataSource.Equals(_localDataSource, StringComparison.OrdinalIgnoreCase) ||
            !actual.InitialCatalog.Equals("tempdb", StringComparison.OrdinalIgnoreCase) ||
            !actual.IntegratedSecurity || actual.UserInstance || actual.Pooling || actual.Enlist ||
            !string.IsNullOrEmpty(actual.FailoverPartner) || !string.IsNullOrEmpty(actual.AttachDBFilename))
        {
            throw new InvalidOperationException("The configured test SQL Server connection has changed.");
        }
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData,
        InterceptionResult result) =>
        throw new InvalidOperationException("The SQL Server test fixture requires asynchronous database access.");

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default) => UseSchemaAsync(connection, cancellationToken);

    private Task UseSchemaAsync(DbConnection connection, CancellationToken cancellationToken = default) =>
        ExecuteAsync(connection, $"""
            {VerifyOwnership()}
            EXECUTE AS USER = N'{_schema}';
            IF SCHEMA_NAME() <> N'{_schema}' OR USER_NAME() <> N'{_schema}'
                THROW 51001, 'Unexpected test schema or user.', 1;
            """, cancellationToken);

    private string VerifyOwnership() => $"""
        {VerifyDatabase}
        IF USER_ID(N'{_schema}') IS NULL OR OBJECT_ID(N'[{_schema}].[TestSchemaOwner]', N'U') IS NULL
            THROW 51002, 'Test schema ownership cannot be verified.', 1;
        IF NOT EXISTS (SELECT 1 FROM [{_schema}].[TestSchemaOwner] WHERE Token = '{_owner:D}')
            THROW 51003, 'Test schema owner does not match this run.', 1;
        """;

    public async ValueTask DisposeAsync()
    {
        if (!_ownsSchema)
        {
            return;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"""
            {VerifyOwnership()}
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            DROP TABLE IF EXISTS [{_schema}].[OrderOutboxMessages], [{_schema}].[ProcessedOrderReservations],
                [{_schema}].[StockMovements], [{_schema}].[OrderItems], [{_schema}].[Orders],
                [{_schema}].[Products], [{_schema}].[Categories];
            DROP TABLE [{_schema}].[TestSchemaOwner];
            DROP USER [{_schema}];
            DROP SCHEMA [{_schema}];
            COMMIT TRANSACTION;
            """);
        _ownsSchema = false;
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql,
        CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
