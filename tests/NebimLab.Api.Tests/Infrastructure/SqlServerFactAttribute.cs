namespace NebimLab.Api.Tests.Infrastructure;

internal sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerTestSchema.ConnectionSetting)))
        {
            Skip = $"Set {SqlServerTestSchema.ConnectionSetting} to a SQL Server tempdb connection.";
        }
    }
}
