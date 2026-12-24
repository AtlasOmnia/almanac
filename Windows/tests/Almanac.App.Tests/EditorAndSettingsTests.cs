using System.Net;
using System.Text.Json;
using Almanac.App;
using Almanac.App.ViewModels;
using Almanac.Core;
using static Almanac.Core.Tests.LocalDataStoreTests;

// Only the UI enum is shimmed; all view-model/store behavior is real linked source.
namespace Microsoft.UI.Xaml { public enum Visibility { Visible, Collapsed } }

namespace Almanac.Core.Tests
{
/// <summary>Real VMs and persistence; all HTTP is injected and all data is temporary.</summary>
public sealed class EditorAndSettingsTests
{
    private sealed class Lane : IDisposable
    {
        public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "editor-settings-data", Guid.NewGuid().ToString("N"));
        public StoreTestDispatcher Dispatcher { get; } = new();
        public HttpClient Http { get; }
        public LocalDataStore Store { get; }
        public int Requests;
        public Lane(bool demo = false, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? reply = null)
        {
            Http = new(new Handler((r, ct) =>
            {
                Interlocked.Increment(ref Requests);
                Assert.Equal("fake.invalid", r.RequestUri!.Host);
                return reply is null ? throw new Exception("Unexpected HTTP") : reply(r, ct);
            }));
            Store = Dispatcher.Invoke(() => new LocalDataStore(demo, Root, Http, Dispatcher, new FakeProtector(), startScheduler: false));
        }
        public void On(Action action) => Dispatcher.Invoke(() => { action(); return true; });
        public Task Execute(Func<Task> command) => Dispatcher.Invoke(command);
        public void Dispose()
        {
            Store.Dispose(); Http.Dispose(); Dispatcher.Dispose();
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }
    private static readonly DateTime Date = new(2026, 10, 20, 10, 0, 0);
    private static CalEvent Original() => new()
    {
        ItemID = "editor-test-item", ExternalID = "editor-test-uid", CalendarID = "personal", Title = "Original",
        Start = CalendarMath.Local(Date), End = CalendarMath.Local(Date.AddHours(1)),
        Location = "Old room", Notes = "Old notes", Url = new("https://fake.invalid/old"),
        Attendees = ["Old attendee"], AttendeeEmails = ["old@example.invalid"], AlarmMinutes = [10],
        Recurrence = Recurrence.Weekly, IsRecurring = true
    };
    private static TravelSetting Travel() => new()
    {
        Mode = TravelMode.Fixed, FixedMinutes = 25, Transport = Transport.Transit, LeaveAlert = true,
        BlockInCalendar = true, BlockEventItemID = "hidden-block-item", LeaveAlarmMinutes = 37
    };
    private static string Snapshot(LocalDataStore store) => JsonSerializer.Serialize(new
    { store.Events, store.Travel, store.SharedPreferences, store.ServerUrl });
    private static EventEditorViewModel Seed(Lane f, CalEvent? item = null)
    {
        item ??= Original();
        f.Store.Events.Add(item);
        f.Store.Travel[item.SyncKey] = Travel();
        return new(f.Store, item, Date);
    }
    private static void EditAll(EventEditorViewModel vm, LocalDataStore store)
    {
        vm.Title = "  Updated title  "; vm.Location = "New room"; vm.Notes = "New notes\nsecond line";
        vm.Url = " https://fake.invalid/meeting?q=1 "; vm.Calendar = store.Calendars.Single(c => c.Id == "work");
        vm.StartDate = CalendarMath.Local(Date.AddDays(2)); vm.EndDate = vm.StartDate;
        vm.StartTime = TimeSpan.FromHours(13); vm.EndTime = TimeSpan.FromHours(15);
        vm.IsFree = true; vm.Repeat = Recurrence.Biweekly; vm.Alerts = "30; 0, -5\r\n60";
        vm.Attendees = "Alex\r\n\nSam"; vm.AttendeeEmails = "alex@example.invalid\nsam@example.invalid";
        vm.TravelMode = TravelMode.Automatic; vm.FixedMinutes = 42; vm.Transport = Transport.Walking;
        vm.LeaveAlert = false; vm.BlockInCalendar = false;
    }

