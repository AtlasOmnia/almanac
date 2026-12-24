namespace Almanac.Core;

/// <summary>A calendar-only projection; the 30-minute duration never changes the stored due date.</summary>
public sealed record CalendarReminder(ReminderItem Reminder, DateTime Date, bool IsAllDay, bool IsOverdue,
    double StartMinute, double EndMinute);

/// <summary>Month capacity includes events first, then reminders, reserving a row for overflow.</summary>
public sealed record MonthReminderCounts(int EventsShown, int RemindersShown, int HiddenCount)
{
    public int ShownCount => EventsShown + RemindersShown;
}

public static class ReminderPlacement
{
    public const int VisualMinutes = 30;

    public static CalendarReminder? Place(ReminderItem item, DateTimeOffset now, bool show = true,
        TimeZoneInfo? zone = null)
    {
        if (!show || item.IsCompleted || item.Due is not { } due) return null;
        var today = CalendarMath.Wall(now, zone).Date;
        var wall = CalendarMath.Wall(due, zone);
        bool overdue = item.DueHasTime ? due < now : wall.Date < today;
        bool allDay = overdue || !item.DueHasTime;
        double minute = allDay ? 0 : wall.TimeOfDay.TotalMinutes;
        // Keep the full visual interval even for 23:45 due times. Renderers may clip at midnight.
        return new(item, overdue ? today : wall.Date, allDay, overdue, minute,
            allDay ? 0 : minute + VisualMinutes);
    }

    public static IReadOnlyList<CalendarReminder> OnDay(IEnumerable<ReminderItem> reminders, DateTime date,
        DateTimeOffset now, bool show = true, TimeZoneInfo? zone = null) => !show ? [] : reminders
        .Select(r => Place(r, now, true, zone))
        .OfType<CalendarReminder>().Where(r => r.Date == date.Date)
        .OrderByDescending(r => r.IsOverdue).ThenByDescending(r => r.IsAllDay)
        .ThenBy(r => r.Reminder.Due).ThenBy(r => r.Reminder.Title, StringComparer.Ordinal).ToArray();

    /// <summary>Pass event wall-clock intervals and timed reminders to ONE overlap pass.
    /// Returned slots preserve input order: event slots first, then timed reminder slots.</summary>
    public static LayoutSlot[] Columns(IReadOnlyList<(double Start, double End)> events,
        IReadOnlyList<CalendarReminder> timedReminders)
    {
        if (timedReminders.Any(r => r.IsAllDay))
            throw new ArgumentException("Only timed reminders belong in time-grid columns.", nameof(timedReminders));
        return EventLayout.Columns(events.Concat(timedReminders.Select(r => (r.StartMinute, r.EndMinute))).ToArray());
    }

    public static MonthReminderCounts MonthCounts(int eventCount, int reminderCount, int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(eventCount);
        ArgumentOutOfRangeException.ThrowIfNegative(reminderCount);
        capacity = Math.Max(0, capacity);
        int total = checked(eventCount + reminderCount);
        int shown = total > capacity ? Math.Max(0, capacity - 1) : total;
        int eventsShown = Math.Min(shown, eventCount);
        return new(eventsShown, Math.Min(shown - eventsShown, reminderCount), total - shown);
    }
}
