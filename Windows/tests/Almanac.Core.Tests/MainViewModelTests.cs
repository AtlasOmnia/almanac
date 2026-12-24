#if MAIN_VIEWMODEL_TESTS
using Almanac.App.ViewModels;
using Almanac.Core;

namespace Almanac.Core.Tests;

/// <summary>Real source-linked VM/store/toolkit, injected dispatcher and fail-closed HTTP only.</summary>
public class MainViewModelTests
{
    private static HttpClient NoNetwork() => new(new LocalDataStoreTests.Handler((_, _) => throw new Exception("Unexpected HTTP")));

    [Fact]
    public void QuickAddDateOnlyReminderPreservesHasTimeFalse()
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = fixture.Create(http, demo: true);
        fixture.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store);
            store.Reminders.Clear();
            model.QuickText = "remind me to buy milk tomorrow";
            model.AddQuickCommand.Execute(null);
            var item = Assert.Single(store.Reminders);
            Assert.NotNull(item.Due);
            Assert.False(item.DueHasTime);
            Assert.Empty(model.QuickText);
            Assert.False(model.HasError);
            return true;
        });
    }
    [Fact]
    public void QuickAddTimedReminderPreservesHasTimeTrue()
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = fixture.Create(http, demo: true);
        fixture.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store);
            store.Reminders.Clear();
            model.QuickText = "remind me to call Sam tomorrow at 3pm";
            model.AddQuickCommand.Execute(null);
            Assert.True(Assert.Single(store.Reminders).DueHasTime);
            return true;
        });
    }
    [Fact]
    public void ReminderPaneStaysOpenAcrossNavigationAndStoreRefresh()
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = fixture.Create(http, demo: true);
        fixture.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store);
            model.ToggleRemindersCommand.Execute(null);
            model.NextCommand.Execute(null);
            model.Mode = "Month";
            store.Save();
            Assert.True(model.ShowReminders);
            model.ToggleRemindersCommand.Execute(null);
            Assert.False(model.ShowReminders);
            return true;
        });
    }
    [Fact]
    public void ErrorRemainsVisibleThroughNavigationUntilDismissed()
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = fixture.Create(http, demo: true);
        fixture.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store);
            model.ReportError("Visible failure");
            model.NextCommand.Execute(null);
            model.Mode = "Year";
            Assert.Equal("Visible failure", model.ErrorMessage);
            model.ClearErrorCommand.Execute(null);
            Assert.False(model.HasError);
            return true;
        });
    }
    [Fact]
    public void DemoTravelUsesBothReferenceMetadataEntries()
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = fixture.Create(http, demo: true);
        fixture.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store);
            Assert.Equal(20, model.TravelMinutes(store.Events.First(e => e.SyncKey == "lunch-sam@demo")));
            Assert.Equal(45, model.TravelMinutes(store.Events.First(e => e.SyncKey == "dentist@demo")));
            return true;
        });
    }
    [Fact]
    public void VisibleEventsHonorStableCalendarKeysAndSetUuid()
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = fixture.Create(http, demo: true);
        fixture.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store);
            var item = store.Events.First(e => store.Calendars.Any(c => c.Id == e.CalendarID && c.Writable));
            var calendarId = item.CalendarID;
            Assert.Contains(item, model.VisibleEvents);
            store.SetCalendarHidden(calendarId, true);
            Assert.DoesNotContain(item, model.VisibleEvents);
            store.SetCalendarHidden(calendarId, false);
            var set = new Almanac.App.CalendarSet { Name = "Selected calendar only", Calendars = [calendarId] };
            store.Sets.Add(set);
            store.ActivateSet(set.Id);
            Assert.All(model.VisibleEvents, e => Assert.Equal(calendarId, e.CalendarID));
            return true;
        });
    }
    [Fact]
    public void DragMutationPreservesDurationAndResizeMinimumAndReadOnlyGuard()
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = fixture.Create(http, demo: true);
        fixture.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store);
            var item = store.Events.First(e => e.Editable && store.Calendars.Any(c => c.Id == e.CalendarID && c.Writable));
            var oldStart = item.Start;
            var duration = item.End - item.Start;
            model.MoveOrResize(item, 15, 1, false);
            Assert.Equal(duration, item.End - item.Start);
            Assert.Equal(oldStart.LocalDateTime.AddDays(1).AddMinutes(15), item.Start.LocalDateTime);
            model.MoveOrResize(item, -10000, 0, true);
            Assert.Equal(TimeSpan.FromMinutes(15), item.End - item.Start);
            item.Editable = false;
            var before = item.Start;
            model.MoveOrResize(item, 60, 2, false);
            Assert.Equal(before, item.Start);
            return true;
        });
    }
    [Fact]
    public void FailedSaveRollsBackQuickAddAndPreservesInputAndBanner()
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        // Existing unreadable file intentionally disables saving, using only the test fixture root.
        Directory.CreateDirectory(fixture.Root);
        File.WriteAllText(Path.Combine(fixture.Root, "store.json"), "invalid json");
        using var store = fixture.Create(http);
        fixture.Dispatcher.Invoke(() =>
        {
            using var model = new MainViewModel(store);
            model.QuickText = "Lunch tomorrow at noon";
            model.AddQuickCommand.Execute(null);
            Assert.Empty(store.Events);
            Assert.Equal("Lunch tomorrow at noon", model.QuickText);
            Assert.True(model.HasError);
            model.NextCommand.Execute(null);
            Assert.True(model.HasError);
            return true;
        });
    }
    [Fact]
    public async Task LaunchInitializationUsesDemoStoreWithoutNetworkOrDisk()
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = fixture.Create(http, demo: true);
        using var model = fixture.Dispatcher.Invoke(() => new MainViewModel(store));
        await fixture.Dispatcher.Invoke(model.InitializeAsync);
        Assert.False(Directory.Exists(fixture.Root));
        Assert.False(model.HasError);
    }
}
#endif