    [Fact]
    public void EditorConstructionAndAbandonedDraftNeverMutateOriginalOrStore()
    {
        using var f = new Lane();
        f.On(() =>
        {
            var original = Original(); var vm = Seed(f, original); var before = Snapshot(f.Store);
            EditAll(vm, f.Store);
            Assert.Equal(before, Snapshot(f.Store)); Assert.Same(original, Assert.Single(f.Store.Events));
            Assert.Null(vm.SavedEvent); Assert.False(Directory.Exists(f.Root));
            var reopened = new EventEditorViewModel(f.Store, original, Date);
            Assert.Equal("Original", reopened.Title); Assert.Equal(25, reopened.FixedMinutes);
            var unsaved = new EventEditorViewModel(f.Store, null, Date); EditAll(unsaved, f.Store);
            Assert.Equal(before, Snapshot(f.Store)); Assert.Equal(0, f.Requests);
        });
    }

    [Fact]
    public void EditorRoundTripsEveryVisibleFieldAndHiddenTravelMetadataToDisk()
    {
        using var f = new Lane();
        f.On(() =>
        {
            var original = Original(); var vm = Seed(f, original); EditAll(vm, f.Store);
            Assert.True(vm.TrySave(), vm.Error); var saved = Assert.Single(f.Store.Events);
            Assert.Same(saved, vm.SavedEvent); Assert.NotSame(original, saved);
            Assert.Equal(original.ItemID, saved.ItemID); Assert.Equal(original.ExternalID, saved.ExternalID);
            Assert.Equal("Original", original.Title); Assert.Equal(new[] { 10 }, original.AlarmMinutes);
            Assert.Equal("Updated title", saved.Title); Assert.Equal("New room", saved.Location);
            Assert.Equal("New notes\nsecond line", saved.Notes); Assert.Equal("https://fake.invalid/meeting?q=1", saved.Url!.AbsoluteUri);
            Assert.Equal("work", saved.CalendarID); Assert.Equal(CalendarMath.Local(Date.AddDays(2).Date.AddHours(13)), saved.Start);
            Assert.Equal(CalendarMath.Local(Date.AddDays(2).Date.AddHours(15)), saved.End);
            Assert.False(saved.IsAllDay); Assert.True(saved.IsFree); Assert.True(saved.Editable);
            Assert.Equal(Recurrence.Biweekly, saved.Recurrence); Assert.True(saved.IsRecurring);
            Assert.Equal(new[] { 30, 0, -5, 60 }, saved.AlarmMinutes); Assert.Equal(new[] { "Alex", "Sam" }, saved.Attendees);
            Assert.Equal(new[] { "alex@example.invalid", "sam@example.invalid" }, saved.AttendeeEmails);
            var travel = f.Store.Travel[saved.SyncKey];
            Assert.Equal(Travel() with { Mode = TravelMode.Automatic, FixedMinutes = 42, Transport = Transport.Walking, LeaveAlert = false, BlockInCalendar = false }, travel);
            using var loaded = new LocalDataStore(false, f.Root, f.Http, f.Dispatcher, new FakeProtector(), startScheduler: false);
            Assert.Equal(Snapshot(f.Store), Snapshot(loaded)); Assert.Equal(0, f.Requests);
        });
    }

    public static IEnumerable<object[]> InvalidEdits() => new[]
    {
        "title", "calendar-null", "calendar-readonly", "calendar-missing", "url", "alerts", "alerts-overflow",
        "repeat", "mode", "transport", "minutes-zero", "minutes-large", "minutes-fraction", "minutes-nan", "minutes-infinity",
        "start-negative", "end-24h", "end-before-start", "end-equal-start", "all-day-empty"
    }.Select(x => new object[] { x });

