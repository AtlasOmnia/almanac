using System.Globalization;
using System.Text.Json.Serialization;

namespace Almanac.Core;

/// <summary>Remote event identity. Occurrence must be copied verbatim from the Mac result.</summary>
public sealed record MacCalendarEventReference(string Id, string Occurrence);
/// <summary>The exact snapshot reviewed by the user; never regenerate these strings from displayed times.</summary>
public sealed record MacCalendarExpect(string Title, string Start, string End);
public enum MacCalendarScope { Occurrence, Future }

/// <summary>Only CalendarGateway.fieldKeys. Dates may be ISO timestamps, local times, or date-only strings.
/// Empty TimeZone clears the zone; negative AlertMinutes clears relative alerts.</summary>
public sealed record MacCalendarFields
{
    public string? Title { get; init; }
    public string? Start { get; init; }
    public string? End { get; init; }
    public int? DurationMinutes { get; init; }
    public bool? AllDay { get; init; }
    public string? Location { get; init; }
    public string? Notes { get; init; }
    public string? Url { get; init; }
    public string? Calendar { get; init; }
    public int? AlertMinutes { get; init; }
    public string? Recurrence { get; init; }
    public string? TimeZone { get; init; }
}

public sealed record MacCalendarFindOptions
{
    public string? Start { get; init; }
    public string? End { get; init; }
    public string? Query { get; init; }
    public string? Calendar { get; init; }
    public int? Limit { get; init; }
}

public sealed record MacCalendarFindTimeOptions
{
    public int? DurationMinutes { get; init; }
    public string? Start { get; init; }
    public int? Days { get; init; }
    public bool? IncludeWeekends { get; init; }
    public int? StartHour { get; init; }
    public int? EndHour { get; init; }
    public int? Limit { get; init; }
    public string? Title { get; init; }
    public MacCalendarPersonBusy[]? Others { get; init; }
}

public sealed record MacCalendarBusyInterval(string Start, string End);
public sealed record MacCalendarPersonBusy(string Who, MacCalendarBusyInterval[] Busy);

public record MacCalendarResponse
{
    public bool Ok { get; init; }
}

public sealed record MacCalendarStatusResponse : MacCalendarResponse
{
    public bool CalendarAccess { get; init; }
    public bool ReminderAccess { get; init; }
    public string Version { get; init; } = "";
}

public sealed record MacCalendarInfo
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Account { get; init; } = "";
    public string Color { get; init; } = "";
    public bool Writable { get; init; }
}

public sealed record MacCalendarCalendarsResponse : MacCalendarResponse
{
    public MacCalendarInfo[] Calendars { get; init; } = [];
    public string Default { get; init; } = "";
}

public sealed record MacCalendarEvent
{
    public string Id { get; init; } = "";
    public string Occurrence { get; init; } = "";
    public string Title { get; init; } = "";
    [JsonPropertyName("start")] public string RawStart { get; init; } = "";
    [JsonPropertyName("end")] public string RawEnd { get; init; } = "";
    [JsonIgnore] public DateTimeOffset Start => MacCalendarDates.Parse(RawStart);
    [JsonIgnore] public DateTimeOffset End => MacCalendarDates.Parse(RawEnd);
    [JsonIgnore] public DateTimeOffset OccurrenceTime => MacCalendarDates.Parse(Occurrence);
    public bool AllDay { get; init; }
    public string Calendar { get; init; } = "";
    public string CalendarId { get; init; } = "";
    public string Color { get; init; } = "";
    public string Account { get; init; } = "";
    public bool Editable { get; init; }
    public bool Recurring { get; init; }
    public int Attachments { get; init; }
    public string? TimeZone { get; init; }
    public string? Location { get; init; }
    public string? Notes { get; init; }
    public string? Url { get; init; }
    public string[]? Attendees { get; init; }
    public int[]? AlertMinutes { get; init; }
    public string? Recurrence { get; init; }

    public MacCalendarEventReference ToReference() => new(Id, Occurrence);
    public MacCalendarExpect ToExpect() => new(Title, RawStart, RawEnd);
}

