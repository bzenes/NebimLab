using System.Net;

namespace NebimLab.Api.Security;

internal static class LocalPanelAccess
{
    internal const string CookieScheme = "LocalPanel";
    internal const string CookieName = "NebimLab.Panel";
    internal const string AntiforgeryHeader = "X-NebimLab-CSRF";
    internal const string LoginLimiter = "panel-login";

    internal static bool IsLoopback(HttpContext context)
    {
        var host = context.Request.Host.Host.Trim('[', ']');
        var hostIsLocal = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(host, out var hostAddress) && IsLoopback(hostAddress);
        return hostIsLocal && context.Connection.RemoteIpAddress is { } address && IsLoopback(address);
    }

    private static bool IsLoopback(IPAddress address) =>
        IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

    internal static bool HasSameOrigin(HttpContext context) =>
        context.Request.Headers.Origin.Count == 1 &&
        string.Equals(context.Request.Headers.Origin[0], $"{context.Request.Scheme}://{context.Request.Host}",
            StringComparison.OrdinalIgnoreCase);
}
