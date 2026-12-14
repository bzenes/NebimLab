using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NebimLab.Api.Data;
using NebimLab.Api.Deployment;

namespace NebimLab.Api.Infrastructure.Messaging;

internal sealed class OrderMessagingMonitor(IServiceScopeFactory scopes, RabbitOrderBroker broker,
    IOptions<OrderMessagingOptions> options, IConfiguration configuration, TimeProvider clock,
    IMeterFactory meters, ILogger<OrderMessagingMonitor> logger) : BackgroundService
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SampleTimeout = TimeSpan.FromSeconds(5);
    private const long Unavailable = -1;
    private long _pendingOutbox = Unavailable;
    private long _readyDeadLetters = Unavailable;

    internal long? ReadyDeadLetters
    {
        get
        {
            var count = Interlocked.Read(ref _readyDeadLetters);
            return count == Unavailable ? null : count;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (DeploymentRoles.Read(configuration) == DeploymentRole.Api || !options.Value.Enabled)
        {
            return;
        }

        var meter = meters.Create("NebimLab.OrderMessaging");
        meter.CreateObservableGauge<long>("nebimlab.order_messaging.outbox.pending", ObserveOutbox, unit: "{event}");
        meter.CreateObservableGauge<long>("nebimlab.order_messaging.dlq.ready", ObserveDeadLetters, unit: "{message}");

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.WhenAll(SampleOutboxAsync(stoppingToken), SampleDeadLettersAsync(stoppingToken));
            await Task.Delay(SampleInterval, clock, stoppingToken);
        }
    }

    private async Task SampleOutboxAsync(CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(SampleTimeout);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var count = await context.OrderOutboxMessages.LongCountAsync(row => row.PublishedAtUtc == null, timeout.Token);
            Interlocked.Exchange(ref _pendingOutbox, count);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _pendingOutbox, Unavailable);
            logger.LogWarning("Outbox depth sample failed with {ExceptionType}.", exception.GetType().Name);
        }
    }

    private async Task SampleDeadLettersAsync(CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(SampleTimeout);
        try
        {
            await using var connection = await broker.ConnectAsync("monitor", timeout.Token);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: timeout.Token);
            var queue = await channel.QueueDeclarePassiveAsync(broker.DeadLetterQueue, timeout.Token);
            Interlocked.Exchange(ref _readyDeadLetters, queue.MessageCount);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _readyDeadLetters, Unavailable);
            logger.LogWarning("Dead-letter queue depth sample failed with {ExceptionType}.", exception.GetType().Name);
        }
    }

    private IEnumerable<Measurement<long>> ObserveOutbox() => Observe(Interlocked.Read(ref _pendingOutbox));

    private IEnumerable<Measurement<long>> ObserveDeadLetters() => Observe(Interlocked.Read(ref _readyDeadLetters));

    private static IEnumerable<Measurement<long>> Observe(long count)
    {
        if (count != Unavailable)
        {
            yield return new Measurement<long>(count);
        }
    }
}
