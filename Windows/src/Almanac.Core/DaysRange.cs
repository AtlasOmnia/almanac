namespace Almanac.Core;

/// <summary>Consecutive local calendar dates, independent of a week boundary or DST duration.</summary>
public static class DaysRange
{
    public const int MinimumCount = 1;
    public const int MaximumCount = 14;
    public const int DefaultCount = 3;
    public const double MinimumColumnWidth = 80;

    public static int ClampCount(int count) => Math.Clamp(count, MinimumCount, MaximumCount);

    public static DateTime[] StartingAt(DateTime selectedDate, int count) =>
        Enumerable.Range(0, ClampCount(count)).Select(i => selectedDate.Date.AddDays(i)).ToArray();

    public static DateTime Move(DateTime selectedDate, int count, int direction) =>
        selectedDate.Date.AddDays(ClampCount(count) * Math.Sign(direction));

    public static DateTime[] Week(DateTime selectedDate, DayOfWeek firstDayOfWeek)
    {
        int offset = ((int)selectedDate.DayOfWeek - (int)firstDayOfWeek + 7) % 7;
        return StartingAt(selectedDate.Date.AddDays(-offset), 7);
    }

    /// <summary>Body width only; the stationary hour gutter is not a day column.</summary>
    public static double ContentWidth(double viewportWidth, int count) =>
        Math.Max(double.IsFinite(viewportWidth) ? Math.Max(0, viewportWidth) : 0,
            ClampCount(count) * MinimumColumnWidth);
}
