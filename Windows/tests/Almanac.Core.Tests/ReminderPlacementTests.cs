using System.Text.Json;
using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class ReminderPlacementTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("ReminderTest", TimeSpan.FromHours(-4), "ReminderTest", "ReminderTest");
    private static DateTimeOffset At(int day, int hour = 0, int minute = 0) => new(2026, 10, day, hour, minute, 0, TimeSpan.FromHours(-4));
    private static readonly DateTimeOffset Now = At(29, 12);
    private static ReminderItem Item(DateTimeOffset? due, bool timed = true) => new("task", "Call Sam", due, timed, "personal", "#26A269");

    [Fact]
    public void TimedReminderUsesDueWallTimeAndThirtyMinuteVisualInterval()
    {
        var reminder = Item(At(30, 15, 15));
        var p = Assert.Single(ReminderPlacement.OnDay([reminder], At(30).Date, Now, zone: Zone));
        Assert.Same(reminder, p.Reminder);
        Assert.False(p.IsAllDay);
        Assert.False(p.IsOverdue);
        Assert.Equal(915, p.StartMinute);
        Assert.Equal(945, p.EndMinute);
        Assert.Equal(At(30, 15, 15), reminder.Due);
    }

    [Fact]
    public void UntimedTodayIsAllDayNotOverdueEvenAfterMidnight()
    {
        var p = ReminderPlacement.Place(Item(At(29), false), Now, zone: Zone)!;
        Assert.True(p.IsAllDay);
        Assert.False(p.IsOverdue);
        Assert.Equal(Now.Date, p.Date);
        Assert.Equal(0, p.StartMinute);
        Assert.Equal(0, p.EndMinute);
    }

    [Theory]
    [InlineData(true, 28, 17)]
    [InlineData(false, 28, 0)]
    [InlineData(true, 29, 11)]
    public void OverdueAppearsOnlyTodayAndAlwaysAllDay(bool timed, int day, int hour)
    {
        var r = Item(At(day, hour), timed);
        var p = Assert.Single(ReminderPlacement.OnDay([r], Now.Date, Now, zone: Zone));
        Assert.True(p.IsOverdue);
        Assert.True(p.IsAllDay);
        Assert.Equal(Now.Date, p.Date);
        if (day != 29) Assert.Empty(ReminderPlacement.OnDay([r], At(day).Date, Now, zone: Zone));
        Assert.Empty(ReminderPlacement.OnDay([r], At(30).Date, Now, zone: Zone));
    }

    [Fact]
    public void DueExactlyNowRemainsTimedAndFutureTodayIsNotOverdue()
    {
        Assert.False(ReminderPlacement.Place(Item(Now), Now, zone: Zone)!.IsAllDay);
        Assert.False(ReminderPlacement.Place(Item(Now.AddMinutes(1)), Now, zone: Zone)!.IsOverdue);
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void CompletedUndatedAndDisabledAreHidden(bool show, bool dated, bool completed)
    {
        var r = Item(dated ? At(30) : null) with { IsCompleted = completed };
        Assert.Null(ReminderPlacement.Place(r, Now, show, Zone));
        Assert.Empty(ReminderPlacement.OnDay([r], At(30).Date, Now, show, Zone));
    }

    [Fact]
    public void PlacementUsesDisplayZoneInsteadOfDueOffset()
    {
        var utc = new DateTimeOffset(2026, 10, 30, 1, 0, 0, TimeSpan.Zero);
        var p = ReminderPlacement.Place(Item(utc), Now, zone: Zone)!;
        Assert.Equal(At(29).Date, p.Date);
        Assert.Equal(21 * 60, p.StartMinute);
        var nextDayNow = new DateTimeOffset(2026, 10, 30, 2, 0, 0, TimeSpan.Zero);
        var overdue = ReminderPlacement.Place(Item(utc), nextDayNow, zone: Zone)!;
        Assert.Equal(At(29).Date, overdue.Date);
        Assert.True(overdue.IsOverdue);
    }

    [Fact]
    public void NearMidnightRetainsThirtyMinuteIntervalWithoutChangingDue()
    {
        var r = Item(At(30, 23, 50));
        var p = ReminderPlacement.Place(r, Now, zone: Zone)!;
        Assert.Equal(1430, p.StartMinute);
        Assert.Equal(1460, p.EndMinute);
        Assert.Equal(At(30, 23, 50), r.Due);
    }

    [Fact]
    public void OverlappingEventAndReminderShareOneColumnLayout()
    {
        var reminder = ReminderPlacement.Place(Item(At(30, 9, 15)), Now, zone: Zone)!;
        var slots = ReminderPlacement.Columns([(540, 600), (600, 660)], [reminder]);
        Assert.Equal(3, slots.Length);
        Assert.Equal(2, slots[0].ColumnCount);
        Assert.Equal(2, slots[2].ColumnCount);
        Assert.NotEqual(slots[0].Column, slots[2].Column);
        Assert.Equal(1, slots[1].ColumnCount);
    }

    [Fact]
    public void ReminderToReminderOverlapAndTouchingBoundariesAreHandled()
    {
        var reminders = new[] { Item(At(30, 9)), Item(At(30, 9, 15)), Item(At(30, 9, 45)) }
            .Select(r => ReminderPlacement.Place(r, Now, zone: Zone)!).ToArray();
        var slots = ReminderPlacement.Columns([], reminders);
        Assert.Equal(2, slots[0].ColumnCount);
        Assert.NotEqual(slots[0].Column, slots[1].Column);
        Assert.Equal(1, slots[2].ColumnCount);
        Assert.Throws<ArgumentException>(() => ReminderPlacement.Columns([], [ReminderPlacement.Place(Item(At(30), false), Now, zone: Zone)!]));
    }

    [Theory]
    [InlineData(1, 2, 3, 1, 2, 0)]
    [InlineData(2, 3, 4, 2, 1, 2)]
    [InlineData(5, 2, 4, 3, 0, 4)]
    [InlineData(0, 5, 3, 0, 2, 3)]
    [InlineData(1, 1, 1, 0, 0, 2)]
    [InlineData(0, 0, 1, 0, 0, 0)]
    [InlineData(1, 2, 0, 0, 0, 3)]
    public void MonthOverflowCountsEventsAndRemindersAndReservesMoreRow(int events, int reminders, int capacity, int eventShown, int reminderShown, int hidden)
    {
        var counts = ReminderPlacement.MonthCounts(events, reminders, capacity);
        Assert.Equal(eventShown, counts.EventsShown);
        Assert.Equal(reminderShown, counts.RemindersShown);
        Assert.Equal(hidden, counts.HiddenCount);
        Assert.Equal(events + reminders, counts.ShownCount + counts.HiddenCount);
    }

    [Fact]
    public void OldSixArgumentAndLegacyJsonRemainCompatible()
    {
        var old = new ReminderItem("old", "Old reminder", null, false, "personal", "#26A269");
        Assert.Null(old.Notes);
        Assert.False(old.IsCompleted);
        var legacy = JsonSerializer.Deserialize<ReminderItem>("""{"Id":"old","Title":"Old reminder","Due":null,"DueHasTime":false,"ListID":"personal","ColorHex":"#26A269"}""")!;
        Assert.Equal(old, legacy);
        var updated = old with { Notes = "Bring notes", IsCompleted = true };
        Assert.Equal(updated, JsonSerializer.Deserialize<ReminderItem>(JsonSerializer.Serialize(updated)));
    }
}
