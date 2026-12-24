using Almanac.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;

namespace Almanac.App.ViewModels;

public sealed record EventDetailLine(string Label, string Value);

/// <summary>Presentation only: mutations are delegated back to the owning window.</summary>
public sealed class EventDetailViewModel : ObservableObject
{
    private readonly LocalDataStore _store;
    internal EventDetailViewModel(LocalDataStore store, CalEvent item)
    {
        _store = store;
        Item = item;
        Title = string.IsNullOrWhiteSpace(item.Title) ? "Untitled event" : item.Title;
        var calendar = store.Calendars.FirstOrDefault(c => c.Id == item.CalendarID);

        var lines = new List<EventDetailLine>
        {
            new("When", item.IsAllDay ? AllDayRange(item) : $"{item.Start.ToLocalTime():ddd, MMM d, yyyy · h:mm tt} – {item.End.ToLocalTime():ddd, MMM d, yyyy · h:mm tt}"),
            new("Calendar", calendar is null ? item.CalendarID : $"{calendar.Title} · {calendar.SourceTitle}")
        };
        if (EventTimeZone.OwnTime(item) is { Length: > 0 } ownTime) lines.Add(new("Event time", ownTime));
        if (!item.IsAllDay && !string.IsNullOrWhiteSpace(store.SecondTimeZone))
        {
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(store.SecondTimeZone);
                lines.Add(new("Second time zone", $"{TimeZoneInfo.ConvertTime(item.Start, zone):MMM d · h:mm tt} – {TimeZoneInfo.ConvertTime(item.End, zone):MMM d · h:mm tt} · {zone.DisplayName}"));
            }
            catch (TimeZoneNotFoundException) { lines.Add(new("Second time zone", "The saved time zone is unavailable on this device.")); }
            catch (InvalidTimeZoneException) { lines.Add(new("Second time zone", "The saved time zone is invalid on this device.")); }
        }
        if (item.IsRecurring) lines.Add(new("Repeat", item.Recurrence?.ToString() ?? "Recurring event"));
        if (item.IsFree) lines.Add(new("Availability", "Shown as free"));
        if (!string.IsNullOrWhiteSpace(item.Location))
        {
            lines.Add(new("Location", item.Location));
            DirectionsUri = new Uri("https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(item.Location));
        }
        if (store.Travel.TryGetValue(item.SyncKey, out var travel))
        {
            if (travel.Mode == TravelMode.Fixed)
            {
                var leave = item.Start.AddMinutes(-travel.FixedMinutes - store.TravelBuffer);
                lines.Add(new("Travel", $"{travel.FixedMinutes} min · {travel.Transport} · leave by {leave.ToLocalTime():ddd h:mm tt} (includes {store.TravelBuffer} min buffer)"));
            }
            else if (travel.Mode == TravelMode.Automatic)
                lines.Add(new("Travel", "Automatic travel needs a routing provider; no estimate is available on Windows."));
            if (travel.Mode != TravelMode.None)
                lines.Add(new("Travel preferences", $"Leave alert: {(travel.LeaveAlert ? "on" : "off")} · Calendar block: {(travel.BlockInCalendar ? "on" : "off")} (saved only; Windows does not use these yet)"));
        }
        else if (store.AutomaticTravel && !string.IsNullOrWhiteSpace(item.Location))
            lines.Add(new("Travel", "Automatic travel needs a routing provider; no estimate is available on Windows."));
        var conference = item.Conference;
        LinkUri = SafeWebUri(conference?.Url) ?? SafeWebUri(item.Url);
        LinkLabel = conference is not null && LinkUri is not null ? "Join " + conference.Service : "Open event link";
        if (item.Url is not null) lines.Add(new("URL", item.Url.OriginalString));
        if (item.AlarmMinutes.Count > 0)
            lines.Add(new("Alerts", string.Join(", ", item.AlarmMinutes.Select(m => m == 0 ? "At start" : m > 0 ? $"{m} min before" : $"{-(long)m} min after"))));
        if (item.Attendees.Count > 0) lines.Add(new("Attendees", string.Join(", ", item.Attendees)));
        if (item.AttendeeEmails.Count > 0) lines.Add(new("Email", string.Join(", ", item.AttendeeEmails)));
        if (!string.IsNullOrWhiteSpace(item.Notes)) lines.Add(new("Notes", item.Notes));
        if (item.IsMacEvent && store.GetMacSnapshot(item) is { Attachments: > 0 } raw)
            lines.Add(new("Attachments", $"{raw.Attachments} files on your Mac"));
        if (!CanEdit) lines.Add(new("Access", item.IsMacEvent ? store.MacEditBlockReason(item) : "Read-only calendar"));
        Lines = lines;
    }

    public CalEvent Item { get; }
    public string Title { get; }
    public bool CanEdit => Item.IsMacEvent ? _store.CanEditMac(Item) : Item.Editable && _store.Calendars.Any(c => c.Id == Item.CalendarID && c.Writable);
    public bool CanOpenEditor => Item.IsMacEvent || CanEdit;
    public string EditorActionLabel => CanEdit ? "Edit" : "View";
    internal void RefreshAccess()
    {
        OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanOpenEditor)); OnPropertyChanged(nameof(EditorActionLabel));
    }
    public IReadOnlyList<EventDetailLine> Lines { get; }
    public Uri? LinkUri { get; }
    public Uri? DirectionsUri { get; }
    public string LinkLabel { get; }
    public Visibility LinkVisibility => LinkUri is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility DirectionsVisibility => DirectionsUri is null ? Visibility.Collapsed : Visibility.Visible;

    private static Uri? SafeWebUri(Uri? uri) => uri is { IsAbsoluteUri: true } && uri.Scheme is "https" or "http" ? uri : null;
    private static string AllDayRange(CalEvent item)
    {
        var first = item.Start.LocalDateTime.Date;
        var end = item.End.LocalDateTime;
        var last = end.TimeOfDay == TimeSpan.Zero && end.Date > first ? end.Date.AddDays(-1) : end.Date;
        return last <= first ? $"{first:ddd, MMM d, yyyy} · All day" : $"{first:MMM d, yyyy} – {last:MMM d, yyyy} · All day";
    }
}
