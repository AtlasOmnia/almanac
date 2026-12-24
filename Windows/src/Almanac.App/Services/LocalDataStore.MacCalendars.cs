using System.Globalization;
using Almanac.App.Services;
using Almanac.Core;

namespace Almanac.App;

internal sealed partial class LocalDataStore
{
    public const string MacUpdateMessage = "Update Almanac Sync on your Mac to see its calendars here.";
    public static readonly TimeSpan MacRefreshInterval = TimeSpan.FromMinutes(2);
    private MacCalendarCache _macCache = null!;
    private HttpClient _macTransport = null!;
    private bool _ownsMacTransport;
    private MacCalendarCacheData? _macData;
    private readonly Dictionary<string, MacCalendarEvent> _macSnapshots = new(StringComparer.Ordinal);
    // Popups can retain an older projection after a refresh. Its reviewed snapshot must never silently
    // become the latest expect. Weak keys retain old snapshots only as long as their UI projection lives.
    private System.Runtime.CompilerServices.ConditionalWeakTable<CalEvent, MacCalendarEvent> _macReviewedSnapshots = new();
    private CancellationTokenSource? _macRequest;
    private long _macGeneration;
    private (DateTimeOffset Start, DateTimeOffset End)? _macRange;
    private ITimer? _macTimer;
    private bool _macWindowVisible;
    private bool _useMacCalendars = true;
    public bool UseMacCalendars
    {
        get => _useMacCalendars;
        set
        {
            if (_demo) return;
            if (_useMacCalendars == value) return;
            ObjectDisposedException.ThrowIf(_disposed, this);
            _useMacCalendars = value;
            ResetMacSource(deleteCache: !value, preserveSupport: true);
            Save();
            if (value) _ = RefreshMacCalendarsAsync();
        }
    }
    public bool? MacSupported { get; private set; }
    public bool MacOnline { get; private set; }
    public bool MacBusy { get; private set; }
    public string MacStatus { get; private set; } = "";
    public string MacOfflineBanner { get; private set; } = "";
    public DateTimeOffset? MacLastLoaded => _macData?.SavedAt;
    public IReadOnlyList<MacCalendarInfo> MacCalendars => _macData?.Calendars.Calendars ?? [];
    // The gateway's default is a title, not an id. Later creation must resolve it against writable calendars.
    public string MacDefaultCalendarTitle => _macData?.Calendars.Default ?? "";
    public bool IsMacCalendar(string id) => MacCalendars.Any(c => c.Id == id);
    public bool IsMacEvent(CalEvent item) => item.IsMacEvent;
    public MacCalendarEvent? GetMacSnapshot(CalEvent item) => item.IsMacEvent && _macReviewedSnapshots.TryGetValue(item, out var raw)
        ? raw with { Attendees = raw.Attendees?.ToArray(), AlertMinutes = raw.AlertMinutes?.ToArray() } : null;
    // Provider events remain Editable=false so synchronous local writers cannot claim them.
    public bool CanEditMac(CalEvent item) => !_disposed && !_macWriting && IsPaired && UseMacCalendars && MacOnline &&
        GetMacSnapshot(item) is { Editable: true } raw && MacCalendars.Any(c => c.Id == raw.CalendarId && c.Writable);
    private IEnumerable<CalendarInfo> MacSidebarCalendars => MacCalendars.Select(c =>
        new CalendarInfo(c.Id, c.Title, c.Color, "mac", "Mac calendars · " + c.Account, c.Writable));

