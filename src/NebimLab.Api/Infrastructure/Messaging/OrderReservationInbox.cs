using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;

namespace NebimLab.Api.Infrastructure.Messaging;

public sealed class OrderReservationInbox(AppDbContext context, TimeProvider clock)
{
    public async Task<bool> AcceptAsync(OrderReservedEvent message, CancellationToken cancellationToken)
    {
        var receipts = context.ProcessedOrderReservations.AsNoTracking();
        var existing = await receipts.SingleOrDefaultAsync(item => item.EventId == message.EventId, cancellationToken);
        if (existing is not null)
        {
            return Matches(existing, message);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var occurredAt = message.OccurredAtUtc.UtcDateTime;
        if (occurredAt <= now - OrderMessagingRetention.ReceiptLifetime &&
            !await context.OrderOutboxMessages.AnyAsync(row => row.Id == message.EventId &&
                row.OrderId == message.OrderId && row.OccurredAtUtc == occurredAt, cancellationToken))
        {
            return false;
        }

        context.ProcessedOrderReservations.Add(new ProcessedOrderReservation(message, now));
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            // A competing consumer might have recorded this event during the insert.
            existing = await receipts.SingleOrDefaultAsync(item => item.EventId == message.EventId, cancellationToken);
            if (existing is not null)
            {
                return Matches(existing, message);
            }
            throw;
        }
    }

    private static bool Matches(ProcessedOrderReservation existing, OrderReservedEvent message) =>
        existing.OrderId == message.OrderId && existing.ReservedAtUtc == message.OccurredAtUtc.UtcDateTime;
}
