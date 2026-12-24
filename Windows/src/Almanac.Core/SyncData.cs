using System.Text.Json;
using System.Text.Json.Serialization;

namespace Almanac.Core;

/// <summary>Every shared v1 preference, including fields not yet exposed by the Windows UI.</summary>
public sealed class SharedPreferences
{
    public string WeatherCity { get; set; } = "San Francisco";
    public bool UseFahrenheit { get; set; } = true;
    public string SecondaryTimeZoneID { get; set; } = "";
    public int WorkdayStartHour { get; set; } = 9;
    public int WorkdayEndHour { get; set; } = 17;
    public int MinimumSlotMinutes { get; set; } = 30;
    public bool IncludeWeekends { get; set; }
    public string HomeAddress { get; set; } = "";
    public string DefaultTransport { get; set; } = "driving";
    public bool AutoTravelForLocations { get; set; }
    public int LeaveBufferMinutes { get; set; } = 5;
    public string MyName { get; set; } = "";
    public string MyEmail { get; set; } = "";
    // Preserve newer preference fields, rather than deleting them when an older UI saves.
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalFields { get; set; }
}

public sealed class SyncedCalendarSet
{
    // Identity never depends on a mutable/non-unique display name.
    [JsonIgnore] public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string Name { get; set; } = "";
    public List<string> CalendarKeys { get; set; } = [];
}

/// <summary>Almanac-only values. Events, reminders, subscription URLs and active set are deliberately absent.</summary>
public sealed class AlmanacSyncData
{
    // Null means never chosen (or a remote tombstone), NOT an implicit default to upload.
    public ThemeSelection? ThemeSelection { get; set; }
    public SharedPreferences Preferences { get; set; } = new();
    public HashSet<string> HiddenCalendarKeys { get; set; } = new(StringComparer.Ordinal);
    public List<EventTemplate> Templates { get; set; } = [];
    public List<SyncedCalendarSet> CalendarSets { get; set; } = [];
    public Dictionary<string, TravelSetting> Travel { get; set; } = new(StringComparer.Ordinal);
}
