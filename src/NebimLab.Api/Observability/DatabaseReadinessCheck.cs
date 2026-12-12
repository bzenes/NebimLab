using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NebimLab.Api.Data;

namespace NebimLab.Api.Observability;

internal sealed class DatabaseReadinessCheck(AppDbContext context) : IHealthCheck
{
    internal const string ReadinessTag = "ready";

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext healthContext, CancellationToken cancellationToken = default)
    {
        return await context.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy();
    }
}
