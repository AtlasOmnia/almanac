using Almanac.Core;

namespace Almanac.App;

internal sealed class CalendarSet
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Name { get; set; } = "";
    // Device calendar IDs retained for compatibility; unresolved stable keys survive here too.
    public List<string> Calendars { get; set; } = [];
    public List<string> CalendarKeys { get; set; } = [];
}

internal sealed class CalendarSubscription
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string IcsText { get; set; } = "";
    public DateTimeOffset? LastRefresh { get; set; }
}

internal sealed class LocalStoreFile
{
    public int Version { get; set; } = 1;
    public List<CalEvent> Events { get; set; } = [];
    public PreferencesFile Preferences { get; set; } = new();
    public SyncState Sync { get; set; } = new();
    public DateTimeOffset? LastSync { get; set; }
}

internal sealed class PreferencesFile
{
    public bool UseMacCalendars { get; set; } = true;
    // Absent on old/fresh installs. A chosen default must be distinguishable from no choice.
    public ThemeSelection? ThemeSelection { get; set; }
    public List<ReminderItem> Reminders { get; set; } = [];
    public Dictionary<string, TravelSetting> Travel { get; set; } = new(StringComparer.Ordinal);
    public HashSet<string> HiddenCalendars { get; set; } = new(StringComparer.Ordinal);
    public int TemplateSyncVersion { get; set; }
    public List<EventTemplate> Templates { get; set; } = [];
    public List<CalendarSet> Sets { get; set; } = [];
    public List<CalendarSubscription> Subscriptions { get; set; } = [];
    public string ActiveSet { get; set; } = "";
    public string ServerUrl { get; set; } = "http://localhost:47600";
    public string SyncDeviceId { get; set; } = "";
    public SharedPreferences? Shared { get; set; }
    // Legacy preferences.json migration only (new snapshots keep all shared fields in Shared).
    public string HomeAddress { get; set; } = "";
    public bool AutomaticTravel { get; set; }
    public int TravelBuffer { get; set; } = 5;
    public string SecondTimeZone { get; set; } = "";
    public int WorkStartHour { get; set; } = 9;
    public int WorkEndHour { get; set; } = 17;
}
