namespace NebimLab.Api.Deployment;

internal enum DeploymentRole
{
    Combined,
    Api,
    Worker
}

internal static class DeploymentRoles
{
    internal static DeploymentRole Read(IConfiguration configuration) =>
        configuration["Deployment:Role"]?.Trim().ToUpperInvariant() switch
        {
            null or "COMBINED" => DeploymentRole.Combined,
            "API" => DeploymentRole.Api,
            "WORKER" => DeploymentRole.Worker,
            _ => throw new InvalidOperationException("Deployment:Role must be Combined, Api, or Worker.")
        };
}
