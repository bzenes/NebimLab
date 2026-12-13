using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NebimLab.Api.Data;
using NebimLab.Api.Deployment;

namespace NebimLab.Api.Infrastructure.Messaging;

public sealed class OrderMessagingRetention(AppDbContext context, TimeProvider clock)
{
    internal static readonly TimeSpan ReceiptLifetime = TimeSpan.FromDays(90);
    private static readonly TimeSpan OutboxLifetime = TimeSpan.FromDays(30);
    private const int BatchSize = 500;

    public async Task<(int Outbox, int Receipts)> PruneAsync(CancellationToken cancellationToken)
    {
        if (!context.Database.IsSqlServer())
        {
            throw new InvalidOperationException("Order messaging cleanup requires SQL Server.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var outboxCutoff = now - OutboxLifetime;
        var receiptCutoff = now - ReceiptLifetime;
        var outbox = context.OrderOutboxMessages;
        var receipts = context.ProcessedOrderReservations;

        var oldPublishedIds = outbox
            .Where(row => row.PublishedAtUtc <= outboxCutoff && receipts.Any(receipt => receipt.EventId == row.Id &&
                receipt.OrderId == row.OrderId && receipt.ReservedAtUtc == row.OccurredAtUtc))
            .OrderBy(row => row.PublishedAtUtc).ThenBy(row => row.Id)
            .Select(row => row.Id).Take(BatchSize);
        var deletedOutbox = await outbox.Where(row => oldPublishedIds.Contains(row.Id)).ExecuteDeleteAsync(cancellationToken);

        var oldReceiptIds = receipts
            .Where(receipt => receipt.ReceivedAtUtc <= receiptCutoff && receipt.ReservedAtUtc <= receiptCutoff &&
                !outbox.Any(row => row.Id == receipt.EventId))
            .OrderBy(receipt => receipt.ReceivedAtUtc).ThenBy(receipt => receipt.EventId)
            .Select(receipt => receipt.EventId).Take(BatchSize);
        var deletedReceipts = await receipts.Where(receipt => oldReceiptIds.Contains(receipt.EventId))
            .ExecuteDeleteAsync(cancellationToken);

        return (deletedOutbox, deletedReceipts);
    }
}

internal sealed class OrderMessagingRetentionWorker(IServiceScopeFactory scopes, IOptions<OrderMessagingOptions> options,
    IConfiguration configuration, TimeProvider clock, ILogger<OrderMessagingRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (DeploymentRoles.Read(configuration) == DeploymentRole.Api || !options.Value.Enabled ||
            !options.Value.RetentionCleanupEnabled)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var retention = scope.ServiceProvider.GetRequiredService<OrderMessagingRetention>();
                var (outbox, receipts) = await retention.PruneAsync(stoppingToken);
                if (outbox > 0 || receipts > 0)
                {
                    logger.LogInformation("Order messaging retention removed {OutboxCount} published events and {ReceiptCount} receipts.",
                        outbox, receipts);
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Order messaging retention failed with {ExceptionType}.", exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromHours(1), clock, stoppingToken);
        }
    }
}
