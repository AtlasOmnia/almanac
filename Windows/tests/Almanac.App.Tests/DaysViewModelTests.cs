using Almanac.App.ViewModels;
using Almanac.Core;

namespace Almanac.Core.Tests;

/// <summary>Source-linked production model/store, no WinUI window or real device data.</summary>
public sealed class DaysViewModelTests
{
    private static HttpClient NoNetwork() => new(new LocalDataStoreTests.Handler((_, _) => throw new Exception("Unexpected HTTP")));

    [Fact]
    public void DaysCountClampsAndNavigationAndTodayStartTheRange()
    {
        using var files = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = files.Create(http, demo: true);
        files.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store);
            var selected = new DateTime(2026, 10, 29, 13, 45, 0);
            model.SelectDate(selected, "Days");
            model.DaysCount = int.MaxValue;
            Assert.Equal(14, model.DaysCount);
            Assert.Equal(selected.Date, model.Days[0]);
            Assert.Equal(14, model.Days.Length);
            model.NextCommand.Execute(null);
            Assert.Equal(selected.Date.AddDays(14), model.SelectedDate);
            model.PreviousCommand.Execute(null);
            Assert.Equal(selected.Date, model.SelectedDate);
            model.DaysCount = int.MinValue;
            Assert.Equal(1, model.DaysCount);
            Assert.Single(model.Days);
            model.DaysCount = 9;
            model.TodayCommand.Execute(null);
            Assert.Equal("Days", model.Mode);
            Assert.Equal(DateTime.Today, model.Days[0]);
            Assert.Equal(DateTime.Today.AddDays(8), model.Days[^1]);
            Assert.False(Directory.Exists(files.Root));
            return true;
        });
    }

    [Fact]
    public void DayAndWeekAreUnaffectedByDaysCount()
    {
        using var files = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = files.Create(http, demo: true);
        files.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store);
            var selected = new DateTime(2026, 10, 29);
            model.DaysCount = 14;
            model.SelectDate(selected, "Day");
            Assert.Equal(selected, Assert.Single(model.Days));
            model.NextCommand.Execute(null);
            Assert.Equal(selected.AddDays(1), model.SelectedDate);
            model.SelectDate(selected, "Week");
            Assert.Equal(7, model.Days.Length);
            Assert.Equal(model.FirstDayOfWeek, model.Days[0].DayOfWeek);
            Assert.Contains(selected, model.Days);
            model.NextCommand.Execute(null);
            Assert.Equal(selected.AddDays(7), model.SelectedDate);
            return true;
        });
    }

    [Fact]
    public void ModeAndCountAndReminderTogglePersistButNeverChangeSharedPreferences()
    {
        using var files = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = files.Create(http);
        files.Dispatcher.Invoke(() =>
        {
            var shared = store.SharedPreferences;
            int storeChanges = 0;
            store.Changed += (_, _) => storeChanges++;
            using (var model = new MainViewModel(store, new DevicePreferencesStore(files.Root)))
            {
                Assert.True(model.ShowCalendarReminders);
                model.Mode = "Days";
                model.DaysCount = 12;
                model.ShowCalendarReminders = false;
            }
            using (var restarted = new MainViewModel(store, new DevicePreferencesStore(files.Root)))
            {
                Assert.Equal("Days", restarted.Mode);
                Assert.Equal(12, restarted.DaysCount);
                Assert.False(restarted.ShowCalendarReminders);
                // Header/day/year drill-down uses SelectDate(mode), not the Mode setter.
                restarted.SelectDate(DateTime.Today, "Year");
            }
            using var third = new MainViewModel(store, new DevicePreferencesStore(files.Root));
            Assert.Equal("Year", third.Mode);
            Assert.Equal(12, third.DaysCount);
            Assert.False(third.ShowCalendarReminders);
            Assert.Same(shared, store.SharedPreferences);
            Assert.Equal(0, storeChanges);
            Assert.False(File.Exists(Path.Combine(files.Root, "store.json")));
            return true;
        });
    }

    [Fact]
    public void DemoModelIgnoresEvenExplicitDiskPreferenceDependency()
    {
        using var files = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = files.Create(http, demo: true);
        files.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store, new DevicePreferencesStore(files.Root));
            model.Mode = "Days";
            model.DaysCount = 13;
            model.ShowCalendarReminders = false;
            Assert.False(Directory.Exists(files.Root));
            return true;
        });
    }

    [Fact]
    public void PreferenceFailureIsVisibleWithoutPreventingInSessionNavigation()
    {
        using var files = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = files.Create(http);
        Directory.CreateDirectory(files.Root);
        var path = Path.Combine(files.Root, DevicePreferencesStore.FileName);
        File.WriteAllText(path, "original unreadable preferences");
        files.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store, new DevicePreferencesStore(files.Root));
            Assert.True(model.HasError);
            model.Mode = "Days";
            model.DaysCount = 8;
            var start = model.SelectedDate;
            model.NextCommand.Execute(null);
            Assert.Equal(start.AddDays(8), model.Days[0]);
            Assert.True(model.HasError);
            Assert.Equal("original unreadable preferences", File.ReadAllText(path));
            return true;
        });
    }
}
