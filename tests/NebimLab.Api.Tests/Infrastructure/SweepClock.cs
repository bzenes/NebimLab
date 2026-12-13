namespace NebimLab.Api.Tests.Infrastructure;

internal sealed class SweepClock : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
    public TaskCompletionSource SweepFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override DateTimeOffset GetUtcNow() => UtcNow;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        SweepFinished.TrySetResult();
        return timer;
    }
}
