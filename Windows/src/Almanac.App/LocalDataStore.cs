using System.Text.Json;
using Almanac.App.Services;
using Almanac.Core;

namespace Almanac.App;

/// <summary>UI-owned local data. Shared metadata is synced, never provider events/reminders.</summary>
internal sealed partial class LocalDataStore : IDisposable
{
    private readonly string _root;
    private readonly bool _demo;
    private readonly IStoreDispatcher _dispatcher;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly SyncTokenStorage _tokens;
    private readonly TimeProvider _clock;
    private readonly List<CalendarInfo> _baseCalendars;
    private bool _disposed;
    private bool _loadFailed;
    private bool _migrateTemplates;
    private bool _recoveredBackup;
    private string? _lastLocalFingerprint;
    private static readonly JsonSerializerOptions JsonOptions = new()
    { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public event EventHandler? Changed;
    public event EventHandler? ErrorChanged;
    public List<CalEvent> Events { get; private set; } = [];
    public IReadOnlyList<CalendarInfo> Calendars => _baseCalendars.Concat(Subscriptions.Select(s =>
        new CalendarInfo(s.Id, s.Title, "#64748B", "subscriptions", "Subscribed", false))).Concat(MacSidebarCalendars).ToArray();
    public IReadOnlyList<CalendarInfo> ReminderLists => _demo ? new DemoProvider().ReminderLists : Reminders.Where(r => !r.IsMacReminder)
        .Select(r=>r.ListID).Distinct().Select(id=>Calendars.FirstOrDefault(c=>c.Id==id)??new CalendarInfo(id,id,"#64748B","local","On this device",true))
        .Concat(MacReminderLists).ToArray();
    public List<EventTemplate> Templates { get; private set; } = [];
    public List<ReminderItem> Reminders { get; private set; } = [];
    public Dictionary<string, TravelSetting> Travel { get; private set; } = new(StringComparer.Ordinal);
    public HashSet<string> HiddenCalendars { get; private set; } = new(StringComparer.Ordinal);
    public List<CalendarSet> Sets { get; private set; } = [];
    public string ActiveSet { get; set; } = "";
    public string SyncDeviceId { get; private set; } = "";
    public string ServerUrl { get; set; } = "http://localhost:47600";
    public SharedPreferences SharedPreferences { get; private set; } = new();
    private ThemeSelection? _themeSelection;
    public ThemeSelection ThemeSelection => _themeSelection ?? new();

    public bool SetThemeSelection(ThemeSelection selection)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(selection);
        if (_themeSelection == selection) return true;
        var previous = _themeSelection;
        _themeSelection = selection;
        if (TrySave()) return true;
        // Preserve both the previous value and whether this device had ever made a choice.
        _themeSelection = previous;
        return false;
    }
    public string HomeAddress { get => SharedPreferences.HomeAddress; set => SharedPreferences.HomeAddress = value; }
    public bool AutomaticTravel { get => SharedPreferences.AutoTravelForLocations; set => SharedPreferences.AutoTravelForLocations = value; }
    public int TravelBuffer { get => SharedPreferences.LeaveBufferMinutes; set => SharedPreferences.LeaveBufferMinutes = value; }
    public string SecondTimeZone { get => SharedPreferences.SecondaryTimeZoneID; set => SharedPreferences.SecondaryTimeZoneID = value; }
    public int WorkStartHour { get => SharedPreferences.WorkdayStartHour; set => SharedPreferences.WorkdayStartHour = value; }
    public int WorkEndHour { get => SharedPreferences.WorkdayEndHour; set => SharedPreferences.WorkdayEndHour = value; }
    public string WeatherCity { get => SharedPreferences.WeatherCity; set => SharedPreferences.WeatherCity = value; }
    public bool UseFahrenheit { get => SharedPreferences.UseFahrenheit; set => SharedPreferences.UseFahrenheit = value; }
    public int MinimumSlotMinutes { get => SharedPreferences.MinimumSlotMinutes; set => SharedPreferences.MinimumSlotMinutes = value; }
    public bool IncludeWeekends { get => SharedPreferences.IncludeWeekends; set => SharedPreferences.IncludeWeekends = value; }
    public string DefaultTransport { get => SharedPreferences.DefaultTransport; set => SharedPreferences.DefaultTransport = value; }
    public string MyName { get => SharedPreferences.MyName; set => SharedPreferences.MyName = value; }
    public string MyEmail { get => SharedPreferences.MyEmail; set => SharedPreferences.MyEmail = value; }
    public bool IsDemo => _demo;
    public string? LastError { get; private set; }

