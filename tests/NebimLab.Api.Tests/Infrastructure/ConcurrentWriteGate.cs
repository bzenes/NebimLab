using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace NebimLab.Api.Tests.Infrastructure;

internal sealed class ConcurrentWriteGate<TEntity>(EntityState state, int participants) : SaveChangesInterceptor
    where TEntity : class
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _writers;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context!.ChangeTracker.Entries<TEntity>().Any(entry => entry.State == state))
        {
            // Each participant must finish its reads before any can write to SQL Server.
            if (Interlocked.Increment(ref _writers) == participants)
            {
                _ready.SetResult();
            }
            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }
        return result;
    }
}
