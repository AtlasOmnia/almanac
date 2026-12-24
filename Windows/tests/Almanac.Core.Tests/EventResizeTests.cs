using Almanac.Core;

namespace Almanac.Core.Tests;

public class EventResizeTests
{
    private static DateTimeOffset At(int hour, int minute = 0, int second = 0) =>
        CalendarMath.Local(new DateTime(2030, 3, 4, hour, minute, second));

    [Theory]
    [InlineData(60, 10)]
    [InlineData(20, 10)]
    [InlineData(19, 9.5)]
    [InlineData(16, 8)]
    [InlineData(12, 6)]
    [InlineData(8, 6)]
    [InlineData(4, 4)]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    public void HitAreaIsBottomTenWithMinimumSixOnShortCards(double height, double hitHeight)
    {
        Assert.Equal(hitHeight, EventResize.HandleHeight(height));
        if (hitHeight == 0) { Assert.False(EventResize.HitHandle(0, height)); return; }
        Assert.True(EventResize.HitHandle(height - hitHeight, height));
        Assert.True(EventResize.HitHandle(height, height));
        Assert.False(EventResize.HitHandle(height - hitHeight - .01, height));
        Assert.False(EventResize.HitHandle(height + .01, height));
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, true, false)]
    public void ReadOnlyContinuingAndAllDayHaveNoHandle(bool writable, bool after, bool allDay, bool expected)
    {
        Assert.Equal(expected, EventResize.HasHandle(writable, after, allDay));
        if (!allDay) Assert.Equal(expected, EventResize.HitHandle(59, 60, writable, after));
    }

    [Theory]
    [InlineData(7, 0, 0)]
    [InlineData(7, 29, 0)]
    [InlineData(7, 30, 15)]
    [InlineData(8, 0, 15)]
    [InlineData(22, 30, 30)]
    [InlineData(53, 0, 60)]
    public void SnapsAbsoluteEndIncludingHalfwayAndSeconds(int minute, int second, int snappedMinute)
    {
        var end = EventResize.EndAt(At(9), At(10, minute, second));
        Assert.Equal(At(10).AddMinutes(snappedMinute), end);
        Assert.Equal(0, end.Second);
    }

    [Fact]
    public void ImportedOffGridEndDoesNotKeepItsOffsetFromQuarterHour()
    {
        var session = new EventResizeSession(At(9, 5), At(10, 7, 23));
        Assert.Equal(At(10, 15), session.Preview(15)); // Old delta snapping produced 10:22:23.
        Assert.Equal(At(9, 5), session.Start);
        Assert.Equal(At(10, 7, 23), session.OriginalEnd);
    }

    [Theory]
    [InlineData(0, 0, 15)]
    [InlineData(5, 0, 30)]
    [InlineData(14, 1, 30)]
    public void MinimumIsFifteenAndAlsoOnQuarterHourGrid(int startMinute, int startSecond, int minimumEndMinute)
    {
        var start = At(10, startMinute, startSecond);
        var result = EventResize.EndAt(start, At(8));
        Assert.Equal(At(10, minimumEndMinute), result);
        Assert.True(result - start >= TimeSpan.FromMinutes(15));
        Assert.Equal(0, result.Minute % 15);
    }

    [Fact]
    public void ResizeDoesNotMutateEventUntilCallerCommitsAndCancelRestoresOriginal()
    {
        var item = new CalEvent { Start = At(9, 5), End = At(10, 7, 23) };
        var session = new EventResizeSession(item.Start, item.End);
        session.Preview(42);
        Assert.Equal(At(9, 5), item.Start);
        Assert.Equal(At(10, 7, 23), item.End);
        session.Cancel(); // Both Escape and capture-loss paths call this same cancel API.
        Assert.False(session.Active);
        Assert.Equal(item.End, session.End);
        Assert.Equal(item.End, session.Preview(120));
        Assert.Equal(0, session.CommitMinutes);
    }

    [Fact]
    public void PreviewIsAlwaysRelativeToOriginalNotAccumulated()
    {
        var session = new EventResizeSession(At(9), At(10));
        Assert.Equal(At(10, 30), session.Preview(30));
        Assert.Equal(At(10, 15), session.Preview(15));
        Assert.Equal(At(9, 45), session.Preview(-15));
    }

    [Fact]
    public void PreviewAndExistingVmPersistenceMathMatchForEveryImportedSecond()
    {
        for (int seconds = 0; seconds < 60; seconds++)
        foreach (double delta in new[] { -500d, -17.5, -4, 0, 7.5, 15, 93, 2000 })
        {
            var session = new EventResizeSession(At(9, 5, seconds), At(10, 7, seconds));
            var preview = session.Preview(delta, At(0).AddDays(1));
            var persistedEnd = DragMath.Resized(session.Start, session.OriginalEnd, session.CommitMinutes);
            Assert.Equal(preview, persistedEnd);
            Assert.Equal(At(9, 5, seconds), session.Start);
        }
    }

    [Fact]
    public void CompletedSessionRetainsPreviewAndDoesNotAcceptMoreMovement()
    {
        var session = new EventResizeSession(At(9), At(10));
        var end = session.Preview(30);
        session.Complete();
        Assert.False(session.Active);
        Assert.Equal(end, session.Preview(60));
    }

    [Fact]
    public void ContinuingFromPriorDayUsesActualStartForMinimumNotSliceStart()
    {
        var session = new EventResizeSession(At(23).AddDays(-1), At(1));
        Assert.Equal(At(0), session.Preview(-60));
        Assert.Equal(At(23).AddDays(-1), session.Start);
    }

    [Fact]
    public void ColumnEndClampAndMidnightSnapUseTheSameCommittedEndpoint()
    {
        var session = new EventResizeSession(At(22), At(23, 45));
        var midnight = At(0).AddDays(1);
        Assert.Equal(midnight, session.Preview(180, midnight));
        Assert.Equal(midnight, DragMath.Resized(session.Start, session.OriginalEnd, session.CommitMinutes));
    }

    [Fact]
    public void MinimumTakesPriorityOverColumnClipForOffGridLateStart()
    {
        var session = new EventResizeSession(At(23, 55), At(23, 59));
        Assert.Equal(At(0, 15).AddDays(1), session.Preview(-60, At(0).AddDays(1)));
        Assert.Equal(At(23, 55), session.Start);
    }

    [Fact]
    public void AbsoluteSnapHonorsSuppliedZoneInsteadOfUtcQuarterHour()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("odd offset", TimeSpan.FromMinutes(20), "odd offset", "odd offset");
        var start = new DateTimeOffset(2030, 3, 4, 9, 0, 0, TimeSpan.FromMinutes(20));
        var end = start.AddMinutes(67);
        var result = EventResize.EndAt(start, end.AddMinutes(15), zone: zone);
        Assert.Equal(15, CalendarMath.Wall(result, zone).Minute);
        Assert.Equal(10, CalendarMath.Wall(result, zone).Hour);
    }

    [Fact]
    public void RejectsInvalidGeometryAndNonFiniteDelta()
    {
        Assert.Equal(0, EventResize.HandleHeight(double.NaN));
        Assert.False(EventResize.HitHandle(double.NaN, 60));
        Assert.Throws<ArgumentOutOfRangeException>(() => EventResize.EndAt(At(9), At(10), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EventResizeSession(At(9), At(10)).Preview(double.NaN));
    }
}
