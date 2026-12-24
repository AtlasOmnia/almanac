using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Almanac.App;
using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class MacCalendarEditingTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Day = DateTimeOffset.Parse("2026-11-02T00:00:00-05:00", CultureInfo.InvariantCulture);
    private const string CalendarId = "mac-calendar-real-id";
    private const string Human = "  Exact human error from the Mac.  ";
    private static MacCalendarEvent Raw(bool recurring = true, bool editable = true) => new()
    {
        Id = "event/original-id", Occurrence = "2026-11-02T09:03:12.123400-05:00", Title = "Reviewed title",
        RawStart = "2026-11-02T09:03:12.123400-05:00", RawEnd = "2026-11-02T10:07:45.456700-05:00",
        CalendarId = CalendarId, Calendar = "Actual default TITLE", Color = "#123456", Account = "Fake account",
        Editable = editable, Recurring = recurring, Attachments = 2, TimeZone = "America/New_York",
        Notes = "Detail notes", Url = "https://fake.invalid/meeting", Attendees = ["Mac attendee"], AlertMinutes = [5, 10], Recurrence = recurring ? "weekly" : null
    };
    private static HttpResponseMessage Reply(object data, int status = 200) => new((HttpStatusCode)status)
    { Content = new StringContent(JsonSerializer.Serialize(data, Web), Encoding.UTF8, "application/json") };
    private sealed class Protector : ITokenProtector
    {
        public byte[] Protect(byte[] bytes) => bytes.Select(b => (byte)(b ^ 0xC5)).ToArray();
        public byte[] Unprotect(byte[] bytes) => Protect(bytes);
    }
    private sealed class FakeMac
    {
        public MacCalendarEvent? Current = Raw();
        public MacCalendarEvent? Detail;
        public readonly ConcurrentQueue<(string Op, JsonElement Body)> Calls = new();
        public int Failure;
        public bool Offline, Locked, FailReload;
        public Func<Task>? BeforeWrite;
        public IEnumerable<(string Op, JsonElement Body)> Writes => Calls.Where(c => c.Op is "create" or "update" or "delete");
        public HttpClient Client() => new(new LocalDataStoreTests.Handler(async (request, ct) =>
        {
            Assert.Equal("fake.invalid", request.RequestUri!.Host);
            if (Offline) throw new HttpRequestException("Fake offline");
            if (request.RequestUri.AbsolutePath == "/v1/health") return Reply(new { ok = true, protocolVersion = 1, serverTime = 0, serverName = "Fake Mac", features = new[] { "calendar" } });
            if (request.RequestUri.AbsolutePath == "/v1/changes") return Reply(new ChangesResponse([], 0, false));
            Assert.Equal("/v1/calendar", request.RequestUri.AbsolutePath);
            var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            string op = body.GetProperty("op").GetString()!;
            Calls.Enqueue((op, body));
            bool write = op is "create" or "update" or "delete";
            if (write && BeforeWrite is not null) await BeforeWrite();
            if (write && Failure != 0) return Reply(new { ok = false, code = Failure == 409 ? "changed" : "failure", message = Human }, Failure);
            if (!write && FailReload) throw new HttpRequestException("Reload unavailable");
            if (op == "calendars") return Reply(new
            {
                ok = true, @default = "Actual default TITLE", calendars = new[]
                {
                    new { id = CalendarId, title = "Actual default TITLE", writable = !Locked, color = "#123456", account = "Fake account" },
                    new { id = "mac-locked", title = "Read only", writable = false, color = "#654321", account = "Work" }
                }
            });
            if (op == "find") return Reply(new { ok = true, events = Current is null ? Array.Empty<MacCalendarEvent>() : [Current], total = Current is null ? 0 : 1, truncated = false });
            if (op == "reminders") return Reply(new { ok = true, reminders = Array.Empty<MacCalendarReminder>(), total = 0 });
            if (op == "get") return Reply(new { ok = true, @event = Detail ?? Current! });
            Assert.True(write, "No later-stage operations are permitted: " + op);
            if (op != "create")
            {
                var expected = body.GetProperty("expect").Deserialize<MacCalendarExpect>(Web)!;
                if (Current is null || Current.Title != expected.Title ||
                    Math.Abs((Current.Start - DateTimeOffset.Parse(expected.Start, CultureInfo.InvariantCulture)).TotalSeconds) >= 1 ||
                    Math.Abs((Current.End - DateTimeOffset.Parse(expected.End, CultureInfo.InvariantCulture)).TotalSeconds) >= 1)
                    return Reply(new { ok = false, code = "changed", message = Human }, 409);
            }
            if (op == "delete")
            {
                var deleted = Current!; Current = null;
                return Reply(new { ok = true, deleted, scope = body.GetProperty("scope").GetString(), attachmentsKept = 2, attachmentsNote = "Kept on the Mac." });
            }
            var fields = body.GetProperty("fields").Deserialize<MacCalendarFields>(Web)!;
            var before = Current;
            var changed = (Current ?? Raw(false)) with
            {
                Title = fields.Title ?? Current!.Title, CalendarId = fields.Calendar ?? Current!.CalendarId,
                RawStart = fields.Start ?? Current!.RawStart, RawEnd = fields.End ?? Current!.RawEnd,
                Notes = fields.Notes ?? Current!.Notes, Location = fields.Location ?? Current!.Location,
                Url = fields.Url ?? Current!.Url
            };
            if (fields.Start is not null) changed = changed with { Occurrence = fields.Start };
            Current = changed;
            return Reply(new { ok = true, @event = changed, before });
        }));
    }
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "mac-edit-tests", Guid.NewGuid().ToString("N"));
        public readonly StoreTestDispatcher Dispatcher = new();
        public readonly FakeMac Mac = new();
        public readonly HttpClient Http;
        public readonly LocalDataStore Store;
        public Fixture()
        {
            Http = Mac.Client();
            Store = UI(() => new LocalDataStore(false, Root, Http, Dispatcher, new Protector(), startScheduler: false));
            UI(() => { Store.ServerUrl = "http://fake.invalid"; Store.SaveSyncToken("fake-token"); Store.SetSyncDeviceId("fake-device"); });
        }
        public T UI<T>(Func<T> call) => Dispatcher.Invoke(call);
        public void UI(Action call) => UI(() => { call(); return true; });
        public Task Load() => Store.SetMacVisibleRangeAsync(Day, Day.AddDays(7), true);
        public CalEvent Item => Store.Events.Single(e => e.IsMacEvent);
        public async Task<EventEditorViewModel> Editor(CalEvent? item)
        {
            var editor = UI(() => new EventEditorViewModel(Store, item, Day.LocalDateTime.AddHours(12)));
            await UI(editor.InitializeAsync);
            return editor;
        }
        public MainViewModel Main() => UI(() => new MainViewModel(Store));
        public void Dispose() { Store.Dispose(); Http.Dispose(); Dispatcher.Dispose(); if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
    private static void AssertReviewed(JsonElement body, MacCalendarEvent reviewed)
    {
        Assert.Equal(reviewed.ToReference(), body.GetProperty("event").Deserialize<MacCalendarEventReference>(Web));
        Assert.Equal(reviewed.ToExpect(), body.GetProperty("expect").Deserialize<MacCalendarExpect>(Web));
        Assert.DoesNotContain("mac:", body.GetProperty("event").GetRawText());
    }

    [Fact]
    public async Task EditorFetchesDetailOnceThenUsesExactlyTheReviewedRawSnapshotDespiteBackgroundRefresh()
    {
        using var f = new Fixture(); await f.Load(); var original = f.Item;
        f.Mac.Detail = Raw() with { Notes = "Fetched detail", RawStart = "2026-11-02T09:03:12.1234000-05:00", Occurrence = "2026-11-02T09:03:12.1234000-05:00" };
        var reviewed = f.Mac.Detail;
        var editor = await f.Editor(original);
        Assert.Equal("Fetched detail", editor.Notes); Assert.Equal("2 files on your Mac", editor.MacAttachmentText);
        Assert.Contains(f.Mac.Calls, c => c.Op == "get");
        Assert.Null(editor.ScopeChoice); Assert.True(editor.RequiresScope); Assert.True(editor.CanSave);
        editor.Title = "User change";
        Assert.False(await f.UI(editor.SaveAsync)); Assert.Empty(f.Mac.Writes); // scope is never assumed
        editor.ScopeChoice = "This event";
        f.Mac.Current = Raw() with { Title = "Newer background title" }; f.Mac.Detail = null;
        await f.Store.RefreshMacCalendarsAsync();
        Assert.Equal("User change", editor.Title); // background refresh is not a review
        Assert.False(await f.UI(editor.SaveAsync));
        var write = Assert.Single(f.Mac.Writes); AssertReviewed(write.Body, reviewed);
        Assert.Equal("occurrence", write.Body.GetProperty("scope").GetString());
        Assert.StartsWith(LocalDataStore.MacChangedMessage, editor.Error); Assert.Contains(Human, editor.Error);
        Assert.Equal("Newer background title", editor.Title); // latest is visibly shown after conflict
        Assert.Null(editor.ScopeChoice); // latest repeating event requires a new explicit scope
        Assert.Equal(2, f.Mac.Calls.Count(c => c.Op == "get")); // no prewrite get, no mutation retry
    }

    [Theory]
    [InlineData("This event", "occurrence")]
    [InlineData("This and future events", "future")]
    public async Task EditorSuccessSendsRawReferenceAndExpectAndDoesNotPersistMacContentLocally(string choice, string expectedScope)
    {
        using var f = new Fixture(); await f.Load(); var raw = f.Store.GetMacSnapshot(f.Item)!;
        var local = new CalEvent { Title = "Keep local", CalendarID = "personal", Start = Day, End = Day.AddHours(1) };
        f.UI(() => { f.Store.Events.Add(local); f.Store.Travel[local.SyncKey] = new(); f.Store.Save(); });
        var before = File.ReadAllText(Path.Combine(f.Root, "store.json"));
        var editor = await f.Editor(f.Item); editor.Title = "Changed on Mac"; editor.ScopeChoice = choice;
        Assert.True(await f.UI(editor.SaveAsync));
        var sent = Assert.Single(f.Mac.Writes).Body; AssertReviewed(sent, raw);
        Assert.Equal(expectedScope, sent.GetProperty("scope").GetString());
        var fields = sent.GetProperty("fields");
        Assert.Equal(raw.RawStart, fields.GetProperty("start").GetString()); Assert.Equal(raw.RawEnd, fields.GetProperty("end").GetString());
        Assert.False(fields.TryGetProperty("notes", out _)); Assert.False(fields.TryGetProperty("alertMinutes", out _));
        Assert.False(fields.TryGetProperty("attendees", out _)); Assert.False(fields.TryGetProperty("recurrence", out _));
        Assert.Contains(local, f.Store.Events); Assert.Single(f.Store.Travel);
        Assert.Equal(before, File.ReadAllText(Path.Combine(f.Root, "store.json")));
        Assert.Equal("Changed on Mac", f.Item.Title); Assert.NotNull(editor.SavedEvent);
        Assert.Equal(TimeSpan.FromSeconds(100), f.Http.Timeout); // dedicated wrapper did not mutate injection
    }

    [Fact]
    public async Task NewEditorIncludesWritableMacCalendarsResolvesActualDefaultTitleToIdAndCreatesOnlyRemotely()
    {
        using var f = new Fixture(); await f.Load(); var editor = await f.Editor(null);
        Assert.Contains(editor.Calendars, c => c.Id == CalendarId); Assert.DoesNotContain(editor.Calendars, c => c.Id == "mac-locked");
        Assert.Equal(CalendarId, f.Store.MacDefaultCalendarId); Assert.Equal(CalendarId, editor.Calendar!.Id);
        editor.Title = "New Mac event"; editor.Repeat = Recurrence.Weekly; editor.Alerts = "15";
        Assert.False(editor.TrySave()); Assert.Empty(f.Mac.Writes);
        Assert.True(await f.UI(editor.SaveAsync));
        var sent = Assert.Single(f.Mac.Writes); Assert.Equal("create", sent.Op);
        var fields = sent.Body.GetProperty("fields"); Assert.Equal(CalendarId, fields.GetProperty("calendar").GetString());
        Assert.Equal("weekly", fields.GetProperty("recurrence").GetString()); Assert.Equal(15, fields.GetProperty("alertMinutes").GetInt32());
        Assert.False(sent.Body.TryGetProperty("expect", out _));
        Assert.All(f.Store.Events, e => Assert.True(e.IsMacEvent)); Assert.Empty(f.Store.Travel);
    }

    [Fact]
    public async Task QuickAddMacDefaultIsAsyncRemoteAndFailureLeavesTextAndNoFakeLocalItem()
    {
        using var f = new Fixture(); await f.Load(); using var main = f.Main();
        f.UI(() => main.QuickText = "Lunch tomorrow at noon"); f.Mac.Failure = 403;
        await f.UI(() => main.AddQuickCommand.ExecuteAsync(null));
        Assert.Equal("Lunch tomorrow at noon", main.QuickText); Assert.All(f.Store.Events, e => Assert.True(e.IsMacEvent));
        Assert.Equal(CalendarId, Assert.Single(f.Mac.Writes).Body.GetProperty("fields").GetProperty("calendar").GetString());
        Assert.Equal(Human, main.ErrorMessage);
        f.Mac.Failure = 0; await f.UI(() => main.AddQuickCommand.ExecuteAsync(null));
        Assert.Empty(main.QuickText); Assert.Equal(2, f.Mac.Writes.Count()); Assert.All(f.Store.Events, e => Assert.True(e.IsMacEvent));
        await main.MacRefreshTask;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ReadOnlyAndOfflineDisableAllMutationSurfacesEvenRetainedObjects(bool lockedCalendar, bool offline)
    {
        using var f = new Fixture(); f.Mac.Locked = lockedCalendar;
        if (!lockedCalendar && !offline) f.Mac.Current = Raw(editable: false);
        await f.Load(); var item = f.Item; var raw = f.Store.GetMacSnapshot(item)!;
        var details = f.UI(() => new EventDetailViewModel(f.Store, item));
        if (offline) { f.Mac.Offline = true; await f.Store.RefreshMacCalendarsAsync(); }
        var editor = await f.Editor(item);
        Assert.False(editor.CanSave); Assert.False(details.CanEdit);
        if (!offline) Assert.Equal(LocalDataStore.MacReadOnlyMessage, editor.Error);
        Assert.False(await f.UI(editor.SaveAsync));
        using var main = f.Main();
        Assert.False(await f.UI(() => main.MoveOrResizeAsync(item, 30, 1, false)));
        Assert.False(await f.UI(() => main.MoveOrResizeAsync(item, 30, 0, true)));
        Assert.False(await f.UI(() => main.DeleteMacAsync(item, MacCalendarScope.Occurrence)));
        Assert.False((await f.Store.UpdateMacEventAsync(item, raw, new() { Title = "No" }, MacCalendarScope.Future)).Success);
        Assert.False((await f.Store.DeleteMacEventAsync(item, raw, MacCalendarScope.Future)).Success);
        f.UI(() => { main.MoveOrResize(item, 15, 1, false); main.Delete(item); });
        Assert.Equal(raw.Start, item.Start); Assert.Equal(raw.End, item.End); Assert.Contains(item, f.Store.Events);
        Assert.Empty(f.Mac.Writes);
    }

    [Fact]
    public async Task EditorBecameOfflineAfterDetailReviewCannotWriteAndSourceDisableBlocksCreate()
    {
        using var f = new Fixture(); await f.Load(); var editor = await f.Editor(f.Item);
        f.Mac.Offline = true; await f.Store.RefreshMacCalendarsAsync();
        Assert.False(editor.CanSave); editor.ScopeChoice = "This event"; Assert.False(await f.UI(editor.SaveAsync));
        Assert.False((await f.Store.CreateMacEventAsync(new() { Title = "No", Calendar = CalendarId, Start = "2026-11-03" })).Success);
        Assert.Empty(f.Mac.Writes);
        f.UI(() => f.Store.UseMacCalendars = false);
        Assert.False(await f.UI(editor.SaveAsync)); Assert.Empty(f.Mac.Writes);
    }

    [Theory]
    [InlineData("editor", 403)] [InlineData("editor", 401)] [InlineData("editor", 503)] [InlineData("editor", 504)]
    [InlineData("delete", 403)] [InlineData("delete", 401)] [InlineData("delete", 503)] [InlineData("delete", 504)] [InlineData("delete", 409)]
    [InlineData("move", 403)] [InlineData("move", 401)] [InlineData("move", 503)] [InlineData("move", 504)] [InlineData("move", 409)]
    [InlineData("resize", 403)] [InlineData("resize", 401)] [InlineData("resize", 503)] [InlineData("resize", 504)] [InlineData("resize", 409)]
    public async Task HumanErrorsArePreservedNoWriteIsRetriedAndFailedDragOrResizeIsNotApplied(string surface, int status)
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item; var raw = f.Store.GetMacSnapshot(item)!;
        using var main = f.Main(); main.MacScopeRequested = _ => Task.FromResult<MacCalendarScope?>(MacCalendarScope.Occurrence);
        var editor = await f.Editor(item); editor.ScopeChoice = "This event"; editor.Title = "Don't apply";
        f.Mac.Failure = status;
        bool success = surface switch
        {
            "editor" => await f.UI(editor.SaveAsync),
            "delete" => await f.UI(() => main.DeleteMacAsync(item, MacCalendarScope.Occurrence)),
            _ => await f.UI(() => main.MoveOrResizeAsync(item, 30, surface == "move" ? 1 : 0, surface == "resize"))
        };
        Assert.False(success); var write = Assert.Single(f.Mac.Writes); AssertReviewed(write.Body, raw);
        Assert.Equal(raw.Start, item.Start); Assert.Equal(raw.End, item.End); Assert.Equal(raw.Title, item.Title);
        string message = surface == "editor" ? editor.Error : main.ErrorMessage;
        Assert.Contains(Human, message);
        if (status == 409) { Assert.StartsWith(LocalDataStore.MacChangedMessage, message); Assert.True(f.Mac.Calls.Count(c => c.Op == "find") >= 2); }
        if (status == 401) { Assert.False(f.Store.IsPaired); Assert.Empty(f.Store.MacCalendars); Assert.Empty(f.Store.Events.Where(e => e.IsMacEvent)); Assert.Contains("Pair", main.ErrorMessage); }
        else Assert.Contains(f.Store.Events, e => e.IsMacEvent && e.Title == raw.Title);
        if (status == 503) { Assert.False(f.Store.MacOnline); Assert.Equal(Human, f.Store.MacStatus); }
        if (status == 504) { Assert.Contains(LocalDataStore.MacUncertainMessage, message); Assert.True(f.Mac.Calls.Count(c => c.Op == "find") >= 2); }
        Assert.Empty(f.Store.Travel);
    }

    [Fact]
    public async Task UncertainWriteDisablesRetryUntilReloadSucceeds()
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item; var raw = f.Store.GetMacSnapshot(item)!;
        f.Mac.Failure = 504; f.Mac.FailReload = true;
        var result = await f.Store.UpdateMacEventAsync(item, raw, new() { Title = "Uncertain" }, MacCalendarScope.Occurrence);
        Assert.False(result.Success); Assert.False(f.Store.MacOnline); Assert.Contains(LocalDataStore.MacUncertainMessage, result.Message);
        Assert.False((await f.Store.UpdateMacEventAsync(item, raw, new() { Title = "Blind retry" }, MacCalendarScope.Occurrence)).Success);
        Assert.Single(f.Mac.Writes);
        f.Mac.FailReload = false; await f.Store.RefreshMacCalendarsAsync(); Assert.True(f.Store.MacOnline);
    }

    [Theory]
    [InlineData(false, MacCalendarScope.Occurrence)] [InlineData(false, MacCalendarScope.Future)]
    [InlineData(true, MacCalendarScope.Occurrence)] [InlineData(true, MacCalendarScope.Future)]
    public async Task DragAndRoundedResizeUseExplicitScopeRawExpectAndReloadAfterSuccess(bool resize, MacCalendarScope scope)
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item; var raw = f.Store.GetMacSnapshot(item)!;
        using var main = f.Main(); int prompts = 0;
        main.MacScopeRequested = async _ => { ++prompts; await f.Store.RefreshMacCalendarsAsync(); return scope; };
        var session = new EventResizeSession(item.Start, item.End);
        var preview = session.Preview(24.8); int minutes = resize ? session.CommitMinutes : 30;
        Assert.True(await f.UI(() => main.MoveOrResizeAsync(item, minutes, resize ? 0 : 1, resize)));
        Assert.Equal(1, prompts); var body = Assert.Single(f.Mac.Writes).Body; AssertReviewed(body, raw);
        Assert.Equal(scope == MacCalendarScope.Future ? "future" : "occurrence", body.GetProperty("scope").GetString());
        var expected = resize ? (Start: item.Start, End: preview) : DragMath.Moved(item.Start, item.End, 30, 1);
        var fields = body.GetProperty("fields");
        Assert.Equal(expected.Start, DateTimeOffset.Parse(fields.GetProperty("start").GetString()!));
        Assert.Equal(expected.End, DateTimeOffset.Parse(fields.GetProperty("end").GetString()!));
        Assert.Equal(raw.Start, item.Start); Assert.Equal(raw.End, item.End); // even success never edits the reviewed object
        Assert.Equal(expected.Start, f.Item.Start); Assert.Equal(expected.End, f.Item.End);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task CancelledOrMissingScopeNeverSendsMoveResizeOrDelete(bool resize)
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item;
        using var main = f.Main();
        Assert.False(await f.UI(() => main.MoveOrResizeAsync(item, 15, 1, resize)));
        main.MacScopeRequested = _ => Task.FromResult<MacCalendarScope?>(null);
        Assert.False(await f.UI(() => main.MoveOrResizeAsync(item, 15, 1, resize)));
        Assert.False(await f.UI(() => main.DeleteMacAsync(item, null)));
        Assert.Empty(f.Mac.Writes); Assert.Contains(item, f.Store.Events);
    }

    [Theory]
    [InlineData(MacCalendarScope.Occurrence)] [InlineData(MacCalendarScope.Future)]
    public async Task DetailsDeleteUsesReviewedSnapshotAndExplicitScopeWithNoLocalDeletion(MacCalendarScope scope)
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item; var raw = f.Store.GetMacSnapshot(item)!;
        using var main = f.Main();
        f.Mac.Detail = raw with { Notes = "Rich detail only from get", RawStart = "2026-11-02T09:03:12.1234000-05:00" };
        var reviewedItem = await f.UI(() => main.LoadDetailsAsync(item));
        Assert.NotSame(item, reviewedItem); Assert.Equal("Rich detail only from get", reviewedItem.Notes);
        Assert.Equal(raw.ToExpect(), f.Store.GetMacSnapshot(item)!.ToExpect());
        var detail = f.UI(() => new EventDetailViewModel(f.Store, reviewedItem));
        Assert.True(detail.CanEdit); Assert.Contains(detail.Lines, l => l.Value == "2 files on your Mac");
        await f.Store.RefreshMacCalendarsAsync();
        Assert.True(await f.UI(() => main.DeleteMacAsync(detail.Item, scope)));
        AssertReviewed(Assert.Single(f.Mac.Writes).Body, f.Mac.Detail); Assert.Empty(f.Store.Events); Assert.Empty(f.Store.Travel);
    }

    [Theory]
    [InlineData(403)] [InlineData(409)] [InlineData(504)]
    public async Task RoundedRendererResizeFailureRestoresOriginalPreciseEnd(int status)
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item;
        var start = item.Start; var end = item.End;
        var rendererSession = new EventResizeSession(start, end);
        var preview = rendererSession.Preview(24.8); int commit = rendererSession.CommitMinutes;
        rendererSession.Complete(); Assert.NotEqual(end, preview);
        f.Mac.Failure = status; using var main = f.Main();
        main.MacScopeRequested = _ => Task.FromResult<MacCalendarScope?>(MacCalendarScope.Occurrence);
        Assert.False(await f.UI(() => main.MoveOrResizeAsync(item, commit, 0, true)));
        var sentEnd = Assert.Single(f.Mac.Writes).Body.GetProperty("fields").GetProperty("end").GetString()!;
        Assert.Equal(preview, DateTimeOffset.Parse(sentEnd)); Assert.Equal(start, item.Start); Assert.Equal(end, item.End);
    }

    [Theory]
    [InlineData(403)] [InlineData(401)] [InlineData(503)] [InlineData(504)]
    public async Task MacCreateFailuresNeverLeaveFakeLocalDataOrRetry(int status)
    {
        using var f = new Fixture(); await f.Load(); var editor = await f.Editor(null);
        editor.Title = "Remote creation"; f.Mac.Failure = status;
        Assert.False(await f.UI(editor.SaveAsync)); Assert.Single(f.Mac.Writes); Assert.Contains(Human, editor.Error);
        Assert.All(f.Store.Events, e => Assert.True(e.IsMacEvent)); Assert.Empty(f.Store.Travel);
        if (status == 401) Assert.False(f.Store.IsPaired);
        if (status == 503) Assert.False(editor.CanSave);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task AllDayCreationAndEditKeepMacDatesAndExclusiveEnd(bool create)
    {
        using var f = new Fixture();
        f.Mac.Current = Raw(false) with { AllDay = true, TimeZone = null, RawStart = "2026-11-02T00:00:00+14:00", RawEnd = "2026-11-04T00:00:00+14:00" };
        await f.Load(); var raw = f.Store.GetMacSnapshot(f.Item)!;
        var editor = await f.Editor(create ? null : f.Item); editor.Title = "All day";
        if (create) { editor.IsAllDay = true; editor.StartDate = Day; editor.EndDate = Day.AddDays(2); }
        Assert.True(await f.UI(editor.SaveAsync)); var fields = Assert.Single(f.Mac.Writes).Body.GetProperty("fields");
        Assert.Equal(create ? "2026-11-02" : raw.RawStart, fields.GetProperty("start").GetString());
        Assert.Equal(create ? "2026-11-04" : raw.RawEnd, fields.GetProperty("end").GetString());
    }

    [Fact]
    public async Task ReadOnlyMacDetailsLoadRichInformationWithoutEnablingMutationAndOldReviewsCannotSurviveUnpair()
    {
        using var f = new Fixture(); f.Mac.Locked = true; f.Mac.Current = Raw(editable: false);
        await f.Load(); var original = f.Item; using var main = f.Main();
        var reviewed = await f.UI(() => main.LoadDetailsAsync(original));
        Assert.NotSame(original, reviewed); Assert.Equal("Detail notes", reviewed.Notes);
        var detail = f.UI(() => new EventDetailViewModel(f.Store, reviewed));
        Assert.False(detail.CanEdit); Assert.Contains(detail.Lines, l => l.Value == LocalDataStore.MacReadOnlyMessage);
        Assert.False(await f.UI(() => main.DeleteMacAsync(reviewed, MacCalendarScope.Future))); Assert.Empty(f.Mac.Writes);
        f.UI(f.Store.Unpair);
        Assert.Null(f.Store.ReviewMacDetail(original, Raw())); Assert.Null(f.Store.GetMacSnapshot(reviewed));
    }

    [Fact]
    public async Task UnpairDuringWriteCannotResurrectSourceAndBusyWriteCannotDuplicate()
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item; var raw = f.Store.GetMacSnapshot(item)!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Mac.BeforeWrite = async () => { entered.SetResult(); await release.Task; };
        var task = f.Store.UpdateMacEventAsync(item, raw, new() { Title = "Pending" }, MacCalendarScope.Occurrence);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(f.Store.CanEditMac(item));
        Assert.False((await f.Store.DeleteMacEventAsync(item, raw, MacCalendarScope.Future)).Success); Assert.Single(f.Mac.Writes);
        f.UI(f.Store.Unpair); release.SetResult();
        Assert.False((await task).Success); Assert.False(f.Store.IsPaired); Assert.Empty(f.Store.MacCalendars); Assert.Empty(f.Store.Events);
    }

    [Fact]
    public async Task LocalEditorStaysLocalAndNewMacCreationCanBeExplicitlyChangedToLocal()
    {
        using var f = new Fixture(); await f.Load();
        var local = new CalEvent { Title = "Local", Start = Day, End = Day.AddHours(1), CalendarID = "personal" };
        f.UI(() => f.Store.Events.Add(local)); var editor = await f.Editor(local);
        Assert.DoesNotContain(editor.Calendars, c => c.SourceID == "mac"); editor.Title = "Local edit";
        Assert.True(await f.UI(editor.SaveAsync)); Assert.Empty(f.Mac.Writes);
        var create = await f.Editor(null); create.Calendar = create.Calendars.First(c => c.SourceID != "mac"); create.Title = "Local new";
        Assert.True(await f.UI(create.SaveAsync)); Assert.Empty(f.Mac.Writes);
        Assert.Contains(f.Store.Events, e => !e.IsMacEvent && e.Title == "Local new");
    }

    [Fact]
    public void RealUiPathsUseAsyncProviderIntegrationAndExcludeWindowsAttachmentsForMacEvents()
    {
        var repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "Almanac.sln"))) repo = Directory.GetParent(repo)!.FullName;
        string Source(string path) => File.ReadAllText(Path.Combine(repo, "src", "Almanac.App", path));
        var window = Source("MainWindow.xaml.cs");
        Assert.Contains("await dialog.InitializeAsync()", window); Assert.Contains("await _model.DeleteMacAsync(item, scope)", window);
        Assert.Contains("await _model.LoadDetailsAsync(item)", window);
        Assert.Contains("_model.MacScopeRequested = PromptMacScopeAsync", window);
        Assert.Contains("PrimaryButtonText = \"This event\"", window); Assert.Contains("SecondaryButtonText = \"This and future events\"", window);
        Assert.Contains("await model.MoveOrResizeAsync", Source("Views/TimeGridRenderer.cs"));
        Assert.Contains("await model.MoveOrResizeAsync", Source("Views/MonthView.xaml.cs"));
        Assert.Contains("if (!await ViewModel.SaveAsync())", Source("Views/EventEditorDialog.xaml.cs"));
        Assert.Contains("if (original?.IsMacEvent != true)", Source("Views/EventEditorDialog.xaml.cs"));
        Assert.Contains("if (!item.IsMacEvent)", Source("Views/EventDetailFlyout.xaml.cs"));
    }
}
