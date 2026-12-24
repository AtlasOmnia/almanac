using Almanac.App.ViewModels;
using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class ReminderViewModelTests
{
    private static HttpClient NoNetwork() => new(new LocalDataStoreTests.Handler((_, _) => throw new Exception("Unexpected HTTP")));
    private static readonly DateTimeOffset Now = new(2026, 10, 29, 12, 0, 0, TimeSpan.Zero);
    private static ReminderItem Item() => new("task", "Reminder", Now.AddDays(1), true, "personal", "#26A269");

    [Fact]
    public void CalendarQueryRespectsToggleAndCompletionAndHidesOriginalOverdueDate()
    {
        using var files = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = files.Create(http, demo: true);
        files.Dispatcher.Invoke(() =>
        {
            store.Reminders.Clear();
            var r = Item() with { Due = Now.AddDays(-1) };
            store.Reminders.Add(r);
            using var vm = new MainViewModel(store);
            var placed = Assert.Single(vm.CalendarRemindersOn(Now.Date, Now, TimeZoneInfo.Utc));
            Assert.True(placed.IsOverdue);
            Assert.True(placed.IsAllDay);
            Assert.Empty(vm.CalendarRemindersOn(Now.AddDays(-1).Date, Now, TimeZoneInfo.Utc));
            vm.ShowCalendarReminders = false;
            Assert.Empty(vm.CalendarRemindersOn(Now.Date, Now, TimeZoneInfo.Utc));
            vm.ShowCalendarReminders = true;
            Assert.True(vm.CompleteReminder(r));
            Assert.True(Assert.Single(store.Reminders).IsCompleted);
            Assert.Empty(vm.CalendarRemindersOn(Now.Date, Now, TimeZoneInfo.Utc));
            return true;
        });
    }

    [Fact]
    public void EditedNotesDueAndListAndCompletionSurviveRestartAndDeletePersists()
    {
        using var files = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        var original = Item();
        using (var store = files.Create(http))
        {
            files.Dispatcher.Invoke(() =>
            {
                store.Reminders.Add(original);
                store.Save();
                using var vm = new MainViewModel(store);
                Assert.True(vm.UpdateReminder(original with { Title = " Updated ", Due = Now.AddDays(2), DueHasTime = false,
                    ListID = "family", ColorHex = "#E58B35", Notes = "Details\nSecond line" }));
                // Stable-ID lookup accepts the original snapshot, not just the new record instance.
                Assert.True(vm.CompleteReminder(original));
                return true;
            });
        }
        using (var restarted = files.Create(http))
        {
            files.Dispatcher.Invoke(() =>
            {
                var saved = Assert.Single(restarted.Reminders);
                Assert.Equal("Updated", saved.Title);
                Assert.Equal(Now.AddDays(2), saved.Due);
                Assert.False(saved.DueHasTime);
                Assert.Equal("family", saved.ListID);
                Assert.Equal("#E58B35", saved.ColorHex);
                Assert.Equal("Details\nSecond line", saved.Notes);
                Assert.True(saved.IsCompleted);
                using var vm = new MainViewModel(restarted);
                Assert.True(vm.DeleteReminder(original));
                Assert.Empty(restarted.Reminders);
                return true;
            });
        }
        using var third = files.Create(http);
        Assert.Empty(third.Reminders);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("complete")]
    [InlineData("delete")]
    public void FailedPersistenceRollsBackReminderMutation(string operation)
    {
        using var files = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = files.Create(http);
        Directory.CreateDirectory(files.Root);
        // A directory at the exact file destination forces deterministic local IO failure.
        Directory.CreateDirectory(Path.Combine(files.Root, "store.json"));
        files.Dispatcher.Invoke(() =>
        {
            var original = Item();
            store.Reminders.Add(original);
            using var vm = new MainViewModel(store);
            bool result = operation switch
            {
                "edit" => vm.UpdateReminder(original with { Title = "Changed", Notes = "Changed" }),
                "complete" => vm.CompleteReminder(original),
                _ => vm.DeleteReminder(original)
            };
            Assert.False(result);
            Assert.Same(original, Assert.Single(store.Reminders));
            Assert.True(vm.HasError);
            return true;
        });
    }

    [Fact]
    public void InvalidOrStaleEditsDoNotChangeStoreAndUndatedCannotKeepTimeFlag()
    {
        using var files = new LocalDataStoreTests.Fixture();
        using var http = NoNetwork();
        using var store = files.Create(http, demo: true);
        files.Dispatcher.Invoke(() =>
        {
            store.Reminders.Clear();
            var item = Item();
            store.Reminders.Add(item);
            using var vm = new MainViewModel(store);
            Assert.False(vm.UpdateReminder(item with { Title = " " }));
            Assert.False(vm.UpdateReminder(item with { ListID = " " }));
            Assert.False(vm.UpdateReminder(item with { ColorHex = "not a color" }));
            Assert.Same(item, Assert.Single(store.Reminders));
            Assert.True(vm.UpdateReminder(item with { Due = null, DueHasTime = true }));
            Assert.False(Assert.Single(store.Reminders).DueHasTime);
            Assert.True(vm.DeleteReminder(item));
            Assert.False(vm.UpdateReminder(item));
            Assert.False(vm.CompleteReminder(item));
            Assert.False(vm.DeleteReminder(item));
            Assert.Empty(store.Reminders);
            return true;
        });
    }
}
