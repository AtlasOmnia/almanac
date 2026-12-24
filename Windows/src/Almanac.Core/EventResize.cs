namespace Almanac.Core;

/// <summary>Platform-independent bottom-handle geometry and absolute wall-clock end snapping.</summary>
public static class EventResize
{
    public static bool HasHandle(bool writable, bool continuesAfter, bool isAllDay = false) =>
        writable && !continuesAfter && !isAllDay;

    // Reserve half of a short card for its body, but never less than six pixels for resizing.
    public static double HandleHeight(double cardHeight) => double.IsFinite(cardHeight) && cardHeight > 0
        ? Math.Min(cardHeight, cardHeight < 20 ? Math.Max(6, cardHeight / 2) : 10) : 0;

    public static bool HitHandle(double y, double cardHeight, bool writable = true, bool continuesAfter = false) =>
        HasHandle(writable, continuesAfter) && HandleHeight(cardHeight) > 0
        && y >= cardHeight - HandleHeight(cardHeight) && y <= cardHeight;

    /// <summary>Snap the END, not its delta. Round a non-grid minimum up so both constraints hold.</summary>
    public static DateTimeOffset EndAt(DateTimeOffset start, DateTimeOffset proposedEnd,
        int minimumMinutes = 15, TimeZoneInfo? zone = null)
    {
        if (minimumMinutes < 15) throw new ArgumentOutOfRangeException(nameof(minimumMinutes));
        var wall = CalendarMath.Wall(proposedEnd, zone);
        var snapped = CalendarMath.Local(wall.Date.AddMinutes(DragMath.SnappedMinutes(wall.TimeOfDay.TotalMinutes)), zone);
        var minimum = start.AddMinutes(minimumMinutes);
        if (snapped >= minimum) return snapped;
        var minWall = CalendarMath.Wall(minimum, zone);
        snapped = CalendarMath.Local(minWall.Date.AddMinutes(Math.Ceiling(minWall.TimeOfDay.TotalMinutes / 15) * 15), zone);
        // Ambiguous fall-back times can resolve to the earlier occurrence. Advance until the real minimum holds.
        while (snapped < minimum) snapped = snapped.AddMinutes(15);
        return snapped;
    }
}

/// <summary>A preview transaction never mutates the event; cancel/capture loss discards it.</summary>
public sealed class EventResizeSession(DateTimeOffset start, DateTimeOffset end, TimeZoneInfo? zone = null)
{
    public DateTimeOffset Start { get; } = start;
    public DateTimeOffset OriginalEnd { get; } = end;
    public DateTimeOffset End { get; private set; } = end;
    public bool Active { get; private set; } = true;

    public DateTimeOffset Preview(double deltaMinutes, DateTimeOffset? columnEnd = null)
    {
        if (!Active) return End;
        if (!double.IsFinite(deltaMinutes)) throw new ArgumentOutOfRangeException(nameof(deltaMinutes));
        var proposed = OriginalEnd.AddMinutes(deltaMinutes);
        if (columnEnd is { } limit && proposed > limit) proposed = limit;
        return End = EventResize.EndAt(Start, proposed, zone: zone);
    }

    // The existing VM accepts integer deltas. EndAt re-snaps this delta at persistence time,
    // preserving exact preview/commit parity even when the imported original end has seconds.
    public int CommitMinutes => (int)Math.Round((End - OriginalEnd).TotalMinutes, MidpointRounding.AwayFromZero);
    public void Complete() => Active = false;
    public void Cancel() { End = OriginalEnd; Active = false; }
}
