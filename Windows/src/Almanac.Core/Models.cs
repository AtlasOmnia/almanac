using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Almanac.Core;
public sealed class CamelCaseEnumConverter<T> : JsonStringEnumConverter<T> where T : struct, Enum
{
    public CamelCaseEnumConverter() : base(JsonNamingPolicy.CamelCase) { }
}

public record CalendarInfo(string Id, string Title, string ColorHex, string SourceID, string SourceTitle, bool Writable)
{ public string StableKey => $"{SourceTitle}/{Title}"; }
public record CalEvent
{
    // Provider projection marker survives detached record copies, but never enters local JSON.
    [JsonIgnore] public bool IsMacEvent { get; init; }
    public string ItemID { get; set; } = Guid.NewGuid().ToString();
    public string? ExternalID { get; set; }
    public string Title { get; set; } = "New event";
    private DateTimeOffset _start, _end;
    [JsonPropertyOrder(10)] public DateTime? FloatingStart { get; set; }
    [JsonPropertyOrder(10)] public DateTime? FloatingEnd { get; set; }
    public DateTimeOffset Start
    {
        get => TimeZoneID is null && !IsAllDay && FloatingStart is {} wall ? EventTimeZone.FromWall(wall) : _start;
        set { _start=value; if(TimeZoneID is null && FloatingStart is not null) FloatingStart=value.LocalDateTime; }
    }
    public string? TimeZoneID { get; set; }
    public DateTimeOffset End
    {
        get => TimeZoneID is null && !IsAllDay && FloatingEnd is {} wall ? EventTimeZone.FromWall(wall) : _end;
        set { _end=value; if(TimeZoneID is null && FloatingEnd is not null) FloatingEnd=value.LocalDateTime; }
    }
    public (DateTimeOffset Start,DateTimeOffset End) InViewerZone(TimeZoneInfo viewer) =>
        (TimeZoneID is null && !IsAllDay && FloatingStart is {} s ? EventTimeZone.FromWall(s,viewer) : Start,
         TimeZoneID is null && !IsAllDay && FloatingEnd is {} e ? EventTimeZone.FromWall(e,viewer) : End);
    public bool IsAllDay { get; set; }
    public string? Location { get; set; }
    public string? Notes { get; set; }
    public Uri? Url { get; set; }
    public string CalendarID { get; set; } = "personal";
    public List<string> Attendees { get; set; } = [];
    public List<string> AttendeeEmails { get; set; } = [];
    public bool IsRecurring { get; set; }
    public bool IsFree { get; set; }
    public bool Editable { get; set; } = true;
    public List<int> AlarmMinutes { get; set; } = [];
    public Recurrence? Recurrence { get; set; }
    /// <summary>Dates (in the event's own zone) removed from a repeating event.</summary>
    public List<DateTime> SkippedDates { get; set; } = [];
    /// <summary>First date on which a repeating event no longer occurs. Null repeats forever.</summary>
    public DateTime? RepeatUntil { get; set; }
    // Set only on generated occurrences, which are never stored.
    [JsonIgnore] public CalEvent? Series { get; init; }
    [JsonIgnore] public DateTime? OccurrenceDate { get; init; }
    public string Id => $"{ItemID}|{(Start - new DateTimeOffset(2001,1,1,0,0,0,TimeSpan.Zero)).TotalSeconds.ToString("0.0###############",CultureInfo.InvariantCulture)}";
    public string SyncKey => ExternalID ?? ItemID;
    public ConferenceLink? Conference => Conferencing.Detect([Url?.AbsoluteUri, Location, Notes]);
    public bool Overlaps(DateTimeOffset s, DateTimeOffset e) => Start < e && (End > s || (Start == End && Start >= s));
}
public record ReminderItem(string Id, string Title, DateTimeOffset? Due, bool DueHasTime, string ListID, string ColorHex,
    string? Notes = null, bool IsCompleted = false)
{
    // Provider identity survives record copies, but provider payloads must never enter local persistence.
    [JsonIgnore] public bool IsMacReminder { get; init; }
}
[JsonConverter(typeof(CamelCaseEnumConverter<Transport>))]
public enum Transport { Driving, Transit, Walking }
[JsonConverter(typeof(CamelCaseEnumConverter<TravelMode>))]
public enum TravelMode { None, Fixed, Automatic }
public record TravelSetting
{
    public TravelMode Mode { get; set; }
    public int FixedMinutes { get; set; } = 30;
    public Transport Transport { get; set; } = Transport.Driving;
    public bool LeaveAlert { get; set; } = true;
    public bool BlockInCalendar { get; set; }
    public string? BlockEventItemID { get; set; }
    public int? LeaveAlarmMinutes { get; set; }
    public static readonly int[] FixedChoices = [5,10,15,20,30,45,60,90,120];
}
public record TravelEstimate(int Minutes, Transport Transport, string? Origin, bool Automatic);
[JsonConverter(typeof(CamelCaseEnumConverter<Recurrence>))]
public enum Recurrence { None, Daily, Weekdays, Weekly, Biweekly, Monthly, Yearly }
[JsonConverter(typeof(CamelCaseEnumConverter<ItemKind>))]
public enum ItemKind { Event, Reminder }
public record ParsedItem
{
    public bool HasTime { get; set; }
    public ItemKind Kind { get; set; } = ItemKind.Event;
    public string Title { get; set; } = "";
    public DateTimeOffset? Start { get; set; }
    public DateTimeOffset? End { get; set; }
    public bool IsAllDay { get; set; }
    public string? Location { get; set; }
    public List<string> Attendees { get; set; } = [];
    public Uri? Url { get; set; }
    public Recurrence Recurrence { get; set; }
    public string? CalendarHint { get; set; }
    public int? AlertMinutes { get; set; }
}
