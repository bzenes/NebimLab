using System.Text.Json;
using Microsoft.Extensions.Options;
using NebimLab.Api.Deployment;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NebimLab.Api.Infrastructure.Messaging;

internal sealed class RabbitOrderConsumer(RabbitOrderBroker broker, IServiceScopeFactory scopes,
    IOptions<OrderMessagingOptions> options, IConfiguration configuration, TimeProvider clock,
    ILogger<RabbitOrderConsumer> logger) : BackgroundService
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
                await ConsumeAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Order consumer connection failed with {ExceptionType}.", exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(2), clock, stoppingToken);
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        await using var connection = await broker.ConnectAsync("consumer", stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) =>
        {
            disconnected.TrySetResult();
            return Task.CompletedTask;
        };

        await broker.DeclareQueuesAsync(channel, stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.UnregisteredAsync += (_, _) =>
        {
            disconnected.TrySetResult();
            return Task.CompletedTask;
        };
        consumer.ReceivedAsync += (_, delivery) => HandleAsync(channel, delivery, stoppingToken);
        await channel.BasicConsumeAsync(broker.Queue, autoAck: false, consumer, stoppingToken);
        await disconnected.Task.WaitAsync(stoppingToken);
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        var message = Decode(delivery);
        if (message is null)
        {
            logger.LogWarning("Invalid order reservation event was rejected.");
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, stoppingToken);
            return;
        }

        bool accepted;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var inbox = scope.ServiceProvider.GetRequiredService<OrderReservationInbox>();
            accepted = await inbox.AcceptAsync(message, stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning("Order event {EventId} could not be processed. Failure: {ExceptionType}.",
                message.EventId, exception.GetType().Name);
            await Task.Delay(TimeSpan.FromSeconds(1), clock, stoppingToken);
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: true, stoppingToken);
            return;
        }

        if (accepted)
        {
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, stoppingToken);
        }
        else
        {
            logger.LogWarning("Order event {EventId} failed inbox validation and was rejected.", message.EventId);
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, stoppingToken);
        }
    }

    private static OrderReservedEvent? Decode(BasicDeliverEventArgs delivery)
    {
        if (delivery.Body.Length is 0 or > 4096 ||
            delivery.BasicProperties.Type != OrderReservedEvent.EventType ||
            !Guid.TryParseExact(delivery.BasicProperties.MessageId, "D", out var id))
        {
            return null;
        }

        try
        {
            var message = JsonSerializer.Deserialize<OrderReservedEvent>(delivery.Body.Span, OrderReservedEvent.JsonOptions);
            return message is not null && message.EventId != Guid.Empty && message.EventId == id &&
                message.OrderId > 0 && message.OccurredAtUtc != default ? message : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
