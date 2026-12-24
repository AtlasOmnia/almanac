using Almanac.App.ViewModels;
using Almanac.Core;
using Almanac.Core.Tests;

namespace Almanac.App.Tests;

/// <summary>Repeating events through the real store and view models, including restart and failed saves.</summary>
public sealed class SeriesTests : IDisposable
{
    private static readonly DateTime First = DateTime.Today.AddDays(1).AddHours(9);
    private readonly LocalDataStoreTests.Fixture _fixture = new();
    private readonly HttpClient _http = new(new LocalDataStoreTests.Handler((_, _) => throw new Exception("Unexpected HTTP")));
    private LocalDataStore _store;
    public SeriesTests() => _store = _fixture.Create(_http);
    public void Dispose() { _store.Dispose(); _http.Dispose(); _fixture.Dispose(); }
    private T On<T>(Func<T> action) => _fixture.Dispatcher.Invoke(action);

    private MainViewModel Seed(MacCalendarScope? scope = null, Recurrence repeat = Recurrence.Daily)
    {
        _store.Events.Add(new CalEvent { ItemID = "daily", Title = "Standup", CalendarID = "personal", TimeZoneID = EventTimeZone.LocalId,
            Start = CalendarMath.Local(First), End = CalendarMath.Local(First.AddMinutes(30)), Recurrence = repeat, IsRecurring = true, AlarmMinutes = [10] });
        _store.Travel["daily"] = new() { Mode = TravelMode.Fixed, FixedMinutes = 25 };
        _store.Save();
        return new MainViewModel(_store) { MacScopeRequested = _ => Task.FromResult(scope) };
    }
    private static CalEvent On(MainViewModel model, int day) => model.EventsOn(First.Date.AddDays(day)).Single();
    private static string Shape(MainViewModel model, int days = 6) => string.Concat(Enumerable.Range(0, days).Select(d => model.EventsOn(First.Date.AddDays(d)).Count));
    private void Restart() { _store.Dispose(); _store = _fixture.Create(_http); }

    [Fact]
    public async Task QuickAddedRepeatShowsOnEveryDateAfterRestart()
    {
        var quick = On(() => new MainViewModel(_store) { QuickText = "Standup every day 9am alert 10 min" });
        await On(quick.AddQuickAsync);
        Assert.False(quick.HasError, quick.ErrorMessage);
        quick.Dispose();
        Restart();
        On(() =>
        {
            using var model = new MainViewModel(_store);
            Assert.Single(_store.Events);
            var day = _store.Events[0].Start.LocalDateTime.Date;
            Assert.All(Enumerable.Range(0, 400), d => Assert.Single(model.EventsOn(day.AddDays(d))));
            Assert.Empty(model.EventsOn(day.AddDays(-1)));
            Assert.Equal([10], model.EventsOn(day.AddDays(3)).Single().AlarmMinutes);
            return true;
        });
    }

    [Theory]
    [InlineData(2, MacCalendarScope.Occurrence, "110111")]
    [InlineData(2, MacCalendarScope.Future, "110000")]
    [InlineData(0, MacCalendarScope.Occurrence, "011111")]
    [InlineData(0, MacCalendarScope.Future, "000000")]
    public void DeleteAffectsOnlyTheChosenDates(int day, MacCalendarScope scope, string expected)
    {
        On(() => { using var model = Seed(); Assert.True(model.DeleteOccurrence(On(model, day), scope)); Assert.Equal(expected, Shape(model)); return true; });
        Restart();
        On(() =>
        {
            using var model = new MainViewModel(_store);
            Assert.Equal(expected, Shape(model));
            Assert.Equal(expected != "000000", _store.Travel.ContainsKey("daily"));
            Assert.Equal(expected == "000000" ? 0 : 1, _store.Events.Count);
            return true;
        });
    }

    [Theory]
    [InlineData(MacCalendarScope.Occurrence)]
    [InlineData(MacCalendarScope.Future)]
    public async Task DraggingMovesOnlyTheChosenDates(MacCalendarScope scope)
    {
        var model = On(() => Seed(scope));
        Assert.True(await On(() => model.MoveOrResizeAsync(On(model, 2), 60, 0, false)));
        Restart();
        On(() =>
        {
            using var after = new MainViewModel(_store);
            Assert.Equal("111111", Shape(after));
            int[] hours = Enumerable.Range(0, 6).Select(d => On(after, d).Start.LocalDateTime.Hour).ToArray();
            Assert.Equal(scope == MacCalendarScope.Future ? [9, 9, 10, 10, 10, 10] : [9, 9, 10, 9, 9, 9], hours);
            var moved = On(after, 2);
            Assert.NotEqual("daily", moved.ItemID);
            Assert.Equal(25, after.TravelMinutes(moved));
            Assert.Equal(scope == MacCalendarScope.Future, moved.IsRecurring);
            return true;
        });
        model.Dispose();
    }

