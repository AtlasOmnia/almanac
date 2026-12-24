namespace Almanac.Core.Tests;

public sealed class LocalRecurrenceTests
{
    private static readonly TimeZoneInfo NewYork = EventTimeZone.Resolve("America/New_York")!;
    private static CalEvent Series(DateTime start, Recurrence repeat, int minutes = 60) => new()
    {
        ItemID = "series", TimeZoneID = "America/New_York", Recurrence = repeat, IsRecurring = true,
        Start = EventTimeZone.FromWall(start, NewYork), End = EventTimeZone.FromWall(start, NewYork).AddMinutes(minutes)
    };
    private static DateTime[] Dates(CalEvent e, DateTime from, DateTime to) => LocalRecurrence.Between(e,
        EventTimeZone.FromWall(from, NewYork), EventTimeZone.FromWall(to, NewYork)).Select(o => o.OccurrenceDate!.Value).ToArray();
    private static DateTime D(int year, int month, int day) => new(year, month, day);

    [Theory]
    [InlineData(Recurrence.Daily, "2026-12-24,2026-12-25,2026-12-26,2026-12-27,2026-12-28")]
    [InlineData(Recurrence.Weekdays, "2026-12-24,2026-12-25,2026-12-28")]
    [InlineData(Recurrence.Weekly, "2026-12-24")]
    public void ShortPatterns(Recurrence repeat, string expected) => Assert.Equal(expected,
        string.Join(',', Dates(Series(new(2026, 12, 24, 9, 0, 0), repeat), D(2026, 12, 1), D(2026, 12, 29)).Select(d => d.ToString("yyyy-MM-dd"))));

    [Fact]
    public void WeeklyAndBiweeklyKeepTheirCycleInFarWindows()
    {
        var start = new DateTime(2026, 1, 5, 9, 0, 0);
        Assert.Equal([D(2036, 1, 2), D(2036, 1, 9)], Dates(Series(start.AddDays(2), Recurrence.Weekly), D(2036, 1, 2), D(2036, 1, 15)));
        foreach (var date in Dates(Series(start, Recurrence.Biweekly), D(2036, 1, 1), D(2036, 3, 1))) Assert.Equal(0, (date - start.Date).Days % 14);
    }

    [Fact]
    public void MonthlyAndYearlySkipDatesThatDoNotExist()
    {
        Assert.Equal([D(2026, 1, 31), D(2026, 3, 31), D(2026, 5, 31)], Dates(Series(new(2026, 1, 31, 9, 0, 0), Recurrence.Monthly), D(2026, 1, 1), D(2026, 6, 30)));
        Assert.Equal([D(2028, 2, 29), D(2032, 2, 29)], Dates(Series(new(2028, 2, 29, 9, 0, 0), Recurrence.Yearly), D(2028, 1, 1), D(2033, 1, 1)));
        Assert.Equal([D(2027, 12, 31)], Dates(Series(new(2026, 12, 31, 9, 0, 0), Recurrence.Yearly), D(2027, 1, 1), D(2028, 1, 1)));
    }

    [Fact]
    public void ClockTimeAndLengthHoldAcrossDaylightSaving()
    {
        var hits = LocalRecurrence.Between(Series(new(2026, 3, 7, 9, 0, 0), Recurrence.Daily),
            EventTimeZone.FromWall(D(2026, 3, 7), NewYork), EventTimeZone.FromWall(D(2026, 3, 10), NewYork)).ToArray();
        Assert.Equal(3, hits.Length);
        Assert.All(hits, h => { Assert.Equal(9, CalendarMath.Wall(h.Start, NewYork).Hour); Assert.Equal(TimeSpan.FromHours(1), h.End - h.Start); });
        Assert.Equal(TimeSpan.FromHours(23), hits[1].Start - hits[0].Start);
    }

    [Fact]
    public void OvernightAndMultiDayOccurrencesAreFoundFromLaterDays()
    {
        Assert.Equal([D(2026, 6, 1)], Dates(Series(new(2026, 6, 1, 23, 0, 0), Recurrence.Weekly, 120), D(2026, 6, 2), D(2026, 6, 3)));
        Assert.Equal([D(2026, 6, 1)], Dates(Series(new(2026, 6, 1, 9, 0, 0), Recurrence.Monthly, 3 * 1440), D(2026, 6, 4), D(2026, 6, 5)));
    }

    [Fact]
    public void AllDayAndFloatingOccurrencesKeepTheirKind()
    {
        var day = new CalEvent { IsAllDay = true, Recurrence = Recurrence.Weekly, Start = CalendarMath.Local(D(2026, 3, 1)), End = CalendarMath.Local(D(2026, 3, 2)) };
        var next = LocalRecurrence.Between(day, CalendarMath.Local(D(2026, 3, 8)), CalendarMath.Local(D(2026, 3, 9))).Single();
        Assert.Equal((D(2026, 3, 8), D(2026, 3, 9)), (next.Start.LocalDateTime, next.End.LocalDateTime));
        var wall = new DateTime(2026, 3, 1, 8, 0, 0);
        var floating = new CalEvent { Recurrence = Recurrence.Daily, Start = CalendarMath.Local(wall), End = CalendarMath.Local(wall.AddHours(1)), FloatingStart = wall, FloatingEnd = wall.AddHours(1) };
        var later = LocalRecurrence.Between(floating, CalendarMath.Local(D(2026, 3, 9)), CalendarMath.Local(D(2026, 3, 10))).Single();
        Assert.Equal((wall.AddDays(8), wall.AddDays(8).AddHours(1)), (later.FloatingStart, later.FloatingEnd));
    }

