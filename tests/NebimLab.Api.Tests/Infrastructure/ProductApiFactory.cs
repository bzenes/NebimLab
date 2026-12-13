using System.Data.Common;
using System.Net.Http.Headers;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NebimLab.Api.Data;

namespace NebimLab.Api.Tests.Infrastructure;

internal sealed class ProductApiFactory(
    Action<DbContextOptionsBuilder> configureDatabase, bool signInAsAdmin = true, bool configureTestTrust = true)
    : WebApplicationFactory<Program>
{
    public ProductApiFactory(SqliteConnection connection, bool signInAsAdmin = true, bool configureTestTrust = true)
        : this(options => options.UseSqlite(connection), signInAsAdmin, configureTestTrust)
    {
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "",
                ["ConnectionStrings:Redis"] = "",
                ["ConnectionStrings:RabbitMq"] = "",
                ["OrderMessaging:Enabled"] = "false",
                ["ReservationExpiry:Enabled"] = "false"
            });
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IStartupFilter, TestLoopbackConnection>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options =>
            {
                configureDatabase(options);
                var interceptors = options.Options.FindExtension<CoreOptionsExtension>()?.Interceptors;
                var boundary = new TestDatabaseBoundary(interceptors?.Any(item => item is SqlServerTestSchema) == true);
                boundary.VerifyConfiguration(RelationalOptionsExtension.Extract(options.Options));
                options.AddInterceptors(boundary);
            });
            if (configureTestTrust)
            {
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.TokenValidationParameters.ValidIssuer = TestTokens.Issuer;
                    options.TokenValidationParameters.ValidAudience = TestTokens.Audience;
                    options.TokenValidationParameters.IssuerSigningKey = TestTokens.VerificationKey;
                });
            }
        });
    }

    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        if (signInAsAdmin)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create("Admin"));
        }
    }

    private sealed class TestLoopbackConnection : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                return following(context);
            });
            next(app);
        };
    }

    private sealed class TestDatabaseBoundary(bool hasSqlServerFixture) : DbConnectionInterceptor
    {
        public void VerifyConfiguration(RelationalOptionsExtension options)
        {
            if (options.GetType().Assembly.GetName().Name == "Microsoft.EntityFrameworkCore.Sqlite")
            {
                VerifySqlite(options.Connection?.ConnectionString ?? options.ConnectionString);
                return;
            }
            if (options.GetType().Assembly.GetName().Name != "Microsoft.EntityFrameworkCore.SqlServer" || !hasSqlServerFixture)
            {
                throw NoTestDatabase();
            }
        }

        public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData,
            InterceptionResult result)
        {
            Verify(connection);
            return result;
        }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
            ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ConnectionOpening(connection, eventData, result));

        private void Verify(DbConnection connection)
        {
            if (connection is SqlConnection && hasSqlServerFixture)
            {
                return;
            }
            if (connection is not SqliteConnection)
            {
                throw NoTestDatabase();
            }
            VerifySqlite(connection.ConnectionString);
        }

        private static InvalidOperationException NoTestDatabase() =>
            new("API tests require an isolated SQL Server fixture or in-memory SQLite.");

        private static void VerifySqlite(string? connectionString)
        {
            var settings = new SqliteConnectionStringBuilder(connectionString);
            if (settings.DataSource != ":memory:" && (settings.Mode != SqliteOpenMode.Memory ||
                string.IsNullOrEmpty(settings.DataSource) ||
                settings.DataSource.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))))
            {
                throw new InvalidOperationException("API tests only allow in-memory SQLite databases.");
            }
        }
    }
}
