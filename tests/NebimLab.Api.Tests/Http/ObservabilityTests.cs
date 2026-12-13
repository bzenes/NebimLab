using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NebimLab.Api.Tests.Infrastructure;

namespace NebimLab.Api.Tests.Http;

public sealed class ObservabilityTests
{
    [Fact]
    public async Task DatabaseOutageStopsReadinessButNotLiveness()
    {
        await using var factory = new ProductApiFactory(options => options.UseSqlite("Data Source=:memory:")
            .ReplaceService<IDatabaseCreator, UnavailableDatabase>(), signInAsAdmin: false);
        using var client = CreateClient(factory);

        using var live = await client.GetAsync("/health/live");
        using var ready = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        var body = await ready.Content.ReadAsStringAsync();
        Assert.Equal("Unhealthy", body);
    }

    private sealed class UnavailableDatabase : IDatabaseCreator
    {
        public bool CanConnect() => false;
        public Task<bool> CanConnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public bool EnsureCreated() => throw new NotSupportedException();
        public Task<bool> EnsureCreatedAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public bool EnsureDeleted() => throw new NotSupportedException();
        public Task<bool> EnsureDeletedAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ReadinessReturnsHealthyAndRecordsRequestDuration()
    {
        var measurement = new TaskCompletionSource<(int Status, double Seconds)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, activeListener) =>
            {
                if (instrument.Meter.Name == "Microsoft.AspNetCore.Hosting" &&
                    instrument.Name == "http.server.request.duration")
                {
                    activeListener.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<double>((_, seconds, tags, _) =>
        {
            int? status = null;
            var readiness = false;
            foreach (var (key, value) in tags)
            {
                if (key == "http.route" && Equals(value, "/health/ready")) readiness = true;
                if (key == "http.response.status_code" && value is int code) status = code;
            }
            if (readiness && status is int codeValue) measurement.TrySetResult((codeValue, seconds));
        });
        listener.Start();
        await using var db = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await db.OpenAsync();
        await using var factory = new ProductApiFactory(db, signInAsAdmin: false);
        using var client = CreateClient(factory);

        using var ready = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("Healthy", await ready.Content.ReadAsStringAsync());
        var sample = await measurement.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(200, sample.Status);
        Assert.True(sample.Seconds >= 0);
    }

    [Fact]
    public async Task RequestLogUsesRouteTemplateAndOmitsSensitiveInput()
    {
        const string queryMarker = "private-search-value";
        const string headerMarker = "private-token-value";
        await using var db = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await using var baseFactory = new ProductApiFactory(db, signInAsAdmin: false);
        using var logs = new RequestLogProvider();
        await using var factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<ILoggerProvider>(logs)));
        using var client = CreateClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/products/4321?name={queryMarker}");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", headerMarker);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var trace = Assert.Single(response.Headers.GetValues("X-Trace-Id"));
        var entry = Assert.Single(logs.Entries);
        Assert.Equal("GET", entry.Fields["RequestMethod"]);
        Assert.Equal(401, entry.Fields["StatusCode"]);
        Assert.Equal(trace, entry.Fields["TraceId"]);
        Assert.EndsWith("{id}", entry.Fields["Route"]?.ToString());
        Assert.DoesNotContain("4321", entry.Message);
        Assert.DoesNotContain(queryMarker, entry.Message);
        Assert.DoesNotContain(headerMarker, entry.Message);
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });

    private sealed class RequestLogProvider : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<(string Message, Dictionary<string, object?> Fields)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel) && eventId.Id == 1000 &&
                state is IEnumerable<KeyValuePair<string, object?>> properties)
            {
                Entries.Enqueue((formatter(state, exception), properties.ToDictionary()));
            }
        }

        public void Dispose()
        {
        }
    }
}