    [Fact]
    public void SkippedDatesAndEndDateAreHonored()
    {
        var series = Series(new(2026, 6, 1, 9, 0, 0), Recurrence.Daily) with { SkippedDates = [D(2026, 6, 1), D(2026, 6, 3)], RepeatUntil = D(2026, 6, 5) };
        Assert.Equal([D(2026, 6, 2), D(2026, 6, 4)], Dates(series, D(2026, 5, 1), D(2027, 1, 1)));
        Assert.False(LocalRecurrence.HasOccurrenceBefore(series, D(2026, 6, 2)));
        Assert.True(LocalRecurrence.HasOccurrenceBefore(series, D(2026, 6, 3)));
        Assert.False(LocalRecurrence.HasAny(series with { RepeatUntil = D(2026, 6, 2) }));
    }

    [Fact]
    public void OnlyLocallyCreatedRepeatsExpandAndIdsStayUnique()
    {
        var series = Series(new(2026, 6, 1, 9, 0, 0), Recurrence.Daily);
        Assert.False(LocalRecurrence.IsSeries(series with { ExternalID = "feed" }));
        Assert.False(LocalRecurrence.IsSeries(series with { IsMacEvent = true }));
        var hits = LocalRecurrence.Between(series, DateTimeOffset.MinValue, EventTimeZone.FromWall(D(2026, 7, 1), NewYork)).ToArray();
        Assert.Equal(30, hits.Length);
        Assert.Equal(30, hits.Select(h => h.Id).Distinct().Count());
        Assert.All(hits, h => { Assert.False(LocalRecurrence.IsSeries(h)); Assert.Same(series, h.Series); });
        Assert.Equal(366, Dates(series, D(2028, 1, 1), D(2029, 1, 1)).Length);
    }
}

public sealed class AlertPlanTests
{
    private static readonly DateTimeOffset Now = CalendarMath.Local(new DateTime(2026, 12, 24, 12, 0, 0));
    private static CalEvent Event(double hours, params int[] alarms) => new() { ItemID = "e", Title = "Call <Sam> & Ana", Location = "Room 4", Start = Now.AddHours(hours), End = Now.AddHours(hours + 1), AlarmMinutes = [.. alarms] };

    [Fact]
    public void PlansEachFutureAlertOnce()
    {
        var plan = AlertPlan.Make([Event(2, 10, 60, 10, 0, 180, -15)], [], Now);
        Assert.Equal([Now.AddMinutes(60), Now.AddMinutes(110), Now.AddMinutes(120), Now.AddMinutes(135)], plan.Select(a => a.At));
        Assert.Equal(4, plan.Select(a => a.Key).Distinct().Count());
        Assert.All(plan, a => { Assert.Equal("Call <Sam> & Ana", a.Title); Assert.Contains("Room 4", a.Detail); Assert.True(a.Key.Length <= 64); });
    }

    [Fact]
    public void RepeatingAlertsCoverTheHorizonIncludingLongNotice()
    {
        var plan = AlertPlan.Make([Event(1, 15) with { Recurrence = Recurrence.Daily }], [], Now);
        Assert.Equal(AlertPlan.HorizonDays, plan.Count);
        var early = AlertPlan.Make([Event(24 * 70, 14 * 1440) with { Recurrence = Recurrence.Yearly }], [], Now);
        Assert.Equal(Now.AddDays(56), early.Single().At);
        var after = AlertPlan.Make([Event(-1, -90) with { Recurrence = Recurrence.Yearly }], [], Now);
        Assert.Equal(Now.AddMinutes(30), after.Single().At);
    }

    [Fact]
    public void TimedOpenRemindersAlertAndOthersDoNot()
    {
        ReminderItem R(string id, bool timed, bool done, double hours) => new(id, id, Now.AddHours(hours), timed, "personal", "#26A269", IsCompleted: done);
        Assert.Equal("due", AlertPlan.Make([], [R("due", true, false, 1), R("date", false, false, 1), R("done", true, true, 1), R("past", true, false, -1)], Now).Single().Title);
    }

    [Fact]
    public void KeysAreStableAndChangeWithContentAndPlanIsCapped()
    {
        string Key(CalEvent e) => AlertPlan.Make([e], [], Now).Single().Key;
        Assert.Equal(Key(Event(2, 10)), Key(Event(2, 10)));
        Assert.NotEqual(Key(Event(2, 10)), Key(Event(2, 10) with { Title = "Other" }));
        Assert.NotEqual(Key(Event(2, 10)), Key(Event(2, 10) with { Location = "Elsewhere" }));
        var many = AlertPlan.Make(Enumerable.Range(0, 30).Select(i => Event(1 + i / 60.0, 5) with { ItemID = "e" + i, Recurrence = Recurrence.Daily }), [], Now);
        Assert.Equal(AlertPlan.Maximum, many.Count);
        Assert.True(many[^1].At < Now.AddDays(35));
        Assert.Empty(AlertPlan.Make([Event(2, int.MinValue, int.MaxValue)], [], Now));
    }
}
