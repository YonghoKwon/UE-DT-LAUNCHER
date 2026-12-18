using System.Collections.Concurrent;
using System.Threading.Channels;

namespace UeDtLauncher.Tests;

internal sealed class ControlledTimerClock : TimeProvider
{
    private readonly Channel<OneShot> scheduled = Channel.CreateUnbounded<OneShot>();
    private readonly ConcurrentBag<OneShot> observations = [];
    private long ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref ticks);
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (period != Timeout.InfiniteTimeSpan) throw new NotSupportedException("The fixture expects one-shot timers.");
        var timer = new OneShot(dueTime, GetTimestamp() + dueTime.Ticks, callback, state);
        observations.Add(timer);
        scheduled.Writer.TryWrite(timer);
        return timer;
    }

    internal bool HasActiveTimer(TimeSpan duration) => observations.Any(timer => timer.Due == duration && timer.Active);
    internal TimeSpan? ActiveTimer(TimeSpan minimum, TimeSpan maximum) =>
        observations.FirstOrDefault(timer => timer.Due >= minimum && timer.Due <= maximum && timer.Active)?.Due;

    internal void Advance(TimeSpan duration)
    {
        var now = Interlocked.Add(ref ticks, duration.Ticks);
        foreach (var timer in observations.Where(timer => timer.DueAt <= now).OrderBy(timer => timer.DueAt))
            if (timer.TryTake()) timer.Invoke();
    }

    internal async Task FireNextAsync(TimeSpan due, CancellationToken watchdog)
    {
        while (true)
        {
            var timer = await scheduled.Reader.ReadAsync(watchdog);
            if (timer.Due != due || !timer.TryTake()) continue;
            Interlocked.Add(ref ticks, due.Ticks);
            timer.Invoke();
            return;
        }
    }

    private sealed class OneShot(TimeSpan due, long dueAt, TimerCallback callback, object? state) : ITimer
    {
        private int disposed;
        internal TimeSpan Due { get; } = due;
        internal long DueAt { get; } = dueAt;
        internal bool Active => Volatile.Read(ref disposed) == 0;
        internal bool TryTake() => Interlocked.Exchange(ref disposed, 1) == 0;
        internal void Invoke() => callback(state);
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
        public void Dispose() => TryTake();
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
