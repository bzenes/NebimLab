using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace NebimLab.Api.Infrastructure.Messaging;

internal sealed class RabbitOrderBroker(IConfiguration configuration, IOptions<OrderMessagingOptions> options)
{
    public string Queue => $"{options.Value.QueuePrefix}.{OrderReservedEvent.EventType}";
    private string DeadLetterQueue => $"{Queue}.dead";

    public Task<IConnection> ConnectAsync(string role, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(configuration.GetConnectionString("RabbitMq"), UriKind.Absolute, out var address) ||
            address.Scheme is not ("amqp" or "amqps") || string.IsNullOrWhiteSpace(address.Host))
        {
            throw new InvalidOperationException("A RabbitMQ connection URI is required.");
        }

        var factory = new ConnectionFactory
        {
            Uri = address,
            AutomaticRecoveryEnabled = false,
            ConsumerDispatchConcurrency = 1,
            RequestedConnectionTimeout = TimeSpan.FromSeconds(3),
            ContinuationTimeout = TimeSpan.FromSeconds(5),
            RequestedHeartbeat = TimeSpan.FromSeconds(10)
        };
        return factory.CreateConnectionAsync($"nebimlab-{role}", cancellationToken);
    }

    public async Task DeclareQueuesAsync(IChannel channel, CancellationToken cancellationToken)
    {
        await channel.QueueDeclareAsync(DeadLetterQueue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" },
            cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum",
                ["x-delivery-limit"] = 5,
                ["x-dead-letter-strategy"] = "at-least-once",
                ["x-overflow"] = "reject-publish",
                ["x-dead-letter-exchange"] = "",
                ["x-dead-letter-routing-key"] = DeadLetterQueue
            },
            cancellationToken: cancellationToken);
    }
}

// The dispatcher invokes the publisher serially. Each consumer uses its own channel.
internal sealed class RabbitOrderPublisher(RabbitOrderBroker broker) : IOrderEventPublisher, IAsyncDisposable
{
    private IConnection? _connection;
    private IChannel? _channel;

    public async Task PublishAsync(OrderReservedEvent message, CancellationToken cancellationToken)
    {
        try
        {
            if (_channel?.IsOpen != true)
            {
                await DisposeAsync();
                _connection = await broker.ConnectAsync("publisher", cancellationToken);
                _channel = await _connection.CreateChannelAsync(
                    new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
                    cancellationToken);
                await broker.DeclareQueuesAsync(_channel, cancellationToken);
            }

            var properties = new BasicProperties
            {
                ContentType = "application/json",
                Persistent = true,
                Type = OrderReservedEvent.EventType,
                MessageId = message.EventId.ToString("D")
            };
            await _channel.BasicPublishAsync("", broker.Queue, mandatory: true, properties,
                JsonSerializer.SerializeToUtf8Bytes(message, OrderReservedEvent.JsonOptions), cancellationToken);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        var channel = _channel;
        var connection = _connection;
        _channel = null;
        _connection = null;
        try
        {
            if (channel is not null)
            {
                await channel.DisposeAsync();
            }
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }
    }
}