    public LocalDataStore(bool demo, string? root = null, HttpClient? httpClient = null,
        IStoreDispatcher? dispatcher = null, ITokenProtector? tokenProtector = null,
        TimeProvider? timeProvider = null, bool startScheduler = true)
    {
        _demo = demo;
        _root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Almanac");
        _dispatcher = dispatcher ?? StoreDispatcher.Capture();
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _ownsHttp = httpClient is null;
        _clock = timeProvider ?? TimeProvider.System;
        _tokens = new(Path.Combine(_root, "sync-token.dpapi"), tokenProtector ?? new DpapiTokenProtector());
        _baseCalendars = demo ? new DemoProvider().Calendars.ToList() :
        [
            new("work", "Work", "#4F7DE8", "local", "On this device", true),
            new("personal", "Personal", "#26A269", "local", "On this device", true),
            new("family", "Family", "#E58B35", "local", "On this device", true),
            new("holidays", "Holidays", "#D85858", "subscriptions", "Subscribed", false)
        ];
        if (demo)
        {
            var provider = new DemoProvider();
            Events = provider.GetEvents(DateTimeOffset.MinValue, DateTimeOffset.MaxValue).ToList();
            Reminders = provider.GetReminders().ToList();
            Travel = DemoProvider.TravelSettings.ToDictionary(k => k.Key, k => k.Value with { }, StringComparer.Ordinal);
            SyncStatus = "Off in demo mode";
        }
        else
        {
            Load();
            LoadCachedSubscriptions();
            InitializeSync(startScheduler);
        }
        InitializeMacCalendars(tokenProtector ?? new DpapiTokenProtector(), httpClient);
        if (!_loadFailed) _lastLocalFingerprint = LocalFingerprint();
    }

    private void Load()
    {
        try
        {
            var path = Path.Combine(_root, "store.json");
            var file = AtomicFile.ReadJson<LocalStoreFile>(path, JsonOptions, message =>
            {
                _recoveredBackup = true;
                SetError(message);
            });
            if (file is not null)
            {
                if (file.Version != 1) throw new InvalidDataException("Unsupported local store version; original file was left untouched.");
                Events = file.Events;
                ApplyPreferences(file.Preferences);
                _syncState = file.Sync;
                LastSync = file.LastSync;
            }
            else
            {
                Events = AtomicFile.ReadJson<List<CalEvent>>(Path.Combine(_root, "calendar.json"), JsonOptions, SetError) ?? [];
                var legacy = AtomicFile.ReadJson<PreferencesFile>(Path.Combine(_root, "preferences.json"), JsonOptions, SetError);
                if (legacy is not null) ApplyPreferences(legacy);
            }
            if(_migrateTemplates)
            {
                // Previous versions retained unknown template records in the sync ledger only.
                // Materialize them before the new client can infer missing local items as deletions.
                var data=new AlmanacSyncData {Templates=Templates.ToList()};
                foreach(var record in _syncState.Synced.Values.Where(r=>r.Type=="template"&&AlmanacSyncAdapter.Supports(r)))
                    AlmanacSyncAdapter.Apply(data,record);
                Templates=data.Templates;
            }
            NormalizeSets();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or NullReferenceException)
        {
            _loadFailed = true;
            SetError("Local data could not be loaded; saving is disabled to protect it: " + e.Message);
        }
    }

