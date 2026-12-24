using Almanac.Core;

namespace Almanac.App;

internal sealed partial class LocalDataStore
{
    private SyncState _syncState = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private SyncScheduler? _scheduler;
    private bool _remoteChanged;
    public string SyncStatus { get; private set; } = "Not set up";
    public bool SyncBusy { get; private set; }
    public bool IsPaired { get; private set; }
    public DateTimeOffset? LastSync { get; private set; }

    private void InitializeSync(bool startScheduler)
    {
        if (_loadFailed) { SyncStatus = "Sync paused: local data needs recovery"; return; }
        IsPaired = !string.IsNullOrEmpty(SyncDeviceId) && !string.IsNullOrEmpty(LoadSyncToken());
        SyncStatus = IsPaired ? "Paired" : HasSyncToken ? "Pair again" : "Not set up";
        _scheduler = new SyncScheduler(SyncNowAsync,
            e => Dispatch(() => { SetError("Sync paused: " + e.Message); return true; }), _clock);
        if (startScheduler) _scheduler.Start();
    }

    private T Dispatch<T>(Func<T> action) => _dispatcher.Invoke(action);
    private void SetSyncStatus(string status, bool busy)
    {
        SyncStatus = status;
        SyncBusy = busy;
        ErrorChanged?.Invoke(this, EventArgs.Empty);
    }
    private static Uri ValidateServer(string serverUrl)
    {
        if (!Uri.TryCreate(serverUrl.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath != "/")
            throw new ArgumentException("Enter an http(s) sync server origin, without credentials, query or path.", nameof(serverUrl));
        return uri;
    }
    private static SyncState CopyState(SyncState state) => new()
    { Cursor = state.Cursor, Synced = new(state.Synced, StringComparer.Ordinal) };

    public async Task PairAsync(string serverUrl, string code, CancellationToken cancellationToken = default)
    {
        if (_demo) return;
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("Enter the pairing code shown on the Mac.", nameof(code));
        var server = ValidateServer(serverUrl);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        await _syncGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            Dispatch(() => { SetSyncStatus("Pairing…", true); return true; });
            var client = new SyncClient(_http, server);
            var result = await client.PairAsync(code.Trim(), Environment.MachineName, "windows", linked.Token).ConfigureAwait(false);
            if (string.IsNullOrEmpty(result.Token) || string.IsNullOrEmpty(result.DeviceId)) throw new InvalidDataException("Pairing response has no device identity.");
            Dispatch(() =>
            {
                ResetMacSource();
                SaveSyncToken(result.Token);
                ServerUrl = server.GetLeftPart(UriPartial.Authority);
                SyncDeviceId = result.DeviceId;
                _syncState = new();
                LastSync = null;
                PersistLocal();
                IsPaired = true;
                SetError(null);
                SetSyncStatus("Paired with " + result.ServerName, false);
                return true;
            });
        }
        catch (Exception e)
        {
            Dispatch(() => { SetError("Pairing failed: " + e.Message); SetSyncStatus("Pairing failed", false); return true; });
            throw;
        }
        finally { _syncGate.Release(); }
        // Pairing succeeded. A metadata-sync failure must not prevent the independent calendar
        // capability probe, and an already-recorded visible range must load without navigation.
        try { await SyncNowAsync(linked.Token).ConfigureAwait(false); }
        finally { await RefreshMacCalendarSettingsAsync(linked.Token).ConfigureAwait(false); }
    }

    public async Task SyncNowAsync(CancellationToken cancellationToken = default)
    {
        if (_demo || _disposed) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        await _syncGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            var setup = Dispatch(() =>
            {
                if (!IsPaired || _loadFailed) return null;
                var token = LoadSyncToken();
                if (string.IsNullOrEmpty(token))
                {
                    IsPaired = false;
                    ResetMacSource();
                    SetSyncStatus("Pair again", false);
                    return null;
                }
                SetSyncStatus("Syncing…", true);
                return new SyncClient(_http, ValidateServer(ServerUrl), SyncDeviceId, token);
            });
            if (setup is null) return;
            var state = Dispatch(() => CopyState(_syncState));
            Dictionary<string, LocalItem>? baseline = null;
            // SyncSession is intentionally run off-UI. Its synchronous callbacks are explicitly
            // dispatched; the UI remains free while HTTP is pending and can continue editing.
            await Task.Run(() => AlmanacSyncAdapter.SynchronizeAsync(setup, state,
                () => Dispatch(() => baseline = new Dictionary<string, LocalItem>(AlmanacSyncAdapter.Collect(CaptureSyncData()), StringComparer.Ordinal)),
                r => Dispatch(() => ApplyRemoteRecord(r, baseline!)),
                updated => Dispatch(() =>
                {
                    _syncState = CopyState(updated);
                    PersistLocal();
                    if (_remoteChanged) { _remoteChanged = false; Changed?.Invoke(this, EventArgs.Empty); }
                    return true;
                }), _clock.GetUtcNow(), linked.Token), linked.Token).ConfigureAwait(false);
            Dispatch(() =>
            {
                LastSync = _clock.GetUtcNow();
                PersistLocal();
                SetSyncStatus("Synced " + LastSync.Value.ToLocalTime().ToString("t"), false);
                return true;
            });
        }
        catch (SyncHttpException e) when (e.Status == 401)
        {
            Dispatch(() =>
            {
                RevokeMacPairing();
                PersistLocal();
                return true;
            });
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            if (!_disposed) Dispatch(() => { SetSyncStatus("Sync cancelled", false); return true; });
            throw;
        }
        catch (Exception e)
        {
            if (!_disposed) Dispatch(() =>
            {
                SetError("Sync paused: " + e.Message);
                SetSyncStatus("Sync paused", false);
                return true;
            });
            throw;
        }
        finally { _syncGate.Release(); }
    }

    public async Task UnpairAsync(CancellationToken cancellationToken = default)
    {
        if (_demo) return;
        ObjectDisposedException.ThrowIf(_disposed, this);
        Dispatch(() =>
        {
            IsPaired = false;
            try { _tokens.Delete(); }
            finally { ResetMacSource(); }
            return true;
        });
        await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { Dispatch(() => { UnpairCore(); return true; }); }
        catch (Exception e)
        {
            Dispatch(() => { SetError("Unpair failed: " + e.Message); return true; });
            throw;
        }
        finally { _syncGate.Release(); }
    }

    /// <summary>UI convenience. Use UnpairAsync when an operation may be in flight.</summary>
    public void Unpair()
    {
        if (_demo) return;
        if (!_syncGate.Wait(0)) throw new InvalidOperationException("Sync is busy; await UnpairAsync instead.");
        try { UnpairCore(); }
        catch (Exception e) { SetError("Unpair failed: " + e.Message); throw; }
        finally { _syncGate.Release(); }
    }
    private void UnpairCore()
    {
        IsPaired = false;
        try { _tokens.Delete(); }
        finally { ResetMacSource(); }
        SyncDeviceId = "";
        _syncState = new();
        LastSync = null;
        PersistLocal();
        SetSyncStatus("Not set up", false);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
