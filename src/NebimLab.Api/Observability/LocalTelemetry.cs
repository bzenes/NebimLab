namespace NebimLab.Api.Observability;

// A bounded process-local view. Never retain query strings, bodies, identities or exception details.
internal sealed class LocalTelemetry
{
    private sealed record Entry(DateTime Timestamp, string Method, string Route, int? Status, double Ms, string TraceId);
    private readonly Queue<Entry> recent = new();
    private readonly Lock gate = new();
    private sealed record Signal(DateTime Timestamp, string Category, string Level, int EventId, string? TraceId);
    private readonly Queue<Signal> warnings = new();
    private long total;
    private long errors;

    public void Record(string method, string route, int? status, double ms, string traceId)
    {
        lock (gate)
        {
            total++;
            if (status >= 500) errors++;
            if (recent.Count == 500) recent.Dequeue();
            recent.Enqueue(new(DateTime.UtcNow, method, route, status, Math.Round(ms, 2), traceId));
        }
    }

    public void RecordWarning(string category, LogLevel level, EventId id)
    {
        lock (gate)
        {
            if (warnings.Count == 25) warnings.Dequeue();
            warnings.Enqueue(new(DateTime.UtcNow, category, level.ToString(), id.Id,
                System.Diagnostics.Activity.Current?.TraceId.ToString()));
        }
    }

    public object Snapshot()
    {
        lock (gate)
        {
            var durations = recent.Select(e => e.Ms).Order().ToArray();
            var p95 = durations.Length == 0 ? 0 : durations[(int)Math.Ceiling(durations.Length * .95) - 1];
            return new { total, errors, p95, warnings = warnings.Reverse().ToArray(), recent = recent.Reverse().Take(25).ToArray() };
        }
    }
}

internal sealed class LocalWarningProvider(LocalTelemetry telemetry) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new WarningLogger(categoryName, telemetry);
    public void Dispose() { }

    private sealed class WarningLogger(string category, LocalTelemetry telemetry) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning &&
            category.StartsWith("NebimLab.", StringComparison.Ordinal);

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level)) telemetry.RecordWarning(category, level, eventId);
        }
    }
}
