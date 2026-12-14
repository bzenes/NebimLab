using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;

namespace NebimLab.Api.Infrastructure.Messaging;

// Explicit reconciliation after confirmed broker storage loss. No scheduled replay.
public sealed class OrderOutboxRecovery(AppDbContext context, IOrderEventPublisher publisher)
{
    public async Task<int> ReplayMissingAsync(IReadOnlyCollection<Guid> confirmedLostIds, CancellationToken token)
    {
        if (confirmedLostIds.Count is < 1 or > 500)
            throw new ArgumentOutOfRangeException(nameof(confirmedLostIds));

        var lost = await context.OrderOutboxMessages.AsNoTracking()
            .Where(row => confirmedLostIds.Contains(row.Id) && row.PublishedAtUtc != null &&
                !context.ProcessedOrderReservations.Any(receipt => receipt.EventId == row.Id))
            .OrderBy(row => row.PublishedAtUtc).ThenBy(row => row.Id).ToListAsync(token);
        foreach (var row in lost)
        {
            // Preserve the original identity even if the confirmation is lost during recovery.
            await publisher.PublishAsync(row.ToEvent(), token);
        }
        return lost.Count;
    }
}
