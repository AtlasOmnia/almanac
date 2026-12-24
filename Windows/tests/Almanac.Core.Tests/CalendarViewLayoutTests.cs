using Almanac.Core;

namespace Almanac.Core.Tests;

public class CalendarViewLayoutTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private static DateTimeOffset At(int day, int hour = 0, int minute = 0) => CalendarMath.Local(new DateTime(2030, 3, day, hour, minute, 0), Zone);
    private static CalEvent Item(DateTimeOffset start, DateTimeOffset end, bool allDay = false) => new() { Start = start, End = end, IsAllDay = allDay };

    [Fact]
    public void AllDayUsesExclusiveEndAndOccupiesEveryCoveredDay()
    {
        var item = Item(At(4), At(7), true);
        Assert.False(CalendarViewLayout.OnDay(item, new DateTime(2030, 3, 3), Zone));
        foreach (int day in new[] { 4, 5, 6 }) Assert.True(CalendarViewLayout.OnDay(item, new DateTime(2030, 3, day), Zone));
        Assert.False(CalendarViewLayout.OnDay(item, new DateTime(2030, 3, 7), Zone));
    }
    [Fact]
    public void ImportedInclusiveEndStillOccupiesFinalDate()
    {
        var item = Item(At(4), At(7).AddSeconds(-1), true);
        Assert.True(CalendarViewLayout.OnDay(item, new DateTime(2030, 3, 6), Zone));
        Assert.False(CalendarViewLayout.OnDay(item, new DateTime(2030, 3, 7), Zone));
    }
    [Fact]
    public void OvernightSlicesClipToEachDayAndDoNotLeakPastMidnight()
    {
        var item = Item(At(4, 23), At(6, 2));
        Assert.Equal(new DaySlice(1380, 1440, false, true), CalendarViewLayout.Clip(item, new DateTime(2030, 3, 4), Zone));
        Assert.Equal(new DaySlice(0, 1440, true, true), CalendarViewLayout.Clip(item, new DateTime(2030, 3, 5), Zone));
        Assert.Equal(new DaySlice(0, 120, true, false), CalendarViewLayout.Clip(item, new DateTime(2030, 3, 6), Zone));
        Assert.Null(CalendarViewLayout.Clip(item, new DateTime(2030, 3, 7), Zone));
    }
    [Fact]
    public void MidnightEndDoesNotCreateAnExtraSlice()
    {
        var item = Item(At(4, 23), At(5));
        Assert.Equal(1440, CalendarViewLayout.Clip(item, new DateTime(2030, 3, 4), Zone)!.EndMinute);
        Assert.Null(CalendarViewLayout.Clip(item, new DateTime(2030, 3, 5), Zone));
    }
    [Fact]
    public void ZeroLengthEventsHaveVisibleMinimumWithoutCrossingDay()
    {
        var slice = CalendarViewLayout.Clip(Item(At(4, 23, 59), At(4, 23, 59)), new DateTime(2030, 3, 4), Zone)!;
        Assert.Equal(1439, slice.StartMinute);
        Assert.Equal(1440, slice.EndMinute);
    }
    [Fact]
    public void DSTUsesWallMinutesRatherThanElapsedMinutes()
    {
        var slice = CalendarViewLayout.Clip(Item(At(10, 1), At(10, 4)), new DateTime(2030, 3, 10), Zone)!;
        Assert.Equal(60, slice.StartMinute);
        Assert.Equal(240, slice.EndMinute);
    }
    [Theory]
    [InlineData(4, 4)]
    [InlineData(9, 4)]
    [InlineData(10, 4)]
    public void WeeksStartMondayIncludingSunday(int selected, int first)
    {
        var days = CalendarViewLayout.Week(new DateTime(2030, 3, selected), true);
        Assert.Equal(7, days.Length);
        Assert.Equal(new DateTime(2030, 3, first), days[0]);
        Assert.Equal(DayOfWeek.Sunday, days[^1].DayOfWeek);
    }
    [Fact]
    public void WeekendsCanBeExcluded() => Assert.Equal(5, CalendarViewLayout.Week(new DateTime(2030, 3, 10), false).Length);
    [Theory]
    [InlineData(-1000, 100, 3, 7, -3)]
    [InlineData(1000, 100, 3, 7, 3)]
    [InlineData(60, 100, 2, 7, 1)]
    [InlineData(-60, 100, 2, 7, -1)]
    [InlineData(10, 0, 2, 7, 0)]
    public void DragUsesDisplayedSliceAndClampsToVisibleDays(double dx, double width, int index, int count, int expected)
        => Assert.Equal(expected, CalendarViewLayout.DragDays(dx, width, index, count));
    [Fact]
    public void OverlappingClippedSlicesAllocateSeparateTracks()
    {
        var day = new DateTime(2030, 3, 5);
        var slices = new[] { Item(At(4, 23), At(5, 2)), Item(At(5, 1), At(5, 3)) }.Select(e => CalendarViewLayout.Clip(e, day, Zone)!).ToArray();
        var slots = EventLayout.Columns(slices.Select(s => (s.StartMinute, s.EndMinute)).ToArray());
        Assert.Equal(2, slots[0].ColumnCount);
        Assert.NotEqual(slots[0].Column, slots[1].Column);
    }
    [Fact]
    public void ReminderGroupsRespectDateOnlyVersusPastTimeToday()
    {
        var now = At(4, 12);
        ReminderItem Reminder(DateTimeOffset? due, bool timed) => new("id", "Task", due, timed, "list", "#000000");
        Assert.Equal("No Date", CalendarViewLayout.ReminderGroup(Reminder(null, false), now, Zone));
        Assert.Equal("Today", CalendarViewLayout.ReminderGroup(Reminder(At(4), false), now, Zone));
        Assert.Equal("Overdue", CalendarViewLayout.ReminderGroup(Reminder(At(4, 11), true), now, Zone));
        Assert.Equal("Today", CalendarViewLayout.ReminderGroup(Reminder(At(4, 13), true), now, Zone));
        Assert.Equal("Overdue", CalendarViewLayout.ReminderGroup(Reminder(At(3), false), now, Zone));
        Assert.Equal("Upcoming", CalendarViewLayout.ReminderGroup(Reminder(At(5), false), now, Zone));
    }
}