    private void ApplyPreferences(PreferencesFile p)
    {
        _useMacCalendars = p.UseMacCalendars;
        _themeSelection = p.ThemeSelection;
        _migrateTemplates = p.TemplateSyncVersion < 1;
        Templates = p.Templates.Select(t=>t.Sanitize()).ToList();
        Reminders = p.Reminders;
        Travel = new(p.Travel, StringComparer.Ordinal);
        HiddenCalendars = new(p.HiddenCalendars, StringComparer.Ordinal);
        Sets = p.Sets;
        Subscriptions = p.Subscriptions;
        ActiveSet = p.ActiveSet;
        ServerUrl = p.ServerUrl;
        SyncDeviceId = p.SyncDeviceId;
        SharedPreferences = p.Shared ?? new SharedPreferences
        {
            HomeAddress = p.HomeAddress,
            AutoTravelForLocations = p.AutomaticTravel,
            LeaveBufferMinutes = p.TravelBuffer,
            SecondaryTimeZoneID = p.SecondTimeZone,
            WorkdayStartHour = p.WorkStartHour,
            WorkdayEndHour = p.WorkEndHour
        };
    }

    private PreferencesFile CapturePreferences() => new()
    {
        UseMacCalendars = UseMacCalendars,
        ThemeSelection = _themeSelection,
        TemplateSyncVersion = 1,
        Templates = Templates,
        Reminders = Reminders.Where(r => !r.IsMacReminder).ToList(),
        Travel = Travel,
        HiddenCalendars = HiddenCalendars,
        Sets = Sets,
        ActiveSet = ActiveSet,
        ServerUrl = ServerUrl,
        SyncDeviceId = SyncDeviceId,
        Shared = SharedPreferences,
        Subscriptions = Subscriptions
    };

    /// <summary>Call after direct collection edits. UI-only state does not trigger a sync echo.</summary>
    public void Save() => TrySave();

    private bool TrySave()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            NormalizeSets();
            PersistLocal();
            var fingerprint = LocalFingerprint();
            if (fingerprint != _lastLocalFingerprint) _scheduler?.LocalChanged();
            _lastLocalFingerprint = fingerprint;
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            SetError("Local data could not be saved: " + e.Message);
            return false;
        }
    }

    private void PersistLocal()
    {
        if (_demo) return;
        if (_loadFailed) throw new IOException("An unreadable local store must be recovered before saving.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new LocalStoreFile
        {
            Events = Events.Where(e => !e.IsMacEvent && !Subscriptions.Any(s => s.Id == e.CalendarID)).ToList(),
            Preferences = CapturePreferences(),
            Sync = _syncState,
            LastSync = LastSync
        }, JsonOptions);
        var path = Path.Combine(_root, "store.json");
        if (_recoveredBackup && File.Exists(path)) File.Delete(path);
        AtomicFile.Write(path, bytes);
        _recoveredBackup = false;
    }

    private void SetError(string? message)
    {
        if (LastError == message) return;
        LastError = message;
        ErrorChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearError() => _dispatcher.Invoke(() => { SetError(null); return true; });
    public void SetSyncDeviceId(string id)
    {
        if (id != SyncDeviceId && !_demo) ResetMacSource();
        SyncDeviceId = id;
        IsPaired = !_demo && !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(LoadSyncToken());
        if (!IsPaired && !_demo) ResetMacSource();
        Save();
        if (IsPaired) _scheduler?.LocalChanged();
    }
    public bool HasSyncToken => !_demo && _tokens.Exists;
    public void SaveSyncToken(string token)
    {
        if (_demo) return;
        try { _tokens.Save(token); }
        catch (Exception e) { SetError("Sync credentials could not be protected: " + e.Message); throw; }
    }
    public string? LoadSyncToken()
    {
        if (_demo) return null;
        try { return _tokens.Load(); }
        catch (Exception e) { SetError("Sync credentials could not be opened. Pair again: " + e.Message); return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ++_macGeneration;
        _macTimer?.Dispose();
        _macRequest?.Cancel();
        _scheduler?.Dispose();
        _lifetime.Cancel();
        if (_ownsMacTransport) _macTransport.Dispose();
        if (_ownsHttp) _http.Dispose();
    }
}
