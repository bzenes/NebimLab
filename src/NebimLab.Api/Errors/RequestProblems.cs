using System.Diagnostics;

namespace NebimLab.Api.Errors;

internal static class RequestProblems
{
    internal static string GetTraceId(HttpContext context) =>
        Activity.Current?.Id ?? context.TraceIdentifier;

    internal static Task WriteAsync(HttpContext context, int statusCode, string? detail = null) =>
        Results.Problem(
            detail: detail,
            statusCode: statusCode,
            extensions: new Dictionary<string, object?>
            {
                ["traceId"] = GetTraceId(context)
            })
        .ExecuteAsync(context);
}
