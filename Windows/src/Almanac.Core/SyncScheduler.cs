namespace Almanac.Core;

/// <summary>Launch, trailing-edge debounce, and periodic sync, with no overlapping callbacks.</summary>
public sealed class SyncScheduler : IDisposable
{
    public static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private readonly object _gate = new();
    private readonly Func<CancellationToken, Task> _sync;
    private readonly Action<Exception> _error;
    private readonly CancellationTokenSource _stop = new();
    private readonly ITimer _debounce;
    private readonly ITimer _periodic;
    private Task _running = Task.CompletedTask;
    private bool _pending;
    private bool _disposed;

    public SyncScheduler(Func<CancellationToken, Task> sync, Action<Exception> error, TimeProvider? clock = null)
    {
        _sync = sync;
        _error = error;
        var time = clock ?? TimeProvider.System;
        _debounce = time.CreateTimer(_ => RequestRun(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _periodic = time.CreateTimer(_ => RequestRun(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _periodic.Change(PollInterval, PollInterval);
        }
        RequestRun();
    }

    public void LocalChanged()
    {
        lock (_gate)
            if (!_disposed) _debounce.Change(DebounceDelay, Timeout.InfiniteTimeSpan);
    }

    private void RequestRun()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pending = true;
            if (_running.IsCompleted) _running = Task.Run(DrainAsync);
        }
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            lock (_gate)
            {
                if (_disposed || !_pending) { _running = Task.CompletedTask; return; }
                _pending = false;
            }
            try { await _sync(_stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception e) { _error(e); }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _debounce.Dispose();
            _periodic.Dispose();
            _stop.Cancel();
        }
        // CancellationTokenSource remains alive until an in-flight callback exits.
    }
}