public sealed record MacCalendarFindResponse : MacCalendarResponse
{
    public MacCalendarEvent[] Events { get; init; } = [];
    public int Total { get; init; }
    public bool Truncated { get; init; }
    [JsonPropertyName("start")] public string RawStart { get; init; } = "";
    [JsonPropertyName("end")] public string RawEnd { get; init; } = "";
    [JsonIgnore] public DateTimeOffset Start => MacCalendarDates.Parse(RawStart);
    [JsonIgnore] public DateTimeOffset End => MacCalendarDates.Parse(RawEnd);
}

public sealed record MacCalendarEventResponse : MacCalendarResponse
{
    public MacCalendarEvent Event { get; init; } = new();
    public MacCalendarEvent? Before { get; init; }
}

public sealed record MacCalendarSearchResponse : MacCalendarResponse
{
    public MacCalendarEvent[] Upcoming { get; init; } = [];
    public MacCalendarEvent[] Past { get; init; } = [];
    public int TotalUpcoming { get; init; }
    public int TotalPast { get; init; }
    [JsonPropertyName("start")] public string RawStart { get; init; } = "";
    [JsonPropertyName("end")] public string RawEnd { get; init; } = "";
    [JsonIgnore] public DateTimeOffset Start => MacCalendarDates.Parse(RawStart);
    [JsonIgnore] public DateTimeOffset End => MacCalendarDates.Parse(RawEnd);
}

public sealed record MacCalendarReminder
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string List { get; init; } = "";
    public string? Color { get; init; }
    public string? Notes { get; init; }
    public string? Due { get; init; }
    public bool? DueHasTime { get; init; }
    [JsonIgnore] public DateTimeOffset? DueTime => DueHasTime == true && Due is not null ? MacCalendarDates.Parse(Due) : null;
    [JsonIgnore] public DateOnly? DueDate => Due is null ? null : DateOnly.ParseExact(Due[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);
}

public sealed record MacCalendarRemindersResponse : MacCalendarResponse
{
    public MacCalendarReminder[] Reminders { get; init; } = [];
    public int Total { get; init; }
}

public sealed record MacCalendarTemplate
{
    public string Name { get; init; } = "";
    public string Title { get; init; } = "";
    public int DurationMinutes { get; init; }
    public bool AllDay { get; init; }
    public string? Location { get; init; }
    public string? Calendar { get; init; }
    public string? StartTime { get; init; }
    public int? AlertMinutes { get; init; }
    public string? TimeZone { get; init; }
}

public sealed record MacCalendarTemplatesResponse : MacCalendarResponse
{
    public MacCalendarTemplate[] Templates { get; init; } = [];
}

public sealed record MacCalendarDeleteResponse : MacCalendarResponse
{
    public MacCalendarEvent Deleted { get; init; } = new();
    public string Scope { get; init; } = "";
    public int? AttachmentsKept { get; init; }
    public string? AttachmentsNote { get; init; }
}

public sealed record MacCalendarCompleteReminderResponse : MacCalendarResponse
{
    public MacCalendarReminder Completed { get; init; } = new();
}

public sealed record MacCalendarApplyTemplateResponse : MacCalendarResponse
{
    public string Template { get; init; } = "";
    public MacCalendarFields Fields { get; init; } = new();
}

public sealed record MacCalendarTime
{
    [JsonPropertyName("start")] public string RawStart { get; init; } = "";
    [JsonPropertyName("end")] public string RawEnd { get; init; } = "";
    [JsonIgnore] public DateTimeOffset Start => MacCalendarDates.Parse(RawStart);
    [JsonIgnore] public DateTimeOffset End => MacCalendarDates.Parse(RawEnd);
}

public sealed record MacCalendarFindTimeResponse : MacCalendarResponse
{
    public MacCalendarTime[] Times { get; init; } = [];
    public int Total { get; init; }
    public string[] People { get; init; } = [];
    public string? WorkingHours { get; init; }
    public string? Text { get; init; }
}

internal static class MacCalendarDates
{
    internal static DateTimeOffset Parse(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.None);
}
