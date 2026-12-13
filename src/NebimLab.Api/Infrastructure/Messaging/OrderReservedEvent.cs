using System.Text.Json;
using NebimLab.Domain.Orders;

namespace NebimLab.Api.Infrastructure.Messaging;

public sealed record OrderReservedEvent(Guid EventId, long OrderId, DateTimeOffset OccurredAtUtc)
{
    public const string EventType = "order.reserved.v1";
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

public sealed class OrderOutboxMessage
{
    private OrderOutboxMessage()
    {
    }

    internal OrderOutboxMessage(Order order)
    {
        Id = Guid.NewGuid();
        Order = order;
        OccurredAtUtc = order.CreatedAtUtc;
        NextAttemptAtUtc = order.CreatedAtUtc;
    }

    public Guid Id { get; private set; }
    public Order Order { get; private set; } = null!;
    public long OrderId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public DateTime? PublishedAtUtc { get; private set; }
    public int Attempts { get; private set; }

    internal OrderReservedEvent ToEvent() => new(Id, OrderId,
        new DateTimeOffset(DateTime.SpecifyKind(OccurredAtUtc, DateTimeKind.Utc)));
}

public sealed class ProcessedOrderReservation
{
    private ProcessedOrderReservation()
    {
    }

    internal ProcessedOrderReservation(OrderReservedEvent message, DateTime receivedAtUtc)
    {
        EventId = message.EventId;
        OrderId = message.OrderId;
        ReservedAtUtc = message.OccurredAtUtc.UtcDateTime;
        ReceivedAtUtc = receivedAtUtc;
    }

    public Guid EventId { get; private set; }
    public long OrderId { get; private set; }
    public DateTime ReservedAtUtc { get; private set; }
    public DateTime ReceivedAtUtc { get; private set; }
}
