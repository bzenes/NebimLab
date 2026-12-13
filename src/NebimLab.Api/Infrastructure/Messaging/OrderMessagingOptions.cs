namespace NebimLab.Api.Infrastructure.Messaging;

public sealed class OrderMessagingOptions
{
    public bool Enabled { get; set; }
    public bool RetentionCleanupEnabled { get; set; }
    public string QueuePrefix { get; set; } = "nebimlab";
}
