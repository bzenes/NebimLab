using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NebimLab.Api.Data;
using NebimLab.Api.Deployment;

namespace NebimLab.Api.Infrastructure.Messaging;

public interface IOrderEventPublisher
{
    Task PublishAsync(OrderReservedEvent message, CancellationToken cancellationToken);
}

public sealed class OrderOutboxDispatcher(AppDbContext context, IOrderEventPublisher publisher, TimeProvider clock,
    ILogger<OrderOutboxDispatcher> logger)
{
    private const int BatchSize = 30;
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(5);

    public async Task DispatchAsync(CancellationToken cancellationToken)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime;
        var messages = await context.OrderOutboxMessages.AsNoTracking()
            .Where(item => item.PublishedAtUtc == null && item.NextAttemptAtUtc <= cutoff)
            .OrderBy(item => item.NextAttemptAtUtc).ThenBy(item => item.Id)
            .Take(BatchSize).ToListAsync(cancellationToken);

        foreach (var item in messages)
        {
            var attempts = item.Attempts + 1;
            var leaseUntil = clock.GetUtcNow().UtcDateTime.Add(Lease);
            var pending = context.OrderOutboxMessages.Where(row => row.Id == item.Id && row.PublishedAtUtc == null);
            var claimed = await pending.Where(row => row.Attempts == item.Attempts)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.NextAttemptAtUtc, leaseUntil)
                    .SetProperty(row => row.Attempts, attempts), cancellationToken);
            if (claimed == 0)
            {
                continue;
            }

            var claimedRow = pending.Where(row => row.Attempts == attempts);
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(PublishTimeout);
            try
            {
                await publisher.PublishAsync(item.ToEvent(), budget.Token);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                var retryAt = clock.GetUtcNow().UtcDateTime.AddSeconds(Math.Min(60, 1 << Math.Min(attempts, 6)));
                await claimedRow.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.NextAttemptAtUtc, retryAt),
                    cancellationToken);
                logger.LogWarning("Order event {EventId} could not be published on attempt {Attempt}. Failure: {ExceptionType}.",
                    item.Id, attempts, exception.GetType().Name);
                break;
            }

            var publishedAt = clock.GetUtcNow().UtcDateTime;
            await claimedRow.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.PublishedAtUtc, publishedAt),
                cancellationToken);
        }
    }
}

internal sealed class OrderOutboxWorker(IServiceScopeFactory scopes, IOptions<OrderMessagingOptions> options,
    IConfiguration configuration, TimeProvider clock, ILogger<OrderOutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (DeploymentRoles.Read(configuration) == DeploymentRole.Api || !options.Value.Enabled)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OrderOutboxDispatcher>().DispatchAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Order outbox polling failed with {ExceptionType}.", exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(2), clock, stoppingToken);
        }
    }
}
