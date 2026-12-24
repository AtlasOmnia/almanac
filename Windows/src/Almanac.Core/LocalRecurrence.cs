namespace Almanac.Core;

/// <summary>Expands repeating events created on this device. One stored event describes the whole series.</summary>
public static class LocalRecurrence
{
    // Subscribed, demo and provider events carry an ExternalID and arrive already expanded.
    public static bool IsSeries(CalEvent e) => !e.IsMacEvent && e.Series is null && e.ExternalID is null &&
        e.Recurrence is not (null or Recurrence.None);

    private static TimeZoneInfo Zone(CalEvent e) =>
        (e.IsAllDay ? null : EventTimeZone.Resolve(e.TimeZoneID)) ?? TimeZoneInfo.Local;
    public static DateTime StartDate(CalEvent e) => CalendarMath.Wall(e.Start, Zone(e)).Date;

    /// <summary>Occurrences overlapping [from, to), in order. Clock times hold across daylight-saving changes.</summary>
    public static IEnumerable<CalEvent> Between(CalEvent series, DateTimeOffset from, DateTimeOffset to)
    {
        if (!IsSeries(series) || to <= from || to <= series.Start) yield break;
        var zone = Zone(series);
        var start = CalendarMath.Wall(series.Start, zone);
        var end = CalendarMath.Wall(series.End, zone);
        var duration = series.End - series.Start;
        var length = end - start;
        if (from < series.Start) from = series.Start;
        // One spare day on each side absorbs zone offsets; Overlaps applies the exact limits.
        var first = CalendarMath.Wall(from, zone).Date.AddDays(-Math.Ceiling(Math.Max(0, length.TotalDays)) - 1);
        var last = to.Year > 9000 ? new DateTime(9000, 1, 1) : CalendarMath.Wall(to, zone).Date.AddDays(1);
        if (series.RepeatUntil is { } until && until.Date.AddDays(-1) < last) last = until.Date.AddDays(-1);
        foreach (var date in Dates(start.Date, series.Recurrence!.Value, first, last))
        {
            if (series.SkippedDates.Contains(date)) continue;
            var wall = date.Add(start.TimeOfDay);
            var at = EventTimeZone.FromWall(wall, zone);
            var finish = series.IsAllDay ? EventTimeZone.FromWall(wall.Add(length), zone) : at + duration;
            var occurrence = series with
            {
                Start = at, End = finish, IsRecurring = true, Series = series, OccurrenceDate = date,
                FloatingStart = series.FloatingStart is null ? null : wall,
                FloatingEnd = series.FloatingEnd is null ? null : wall.Add(length)
            };
            if (occurrence.Overlaps(from, to)) yield return occurrence;
        }
    }

    public static bool HasOccurrenceBefore(CalEvent series, DateTime date) =>
        Dates(StartDate(series), series.Recurrence ?? Recurrence.None, DateTime.MinValue, date.Date.AddDays(-1))
            .Any(d => !series.SkippedDates.Contains(d) && (series.RepeatUntil is not { } until || d < until.Date));

    /// <summary>False when every occurrence of an ended series has been removed.</summary>
    public static bool HasAny(CalEvent series) => series.RepeatUntil is not { } until || HasOccurrenceBefore(series, until);

    /// <summary>Matching dates in [first, last]. Dates a month or year does not have are skipped.</summary>
    private static IEnumerable<DateTime> Dates(DateTime start, Recurrence repeat, DateTime first, DateTime last)
    {
        if (first < start) first = start;
        if (repeat is Recurrence.Monthly or Recurrence.Yearly)
        {
            var step = repeat == Recurrence.Monthly ? 1 : 12;
            var months = (first.Year - start.Year) * 12 + first.Month - start.Month;
            for (var n = months / step * step; ; n += step)
            {
                var index = start.Year * 12 + start.Month - 1 + n;
                var month = new DateTime(index / 12, index % 12 + 1, 1);
                if (month > last) yield break;
                if (start.Day > DateTime.DaysInMonth(month.Year, month.Month)) continue;
                var date = month.AddDays(start.Day - 1);
                if (date >= first && date <= last) yield return date;
            }
        }
        var interval = repeat switch { Recurrence.Daily or Recurrence.Weekdays => 1, Recurrence.Weekly => 7, Recurrence.Biweekly => 14, _ => 0 };
        if (interval == 0) yield break;
        var skip = ((first - start).Days + interval - 1) / interval * interval;
        for (var date = start.AddDays(skip); date <= last; date = date.AddDays(interval))
            if (repeat != Recurrence.Weekdays || date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) yield return date;
    }
}
