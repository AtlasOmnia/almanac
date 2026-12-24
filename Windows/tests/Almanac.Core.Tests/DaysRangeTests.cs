using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class DaysRangeTests
{
    [Theory]
    [InlineData(int.MinValue, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(14, 14)]
    [InlineData(15, 14)]
    [InlineData(int.MaxValue, 14)]
    public void CountIsClamped(int supplied, int expected) => Assert.Equal(expected, DaysRange.ClampCount(supplied));

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(14)]
    public void RangeStartsAtSelectedDateAndCrossesYearBoundary(int count)
    {
        var selected = new DateTime(2026, 12, 29, 15, 32, 0);
        var days = DaysRange.StartingAt(selected, count);
        Assert.Equal(count, days.Length);
        Assert.Equal(selected.Date, days[0]);
        Assert.Equal(selected.Date.AddDays(count - 1), days[^1]);
        Assert.All(days, day => Assert.Equal(TimeSpan.Zero, day.TimeOfDay));
        for (int i = 0; i < days.Length; i++) Assert.Equal(selected.Date.AddDays(i), days[i]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(14)]
    public void PreviousAndNextMoveExactlyCountCalendarDays(int count)
    {
        var selected = new DateTime(2026, 10, 29, 12, 0, 0);
        Assert.Equal(selected.Date.AddDays(count), DaysRange.Move(selected, count, 1));
        Assert.Equal(selected.Date.AddDays(-count), DaysRange.Move(selected, count, -1));
        Assert.Equal(selected.Date, DaysRange.Move(DaysRange.Move(selected, count, 1), count, -1));
        Assert.Equal(selected.Date, DaysRange.Move(selected, count, 0));
    }

    [Fact]
    public void TodayIsFirstNotTheStartOfItsWeek()
    {
        var today = new DateTime(2026, 10, 29);
        Assert.Equal(today, DaysRange.StartingAt(today, 14)[0]);
        Assert.Equal(today.AddDays(13), DaysRange.StartingAt(today, 14)[^1]);
    }

    [Theory]
    [InlineData(DayOfWeek.Monday, 26)]
    [InlineData(DayOfWeek.Sunday, 25)]
    [InlineData(DayOfWeek.Saturday, 24)]
    public void WeekStillHasSevenDaysAndHonorsFirstWeekday(DayOfWeek first, int expectedDay)
    {
        var days = DaysRange.Week(new DateTime(2026, 10, 29), first);
        Assert.Equal(7, days.Length);
        Assert.Equal(new DateTime(2026, 10, expectedDay), days[0]);
        Assert.Equal(first, days[0].DayOfWeek);
    }

    [Fact]
    public void DstWeekendUsesCalendarDatesNotElapsedHours()
    {
        var selected = new DateTime(2026, 10, 31, 23, 0, 0, DateTimeKind.Local);
        var days = DaysRange.StartingAt(selected, 3);
        Assert.Equal(new[] { selected.Date, selected.Date.AddDays(1), selected.Date.AddDays(2) }, days);
    }

    [Theory]
    [InlineData(600, 14, 1120)]
    [InlineData(1400, 14, 1400)]
    [InlineData(0, 3, 240)]
    [InlineData(-10, 1, 80)]
    public void ColumnsNeverNarrowerThanEighty(double viewport, int count, double expected) =>
        Assert.Equal(expected, DaysRange.ContentWidth(viewport, count));

    [Fact]
    public void MissingPreferencesUseDefaults()
    {
        var prefs = new DevicePreferencesStore();
        Assert.Equal("Week", prefs.Current.LastViewMode);
        Assert.Equal(3, prefs.Current.DaysCount);
        Assert.True(prefs.Current.ShowCalendarReminders);
        Assert.Null(prefs.LastError);
    }

    [Fact]
    public void CountModeAndCalendarReminderToggleSurviveRestartIndependently()
    {
        using var files = new PreferenceFiles();
        var first = new DevicePreferencesStore(files.Root);
        Assert.True(first.Save(new() { DaysCount = 11, LastViewMode = "Days", ShowCalendarReminders = false }));
        var restarted = new DevicePreferencesStore(files.Root);
        Assert.Equal(11, restarted.Current.DaysCount);
        Assert.Equal("Days", restarted.Current.LastViewMode);
        Assert.False(restarted.Current.ShowCalendarReminders);
        Assert.True(restarted.Save(restarted.Current with { LastViewMode = "Month" }));
        var again = new DevicePreferencesStore(files.Root);
        Assert.Equal(11, again.Current.DaysCount);
        Assert.Equal("Month", again.Current.LastViewMode);
        Assert.False(again.Current.ShowCalendarReminders);
        Assert.Single(Directory.GetFiles(files.Root));
    }

    [Theory]
    [InlineData("Day")]
    [InlineData("Week")]
    [InlineData("Month")]
    [InlineData("Year")]
    [InlineData("Days")]
    public void EveryViewModePersists(string mode)
    {
        using var files = new PreferenceFiles();
        Assert.True(new DevicePreferencesStore(files.Root).Save(new() { LastViewMode = mode }));
        Assert.Equal(mode, new DevicePreferencesStore(files.Root).Current.LastViewMode);
    }

    [Fact]
    public void StoredCountAndModeAreNormalizedAndMissingToggleDefaultsOn()
    {
        using var files = new PreferenceFiles();
        Directory.CreateDirectory(files.Root);
        File.WriteAllText(files.Path, "{\"DaysCount\":900,\"LastViewMode\":\"unknown\"}");
        var prefs = new DevicePreferencesStore(files.Root);
        Assert.Equal(14, prefs.Current.DaysCount);
        Assert.Equal("Week", prefs.Current.LastViewMode);
        Assert.True(prefs.Current.ShowCalendarReminders);
        Assert.True(prefs.Save(prefs.Current with { DaysCount = -9 }));
        Assert.Equal(1, new DevicePreferencesStore(files.Root).Current.DaysCount);
    }

    [Theory]
    [InlineData("invalid json")]
    [InlineData("null")]
    public void UnreadableOriginalIsNotOverwritten(string original)
    {
        using var files = new PreferenceFiles();
        Directory.CreateDirectory(files.Root);
        File.WriteAllText(files.Path, original);
        var prefs = new DevicePreferencesStore(files.Root);
        Assert.NotNull(prefs.LastError);
        Assert.False(prefs.Save(new() { DaysCount = 12 }));
        Assert.Equal(original, File.ReadAllText(files.Path));
    }

    [Fact]
    public void DemoNeverReadsOrWritesTheSuppliedRoot()
    {
        using var files = new PreferenceFiles();
        Directory.CreateDirectory(files.Root);
        File.WriteAllText(files.Path, "invalid sentinel");
        var prefs = new DevicePreferencesStore(files.Root, demo: true);
        Assert.Null(prefs.LastError);
        Assert.True(prefs.Current.ShowCalendarReminders);
        Assert.True(prefs.Save(new() { DaysCount = 14, LastViewMode = "Days", ShowCalendarReminders = false }));
        Assert.Equal("invalid sentinel", File.ReadAllText(files.Path));
        Assert.Equal(14, prefs.Current.DaysCount);
    }

    [Fact]
    public void DemoDoesNotCreateAnAbsentRoot()
    {
        using var files = new PreferenceFiles();
        var prefs = new DevicePreferencesStore(files.Root, demo: true);
        Assert.True(prefs.Save(new() { DaysCount = 7 }));
        Assert.False(Directory.Exists(files.Root));
    }

    [Fact]
    public void FailedWriteDoesNotClaimThatPreferencesWereSaved()
    {
        using var files = new PreferenceFiles();
        Directory.CreateDirectory(files.Root);
        Directory.CreateDirectory(files.Path); // A directory cannot be replaced with the preference file.
        var prefs = new DevicePreferencesStore(files.Root);
        Assert.False(prefs.Save(new() { DaysCount = 12 }));
        Assert.Equal(3, prefs.Current.DaysCount);
        Assert.NotNull(prefs.LastError);
        Assert.Empty(Directory.GetFiles(files.Root)); // temporary file was cleaned up
    }

    private sealed class PreferenceFiles : IDisposable
    {
        public string Root { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "days-test-data", Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(Root, DevicePreferencesStore.FileName);
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
    }
}
