namespace Almanac.Core;

/// <summary>Wall-clock projection shared by calendar views. Intervals are half-open.</summary>
public static class CalendarViewLayout
{
    public static bool OnDay(CalEvent item, DateTime day, TimeZoneInfo? zone = null)
    {
        var start = CalendarMath.Local(day.Date, zone);
        var end = CalendarMath.Local(day.Date.AddDays(1), zone);
        return item.Overlaps(start, end);
    }

    public static DaySlice? Clip(CalEvent item, DateTime day, TimeZoneInfo? zone = null)
    {
        if (!OnDay(item, day, zone)) return null;
        var wallStart = CalendarMath.Wall(item.Start, zone);
        var wallEnd = CalendarMath.Wall(item.End, zone);
        double start = Math.Clamp((wallStart - day.Date).TotalMinutes, 0, 1440);
        double end = Math.Clamp((wallEnd - day.Date).TotalMinutes, 0, 1440);
        return new(start, Math.Min(1440, Math.Max(start + 15, end)),
            wallStart < day.Date, wallEnd > day.Date.AddDays(1));
    }

    public static DateTime[] Week(DateTime date, bool includeWeekends)
    {
        var monday = date.Date.AddDays(-((int)date.DayOfWeek + 6) % 7);
        return Enumerable.Range(0, includeWeekends ? 7 : 5).Select(i => monday.AddDays(i)).ToArray();
    }

    public static string ReminderGroup(ReminderItem item, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (item.Due is not { } due) return "No Date";
        var today = CalendarMath.Wall(now, zone).Date;
        var date = CalendarMath.Wall(due, zone).Date;
        if (date < today || (item.DueHasTime && due < now)) return "Overdue";
        return date == today ? "Today" : "Upcoming";
    }

    /// <summary>Move relative to the displayed slice, not the original event's first day.</summary>
    public static int DragDays(double deltaX, double dayWidth, int sourceIndex, int dayCount)
    {
        if (dayWidth <= 0 || dayCount < 1) return 0;
        var offset = (int)Math.Round(deltaX / dayWidth, MidpointRounding.AwayFromZero);
        return Math.Clamp(sourceIndex + offset, 0, dayCount - 1) - sourceIndex;
    }
}

public sealed record DaySlice(double StartMinute, double EndMinute, bool ContinuesBefore, bool ContinuesAfter);
