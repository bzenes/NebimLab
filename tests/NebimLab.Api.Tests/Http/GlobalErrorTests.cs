using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NebimLab.Api.DTOs.Products;
using NebimLab.Api.Interfaces;
using NebimLab.Api.Models;
using NebimLab.Api.Tests.Infrastructure;

namespace NebimLab.Api.Tests.Http;

public class GlobalErrorTests
{
    [Theory]
    [InlineData("Production", "application/problem+json")]
    [InlineData("Production", "text/html")]
    [InlineData("Development", "text/html")]
    public async Task UnexpectedException_ReturnsSafeProblemAndLogsTheSameTrace(
        string environment, string accept)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var baseFactory = new ProductApiFactory(connection);
        using var logs = new ErrorLogProvider();
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IProductService>();
                services.AddScoped<IProductService, ThrowingProductService>();
                services.AddSingleton<ILoggerProvider>(logs);
            });
        });
        using var client = CreateClient(factory, accept);
        Assert.Equal(environment, factory.Services.GetRequiredService<IHostEnvironment>().EnvironmentName);

        using var response = await client.GetAsync("/api/products");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(ThrowingProductService.OuterMessage, json);
        Assert.DoesNotContain(ThrowingProductService.InnerMessage, json);
        Assert.DoesNotContain(nameof(ThrowingProductService), json);
        Assert.DoesNotContain(nameof(InvalidOperationException), json);
        Assert.DoesNotContain("stackTrace", json, StringComparison.OrdinalIgnoreCase);

        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(500, problem.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Type));
        Assert.False(string.IsNullOrWhiteSpace(problem.Title));
        Assert.Null(problem.Detail);
        Assert.True(problem.Extensions.TryGetValue("traceId", out var traceId));
        Assert.False(string.IsNullOrWhiteSpace(traceId?.ToString()));

        Assert.Equal(traceId?.ToString(), Assert.Single(response.Headers.GetValues("X-Trace-Id")));
        var entry = Assert.Single(logs.Errors, error => error.Properties.ContainsKey("ExceptionType"));
        Assert.Equal(typeof(InvalidOperationException).FullName, entry.Properties["ExceptionType"]);
        Assert.Null(entry.Exception);
        Assert.DoesNotContain(ThrowingProductService.OuterMessage, entry.Message);
        Assert.DoesNotContain(ThrowingProductService.InnerMessage, entry.Message);
        Assert.Equal(traceId?.ToString(), entry.Properties["TraceId"]);
        Assert.Equal(500, entry.Properties["StatusCode"]);
        Assert.Equal("GET", entry.Properties["RequestMethod"]);
    }

    [Fact]
    public async Task UnmatchedRoute_ReturnsProblemDetailsEvenWhenClientRequestsHtml()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var factory = new ProductApiFactory(connection);
        using var client = CreateClient(factory, "text/html");

        using var response = await client.GetAsync("/api/unknown-route");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(404, problem.Status);
        Assert.True(problem.Extensions.TryGetValue("traceId", out var traceId));
        Assert.False(string.IsNullOrWhiteSpace(traceId?.ToString()));
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory, string accept)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        return client;
    }

    private sealed class ThrowingProductService : IProductService
    {
        internal const string OuterMessage = "Test internal exception details";
        internal const string InnerMessage = "Test sensitive connection details";

        public Task<ProductPage> GetPageAsync(ProductListQuery query, CancellationToken cancellationToken) =>
            Task.FromException<ProductPage>(
            new InvalidOperationException(OuterMessage, new Exception(InnerMessage)));

        public Task<ProductResponseDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<Product> CreateAsync(Product product, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Product?> UpdateAsync(int id, Product product, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StockMovementDto?> AddStockMovementAsync(int id, int quantityDelta, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<StockMovementDto>?> GetStockMovementsAsync(
            int id, long? beforeId, int pageSize, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ErrorLogProvider : ILoggerProvider
    {
        internal ConcurrentQueue<ErrorLogEntry> Errors { get; } = new();

        public ILogger CreateLogger(string categoryName) => new ErrorLogger(Errors);

        public void Dispose()
        {
        }

        private sealed class ErrorLogger(ConcurrentQueue<ErrorLogEntry> errors) : ILogger
        {
            public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Error;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel) && state is IEnumerable<KeyValuePair<string, object?>> properties)
                {
                    errors.Enqueue(new ErrorLogEntry(exception, formatter(state, exception), properties.ToDictionary()));
                }
            }
        }
    }

    private sealed record ErrorLogEntry(Exception? Exception, string Message, Dictionary<string, object?> Properties);
}