    private string MacPairingIdentity() => ValidateServer(ServerUrl).GetLeftPart(UriPartial.Authority) + "\n" + SyncDeviceId;
    private void InitializeMacCalendars(ITokenProtector protector, HttpClient? injected)
    {
        _macCache = new(Path.Combine(_root, "mac-calendars.cache"), protector);
        // Real calendar commands may take 30 seconds. Never inherit sync's 15-second timeout.
        _macTransport = injected ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _ownsMacTransport = injected is null;
        if (_demo) return;
        try
        {
            if (!IsPaired || !UseMacCalendars) { _macCache.Delete(); return; }
            var cached = _macCache.Load(MacPairingIdentity());
            if (cached is not null)
            {
                ApplyMacData(cached);
                MacSupported = true; // A prior successful calendar fetch established support, not a guessed capability.
                SetMacOffline();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException
            or System.Text.Json.JsonException or ArgumentException or FormatException or InvalidDataException)
        {
            MacStatus = "The encrypted Mac calendar cache could not be opened. Refresh to load it again.";
        }
    }

    /// <summary>UI-owned visible interval (exclusive end), padded by one week on both sides.
    /// Navigation calls this explicitly; Changed/Refresh rendering must never call it.</summary>
    public Task SetMacVisibleRangeAsync(DateTimeOffset start, DateTimeOffset end, bool force = false,
        CancellationToken cancellationToken = default)
    {
        if (end <= start) throw new ArgumentException("Mac calendar range must have a positive duration.");
        var range = (Start: start.AddDays(-7), End: end.AddDays(7));
        if (range.End - range.Start > TimeSpan.FromDays(400))
            throw new ArgumentOutOfRangeException(nameof(end), "Mac calendar find ranges cannot exceed 400 days including padding.");
        bool changed = Dispatch(() =>
        {
            if (_macRange == range && !force) return false;
            _macRange = range;
            return true;
        });
        return changed ? RefreshMacCalendarsAsync(cancellationToken) : Task.CompletedTask;
    }

    /// <summary>Manual refresh and post-mutation reload hook. Errors become MacStatus, never a silent partial answer.</summary>
    public Task RefreshMacCalendarsAsync(CancellationToken cancellationToken = default) =>
        RefreshMacSourceAsync(settingsRefresh: false, cancellationToken);

    /// <summary>Explicit Settings/pairing refresh: always recheck health while paired, even when
    /// opted out or before navigation. Load calendar data only when enabled and a range is known.</summary>
    public Task RefreshMacCalendarSettingsAsync(CancellationToken cancellationToken = default) =>
        RefreshMacSourceAsync(settingsRefresh: true, cancellationToken);

    private async Task RefreshMacSourceAsync(bool settingsRefresh, CancellationToken cancellationToken)
    {
        if (_demo || _disposed) return;
        var setup = Dispatch(() =>
        {
            if (!IsPaired || _loadFailed || (!settingsRefresh && (!UseMacCalendars || _macRange is null))) return null;
            var token = LoadSyncToken();
            if (string.IsNullOrEmpty(token))
            {
                RevokeMacPairing();
                return null;
            }
            var server = ValidateServer(ServerUrl);
            _macRequest?.Cancel();
            var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            _macRequest = request;
            MacBusy = true;
            ErrorChanged?.Invoke(this, EventArgs.Empty);
            return new MacRefreshSetup(++_macGeneration, MacPairingIdentity(), server, token,
                _macRange?.Start ?? default, _macRange?.End ?? default, UseMacCalendars && _macRange is not null, request);
        });
        if (setup is null) return;
        using var requestLifetime = setup.Cancellation;
        var ct = requestLifetime.Token;
        bool Current() => !_disposed && setup.Generation == _macGeneration && IsPaired &&
            setup.Identity == MacPairingIdentity();
        try
        {
            using var http = new HttpClient(new BorrowedHttpClientHandler(_macTransport));
            // Construct before health: the core constructor sets Timeout, which HttpClient forbids after first send.
            var client = new MacCalendarClient(http, setup.Server, setup.Token);
            var health = await new SyncClient(http, setup.Server).HealthAsync(ct).ConfigureAwait(false);
            if (health.Features?.Contains("calendar", StringComparer.Ordinal) != true)
            {
                Dispatch(() =>
                {
                    if (!Current() || ct.IsCancellationRequested) return false;
                    ClearMacProjection();
                    _macCache.Delete();
                    MacSupported = false;
                    MacStatus = MacUpdateMessage;
                    Changed?.Invoke(this, EventArgs.Empty);
                    return true;
                });
                return;
            }
            bool load = Dispatch(() =>
            {
                if (!Current() || ct.IsCancellationRequested) return false;
                MacSupported = true;
                if (!setup.LoadSource)
                {
                    MacStatus = UseMacCalendars
                        ? "Your Mac supports calendars. Open a calendar view, then refresh to load them."
                        : "Mac calendars are off on this PC.";
                    Changed?.Invoke(this, EventArgs.Empty);
                }
                else ErrorChanged?.Invoke(this, EventArgs.Empty);
                return setup.LoadSource;
            });
            if (!load) return;
            var calendars = await client.CalendarsAsync(ct).ConfigureAwait(false);
            var found = new Dictionary<(string Id, string Occurrence), MacCalendarEvent>();
            int budget = 4095; // Explicit failure rather than unbounded requests or a falsely complete result.
            async Task Find(DateTimeOffset start, DateTimeOffset end, int depth)
            {
                ct.ThrowIfCancellationRequested();
                if (--budget < 0) throw new InvalidDataException("Mac calendars are too dense to load completely. Choose a smaller visible range.");
                MacCalendarFindResponse? response = null;
                try
                {
                    response = await client.FindAsync(new()
                    {
                        Start = start.ToString("O", CultureInfo.InvariantCulture), End = end.ToString("O", CultureInfo.InvariantCulture), Limit = 2000
                    }, ct).ConfigureAwait(false);
                }
                catch (MacCalendarException e) when (e.Code == "too_large" || e.Status == 413)
                {
                    // A gateway size ceiling is an incomplete answer, just like truncation.
                    // Subdivide under exactly the same request/depth/minimum-range guards.
                }
                if (response is null || response.Truncated || response.Total > response.Events.Length)
                {
                    // The Mac parses fractions but may serialize seconds. Never keep subdividing an unsplittable second.
                    if (depth >= 24 || end - start <= TimeSpan.FromSeconds(1))
                        throw new InvalidDataException("Mac calendars could not be loaded completely: more than 2000 events overlap a tiny range. Choose a smaller range.");
                    var mid = start.AddTicks((end - start).Ticks / 2);
                    await Find(start, mid, depth + 1).ConfigureAwait(false);
                    await Find(mid, end, depth + 1).ConfigureAwait(false);
                    return;
                }
                foreach (var raw in response.Events)
                {
                    ValidateMacEvent(raw);
                    found[(raw.Id, raw.Occurrence)] = raw;
                }
            }
            await Find(setup.Start, setup.End, 0).ConfigureAwait(false);
            MacCalendarRemindersResponse reminders;
            bool remindersAvailable = true;
            string remindersWarning = "";
            try
            {
                // HermesCommand clamps reminders to 200. There is no offset/cursor to paginate it.
                reminders = await client.RemindersAsync(limit: 200, cancellationToken: ct).ConfigureAwait(false);
                if (reminders.Total > reminders.Reminders.Length)
                    remindersWarning = $"Showing {reminders.Reminders.Length} of {reminders.Total} Mac reminders. The Mac API returns at most 200 and does not support pagination; this list is incomplete.";
            }
            catch (MacCalendarException e) when (e.Status == 503 && e.Code == "no_access")
            {
                // Reminders permission is independent of calendar permission. Publish the complete events,
                // remove inaccessible reminders and keep the exact permission message visible.
                reminders = new();
                remindersAvailable = false;
                remindersWarning = e.Message;
            }
            var data = new MacCalendarCacheData
            {
                PairingIdentity = setup.Identity, ServerName = health.ServerName, SavedAt = _clock.GetUtcNow(),
                RangeStart = setup.Start, RangeEnd = setup.End, Calendars = calendars,
                Events = found.Values.OrderBy(e => e.Start).ThenBy(e => e.Id, StringComparer.Ordinal).ToArray(),
                Reminders = reminders.Reminders, RemindersTotal = reminders.Total,
                RemindersAvailable = remindersAvailable, RemindersWarning = remindersWarning
            };
            Dispatch(() =>
            {
                if (!Current() || ct.IsCancellationRequested) return false;
                // Build/validate first; cache failures do not mislabel a reachable Mac as offline.
                ApplyMacData(data);
                MacSupported = true;
                MacOnline = true;
                MacOfflineBanner = "";
                MacStatus = $"Connected to {health.ServerName}: {calendars.Calendars.Length} calendars ({calendars.Calendars.Count(c => c.Writable)} you can change)";
                if (data.RemindersWarning.Length > 0) MacStatus += "\n" + data.RemindersWarning;
                try { _macCache.Save(data); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or PlatformNotSupportedException)
                { MacStatus += ". The encrypted offline cache could not be saved."; }
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* superseded, unpaired, closed, or caller cancelled */ }
        catch (Exception e)
        {
            Dispatch(() =>
            {
                if (!Current() || ct.IsCancellationRequested) return false;
                if (e is MacCalendarException { Status: 401 } or SyncHttpException { Status: 401 })
                {
                    RevokeMacPairing();
                    SetError(e.Message + "\nPair this device again.");
                }
                else if (e is HttpRequestException or OperationCanceledException or MacCalendarException { Status: 0 or 504 }) SetMacOffline();
                else
                {
                    MacOnline = false;
                    MacOfflineBanner = "";
                    MacStatus = e.Message; // Preserve the server's human-readable error; no automatic retry.
                }
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            });
        }
        finally
        {
            if (!_disposed) Dispatch(() =>
            {
                if (setup.Generation != _macGeneration) return false;
                MacBusy = false;
                _macRequest = null;
                ErrorChanged?.Invoke(this, EventArgs.Empty);
                return true;
            });
        }
    }

    public void SetMacWindowVisible(bool visible)
    {
        if (_demo || _disposed || _macWindowVisible == visible) return;
        _macWindowVisible = visible;
        _macTimer?.Dispose();
        _macTimer = visible ? _clock.CreateTimer(_ =>
        {
            if (_disposed) return;
            Dispatch(() =>
            {
                if (_macWindowVisible && !MacBusy) _ = RefreshMacCalendarsAsync();
                return true;
            });
        }, null, MacRefreshInterval, MacRefreshInterval) : null;
    }

    private void SetMacOffline()
    {
        MacOnline = false;
        MacOfflineBanner = _macData is null ? "" : $"Showing your Mac's calendars from {_macData.SavedAt.ToLocalTime():g}. The Mac isn't reachable.";
        MacStatus = MacOfflineBanner.Length > 0 ? MacOfflineBanner : "The Mac isn't reachable. No cached Mac calendars are available.";
    }
    private static string MacProjectionId(MacCalendarEvent raw) => $"mac:{raw.Id.Length}:{raw.Id}{raw.Occurrence}";
    private static void ValidateMacEvent(MacCalendarEvent raw)
    {
        if (string.IsNullOrEmpty(raw.Id) || string.IsNullOrEmpty(raw.Occurrence) || string.IsNullOrEmpty(raw.CalendarId) || raw.End < raw.Start)
            throw new InvalidDataException("Almanac returned an invalid Mac calendar event.");
        _ = raw.OccurrenceTime;
    }
    private void ApplyMacData(MacCalendarCacheData data)
    {
        if (data.RangeEnd <= data.RangeStart || data.RangeEnd - data.RangeStart > TimeSpan.FromDays(400))
            throw new InvalidDataException("Invalid cached Mac calendar range.");
        var projections = data.Events.Select(raw =>
        {
            ValidateMacEvent(raw);
            return new CalEvent
            {
                IsMacEvent = true, ItemID = MacProjectionId(raw), Title = raw.Title,
                Start = raw.AllDay ? CalendarMath.Local(raw.Start.Date) : raw.Start,
                End = raw.AllDay ? CalendarMath.Local(raw.End.Date) : raw.End,
                IsAllDay = raw.AllDay, TimeZoneID = raw.TimeZone, CalendarID = raw.CalendarId,
                Location = raw.Location, Notes = raw.Notes, Url = Uri.TryCreate(raw.Url, UriKind.Absolute, out var url) ? url : null,
                IsRecurring = raw.Recurring, Attendees = raw.Attendees?.ToList() ?? [], AlarmMinutes = raw.AlertMinutes?.ToList() ?? [],
                // No synchronous local path may change provider events. Stage 3 will use CanEditMac + raw snapshots.
                Editable = false
            };
        }).ToArray();
        var reminderProjections = data.Reminders.Select(ProjectMacReminder).ToArray();
        ClearMacProjection(forgetReviewed: false);
        _macData = data;
        for (int i = 0; i < data.Events.Length; i++)
        {
            var raw = data.Events[i];
            _macSnapshots[MacProjectionId(raw)] = raw;
            _macReviewedSnapshots.Add(projections[i], raw);
        }
        Events.AddRange(projections);
        for (int i = 0; i < reminderProjections.Length; i++)
        {
            _macReminderIds.Add(reminderProjections[i].Id);
            _macReviewedReminders.Add(reminderProjections[i], data.Reminders[i]);
        }
        Reminders.AddRange(reminderProjections);
    }
    private void ClearMacProjection(bool forgetReviewed = true)
    {
        Events.RemoveAll(e => e.IsMacEvent);
        Reminders.RemoveAll(r => r.IsMacReminder);
        _macReminderIds.Clear();
        _macSnapshots.Clear();
        if (forgetReviewed) { _macReviewedSnapshots = new(); _macReviewedReminders = new(); }
        _macData = null;
        MacOnline = false;
        MacOfflineBanner = "";
    }
    private void ResetMacSource(bool deleteCache = true, bool preserveSupport = false)
    {
        ++_macEditEpoch;
        _macWriting = false;
        ++_macGeneration;
        _macRequest?.Cancel();
        _macRequest = null; // The request owns/disposes its own CTS, even if its transport ignores cancellation.
        ClearMacProjection();
        MacBusy = false;
        if (!preserveSupport) MacSupported = null;
        MacStatus = "";
        try { if (deleteCache) _macCache.Delete(); }
        finally { Changed?.Invoke(this, EventArgs.Empty); }
    }
    private void RevokeMacPairing()
    {
        IsPaired = false;
        try { _tokens.Delete(); }
        finally { ResetMacSource(); }
        SetError("This device was removed from sync. Pair it again.");
        SetSyncStatus("Pair again", false);
    }
    private sealed record MacRefreshSetup(long Generation, string Identity, Uri Server, string Token,
        DateTimeOffset Start, DateTimeOffset End, bool LoadSource, CancellationTokenSource Cancellation);
}
