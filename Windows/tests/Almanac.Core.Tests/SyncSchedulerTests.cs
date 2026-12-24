using System.Threading.Channels;
using Almanac.Core;

namespace Almanac.Core.Tests;

public class SyncSchedulerTests
{
    internal sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private long _ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(_ticks);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            _timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }
        public void Advance(TimeSpan amount)
        {
            _ticks += amount.Ticks;
            foreach (var timer in _timers.ToArray()) timer.Fire(_ticks);
        }
        private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            private long _due = long.MaxValue;
            private TimeSpan _period;
            private bool _disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (_disposed) return false;
                _due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock._ticks + dueTime.Ticks;
                _period = period;
                return true;
            }
            public void Fire(long ticks)
            {
                if (_disposed || ticks < _due) return;
                _due = _period == Timeout.InfiniteTimeSpan ? long.MaxValue : ticks + _period.Ticks;
                callback(state);
            }
            public void Dispose() { _disposed = true; }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    [Fact]
    public async Task LaunchDebounceAt1500msAndPollAt30Seconds()
    {
        var clock = new ManualClock();
        var calls = Channel.CreateUnbounded<int>();
        int count = 0;
        using var scheduler = new SyncScheduler(_ =>
        {
            calls.Writer.TryWrite(Interlocked.Increment(ref count));
            return Task.CompletedTask;
        }, e => throw e, clock);
        async Task Expect(int number) => Assert.Equal(number, await calls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        scheduler.Start();
        await Expect(1);
        scheduler.LocalChanged();
        clock.Advance(TimeSpan.FromMilliseconds(1000));
        scheduler.LocalChanged(); // Reset trailing edge.
        clock.Advance(TimeSpan.FromMilliseconds(1499));
        Assert.False(calls.Reader.TryRead(out _));
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Expect(2);
        clock.Advance(TimeSpan.FromMilliseconds(27499));
        Assert.False(calls.Reader.TryRead(out _));
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Expect(3);
        scheduler.Dispose();
        clock.Advance(TimeSpan.FromSeconds(90));
        scheduler.LocalChanged();
        Assert.False(calls.Reader.TryRead(out _));
    }

    [Fact]
    public async Task ChangesDuringAnInflightCycleCoalesceAndNeverOverlap()
    {
        var clock = new ManualClock();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0, active = 0, maximum = 0;
        using var scheduler = new SyncScheduler(async ct =>
        {
            var concurrent = Interlocked.Increment(ref active);
            maximum = Math.Max(maximum, concurrent);
            try
            {
                if (Interlocked.Increment(ref count) == 1)
                {
                    firstStarted.SetResult();
                    await releaseFirst.Task.WaitAsync(ct);
                }
                else secondDone.SetResult();
            }
            finally { Interlocked.Decrement(ref active); }
        }, e => throw e, clock);
        scheduler.Start();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (int i = 0; i < 3; i++) { scheduler.LocalChanged(); clock.Advance(SyncScheduler.DebounceDelay); }
        Assert.Equal(1, count);
        releaseFirst.SetResult();
        await secondDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, count);
        Assert.Equal(1, maximum);
    }

    [Fact]
    public async Task FailureIsReportedAndNextPollStillRuns()
    {
        var clock = new ManualClock();
        var error = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var success = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        using var scheduler = new SyncScheduler(_ =>
        {
            if (Interlocked.Increment(ref count) == 1) throw new IOException("fake offline");
            success.SetResult();
            return Task.CompletedTask;
        }, e => error.TrySetResult(e), clock);
        scheduler.Start();
        Assert.IsType<IOException>(await error.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        clock.Advance(SyncScheduler.PollInterval);
        await success.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, count);
    }
}
