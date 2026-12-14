using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using NebimLab.Api.Errors;

namespace NebimLab.Api.Observability;

internal sealed partial class RequestTelemetryMiddleware(RequestDelegate next, LocalTelemetry telemetry, ILogger<RequestTelemetryMiddleware> logger)
{
    internal const string TraceHeader = "X-Trace-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        var traceId = RequestProblems.GetTraceId(context);
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[TraceHeader] = traceId;
            return Task.CompletedTask;
        });

        var completed = false;
        try
        {
            await next(context);
            completed = true;
        }
        finally
        {
            var endpoint = context.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? context.GetEndpoint();
            var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? "(unmatched)";
            int? status = completed || context.Response.HasStarted ? context.Response.StatusCode : null;
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            telemetry.Record(context.Request.Method, route, status, elapsed, traceId);
            LogRequest(logger, context.Request.Method, route, status, elapsed,
                traceId, context.RequestAborted.IsCancellationRequested);
        }
    }

    [LoggerMessage(EventId = 1000, Level = LogLevel.Information,
        Message = "HTTP {RequestMethod} {Route} returned {StatusCode} in {ElapsedMilliseconds} ms; trace {TraceId}; aborted {Aborted}")]
    private static partial void LogRequest(
        ILogger logger, string requestMethod, string route, int? statusCode, double elapsedMilliseconds, string traceId, bool aborted);
}