    [Fact]
    public async Task CancelledScopeAndFailedSaveChangeNothing()
    {
        var model = On(() => Seed(null));
        Assert.False(await On(() => model.MoveOrResizeAsync(On(model, 2), 60, 0, false)));
        On(() =>
        {
            Assert.Equal("111111", Shape(model));
            var path = Path.Combine(_fixture.Root, "store.json");
            File.Delete(path); File.Delete(path + ".bak"); Directory.CreateDirectory(path);
            var before = _store.Events.Single();
            Assert.False(model.DeleteOccurrence(On(model, 2), MacCalendarScope.Future));
            Assert.Same(before, _store.Events.Single());
            var editor = new EventEditorViewModel(_store, On(model, 2), First, MacCalendarScope.Occurrence) { Title = "Changed" };
            Assert.False(editor.TrySave());
            Assert.Same(before, _store.Events.Single());
            Assert.True(_store.Travel.ContainsKey("daily"));
            Assert.Equal("111111", Shape(model));
            return true;
        });
        model.Dispose();
    }

    [Theory]
    [InlineData(MacCalendarScope.Occurrence, 2, "Standup,Standup,Changed,Standup")]
    [InlineData(MacCalendarScope.Future, 2, "Standup,Standup,Changed,Changed")]
    [InlineData(MacCalendarScope.Future, 0, "Changed,Changed,Changed,Changed")]
    public async Task EditingChangesOnlyTheChosenDates(MacCalendarScope scope, int day, string expected)
    {
        var model = On(() => Seed());
        var editor = On(() => new EventEditorViewModel(_store, On(model, day), First, scope));
        await On(editor.InitializeAsync);
        On(() =>
        {
            Assert.Equal("personal", editor.Calendar!.Id);
            Assert.Equal(First.Date.AddDays(day), editor.StartDate.Date);
            Assert.Equal(scope == MacCalendarScope.Occurrence, !editor.CanChangeRepeat);
            Assert.Equal(TravelMode.Fixed, editor.TravelMode);
            // Editing the whole series keeps its identity, and with it its attachments.
            Assert.Equal(day == 0, editor.AttachmentKey == "daily");
            Assert.Equal(day == 0 ? null : "daily", editor.CopyAttachmentsFrom);
            editor.Title = "Changed";
            Assert.True(editor.TrySave(), editor.Error);
            Assert.Equal(editor.AttachmentKey, editor.SavedEvent!.SyncKey);
            Assert.Equal(expected, string.Join(',', Enumerable.Range(0, 4).Select(d => On(model, d).Title)));
            Assert.Equal(day == 0 ? 1 : 2, _store.Events.Count);
            return true;
        });
        model.Dispose();
    }

    [Fact]
    public void RemovedDatesAndEndFollowASeriesMovedToAnotherDay()
    {
        On(() =>
        {
            using var model = Seed(repeat: Recurrence.Weekly);
            Assert.True(model.DeleteOccurrence(On(model, 28), MacCalendarScope.Future));
            Assert.True(model.DeleteOccurrence(On(model, 14), MacCalendarScope.Occurrence));
            var item = On(model, 7);
            Assert.NotNull(_store.ReplaceOccurrence(item, MacCalendarScope.Future, item with { Start = item.Start.AddDays(1), End = item.End.AddDays(1) }));
            Assert.Equal([0, 8, 22], Enumerable.Range(0, 60).Where(d => model.EventsOn(First.Date.AddDays(d)).Count > 0));
            return true;
        });
    }

    [Fact]
    public void AStaleOccurrenceCannotOverwriteANewerChange()
    {
        On(() =>
        {
            using var model = Seed();
            var stale = On(model, 2);
            var editor = new EventEditorViewModel(_store, On(model, 3), First, MacCalendarScope.Future) { Title = "Late" };
            Assert.True(model.DeleteOccurrence(On(model, 1), MacCalendarScope.Occurrence));
            Assert.False(model.DeleteOccurrence(stale, MacCalendarScope.Occurrence));
            Assert.False(editor.TrySave());
            Assert.Equal("101111", Shape(model));
            return true;
        });
    }

    [Fact]
    public void SplitCopiesAttachmentsOnce()
    {
        On(() =>
        {
            using (var input = new MemoryStream([1, 2, 3])) _store.Attachments.Add("daily", "agenda.txt", input);
            _store.CopyAttachments("daily", "split"); _store.CopyAttachments("daily", "split");
            Assert.Equal("agenda.txt", _store.Attachments.List("split").Single().FileName);
            Assert.Single(_store.Attachments.List("daily"));
            return true;
        });
    }

    [Fact]
    public async Task RepeatsCountAsBusyAndAppearInSearch()
    {
        var model = On(() => Seed());
        var times = await _store.FindAvailableTimesAsync(First.Date.AddDays(7), 14, 30);
        Assert.NotEmpty(times.Times);
        Assert.DoesNotContain(times.Times, t => t.Start.LocalDateTime.TimeOfDay == TimeSpan.FromHours(9));
        On(() => { model.SelectDate(First.Date.AddYears(5)); Assert.Contains(model.VisibleEvents, e => e.Start.LocalDateTime.Date == First.Date.AddYears(5)); return true; });
        model.Dispose();
    }
}
