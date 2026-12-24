using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Almanac.App;
using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class MacReviewRegressionTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Day = DateTimeOffset.Parse("2026-11-02T00:00:00-05:00", CultureInfo.InvariantCulture);
    private const string CalendarId = "provider/raw-calendar-id", Human = "  Exact indeterminate result error.  ";
    private static MacCalendarEvent Raw() => new()
    {
        Id = "event/raw/id", Occurrence = "2026-11-02T09:03:12.123400-05:00", Title = "Reviewed title",
        RawStart = "2026-11-02T09:03:12.123400-05:00", RawEnd = "2026-11-02T10:07:45.456700-05:00",
        CalendarId = CalendarId, Calendar = "Mac default", Color = "#123456", Editable = true,
        TimeZone = "America/New_York", Notes = "Short notes"
    };
    private static HttpResponseMessage Reply(object body, int status = 200) => new((HttpStatusCode)status)
    { Content = new StringContent(JsonSerializer.Serialize(body, Web), Encoding.UTF8, "application/json") };
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Day.AddDays(-2); }

    private sealed class Fixture : IDisposable
    {
        public readonly string Root = Path.Combine(AppContext.BaseDirectory, "mac-review-tests", Guid.NewGuid().ToString("N"));
        public readonly StoreTestDispatcher Dispatcher = new();
        public readonly ConcurrentQueue<(string Op, JsonElement Body)> Calls = new();
        public readonly HttpClient Http;
        public readonly LocalDataStore Store;
        public List<MacCalendarEvent> Events = [Raw()];
        public MacCalendarEvent? Detail;
        public readonly MacCalendarReminder Reminder = new() { Id = "reminder/raw-id", Title = "Reviewed reminder", List = "Private list", Due = "2026-11-02", DueHasTime = false };
        public bool Completed, Offline, FailReload, Unsupported, Locked;
        public string? WriteAnswer;
        public Func<Task>? BeforeWrite;
        public Func<JsonElement, HttpResponseMessage?>? FindAnswer;
        public IEnumerable<(string Op, JsonElement Body)> Writes => Calls.Where(c => c.Op is "create" or "update" or "delete" or "complete_reminder");
        public string Cache => Path.Combine(Root, "mac-calendars.cache");
        public Fixture()
        {
            Http = new(new LocalDataStoreTests.Handler(async (request, ct) =>
            {
                Assert.Equal("fake.invalid", request.RequestUri!.Host);
                if (Offline) throw new HttpRequestException("Fake Mac offline");
                if (request.RequestUri.AbsolutePath == "/v1/health") return Reply(new { ok = true, serverName = "Fake Mac", features = Unsupported ? Array.Empty<string>() : ["calendar"] });
                if (request.RequestUri.AbsolutePath == "/v1/changes") return Reply(new ChangesResponse([], 0, false));
                Assert.Equal("/v1/calendar", request.RequestUri.AbsolutePath);
                var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
                string op = body.GetProperty("op").GetString()!; Calls.Enqueue((op, body));
                bool write = op is "create" or "update" or "delete" or "complete_reminder";
                if (!write && FailReload) throw new HttpRequestException("Fake read reload unavailable");
                if (write && BeforeWrite is not null) await BeforeWrite();
                if (op == "calendars") return Reply(new { ok = true, @default = "Mac default", calendars = new[] {
                    new { id = CalendarId, title = "Mac default", color = "#123456", account = "Fake", writable = !Locked } } });
                if (op == "find")
                {
                    Assert.Equal(2000, body.GetProperty("limit").GetInt32());
                    if (FindAnswer?.Invoke(body) is { } answer) return answer;
                    return Reply(new { ok = true, events = Events.ToArray(), total = Events.Count, truncated = false });
                }
                if (op == "reminders") return Reply(new { ok = true, reminders = Completed ? Array.Empty<MacCalendarReminder>() : [Reminder], total = Completed ? 0 : 1 });
                if (op == "get") return Reply(new { ok = true, @event = Detail ?? Events.Single() });
                Assert.True(write, "Unexpected operation " + op);
                MacCalendarEvent? changed = null;
                if (op == "complete_reminder")
                {
                    Assert.Equal(Reminder.Id, body.GetProperty("id").GetString());
                    Assert.Equal(Reminder.Title, body.GetProperty("expectTitle").GetString());
                    Completed = true; // Commit before returning an indeterminate response.
                }
                else
                {
                    var previous = Events.Single();
                    if (op != "create")
                    {
                        Assert.Equal((Detail ?? previous).ToReference(), body.GetProperty("event").Deserialize<MacCalendarEventReference>(Web));
                        Assert.Equal((Detail ?? previous).ToExpect(), body.GetProperty("expect").Deserialize<MacCalendarExpect>(Web));
                    }
                    if (op == "delete") { changed = previous; Events.Clear(); }
                    else
                    {
                        var fields = body.GetProperty("fields").Deserialize<MacCalendarFields>(Web)!;
                        changed = previous with {
                            Title = fields.Title ?? previous.Title, Location = fields.Location ?? previous.Location,
                            Notes = fields.Notes ?? previous.Notes, RawStart = fields.Start ?? previous.RawStart,
                            RawEnd = fields.End ?? previous.RawEnd, AllDay = fields.AllDay ?? previous.AllDay,
                            Occurrence = fields.Start ?? previous.Occurrence, CalendarId = fields.Calendar ?? previous.CalendarId
                        };
                        Events = [changed];
                    }
                }
                if (WriteAnswer == "malformed") return new(HttpStatusCode.OK) { Content = new StringContent("{broken") };
                if (WriteAnswer == "wrong_type") return Reply(op == "complete_reminder" ? new { ok = true, completed = "wrong" } : new { ok = true, completed = "wrong", @event = "wrong" });
                if (WriteAnswer == "missing_result") return Reply(new { ok = true });
                if (WriteAnswer is not null) return Reply(new { ok = false, code = WriteAnswer, message = Human }, WriteAnswer == "too_large" ? 413 : WriteAnswer == "server_error" ? 500 : 502);
                return op == "complete_reminder" ? Reply(new { ok = true, completed = Reminder }) :
                    op == "delete" ? Reply(new { ok = true, deleted = changed }) : Reply(new { ok = true, @event = changed });
            }));
            Store = UI(() => new LocalDataStore(false, Root, Http, Dispatcher, new LocalDataStoreTests.FakeProtector(), new Clock(), startScheduler: false));
            UI(() => { Store.ServerUrl = "http://fake.invalid"; Store.SaveSyncToken("synthetic-token"); Store.SetSyncDeviceId("synthetic-device"); Store.IncludeWeekends = true; });
        }
        public T UI<T>(Func<T> action) => Dispatcher.Invoke(action);
        public void UI(Action action) => UI(() => { action(); return true; });
        public Task Load() => Store.SetMacVisibleRangeAsync(Day, Day.AddDays(1), true);
        public CalEvent Item => Store.Events.Single(e => e.IsMacEvent);
        public async Task<EventEditorViewModel> Editor(CalEvent? item)
        {
            var vm = UI(() => new EventEditorViewModel(Store, item, Day.Date.AddHours(12)));
            await UI(vm.InitializeAsync); return vm;
        }
        public MainViewModel Main() => UI(() => new MainViewModel(Store));
        public void Dispose() { Store.Dispose(); Http.Dispose(); Dispatcher.Dispose(); if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }

    [Theory]
    [InlineData("ascii", 1999, false)] [InlineData("ascii", 2000, true)]
    [InlineData("supplementary", 1999, false)] [InlineData("supplementary", 2000, true)]
    [InlineData("combining", 2000, true)]
    public async Task NotesPreviewUsesUnicodeScalarsAndCannotReplaceUnseenTail(string kind, int count, bool truncated)
    {
        using var f = new Fixture();
        string unit = kind == "supplementary" ? "😀" : kind == "combining" ? "e\u0301" : "n";
        string notes = string.Concat(Enumerable.Repeat(unit, count));
        string storedNotes = truncated ? notes + "UNSEEN ORIGINAL TAIL" : notes;
        f.Events = [Raw() with { Notes = storedNotes }]; f.Detail = Raw() with { Notes = notes };
        await f.Load(); var editor = await f.Editor(f.Item);
        Assert.Equal(truncated, editor.MacNotesMayBeTruncated); Assert.Equal(truncated, editor.NotesReadOnly);
        if (truncated) Assert.Contains("protect unseen content", editor.NotesNotice); else Assert.Empty(editor.NotesNotice);
        editor.Title = "Title only"; Assert.True(await f.UI(editor.SaveAsync));
        Assert.False(f.Writes.Last().Body.GetProperty("fields").TryGetProperty("notes", out _));
        editor = await f.Editor(f.Item); editor.Notes += " replacement";
        Assert.True(await f.UI(editor.SaveAsync));
        var fields = f.Writes.Last().Body.GetProperty("fields");
        if (truncated) { Assert.False(fields.TryGetProperty("notes", out _)); Assert.Equal(storedNotes, f.Events.Single().Notes); }
        else Assert.Equal(notes + " replacement", fields.GetProperty("notes").GetString());
    }

    [Theory]
    [InlineData(false, "malformed")] [InlineData(true, "malformed")]
    [InlineData(false, "wrong_type")] [InlineData(true, "wrong_type")]
    [InlineData(false, "missing_result")] [InlineData(true, "missing_result")]
    [InlineData(false, "no_result")] [InlineData(true, "no_result")]
    [InlineData(false, "bad_result")] [InlineData(true, "bad_result")]
    [InlineData(false, "http_error")] [InlineData(true, "http_error")]
    [InlineData(false, "too_large")] [InlineData(true, "too_large")]
    [InlineData(false, "server_error")] [InlineData(true, "server_error")]
    public async Task CommittedButIndeterminateAnswersRequireSuccessfulReadAndNeverRetryWrites(bool reminder, string answer)
    {
        using var f = new Fixture(); await f.Load();
        var item = f.Store.Reminders.Single(r => r.IsMacReminder);
        f.WriteAnswer = answer; f.FailReload = true;
        Task<MacEditResult> Write() => reminder ? f.Store.CompleteMacReminderAsync(item) : f.Store.CreateMacEventAsync(new() { Title = "Committed create", Calendar = CalendarId });
        var result = await Write();
        Assert.False(result.Success); Assert.Contains(LocalDataStore.MacUncertainMessage, result.Message);
        if (answer is "no_result" or "bad_result" or "http_error" or "too_large" or "server_error") Assert.Contains(Human, result.Message);
        else if (answer != "missing_result") Assert.Contains("invalid calendar response", result.Message);
        Assert.False(f.Store.MacOnline); Assert.False(f.Store.CanCreateMac); Assert.False(f.Store.CanCompleteMacReminder(item));
        Assert.False((await Write()).Success); Assert.Single(f.Writes);
        Assert.True(reminder ? f.Completed : f.Events.Single().Title == "Committed create");
        f.FailReload = false; await f.Store.RefreshMacCalendarsAsync();
        Assert.True(f.Store.MacOnline); Assert.True(f.Store.CanCreateMac); Assert.Single(f.Writes);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task RepeatedHourTitleOrNotesOnlyEditValidatesOriginalInstantsAndSendsExactRawExpect(bool notes)
    {
        using var f = new Fixture();
        var raw = Raw() with { RawStart = "2026-11-01T01:45:00-04:00", RawEnd = "2026-11-01T01:15:00-05:00", Occurrence = "2026-11-01T01:45:00-04:00" };
        f.Events = [raw]; await f.Load(); var editor = await f.Editor(f.Item);
        if (notes) editor.Notes = "Change notes"; else editor.Title = "Change title";
        Assert.True(await f.UI(editor.SaveAsync), editor.Error);
        var body = Assert.Single(f.Writes).Body;
        Assert.Equal(raw.ToReference(), body.GetProperty("event").Deserialize<MacCalendarEventReference>(Web));
        Assert.Equal(raw.ToExpect(), body.GetProperty("expect").Deserialize<MacCalendarExpect>(Web));
        Assert.Equal(raw.RawStart, body.GetProperty("fields").GetProperty("start").GetString());
        Assert.Equal(raw.RawEnd, body.GetProperty("fields").GetProperty("end").GetString());
    }

    [Fact]
    public async Task Gateway413SplitsDeduplicatesAndPublishesOnlyCompleteAnswers()
    {
        using var f = new Fixture(); var second = Raw() with { Id = "second/raw", Occurrence = "2026-11-03T09:00:00-05:00" };
        int finds = 0;
        f.FindAnswer = body => ++finds == 1 ? Reply(new { ok = false, code = "too_large", message = Human }, 413) :
            Reply(new { ok = true, events = new[] { Raw(), second }, total = 2, truncated = false });
        await f.Load(); Assert.True(f.Store.MacOnline); Assert.Equal(3, finds);
        Assert.Equal(2, f.Store.Events.Count(e => e.IsMacEvent));
        var saved = File.ReadAllBytes(f.Cache); var reviewed = f.Store.Events.Where(e => e.IsMacEvent).ToArray();
        finds = 0;
        f.FindAnswer = _ => { ++finds; return Reply(new { ok = false, code = "too_large", message = Human }, 413); };
        await f.Store.RefreshMacCalendarsAsync();
        Assert.False(f.Store.MacOnline); Assert.Contains("loaded completely", f.Store.MacStatus);
        Assert.InRange(finds, 2, 25); Assert.Equal(reviewed, f.Store.Events.Where(e => e.IsMacEvent));
        Assert.Equal(saved, File.ReadAllBytes(f.Cache)); Assert.Empty(f.Writes);
    }

    [Theory]
    [InlineData("2026-03-08", 1, 2)] [InlineData("2026-03-07", 3, 4)]
    [InlineData("2026-03-10", 1, -2)] [InlineData("2026-03-12", 3, -5)]
    [InlineData("2026-11-01", 1, 2)] [InlineData("2026-10-31", 3, 4)]
    [InlineData("2026-11-03", 1, -2)] [InlineData("2026-11-05", 3, -5)]
    public async Task AllDayMonthMovePreservesCalendarDateDeltaAndExclusiveEndAcrossBothDstBoundaries(string date, int length, int delta)
    {
        using var f = new Fixture(); var day = DateTime.Parse(date, CultureInfo.InvariantCulture);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var start = EventTimeZone.FromWall(day, zone); var end = EventTimeZone.FromWall(day.AddDays(length), zone);
        var raw = Raw() with { AllDay = true, TimeZone = null, RawStart = start.ToString("O"), RawEnd = end.ToString("O"), Occurrence = start.ToString("O") };
        f.Events = [raw]; await f.Load(); var item = f.Item;
        // Model the real PC-local all-day projection in Eastern even if the test host uses another zone.
        f.UI(() => { item.Start = start; item.End = end; });
        using var main = f.Main(); Assert.True(await f.UI(() => main.MoveOrResizeAsync(item, 0, delta, false)));
        var fields = Assert.Single(f.Writes).Body.GetProperty("fields");
        Assert.Equal(day.AddDays(delta).ToString("yyyy-MM-dd"), fields.GetProperty("start").GetString());
        Assert.Equal(day.AddDays(length + delta).ToString("yyyy-MM-dd"), fields.GetProperty("end").GetString());
        Assert.Equal(start, item.Start); Assert.Equal(end, item.End);
    }

    [Fact]
    public async Task SameDateMonthDropDoesNotPromptOrCallMac()
    {
        using var f = new Fixture(); f.Events = [Raw() with { AllDay = true, Recurring = true }]; await f.Load();
        using var main = f.Main(); main.MacScopeRequested = _ => throw new InvalidOperationException("No-op must not prompt");
        int calls = f.Calls.Count;
        Assert.True(await f.UI(() => main.MoveOrResizeAsync(f.Item, 0, 0, false)));
        Assert.Equal(calls, f.Calls.Count); Assert.Empty(f.Writes);
    }

    [Theory]
    [InlineData("new")] [InlineData("same-after-escape")] [InlineData("zone")]
    public async Task QuickAddPreservesNewerDraftRevisionAndRefusesOverlappingSubmission(string change)
    {
        using var f = new Fixture(); await f.Load(); using var main = f.Main();
        var entered = Signal(); var release = Signal(); f.BeforeWrite = async () => { entered.TrySetResult(); await release.Task; };
        const string submitted = "Lunch tomorrow at noon";
        f.UI(() => main.QuickText = submitted);
        var pending = f.UI(() => main.AddQuickCommand.ExecuteAsync(null)); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(main.AddQuickCommand.CanExecute(null));
        f.UI(() => {
            if (change == "new") main.QuickText = "Different draft tomorrow at 3pm";
            else if (change == "same-after-escape") { main.QuickText = ""; main.QuickText = submitted; }
            else main.QuickZone = main.QuickZoneChoices.First(z => z.Id != main.QuickZone?.Id);
        });
        var expected = main.QuickText;
        await f.UI(main.AddQuickAsync); await f.UI(() => main.AddQuickCommand.ExecuteAsync(null));
        Assert.Single(f.Writes); release.SetResult(); await pending; await main.MacRefreshTask;
        Assert.Equal(expected, main.QuickText); Assert.Contains("Added", main.Message); Assert.Single(f.Writes);
    }

    [Theory]
    [InlineData("unsupported", true)] [InlineData("unknown", false)] [InlineData("supported-offline", false)]
    public async Task OnlyProvenUnsupportedServerRestoresLocalAvailabilityAndStillExcludesLocalBusy(string state, bool success)
    {
        using var f = new Fixture();
        if (state == "unsupported") { f.Unsupported = true; await f.Load(); Assert.False(f.Store.MacSupported); }
        else if (state == "supported-offline") { await f.Load(); f.Offline = true; await f.Store.RefreshMacCalendarsAsync(); Assert.True(f.Store.MacSupported); }
        else Assert.Null(f.Store.MacSupported);
        var busy = new CalEvent { Title = "Local busy", CalendarID = "personal", Start = CalendarMath.Local(Day.Date.AddHours(9)), End = CalendarMath.Local(Day.Date.AddHours(12)) };
        f.UI(() => f.Store.Events.Add(busy)); int calls = f.Calls.Count;
        var result = await f.Store.FindAvailableTimesAsync(Day.Date, 1, 30);
        Assert.Equal(success, result.Success); Assert.Equal(calls, f.Calls.Count);
        if (success) { Assert.NotEmpty(result.Times); Assert.Contains("local calendars only", result.Message); Assert.All(result.Times, t => Assert.False(t.Start < busy.End && t.End > busy.Start)); }
        else { Assert.Empty(result.Times); Assert.Contains("Mac availability unavailable", result.Message); }
        var search = await f.Store.SearchMacAsync("needle");
        if (success) Assert.Empty(search.Message); else Assert.Contains("unavailable", search.Message);
    }

    [Theory]
    [InlineData("  spaced title  ")] [InlineData("long")]
    public async Task UnchangedTitleIsOmittedExactlyEvenWhenSpacedOrBeyondApiLimit(string title)
    {
        using var f = new Fixture(); if (title == "long") title = "  " + new string('t', 501) + "  ";
        f.Events = [Raw() with { Title = title }]; await f.Load(); var editor = await f.Editor(f.Item); editor.Location = "New location";
        Assert.True(await f.UI(editor.SaveAsync), editor.Error);
        Assert.False(Assert.Single(f.Writes).Body.GetProperty("fields").TryGetProperty("title", out _));
        Assert.Equal(title, f.Events.Single().Title);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task NewAndChangedTitlesValidateUnicodeCharacterLimitWithoutTruncation(bool create)
    {
        using var f = new Fixture(); await f.Load(); var editor = await f.Editor(create ? null : f.Item);
        editor.Title = string.Concat(Enumerable.Repeat("😀", 501));
        Assert.False(await f.UI(editor.SaveAsync)); Assert.Contains("500", editor.Error); Assert.Empty(f.Writes);
        editor.Title = string.Concat(Enumerable.Repeat("e\u0301", 500));
        Assert.True(await f.UI(editor.SaveAsync));
        Assert.Equal(editor.Title, Assert.Single(f.Writes).Body.GetProperty("fields").GetProperty("title").GetString());
    }

    [Theory]
    [InlineData("saved")] [InlineData("unspecified")] [InlineData("unavailable")]
    public async Task TemplatesUseRawMacCalendarOrInitializedDefaultAndNeverFallbackForUnavailableExplicitProvider(string mode)
    {
        using var f = new Fixture(); await f.Load();
        var template = EventTemplate.From(f.Item, f.Store.CalendarKey(f.Item.CalendarID));
        Assert.Equal(CalendarId, template.CalendarKey);
        if (mode == "unspecified") template.CalendarKey = null;
        if (mode == "unavailable") template.CalendarKey = "missing-provider/raw-id";
        var draft = template.Draft(Day, false, Day.AddDays(-1), f.Store.Calendars);
        var editor = await f.Editor(null); Assert.Equal(CalendarId, editor.Calendar!.Id);
        f.UI(() => editor.ApplyTemplate(draft));
        if (mode == "unavailable") { Assert.Null(editor.Calendar); Assert.False(editor.CanSave); Assert.False(await f.UI(editor.SaveAsync)); Assert.Empty(f.Writes); }
        else { Assert.Equal(CalendarId, editor.Calendar!.Id); Assert.True(await f.UI(editor.SaveAsync)); Assert.Equal(CalendarId, Assert.Single(f.Writes).Body.GetProperty("fields").GetProperty("calendar").GetString()); }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ReadOnlyOrOfflineDetailsCanOpenViewEditorWithActualCalendarAndNoSave(bool offline)
    {
        using var f = new Fixture(); f.Locked = !offline;
        f.Events = [Raw() with { Editable = offline, Notes = "Selectable provider info" }]; await f.Load(); var original = f.Item;
        if (offline) { f.Offline = true; await f.Store.RefreshMacCalendarsAsync(); }
        var detail = f.UI(() => new EventDetailViewModel(f.Store, original));
        Assert.True(detail.CanOpenEditor); Assert.Equal("View", detail.EditorActionLabel); Assert.False(detail.CanEdit);
        var editor = await f.Editor(original);
        Assert.Equal(CalendarId, editor.Calendar!.Id); Assert.True(editor.IsEditorReadOnly); Assert.True(editor.NotesReadOnly);
        Assert.False(editor.CanEditFields); Assert.False(editor.CanEditTimedFields); Assert.False(editor.CanChooseScope); Assert.False(editor.CanChangeRepeat); Assert.False(editor.CanSave);
        Assert.Equal("Selectable provider info", editor.Notes);
        if (offline) Assert.Contains("isn't reachable", editor.AccessExplanation); else Assert.Equal("Change this in its own app (for example Outlook).", editor.AccessExplanation);
        int calls = f.Calls.Count; editor.Title = "Even a programmatic edit cannot write";
        Assert.False(await f.UI(editor.SaveAsync)); Assert.Equal(calls, f.Calls.Count); Assert.Empty(f.Writes);
    }

    [Theory]
    [InlineData("occurrence")] [InlineData("title")] [InlineData("start")] [InlineData("end")]
    public async Task ExactAssociationRejectsMismatchedOccurrenceOrExpectBeforeAnyRequest(string mismatch)
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item; var raw = f.Store.GetMacSnapshot(item)!;
        var wrong = mismatch switch { "occurrence" => raw with { Occurrence = "2026-11-09T09:03:12.123400-05:00" },
            "title" => raw with { Title = "Other review" }, "start" => raw with { RawStart = "2026-11-02T09:03:12.1234000-05:00" },
            _ => raw with { RawEnd = "2026-11-02T10:07:45.4567000-05:00" } };
        int calls = f.Calls.Count;
        Assert.False((await f.Store.UpdateMacEventAsync(item, wrong, new() { Location = "No" })).Success);
        Assert.False((await f.Store.DeleteMacEventAsync(item, wrong)).Success); Assert.Equal(calls, f.Calls.Count);
    }

    [Fact]
    public async Task LegitimateDetailGetMayAdvanceOccurrenceAndExpectOnlyThroughVisibleReviewAssociation()
    {
        using var f = new Fixture(); await f.Load(); var original = f.Item;
        f.Detail = Raw() with { Occurrence = "2026-11-03T09:03:12.123400-05:00", RawStart = "2026-11-03T09:03:12.123400-05:00", RawEnd = "2026-11-03T10:07:45.456700-05:00", Title = "Moved on Mac" };
        var editor = await f.Editor(original); Assert.Equal("Moved on Mac", editor.Title); editor.Location = "Legitimate reviewed edit";
        Assert.True(await f.UI(editor.SaveAsync), editor.Error);
        var body = Assert.Single(f.Writes).Body;
        Assert.Equal(f.Detail.ToReference(), body.GetProperty("event").Deserialize<MacCalendarEventReference>(Web));
        Assert.Equal(f.Detail.ToExpect(), body.GetProperty("expect").Deserialize<MacCalendarExpect>(Web));
        Assert.Equal(Raw().ToExpect(), f.Store.GetMacSnapshot(original)!.ToExpect());
    }

    [Fact]
    public async Task OfflineSummaryCannotBecomeWritableWithoutSuccessfulDetailReadAndWrongEventGetIsRefused()
    {
        using var f = new Fixture(); await f.Load(); var original = f.Item;
        f.Offline = true; await f.Store.RefreshMacCalendarsAsync();
        var editor = await f.Editor(original); Assert.False(editor.CanSave);
        f.Offline = false; await f.Store.RefreshMacCalendarsAsync();
        Assert.True(f.Store.MacOnline); Assert.False(editor.CanSave); Assert.True(editor.IsEditorReadOnly);
        f.Detail = Raw() with { Id = "different-event-id" };
        var wrong = await f.Editor(f.Item); Assert.False(wrong.CanSave); Assert.Contains("different event", wrong.Error);
        Assert.False(await f.UI(wrong.SaveAsync)); Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task Gateway413RequestBudgetStopsWithoutPublishingPartialChildren()
    {
        using var f = new Fixture(); await f.Load(); var saved = File.ReadAllBytes(f.Cache); var original = f.Item;
        int calls = 0;
        f.FindAnswer = body =>
        {
            calls++;
            var start = DateTimeOffset.Parse(body.GetProperty("start").GetString()!, CultureInfo.InvariantCulture);
            var end = DateTimeOffset.Parse(body.GetProperty("end").GetString()!, CultureInfo.InvariantCulture);
            return end - start > TimeSpan.FromMinutes(10)
                ? Reply(new { ok = false, code = "too_large", message = Human }, 413)
                : Reply(new { ok = true, events = new[] { Raw() with { Id = "unpublished-child" } }, total = 1, truncated = false });
        };
        await f.Store.RefreshMacCalendarsAsync();
        Assert.Equal(4095, calls); Assert.False(f.Store.MacOnline); Assert.Contains("too dense", f.Store.MacStatus);
        Assert.Same(original, f.Item); Assert.Equal(saved, File.ReadAllBytes(f.Cache));
    }

    [Theory]
    [InlineData("weekdays")] [InlineData("biweekly")] [InlineData("Weekly")]
    [InlineData("")] [InlineData("none")] [InlineData("unknown")] [InlineData("999")]
    public async Task ContractStoreRejectsUnsupportedCreateRecurrenceBeforeAnyRequest(string recurrence)
    {
        using var f = new Fixture(); await f.Load(); int calls = f.Calls.Count;
        var before = f.Events.ToArray();
        var result = await f.Store.CreateMacEventAsync(new() { Title = "Retain this draft", Calendar = CalendarId, Recurrence = recurrence });
        Assert.False(result.Success); Assert.Equal(LocalDataStore.MacCreateRecurrenceMessage, result.Message);
        Assert.Equal(calls, f.Calls.Count); Assert.Empty(f.Writes); Assert.Equal(before, f.Events);
        Assert.True(f.Store.CanCreateMac); Assert.Empty(f.Store.Travel);
    }

    [Theory]
    [InlineData(Recurrence.Weekdays)] [InlineData(Recurrence.Biweekly)] [InlineData((Recurrence)999)]
    public async Task ContractEditorRetainsUnsupportedRepeatAndDraftWithoutAnyWrite(Recurrence repeat)
    {
        using var f = new Fixture(); await f.Load(); var editor = await f.Editor(null);
        editor.Calendar = editor.Calendars.First(c => c.SourceID != "mac");
        editor.Title = "Keep my input"; editor.Notes = "Keep my notes"; editor.Repeat = repeat;
        editor.Calendar = editor.Calendars.Single(c => c.Id == CalendarId);
        int calls = f.Calls.Count;
        Assert.False(await f.UI(editor.SaveAsync)); Assert.Equal(LocalDataStore.MacCreateRecurrenceMessage, editor.Error);
        Assert.Equal("Keep my input", editor.Title); Assert.Equal("Keep my notes", editor.Notes);
        Assert.Equal(repeat, editor.Repeat); Assert.Equal(CalendarId, editor.Calendar!.Id); Assert.Null(editor.SavedEvent);
        Assert.Equal(calls, f.Calls.Count); Assert.Empty(f.Writes); Assert.Empty(f.Store.Events.Where(e => !e.IsMacEvent));
    }

    [Fact]
    public async Task ContractQuickAddRetainsUnsupportedWeekdaysInputAndDoesNotWriteOrDemote()
    {
        using var f = new Fixture(); await f.Load(); using var main = f.Main(); await main.MacRefreshTask;
        const string text = "Focus tomorrow at noon every weekday";
        f.UI(() => main.QuickText = text); Assert.Contains("Repeats Weekdays", main.Preview);
        int calls = f.Calls.Count;
        await f.UI(() => main.AddQuickCommand.ExecuteAsync(null));
        Assert.Equal(text, main.QuickText); Assert.Equal(LocalDataStore.MacCreateRecurrenceMessage, main.ErrorMessage);
        Assert.Equal(calls, f.Calls.Count); Assert.Empty(f.Writes); Assert.DoesNotContain("Added", main.Message);
        Assert.Empty(f.Store.Events.Where(e => !e.IsMacEvent)); Assert.Empty(f.Store.Travel);
    }

    [Theory]
    [InlineData("editor", Recurrence.None, null)] [InlineData("editor", Recurrence.Daily, "daily")]
    [InlineData("editor", Recurrence.Weekly, "weekly")] [InlineData("editor", Recurrence.Monthly, "monthly")]
    [InlineData("editor", Recurrence.Yearly, "yearly")]
    [InlineData("quick", Recurrence.None, null)] [InlineData("quick", Recurrence.Daily, "daily")]
    [InlineData("quick", Recurrence.Weekly, "weekly")] [InlineData("quick", Recurrence.Monthly, "monthly")]
    [InlineData("quick", Recurrence.Yearly, "yearly")]
    public async Task ContractSupportedMacCreateRecurrenceSerializesExactly(string surface, Recurrence repeat, string? wire)
    {
        using var f = new Fixture(); await f.Load();
        if (surface == "editor")
        {
            var editor = await f.Editor(null); editor.Title = "Supported repeat"; editor.Repeat = repeat;
            Assert.Contains(repeat, editor.RepeatChoices); Assert.True(await f.UI(editor.SaveAsync), editor.Error);
        }
        else
        {
            using var main = f.Main(); await main.MacRefreshTask;
            f.UI(() => main.QuickText = "Supported repeat tomorrow at noon" + (wire is null ? "" : " " + wire));
            await f.UI(() => main.AddQuickCommand.ExecuteAsync(null)); await main.MacRefreshTask;
            Assert.Empty(main.QuickText); Assert.Contains("Added", main.Message);
        }
        var write = Assert.Single(f.Writes); Assert.Equal("create", write.Op);
        var fields = write.Body.GetProperty("fields"); Assert.Equal(CalendarId, fields.GetProperty("calendar").GetString());
        if (wire is null) Assert.False(fields.TryGetProperty("recurrence", out _));
        else Assert.Equal(wire, fields.GetProperty("recurrence").GetString());
        Assert.Empty(f.Store.Events.Where(e => !e.IsMacEvent)); Assert.Empty(f.Store.Travel);
    }

    [Theory]
    [InlineData(Recurrence.Weekdays, false)] [InlineData(Recurrence.Weekdays, true)]
    [InlineData(Recurrence.Biweekly, false)] [InlineData(Recurrence.Biweekly, true)]
    public async Task ContractLocalEditorKeepsAllRepeatChoicesAndExtensionRecurrence(Recurrence repeat, bool existing)
    {
        using var f = new Fixture(); await f.Load();
        var original = new CalEvent { Title = "Local original", CalendarID = "personal", Start = Day, End = Day.AddHours(1), Recurrence = repeat, IsRecurring = true };
        if (existing) f.UI(() => f.Store.Events.Add(original));
        var editor = await f.Editor(existing ? original : null);
        editor.Calendar = editor.Calendars.Single(c => c.Id == "personal"); editor.Title = "Local repeat"; editor.Repeat = repeat;
        Assert.Equal(Enum.GetValues<Recurrence>(), editor.RepeatChoices); Assert.True(editor.CanChangeRepeat);
        Assert.True(await f.UI(editor.SaveAsync), editor.Error);
        var saved = Assert.Single(f.Store.Events.Where(e => !e.IsMacEvent));
        Assert.Equal(repeat, saved.Recurrence); Assert.True(saved.IsRecurring); Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task ContractLocalQuickAddStillCreatesWeekdaysRecurrence()
    {
        using var f = new Fixture(); await f.Load(); using var main = f.Main(); await main.MacRefreshTask;
        f.UI(() => main.QuickText = "Local focus tomorrow at noon every weekday #personal");
        await f.UI(() => main.AddQuickCommand.ExecuteAsync(null)); await main.MacRefreshTask;
        Assert.Empty(main.QuickText); Assert.Empty(f.Writes);
        var saved = Assert.Single(f.Store.Events.Where(e => !e.IsMacEvent));
        Assert.Equal("personal", saved.CalendarID); Assert.Equal(Recurrence.Weekdays, saved.Recurrence); Assert.True(saved.IsRecurring);
    }

    [Fact]
    public async Task ContractCalendarSwitchNotifiesRepeatChoicesWithoutSilentlyChangingSelection()
    {
        using var f = new Fixture(); await f.Load(); var editor = await f.Editor(null);
        Recurrence[] supported = [Recurrence.None, Recurrence.Daily, Recurrence.Weekly, Recurrence.Monthly, Recurrence.Yearly];
        Assert.Equal(supported, editor.RepeatChoices);
        var seen = new List<Recurrence[]>();
        editor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(editor.RepeatChoices)) seen.Add(editor.RepeatChoices.ToArray()); };
        editor.Calendar = editor.Calendars.Single(c => c.Id == "personal");
        Assert.Equal(Enum.GetValues<Recurrence>(), editor.RepeatChoices); editor.Repeat = Recurrence.Biweekly;
        editor.Calendar = editor.Calendars.Single(c => c.Id == CalendarId);
        Assert.Equal(supported, editor.RepeatChoices); Assert.Equal(Recurrence.Biweekly, editor.Repeat);
        editor.Calendar = editor.Calendars.Single(c => c.Id == "personal");
        Assert.Equal(Recurrence.Biweekly, editor.Repeat); Assert.True(editor.CanChangeRepeat);
        Assert.Equal(3, seen.Count); Assert.Equal(Enum.GetValues<Recurrence>(), seen[0]);
        Assert.Equal(supported, seen[1]); Assert.Equal(Enum.GetValues<Recurrence>(), seen[2]); Assert.Empty(f.Writes);
    }

    [Fact]
    public async Task ContractExistingMacRepeatRemainsDisabledAndNeverSendsRecurrenceUpdate()
    {
        using var f = new Fixture(); f.Events = [Raw() with { Recurring = true, Recurrence = "weekly" }];
        await f.Load(); var editor = await f.Editor(f.Item);
        Assert.False(editor.CanChangeRepeat); Assert.Equal(Recurrence.Weekly, editor.Repeat);
        editor.Title = "Only title changes"; editor.Repeat = Recurrence.Biweekly; editor.ScopeChoice = "This event";
        Assert.True(await f.UI(editor.SaveAsync), editor.Error);
        var write = Assert.Single(f.Writes); Assert.Equal("update", write.Op);
        Assert.False(write.Body.GetProperty("fields").TryGetProperty("recurrence", out _));
        Assert.Equal("weekly", f.Events.Single().Recurrence);
    }

    [Fact]
    public async Task ContractZoneChangeRefreshesOnlyTimedFieldGateAndPreviewOnce()
    {
        using var f = new Fixture(); await f.Load(); var editor = await f.Editor(null);
        var changed = new List<string?>(); editor.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var next = editor.ZoneChoices.First(z => z.Id != editor.Zone?.Id);
        editor.Zone = next;
        Assert.Equal(new[] { nameof(editor.Zone), nameof(editor.YourTime), nameof(editor.CanEditTimedFields) }, changed);
        Assert.True(editor.CanEditTimedFields); changed.Clear(); editor.Zone = next; Assert.Empty(changed);
        editor.IsAllDay = true; Assert.False(editor.CanEditTimedFields); Assert.Empty(f.Writes);
    }

    [Fact]
    public void CompiledSurfaceSourcesRouteViewAndGateAllEditableControlsAndEnter()
    {
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "Almanac.sln"))) repo = Directory.GetParent(repo)!.FullName;
        string Source(string path) => File.ReadAllText(Path.Combine(repo, "src", "Almanac.App", path));
        var xaml = XDocument.Parse(Source("Views/EventEditorDialog.xaml"));
        XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var boxes = xaml.Descendants(ui + "TextBox").ToArray();
        Assert.All(boxes, b => Assert.True(b.Attribute("IsReadOnly") is not null || b.Attribute("IsEnabled") is not null, b.ToString()));
        Assert.Equal("{Binding NotesReadOnly}", boxes.Single(b => (string?)b.Attribute("Header") == "Notes").Attribute("IsReadOnly")!.Value);
        Assert.All(xaml.Descendants(ui + "ComboBox"), b => Assert.NotNull(b.Attribute("IsEnabled")));
        Assert.All(xaml.Descendants(ui + "CheckBox"), b => Assert.NotNull(b.Attribute("IsEnabled")));
        Assert.All(xaml.Descendants(ui + "DatePicker"), b => Assert.Equal("{Binding CanEditFields}", b.Attribute("IsEnabled")!.Value));
        Assert.Contains("{Binding AccessExplanation}", Source("Views/EventEditorDialog.xaml"));
        Assert.Contains("IsTextSelectionEnabled=\"True\"", Source("Views/EventEditorDialog.xaml"));
        Assert.Contains("CanOpenEditor", Source("Views/EventDetailFlyout.xaml")); Assert.Contains("EditorActionLabel", Source("Views/EventDetailFlyout.xaml"));
        Assert.Contains("if (!ViewModel.CanOpenEditor) return", Source("Views/EventDetailFlyout.xaml.cs"));
        Assert.Contains("EditRequested?.Invoke(this, ViewModel.Item)", Source("Views/EventDetailFlyout.xaml.cs"));
        Assert.Contains("flyout.EditRequested += (_, original) => OpenEditor", Source("MainWindow.xaml.cs"));
        Assert.Contains("await dialog.InitializeAsync()", Source("MainWindow.xaml.cs"));
        Assert.Contains("!ViewModel.CanSave", Source("Views/EventEditorDialog.xaml.cs"));
        Assert.Contains("ViewModel.RefreshMacAccess()", Source("Views/EventEditorDialog.xaml.cs"));
        Assert.Contains("AddQuickCommand.CanExecute(null) == true", Source("Views/QuickAddBar.xaml.cs"));
        Assert.Contains("await model.MoveOrResizeAsync", Source("Views/MonthView.xaml.cs"));
    }
}
