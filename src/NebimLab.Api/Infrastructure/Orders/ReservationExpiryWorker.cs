using NebimLab.Application.Orders;
using NebimLab.Api.Deployment;

namespace NebimLab.Api.Infrastructure.Orders;

public sealed class ReservationExpiryWorker(
    IServiceScopeFactory scopes, TimeProvider clock, IConfiguration configuration,
    ILogger<ReservationExpiryWorker> logger) : BackgroundService
{
    private const int BatchSize = 100;
    private static readonly TimeSpan SweepDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (DeploymentRoles.Read(configuration) == DeploymentRole.Api ||
            !configuration.GetValue<bool>("ReservationExpiry:Enabled"))
        {
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await SweepAsync(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError("Reservation expiry sweep failed with {ExceptionType}.",
                        exception.GetType().FullName);
                }

                await Task.Delay(SweepDelay, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // StopAsync canceled the current database operation or the delay between sweeps.
        }
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        var cutoffUtc = clock.GetUtcNow().UtcDateTime;
        long afterId = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<long> ids;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IOrderStore>();
                ids = await store.FindExpiredIdsAsync(cutoffUtc, afterId, BatchSize, cancellationToken);
            }

            foreach (var id in ids)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ExpireAsync(id, cancellationToken);
            }

            if (ids.Count < BatchSize)
            {
                return;
            }

            afterId = ids[^1];
        }
    }

    private async Task ExpireAsync(long id, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var orders = scope.ServiceProvider.GetRequiredService<OrderService>();
            if (await orders.TryExpireAsync(id, cancellationToken))
            {
                logger.LogInformation("Expired reservation released for order {OrderId}.", id);
            }
        }
        catch (OrderWriteException exception) when (exception.IsConcurrencyConflict && !cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("Concurrent write while releasing order {OrderId}.", id);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Reservation release failed for order {OrderId} with {ExceptionType}.",
                id, exception.GetType().FullName);
        }
    }
}