    [Theory, MemberData(nameof(InvalidEdits))]
    public void InvalidEditorDraftLeavesEventsTravelAndDiskUntouched(string field)
    {
        using var f = new Lane();
        f.On(() =>
        {
            var vm = Seed(f); f.Store.Save(); var before = Snapshot(f.Store);
            var path = Path.Combine(f.Root, "store.json"); var disk = File.ReadAllBytes(path);
            vm.Title = "Unsaved change";
            switch (field)
            {
                case "title": vm.Title = " \t "; break;
                case "calendar-null": vm.Calendar = null; break;
                case "calendar-readonly": vm.Calendar = f.Store.Calendars.Single(c => !c.Writable); break;
                case "calendar-missing": vm.Calendar = new("missing", "Missing", "#fff", "x", "x", true); break;
                case "url": vm.Url = "relative/path"; break;
                case "alerts": vm.Alerts = "15, not-minutes"; break;
                case "alerts-overflow": vm.Alerts = "2147483648"; break;
                case "repeat": vm.Repeat = (Recurrence)999; break;
                case "mode": vm.TravelMode = (TravelMode)999; break;
                case "transport": vm.Transport = (Transport)999; break;
                case "minutes-zero": vm.FixedMinutes = 0; break;
                case "minutes-large": vm.FixedMinutes = 10081; break;
                case "minutes-fraction": vm.FixedMinutes = 2.5; break;
                case "minutes-nan": vm.FixedMinutes = double.NaN; break;
                case "minutes-infinity": vm.FixedMinutes = double.PositiveInfinity; break;
                case "start-negative": vm.StartTime = TimeSpan.FromMinutes(-1); break;
                case "end-24h": vm.EndTime = TimeSpan.FromDays(1); break;
                case "end-before-start": vm.EndTime = vm.StartTime.Subtract(TimeSpan.FromMinutes(1)); break;
                case "end-equal-start": vm.EndTime = vm.StartTime; break;
                case "all-day-empty": vm.IsAllDay = true; vm.EndDate = vm.StartDate; break;
                default: throw new ArgumentException(field);
            }
            Assert.False(vm.TrySave()); Assert.NotEmpty(vm.Error); Assert.Null(vm.SavedEvent);
            Assert.Equal(before, Snapshot(f.Store)); Assert.Equal(disk, File.ReadAllBytes(path)); Assert.Equal(0, f.Requests);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UneditedAllDayEndPreservesExclusiveAndImportedInclusiveInstants(bool inclusive)
    {
        using var f = new Lane();
        f.On(() =>
        {
            var item = Original() with { IsAllDay = true, Start = CalendarMath.Local(Date.Date),
                End = CalendarMath.Local(inclusive ? Date.Date.AddDays(2).AddSeconds(-1) : Date.Date.AddDays(2)) };
            var vm = Seed(f, item); Assert.Equal(Date.Date.AddDays(2), vm.EndDate.Date);
            vm.Title = "Title-only change"; Assert.True(vm.TrySave(), vm.Error);
            Assert.Equal(item.Start, vm.SavedEvent!.Start); Assert.Equal(item.End, vm.SavedEvent.End);
            Assert.True(vm.SavedEvent.IsAllDay);
        });
    }

    [Theory]
    [InlineData("event")]
    [InlineData("calendar")]
    [InlineData("removed")]
    public void EditorDeniesReadOnlyOrRemovedOriginalEvenWhenTargetIsWritable(string kind)
    {
        using var f = new Lane();
        f.On(() =>
        {
            var item = Original() with { Editable = kind != "event", CalendarID = kind == "calendar" ? "holidays" : "personal" };
            var vm = Seed(f, item); if (kind == "removed") f.Store.Events.Clear();
            var before = Snapshot(f.Store); vm.Calendar = f.Store.Calendars.First(c => c.Writable); vm.Title = "Denied";
            Assert.False(vm.TrySave()); Assert.NotEmpty(vm.Error); Assert.Equal(before, Snapshot(f.Store));
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void EditorSaveFailureRollsBackExistingOrNewEventAndTravel(bool isNew, bool hadTravel)
    {
        using var f = new Lane();
        f.On(() =>
        {
            var vm = isNew ? new EventEditorViewModel(f.Store, null, Date) : Seed(f);
            if (!hadTravel)
            {
                f.Store.Travel.Clear();
                if (!isNew) vm = new EventEditorViewModel(f.Store, f.Store.Events[0], Date);
            }
            f.Store.Save(); var before = Snapshot(f.Store); var path = Path.Combine(f.Root, "store.json"); var disk = File.ReadAllBytes(path);
            vm.Title = "Should roll back";
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            { Assert.False(vm.TrySave()); Assert.Contains("Could not save", vm.Error); }
            Assert.Null(vm.SavedEvent); Assert.Equal(before, Snapshot(f.Store)); Assert.Equal(disk, File.ReadAllBytes(path));
            Assert.True(vm.TrySave(), vm.Error); Assert.Single(f.Store.Events); Assert.Empty(vm.Error);
        });
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("title")]
    [InlineData("attendees")]
    [InlineData("emails")]
    [InlineData("alerts")]
    [InlineData("drag")]
    [InlineData("travel")]
    [InlineData("travel-remove")]
    public void EditorRejectsStaleDraftRatherThanOverwritingAReplacedEvent(string change)
    {
        using var f = new Lane();
        f.On(() =>
        {
            var original = Original(); var vm = Seed(f, original);
            switch (change)
            {
                case "replace": f.Store.Events[0] = original with { Title = "Newer edit from another window" }; break;
                case "title": original.Title = "Newer edit in place"; break;
                case "attendees": original.Attendees.Add("New person"); break;
                case "emails": original.AttendeeEmails.Add("new@example.invalid"); break;
                case "alerts": original.AlarmMinutes.Add(99); break;
                case "drag": original.Start = original.Start.AddMinutes(5); break;
                case "travel": f.Store.Travel[original.SyncKey].FixedMinutes = 99; break;
                case "travel-remove": f.Store.Travel.Remove(original.SyncKey); break;
                default: throw new ArgumentException(change);
            }
            var before = Snapshot(f.Store); vm.Title = "Stale draft";
            Assert.False(vm.TrySave()); Assert.Contains("changed", vm.Error);
            Assert.Equal(before, Snapshot(f.Store)); Assert.Null(vm.SavedEvent);
        });
    }

    [Fact]
    public void UneditedImportedRecurringFlagAndPreciseInstantsArePreserved()
    {
        using var f = new Lane();
        f.On(() =>
        {
            var original = Original() with { Recurrence = null, IsRecurring = true,
                Start = CalendarMath.Local(Date).AddTicks(1234567), End = CalendarMath.Local(Date.AddHours(1)).AddTicks(7654321) };
            var vm = Seed(f, original); vm.Title = "Title-only change";
            Assert.True(vm.TrySave(), vm.Error); Assert.True(vm.SavedEvent!.IsRecurring); Assert.Null(vm.SavedEvent.Recurrence);
            Assert.Equal(original.Start, vm.SavedEvent.Start); Assert.Equal(original.End, vm.SavedEvent.End);
            var reopened = new EventEditorViewModel(f.Store, vm.SavedEvent, Date);
            reopened.Repeat = Recurrence.Daily; Assert.True(reopened.TrySave(), reopened.Error);
            var clear = new EventEditorViewModel(f.Store, reopened.SavedEvent, Date); clear.Repeat = Recurrence.None;
            Assert.True(clear.TrySave(), clear.Error); Assert.False(clear.SavedEvent!.IsRecurring); Assert.Null(clear.SavedEvent.Recurrence);
        });
    }

    [Fact]
    public void NewEventDefaultsAndClearingOptionalFieldsAreSavedWithoutCreatingRoutes()
    {
        using var f = new Lane();
        f.On(() =>
        {
            f.Store.AutomaticTravel = true; f.Store.DefaultTransport = "walking";
            var vm = new EventEditorViewModel(f.Store, null, Date);
            Assert.Equal("New event", vm.Heading); Assert.Equal(TravelMode.Automatic, vm.TravelMode);
            Assert.Equal(Transport.Walking, vm.Transport); Assert.All(vm.Calendars, c => Assert.True(c.Writable));
            vm.Title = "New"; vm.Location = vm.Notes = vm.Url = vm.Attendees = vm.AttendeeEmails = vm.Alerts = "";
            Assert.True(vm.TrySave(), vm.Error); var saved = Assert.Single(f.Store.Events);
            Assert.Null(saved.Url); Assert.Null(saved.Location); Assert.Null(saved.Notes); Assert.Null(saved.Recurrence);
            Assert.False(saved.IsRecurring); Assert.Empty(saved.AlarmMinutes); Assert.Empty(saved.Attendees); Assert.Empty(saved.AttendeeEmails);
            Assert.Null(f.Store.Travel[saved.SyncKey].BlockEventItemID); Assert.Null(f.Store.Travel[saved.SyncKey].LeaveAlarmMinutes);
            Assert.Equal(0, f.Requests);
        });
    }

    [Fact]
    public void SettingsDraftAndAbandonmentDoNotMutateStore()
    {
        using var f = new Lane();
        f.On(() =>
        {
            var before = Snapshot(f.Store); var vm = new SettingsViewModel(f.Store); SetPreferences(vm);
            Assert.Equal(before, Snapshot(f.Store)); Assert.False(Directory.Exists(f.Root));
            var reopened = new SettingsViewModel(f.Store); Assert.Equal(f.Store.HomeAddress, reopened.HomeAddress);
            Assert.Equal(0, f.Requests);
        });
    }
    private static void SetPreferences(SettingsViewModel vm)
    {
        vm.SecondTimeZone = " UTC "; vm.WorkStartHour = 7; vm.WorkEndHour = 19; vm.HomeAddress = "Fake home address";
        vm.AutomaticTravel = true; vm.TravelBuffer = 12; vm.MinimumSlotMinutes = 45;
        vm.IncludeWeekends = true; vm.DefaultTransport = "transit"; vm.ServerUrl = " https://fake.invalid:47600 ";
    }

    public static IEnumerable<object[]> InvalidPreferences() => new[]
    {
        "zone", "hours-reverse", "start-negative", "start-fraction", "end-25", "end-nan", "start-infinity",
        "buffer-negative", "buffer-large", "buffer-fraction", "buffer-nan", "slot-small", "slot-large", "slot-nan", "slot-fraction",
        "transport", "origin-path", "origin-credentials", "origin-query", "origin-fragment", "origin-scheme"
    }.Select(x => new object[] { x });

    [Theory, MemberData(nameof(InvalidPreferences))]
    public void InvalidPreferencesDoNotPartiallyMutateStoreOrDisk(string field)
    {
        using var f = new Lane();
        f.On(() =>
        {
            f.Store.Save(); var before = Snapshot(f.Store); var path = Path.Combine(f.Root, "store.json"); var disk = File.ReadAllBytes(path);
            var vm = new SettingsViewModel(f.Store); SetPreferences(vm); var changed = 0; vm.Changed += (_, _) => changed++;
            switch (field)
            {
                case "zone": vm.SecondTimeZone = "Not/A/Real_Zone"; break;
                case "hours-reverse": vm.WorkEndHour = vm.WorkStartHour; break;
                case "start-negative": vm.WorkStartHour = -1; break;
                case "start-fraction": vm.WorkStartHour = 7.5; break;
                case "end-25": vm.WorkEndHour = 25; break;
                case "end-nan": vm.WorkEndHour = double.NaN; break;
                case "start-infinity": vm.WorkStartHour = double.PositiveInfinity; break;
                case "buffer-negative": vm.TravelBuffer = -1; break;
                case "buffer-large": vm.TravelBuffer = 61; break;
                case "buffer-fraction": vm.TravelBuffer = 1.5; break;
                case "buffer-nan": vm.TravelBuffer = double.NaN; break;
                case "slot-small": vm.MinimumSlotMinutes = 14; break;
                case "slot-large": vm.MinimumSlotMinutes = 241; break;
                case "slot-nan": vm.MinimumSlotMinutes = double.NaN; break;
                case "slot-fraction": vm.MinimumSlotMinutes = 30.5; break;
                case "transport": vm.DefaultTransport = "flying"; break;
                case "origin-path": vm.ServerUrl = "https://fake.invalid/path"; break;
                case "origin-credentials": vm.ServerUrl = "https://user:dummy@fake.invalid"; break;
                case "origin-query": vm.ServerUrl = "https://fake.invalid/?x=1"; break;
                case "origin-fragment": vm.ServerUrl = "https://fake.invalid/#x"; break;
                case "origin-scheme": vm.ServerUrl = "ftp://fake.invalid"; break;
                default: throw new ArgumentException(field);
            }
            vm.SaveCommand.Execute(null); Assert.NotEmpty(vm.Error); Assert.Equal(0, changed);
            Assert.Equal(before, Snapshot(f.Store)); Assert.Equal(disk, File.ReadAllBytes(path)); Assert.Equal(0, f.Requests);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ValidPreferencesPersistOrStayMemoryOnlyInDemo(bool demo)
    {
        using var f = new Lane(demo);
        f.On(() =>
        {
            var vm = new SettingsViewModel(f.Store); SetPreferences(vm); var changed = 0; vm.Changed += (_, _) => changed++;
            vm.SaveCommand.Execute(null); Assert.Empty(vm.Error); Assert.Equal(1, changed);
            Assert.Equal("UTC", f.Store.SecondTimeZone); Assert.Equal(7, f.Store.WorkStartHour); Assert.Equal(19, f.Store.WorkEndHour);
            Assert.Equal("Fake home address", f.Store.HomeAddress); Assert.True(f.Store.AutomaticTravel); Assert.Equal(12, f.Store.TravelBuffer);
            Assert.Equal(45, f.Store.MinimumSlotMinutes); Assert.True(f.Store.IncludeWeekends); Assert.Equal("transit", f.Store.DefaultTransport);
            Assert.Equal("https://fake.invalid:47600", f.Store.ServerUrl); Assert.Equal(0, f.Requests);
            if (demo)
            {
                Assert.Equal("Demo preferences updated in memory.", vm.Status); Assert.False(Directory.Exists(f.Root));
                Assert.Contains("in memory", vm.StorageNotice); Assert.False(vm.CanChangeServer);
                Assert.False(vm.PairCommand.CanExecute(null)); Assert.False(vm.SyncNowCommand.CanExecute(null));
                Assert.False(vm.UnpairCommand.CanExecute(null)); Assert.False(vm.AddSubscriptionCommand.CanExecute(null));
                Assert.False(vm.RefreshSubscriptionsCommand.CanExecute(null));
            }
            else
            {
                Assert.Equal("Preferences saved.", vm.Status);
                using var loaded = new LocalDataStore(false, f.Root, f.Http, f.Dispatcher, new FakeProtector(), startScheduler: false);
                Assert.Equal(Snapshot(f.Store), Snapshot(loaded));
            }
        });
    }

    [Fact]
    public void SettingsSaveFailureRollsBackEveryPreferenceAndCanRetry()
    {
        using var f = new Lane();
        f.On(() =>
        {
            f.Store.Save(); var before = Snapshot(f.Store); var path = Path.Combine(f.Root, "store.json"); var disk = File.ReadAllBytes(path);
            var vm = new SettingsViewModel(f.Store); SetPreferences(vm); var changed = 0; vm.Changed += (_, _) => changed++;
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) vm.SaveCommand.Execute(null);
            Assert.Contains("Could not save preferences", vm.Error); Assert.Equal(0, changed);
            Assert.Equal(before, Snapshot(f.Store)); Assert.Equal(disk, File.ReadAllBytes(path));
            vm.SaveCommand.Execute(null); Assert.Empty(vm.Error); Assert.Equal(1, changed);
        });
    }

    [Fact]
    public async Task PairSyncAndUnpairClearCodeExposeStatusesAndRestoreControlsUsingOnlyFakeHttp()
    {
        var server = new FakeServer(); using var responder = server.Client();
        using var f = new Lane(reply: (r, ct) => responder.SendAsync(Clone(r), ct));
        var vm = f.Dispatcher.Invoke(() => new SettingsViewModel(f.Store));
        f.On(() =>
        {
            vm.ObserveStore(); vm.ServerUrl = "http://fake.invalid"; vm.PairingCode = " ABCDEFGH ";
            Assert.True(vm.PairCommand.CanExecute(null)); Assert.False(vm.SyncNowCommand.CanExecute(null));
        });
        await f.Execute(() => vm.PairCommand.ExecuteAsync(null)).WaitAsync(TimeSpan.FromSeconds(10));
        f.On(() =>
        {
            Assert.Empty(vm.Error); Assert.Empty(vm.PairingCode); Assert.True(vm.IsPaired); Assert.False(vm.IsBusy);
            Assert.StartsWith("Synced ", vm.Status); Assert.DoesNotContain("No successful", vm.LastSyncText);
            Assert.False(vm.CanChangeServer); Assert.False(vm.PairCommand.CanExecute(null));
            Assert.True(vm.SyncNowCommand.CanExecute(null)); Assert.True(vm.UnpairCommand.CanExecute(null));
            vm.ServerUrl = "https://fake.invalid/should-not-replace-paired-origin"; vm.HomeAddress = "Changed while paired";
            vm.SaveCommand.Execute(null); Assert.Empty(vm.Error); Assert.Equal("http://fake.invalid", f.Store.ServerUrl);
        });
        var pulls = server.Cursors.Count;
        await f.Execute(() => vm.SyncNowCommand.ExecuteAsync(null)).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(server.Cursors.Count > pulls);
        var requests = f.Requests;
        await f.Execute(() => vm.UnpairCommand.ExecuteAsync(null)).WaitAsync(TimeSpan.FromSeconds(10));
        f.On(() =>
        {
            Assert.False(vm.IsPaired); Assert.False(f.Store.HasSyncToken); Assert.False(vm.IsBusy); Assert.Empty(vm.Error);
            Assert.Equal("Not set up", vm.Status); Assert.Equal("No successful sync yet.", vm.LastSyncText);
            Assert.True(vm.CanChangeServer); Assert.True(vm.CanEditPreferences); Assert.True(vm.PairCommand.CanExecute(null));
            Assert.False(vm.SyncNowCommand.CanExecute(null)); Assert.False(vm.UnpairCommand.CanExecute(null));
            Assert.Equal(requests, f.Requests); vm.StopObservingStore();
        });
    }
    private static HttpRequestMessage Clone(HttpRequestMessage source)
    {
        var copy = new HttpRequestMessage(source.Method, source.RequestUri) { Content = source.Content };
        foreach (var header in source.Headers) copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
        return copy;
    }

    [Fact]
    public async Task PendingPairDisablesAllMutatingControlsAndRestoresThemOnHttpFailure()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new Lane(reply: async (_, ct) =>
        {
            entered.TrySetResult(); await release.Task.WaitAsync(ct);
            return Reply(new { error = new { message = "dummy pairing denied" } }, HttpStatusCode.Forbidden);
        });
        var vm = f.Dispatcher.Invoke(() => new SettingsViewModel(f.Store));
        f.On(() => { vm.ObserveStore(); vm.ServerUrl = "http://fake.invalid"; vm.PairingCode = "ABCDEFGH"; });
        var pending = f.Execute(() => vm.PairCommand.ExecuteAsync(null));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            f.On(() =>
            {
                Assert.True(vm.IsBusy); Assert.Equal("Pairing…", vm.Status); Assert.False(vm.CanEditPreferences); Assert.False(vm.CanChangeServer);
                Assert.False(vm.SaveCommand.CanExecute(null)); Assert.False(vm.PairCommand.CanExecute(null));
                Assert.False(vm.SyncNowCommand.CanExecute(null)); Assert.False(vm.UnpairCommand.CanExecute(null));
                Assert.False(vm.AddSubscriptionCommand.CanExecute(null));
            });
        }
        finally { release.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(10)); }
        f.On(() =>
        {
            Assert.False(vm.IsBusy); Assert.False(vm.IsPaired); Assert.NotEmpty(vm.Error); Assert.Equal("Pairing failed", vm.Status);
            Assert.Equal("ABCDEFGH", vm.PairingCode); Assert.True(vm.SaveCommand.CanExecute(null)); Assert.True(vm.CanChangeServer);
            vm.StopObservingStore();
        });
    }

    [Fact]
    public async Task UnauthorizedSyncShowsPairAgainAndReenablesPairingWithoutLeavingCredentials()
    {
        var server = new FakeServer(); using var responder = server.Client();
        using var f = new Lane(reply: (r, ct) => responder.SendAsync(Clone(r), ct));
        var vm = f.Dispatcher.Invoke(() => new SettingsViewModel(f.Store));
        f.On(() => { vm.ObserveStore(); vm.ServerUrl = "http://fake.invalid"; vm.PairingCode = "ABCDEFGH"; });
        await f.Execute(() => vm.PairCommand.ExecuteAsync(null)).WaitAsync(TimeSpan.FromSeconds(10));
        server.Revoked = true;
        await f.Execute(() => vm.SyncNowCommand.ExecuteAsync(null)).WaitAsync(TimeSpan.FromSeconds(10));
        f.On(() =>
        {
            Assert.Contains("Pair it again", vm.Error); Assert.Equal("Pair again", vm.Status);
            Assert.False(vm.IsPaired); Assert.False(vm.IsBusy); Assert.False(f.Store.HasSyncToken);
            Assert.True(vm.PairCommand.CanExecute(null)); Assert.True(vm.CanChangeServer); Assert.False(vm.SyncNowCommand.CanExecute(null));
            vm.StopObservingStore();
        });
    }

    [Theory]
    [InlineData(0, 24, 0, 15)]
    [InlineData(23, 24, 60, 240)]
    public void SettingsAcceptInclusiveNumericBoundariesAndEmptyZone(int start, int end, int buffer, int slot)
    {
        using var f = new Lane();
        f.On(() =>
        {
            var vm = new SettingsViewModel(f.Store) { ServerUrl = "https://fake.invalid", SecondTimeZone = " \t ",
                WorkStartHour = start, WorkEndHour = end, TravelBuffer = buffer, MinimumSlotMinutes = slot };
            vm.SaveCommand.Execute(null); Assert.Empty(vm.Error); Assert.Equal("", f.Store.SecondTimeZone);
            Assert.Equal(start, f.Store.WorkStartHour); Assert.Equal(end, f.Store.WorkEndHour);
            Assert.Equal(buffer, f.Store.TravelBuffer); Assert.Equal(slot, f.Store.MinimumSlotMinutes);
        });
    }

    [Fact]
    public void EditedAllDayEndUsesTheNewExclusiveDate()
    {
        using var f = new Lane();
        f.On(() =>
        {
            var original = Original() with { IsAllDay = true, Start = CalendarMath.Local(Date.Date),
                End = CalendarMath.Local(Date.Date.AddDays(1).AddSeconds(-1)) };
            var vm = Seed(f, original); vm.EndDate = CalendarMath.Local(Date.Date.AddDays(3));
            Assert.True(vm.TrySave(), vm.Error); Assert.Equal(CalendarMath.Local(Date.Date.AddDays(3)), vm.SavedEvent!.End);
            Assert.Equal(original.Start, vm.SavedEvent.Start);
        });
    }

    [Fact]
    public async Task ExternalStoreSyncUpdatesBusyControlsAndCommandNotifications()
    {
        var server = new FakeServer(); using var responder = server.Client(); var pause = false;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var f = new Lane(reply: async (r, ct) =>
        {
            if (pause && r.Method == HttpMethod.Get) { entered.TrySetResult(); await release.Task.WaitAsync(ct); }
            return await responder.SendAsync(Clone(r), ct);
        });
        await f.Store.PairAsync("http://fake.invalid", "ABCDEFGH");
        var vm = f.Dispatcher.Invoke(() => new SettingsViewModel(f.Store)); var notices = 0;
        f.On(() => { vm.ObserveStore(); vm.SaveCommand.CanExecuteChanged += (_, _) => notices++; });
        pause = true; var pending = f.Store.SyncNowAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            f.On(() =>
            {
                Assert.True(vm.IsBusy); Assert.Equal("Syncing…", vm.Status); Assert.False(vm.CanEditPreferences);
                Assert.False(vm.SaveCommand.CanExecute(null)); Assert.False(vm.SyncNowCommand.CanExecute(null));
                Assert.False(vm.UnpairCommand.CanExecute(null)); Assert.True(notices > 0);
            });
        }
        finally { release.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(10)); }
        f.On(() =>
        {
            Assert.False(vm.IsBusy); Assert.True(vm.CanEditPreferences); Assert.True(vm.SaveCommand.CanExecute(null));
            Assert.True(vm.SyncNowCommand.CanExecute(null)); Assert.True(vm.UnpairCommand.CanExecute(null));
            Assert.Empty(vm.Error); vm.StopObservingStore();
        });
    }

    [Fact]
    public async Task InvalidPairOriginOrBlankCodeNeverCallsHttp()
    {
        using var f = new Lane(); var vm = f.Dispatcher.Invoke(() => new SettingsViewModel(f.Store));
        f.On(() => { vm.ServerUrl = "https://fake.invalid/path"; vm.PairingCode = "ABCDEFGH"; });
        await f.Execute(() => vm.PairCommand.ExecuteAsync(null));
        Assert.Contains("origin", vm.Error);
        f.On(() => { vm.ServerUrl = "https://fake.invalid"; vm.PairingCode = " \t "; });
        await f.Execute(() => vm.PairCommand.ExecuteAsync(null));
        Assert.Contains("pairing code", vm.Error); Assert.Equal(0, f.Requests); Assert.False(f.Store.IsPaired);
    }
}
}
