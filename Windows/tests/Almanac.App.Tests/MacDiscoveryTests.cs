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

public sealed class MacDiscoveryTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Day = CalendarMath.Local(DateTime.Today.AddDays(10));
    private const string MacId = "real-mac-id", HiddenId = "hidden-mac-id", Human = "  Exact discovery error.  ";
    private static MacCalendarEvent Raw(string id, DateTimeOffset start, string title = "needle", string calendar = MacId, bool allDay = false) => new()
    {
        Id = id, Occurrence = start.ToString("O", CultureInfo.InvariantCulture), Title = title,
        RawStart = start.ToString("O", CultureInfo.InvariantCulture), RawEnd = start.AddMinutes(30).ToString("O", CultureInfo.InvariantCulture),
        CalendarId = calendar, Calendar = "Mac default", Color = "#ABCDEF", Editable = true, AllDay = allDay
    };
    private static HttpResponseMessage Reply(object data, int status = 200) => new((HttpStatusCode)status)
    { Content = new StringContent(JsonSerializer.Serialize(data, Web), Encoding.UTF8, "application/json") };
    private sealed class FakeMac
    {
        public List<MacCalendarEvent> Events = [];
        public List<(MacCalendarEvent Event, bool Free)> Busy = [];
        public readonly ConcurrentQueue<(string Op, JsonElement Body)> Calls = new();
        public Func<string, Task>? Before;
        public Func<string, object?>? Search;
        public bool Offline, DenseFind, BadAvailability, FailReload;
        public int Failure, FailCreateAt = 1, Creates;
        public string FailOp = "";
        public HttpClient Client() => new(new LocalDataStoreTests.Handler(async (request, ct) =>
        {
            Assert.Equal("fake.invalid", request.RequestUri!.Host);
            if (Offline) throw new HttpRequestException("Fake disconnected");
            if (request.RequestUri.AbsolutePath == "/v1/health") return Reply(new { ok = true, serverName = "Fake Mac", features = new[] { "calendar" } });
            if (request.RequestUri.AbsolutePath == "/v1/changes") return Reply(new ChangesResponse([], 0, false));
            Assert.Equal(HttpMethod.Post, request.Method); Assert.Equal("/v1/calendar", request.RequestUri.AbsolutePath);
            var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            string op = body.GetProperty("op").GetString()!; Calls.Enqueue((op, body));
            if (Before is not null) await Before(op); // deliberately ignores cancellation to test late results
            if (op == "create") Creates++;
            if (op == FailOp && Failure != 0 && (op != "create" || Creates == FailCreateAt)) return Reply(new { ok = false, code = "failure", message = Human }, Failure);
            if (FailReload && op is "find" or "calendars") throw new HttpRequestException("Reload disconnected");
            switch (op)
            {
                case "calendars": return Reply(new { ok = true, @default = "Mac default", calendars = new[] {
                    new { id = MacId, title = "Mac default", color = "#123456", writable = true, account = "Fake" },
                    new { id = HiddenId, title = "Hidden", color = "#654321", writable = true, account = "Fake" } } });
                case "reminders": return Reply(new { ok = true, reminders = Array.Empty<MacCalendarReminder>(), total = 0 });
                case "find":
                    var start = DateTimeOffset.Parse(body.GetProperty("start").GetString()!, CultureInfo.InvariantCulture);
                    var end = DateTimeOffset.Parse(body.GetProperty("end").GetString()!, CultureInfo.InvariantCulture);
                    var events = Events.Where(e => e.Start < end && e.End > start).ToArray();
                    return Reply(new { ok = true, events, total = DenseFind ? 2001 : events.Length, truncated = DenseFind });
                case "search":
                    string query = body.GetProperty("query").GetString()!;
                    if (Search?.Invoke(query) is { } result) return Reply(result);
                    var found = Events.Where(e => new SearchQuery(query).Matches(new CalEvent { Title = e.Title })).ToArray();
                    return Reply(new { ok = true, upcoming = found.Where(e => e.End > DateTimeOffset.Now).OrderBy(e => e.Start).Take(300), past = found.Where(e => e.End <= DateTimeOffset.Now).OrderByDescending(e => e.Start).Take(300),
                        totalUpcoming = found.Count(e => e.End > DateTimeOffset.Now), totalPast = found.Count(e => e.End <= DateTimeOffset.Now) });
                case "get":
                    var id = body.GetProperty("event").GetProperty("id").GetString();
                    return Reply(new { ok = true, @event = Events.Single(e => e.Id == id) });
                case "update":
                    var reference = body.GetProperty("event").Deserialize<MacCalendarEventReference>(Web)!;
                    var original = Events.Single(e => e.Id == reference.Id);
                    Assert.Equal(original.ToExpect(), body.GetProperty("expect").Deserialize<MacCalendarExpect>(Web));
                    var changed = original with { Title = body.GetProperty("fields").GetProperty("title").GetString()! };
                    Events[Events.IndexOf(original)] = changed;
                    return Reply(new { ok = true, @event = changed });
                case "create":
                    var fields = body.GetProperty("fields").Deserialize<MacCalendarFields>(Web)!;
                    var created = Raw("created-" + Creates, DateTimeOffset.Parse(fields.Start!, CultureInfo.InvariantCulture), fields.Title!, fields.Calendar!) with { RawEnd = fields.End! };
                    Events.Add(created); return Reply(new { ok = true, @event = created });
                case "find_time":
                    var options = body.Deserialize<MacCalendarFindTimeOptions>(Web)!;
                    var from = DateTimeOffset.Parse(options.Start!, CultureInfo.InvariantCulture);
                    var dates = Enumerable.Range(0, options.Days!.Value * 2 + 4).Select(i => from.AddDays(i))
                        .Where(d => options.IncludeWeekends == true || d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).Take(options.Days.Value);
                    var local = options.Others!.SelectMany(p => p.Busy).Select(b => new FreeSlot(DateTimeOffset.Parse(b.Start, CultureInfo.InvariantCulture), DateTimeOffset.Parse(b.End, CultureInfo.InvariantCulture)));
                    var remote = Busy.Where(e => !e.Free && !e.Event.AllDay).Select(e => new FreeSlot(e.Event.Start, e.Event.End));
                    var all = GroupScheduling.Candidates([new("me", local.Concat(remote).ToArray())], dates, options.StartHour!.Value, options.EndHour!.Value, options.DurationMinutes!.Value, DateTimeOffset.Now);
                    var times = GroupScheduling.Suggest(all, 50).Select(t => new { start = t.Start.ToString("O"), end = t.End.ToString("O") }).ToArray();
                    return Reply(new { ok = true, times, total = BadAvailability ? -1 : all.Count, people = new[] { "me", "Windows calendars" } });
                default: throw new InvalidOperationException("Unexpected operation " + op);
            }
        }));
    }
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "mac-discovery-tests", Guid.NewGuid().ToString("N"));
        public readonly StoreTestDispatcher Dispatcher = new();
        public readonly FakeMac Mac = new();
        public readonly HttpClient Http;
        public readonly LocalDataStore Store;
        public Fixture()
        {
            Http = Mac.Client();
            Store = UI(() => new LocalDataStore(false, Root, Http, Dispatcher, new LocalDataStoreTests.FakeProtector(), startScheduler: false));
            UI(() => { Store.ServerUrl = "http://fake.invalid"; Store.SaveSyncToken("synthetic-token"); Store.SetSyncDeviceId("synthetic-device"); Store.IncludeWeekends = true; });
        }
        public T UI<T>(Func<T> action) => Dispatcher.Invoke(action);
        public void UI(Action action) => UI(() => { action(); return true; });
        public Task Load() => Store.SetMacVisibleRangeAsync(Day, Day.AddDays(1), true);
        public CalendarInfo Calendar => Store.Calendars.Single(c => c.Id == MacId);
        public void Dispose() { Store.Dispose(); Http.Dispose(); Dispatcher.Dispose(); if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
    private static FreeSlot Slot(int offset = 0) => new(Day.AddHours(9 + offset), Day.AddHours(9 + offset).AddMinutes(30));

    [Fact]
    public async Task RemoteSearchExactOperationLimitMergeHiddenColoursOrderingWindowAndNoRangeOrDiskContamination()
    {
        using var f = new Fixture();
        var visible = Raw("visible", Day.AddHours(9)); var far = Raw("remote-only", Day.AddDays(80));
        var past = Raw("past", Day.AddDays(-30)); var hidden = Raw("hidden", Day.AddDays(40), calendar: HiddenId);
        f.Mac.Events = [far, visible, past, hidden, Raw("too-old", Day.AddDays(-500)), Raw("too-new", Day.AddDays(900))];
        await f.Load();
        var local = new CalEvent { ItemID = "local", Title = "needle local", Start = Day.AddDays(50), End = Day.AddDays(50).AddHours(1), CalendarID = "personal" };
        f.UI(() => { f.Store.Events.Add(local); f.Store.SetCalendarHidden(HiddenId, true); });
        var cache = File.ReadAllBytes(Path.Combine(f.Root, "mac-calendars.cache"));
        var store = File.ReadAllText(Path.Combine(f.Root, "store.json"));
        using var vm = f.UI(() => new MainViewModel(f.Store));
        f.UI(() => vm.SearchText = "needle"); await vm.SearchTask;
        var result = f.UI(() => vm.SearchResults);
        Assert.Equal(new[] { "visible", "local", "remote-only" }, result.Upcoming.Select(e => f.Store.GetMacSnapshot(e)?.Id ?? e.ItemID));
        Assert.Equal("past", f.Store.GetMacSnapshot(Assert.Single(result.Past))!.Id);
        var search = Assert.Single(f.Mac.Calls.Where(c => c.Op == "search")).Body;
        Assert.Equal(3, search.EnumerateObject().Count()); Assert.Equal(300, search.GetProperty("limit").GetInt32()); Assert.Equal("needle", search.GetProperty("query").GetString());
        var projection = result.Upcoming.Single(e => e.Title == far.Title && f.Store.GetMacSnapshot(e)?.Id == far.Id);
        Assert.True(projection.IsMacEvent); Assert.False(projection.Editable); Assert.Equal(far, f.Store.GetMacSnapshot(projection));
        Assert.Equal("#ABCDEF", f.Store.EventColor(projection)); Assert.DoesNotContain(projection, f.Store.Events);
        Assert.Equal(cache, File.ReadAllBytes(Path.Combine(f.Root, "mac-calendars.cache")));
        Assert.Equal(store, File.ReadAllText(Path.Combine(f.Root, "store.json")));
        int calls = f.Mac.Calls.Count; f.UI(() => { vm.Refresh(); _ = vm.SearchResults; f.Store.Save(); });
        Assert.Equal(calls, f.Mac.Calls.Count); Assert.DoesNotContain("remote-only", File.ReadAllText(Path.Combine(f.Root, "store.json")));
    }

    [Fact]
    public async Task RemoteSummaryMatchesOmittedDetailsAndDetachedResultsSupportSafeDetailAndExactReviewedEdit()
    {
        using var f = new Fixture(); var raw = Raw("outside", Day.AddDays(70), "Remote summary"); f.Mac.Events = [raw]; await f.Load();
        f.Mac.Search = _ => new { ok = true, upcoming = f.Mac.Events.ToArray(), past = Array.Empty<MacCalendarEvent>(), totalUpcoming = 1, totalPast = 0 };
        using var vm = f.UI(() => new MainViewModel(f.Store)); f.UI(() => vm.SearchText = "term-in-omitted-notes"); await vm.SearchTask;
        var item = Assert.Single(f.UI(() => vm.SearchResults).Upcoming); Assert.True(f.Store.CanEditMac(item)); Assert.Null(f.Store.GetMacSnapshot(item with { }));
        var detail = await f.UI(() => vm.LoadDetailsAsync(item)); Assert.NotSame(item, detail); Assert.True(f.Store.CanEditMac(detail));
        var result = await f.UI(() => f.Store.UpdateMacEventAsync(detail, f.Store.GetMacSnapshot(detail)!, new() { Title = "Reviewed update" }));
        Assert.True(result.Success); Assert.Single(f.Mac.Calls.Where(c => c.Op == "update")); Assert.DoesNotContain(f.Store.Events, e => e.IsMacEvent);
        Assert.True(f.Mac.Calls.Count(c => c.Op == "find") >= 2); Assert.Equal(raw, f.Store.GetMacSnapshot(item));
        await vm.SearchTask; Assert.Equal("Reviewed update", Assert.Single(f.UI(() => vm.SearchResults).Upcoming).Title);
    }

    [Fact]
    public async Task SearchCapsMergedSectionsAt300AndSurfacesUnpaginatedMacTotals()
    {
        using var f = new Fixture();
        f.Mac.Events = Enumerable.Range(0, 340).Select(i => Raw("up-" + i, Day.AddMinutes(i))).Concat(
            Enumerable.Range(0, 340).Select(i => Raw("past-" + i, Day.AddDays(-30).AddMinutes(i)))).ToList();
        await f.Load(); using var vm = f.UI(() => new MainViewModel(f.Store)); f.UI(() => vm.SearchText = "needle"); await vm.SearchTask;
        var result = f.UI(() => vm.SearchResults); Assert.Equal(300, result.Upcoming.Count); Assert.Equal(300, result.Past.Count);
        Assert.Equal(result.Past.OrderByDescending(e => e.Start), result.Past); Assert.Contains("340 upcoming, 340 past", vm.SearchStatus); Assert.Contains("no pagination", vm.SearchStatus);
    }

    [Theory]
    [InlineData(403)] [InlineData(401)] [InlineData(503)] [InlineData(504)]
    public async Task SearchErrorsKeepLocalResultsAnd401RevokesWithoutRetry(int status)
    {
        using var f = new Fixture(); await f.Load(); f.Mac.FailOp = "search"; f.Mac.Failure = status;
        var local = new CalEvent { Title = "needle", Start = Day, End = Day.AddHours(1), CalendarID = "personal" }; f.UI(() => f.Store.Events.Add(local));
        using var vm = f.UI(() => new MainViewModel(f.Store)); f.UI(() => vm.SearchText = "needle"); await vm.SearchTask;
        Assert.Same(local, Assert.Single(f.UI(() => vm.SearchResults).Upcoming)); Assert.Single(f.Mac.Calls.Where(c => c.Op == "search"));
        if (status == 401) { Assert.False(f.Store.IsPaired); Assert.Contains(Human, f.Store.LastError); Assert.False(File.Exists(Path.Combine(f.Root, "mac-calendars.cache"))); }
        else Assert.Contains(Human, vm.SearchStatus);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task StaleQueryOrClearCancelsEvenAnUncancellableRemoteResponse(bool clear)
    {
        using var f = new Fixture(); await f.Load();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Mac.Before = async op => { if (op == "search" && f.Mac.Calls.Last().Body.GetProperty("query").GetString() == "old") { entered.SetResult(); await release.Task; } };
        f.Mac.Search = query => new { ok = true, upcoming = new[] { Raw(query, Day, query) }, past = Array.Empty<MacCalendarEvent>(), totalUpcoming = 1, totalPast = 0 };
        using var vm = f.UI(() => new MainViewModel(f.Store)); f.UI(() => vm.SearchText = "old"); var old = vm.SearchTask; await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.UI(() => vm.SearchText = clear ? "" : "new"); await vm.SearchTask; release.SetResult(); await old;
        var results = f.UI(() => vm.SearchResults); if (clear) Assert.Empty(results.Upcoming); else Assert.Equal("new", Assert.Single(results.Upcoming).Title);
        Assert.DoesNotContain(results.Upcoming, e => e.Title == "old"); Assert.DoesNotContain(f.Store.Events, e => e.IsMacEvent);
    }

    [Theory]
    [InlineData("search")] [InlineData("find_time")]
    public async Task UnpairDuringDiscoveryCannotResurrectAnyProjectionOrCache(string op)
    {
        using var f = new Fixture(); await f.Load(); f.Mac.Events = [Raw("late", Day)];
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Mac.Before = async current => { if (current == op) { entered.SetResult(); await release.Task; } };
        var pending = op == "search" ? (Task)f.Store.SearchMacAsync("needle") : f.Store.FindAvailableTimesAsync(Day.Date, 5, 30);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); await f.Store.UnpairAsync(); release.SetResult(); await pending;
        if (pending is Task<MacSearchResult> search) Assert.Empty((await search).Events);
        if (pending is Task<AvailabilityResult> availability) { var result = await availability; Assert.False(result.Success); Assert.Empty(result.Times); }
        Assert.Empty(f.Store.Events.Where(e => e.IsMacEvent)); Assert.False(File.Exists(Path.Combine(f.Root, "mac-calendars.cache")));
    }

    [Fact]
    public async Task HiddenFilteringChangesWithoutNetworkAndDisableInvalidatesRetainedSearchReviews()
    {
        using var f = new Fixture(); f.Mac.Events = [Raw("far", Day.AddDays(80), calendar: HiddenId)]; await f.Load();
        using var vm = f.UI(() => new MainViewModel(f.Store)); f.UI(() => vm.SearchText = "needle"); await vm.SearchTask;
        var item = Assert.Single(f.UI(() => vm.SearchResults).Upcoming); int calls = f.Mac.Calls.Count;
        f.UI(() => f.Store.SetCalendarHidden(HiddenId, true)); Assert.Empty(f.UI(() => vm.SearchResults).Upcoming);
        f.UI(() => f.Store.SetCalendarHidden(HiddenId, false)); Assert.Single(f.UI(() => vm.SearchResults).Upcoming); Assert.Equal(calls, f.Mac.Calls.Count);
        f.UI(() => f.Store.UseMacCalendars = false); Assert.Empty(f.UI(() => vm.SearchResults).Upcoming); Assert.Null(f.Store.GetMacSnapshot(item)); Assert.False(f.Store.CanEditMac(item));
    }

    [Fact]
    public async Task ListLoadsFullExtendedRangeNavigatesAndResetsSpanWithoutRenderRequests()
    {
        using var f = new Fixture(); f.Mac.Events = [Raw("d20", Day.AddDays(20)), Raw("d55", Day.AddDays(55)), Raw("d85", Day.AddDays(85))];
        using var vm = f.UI(() => new MainViewModel(f.Store)); f.UI(() => vm.SelectDate(Day.Date, "List")); await vm.MacRefreshTask;
        Assert.Equal("d20", f.Store.GetMacSnapshot(Assert.Single(vm.AgendaDays.SelectMany(d => d.Events)))!.Id);
        f.UI(vm.ExtendList); await vm.MacRefreshTask; Assert.Equal(60, vm.ListSpan); Assert.Equal(2, vm.AgendaDays.SelectMany(d => d.Events).Count());
        var find = f.Mac.Calls.Last(c => c.Op == "find").Body;
        Assert.Equal(Day.AddDays(-7), DateTimeOffset.Parse(find.GetProperty("start").GetString()!, CultureInfo.InvariantCulture));
        Assert.Equal(Day.AddDays(67), DateTimeOffset.Parse(find.GetProperty("end").GetString()!, CultureInfo.InvariantCulture)); Assert.Equal(2000, find.GetProperty("limit").GetInt32());
        int count = f.Mac.Calls.Count; f.UI(vm.Refresh); _ = vm.AgendaDays; Assert.Equal(count, f.Mac.Calls.Count);
        f.UI(() => vm.NextCommand.Execute(null)); await vm.MacRefreshTask; Assert.Equal(30, vm.ListSpan); Assert.Equal(Day.Date.AddDays(30), vm.SelectedDate);
        Assert.Equal("d55", f.Store.GetMacSnapshot(Assert.Single(vm.AgendaDays.SelectMany(d => d.Events)))!.Id);
        f.UI(() => vm.PreviousCommand.Execute(null)); await vm.MacRefreshTask; Assert.Equal(Day.Date, vm.SelectedDate);
    }

    [Fact]
    public async Task FindTimeLoadsActualProposalRangeIncludesHiddenMacBusyAndExcludesMacAllDayAndFree()
    {
        using var f = new Fixture(); await f.Load();
        var proposal = Day.AddDays(70); var blocked = Raw("hidden-busy", proposal.AddHours(9), calendar: HiddenId);
        var free = Raw("free", proposal.AddHours(10)); var allDay = Raw("all-day", proposal.AddHours(11), allDay: true);
        f.Mac.Busy = [(blocked, false), (free, true), (allDay, false)]; f.UI(() => f.Store.SetCalendarHidden(HiddenId, true));
        var local = new CalEvent { Start = proposal.AddHours(12), End = proposal.AddHours(13), CalendarID = "personal" };
        f.UI(() => { f.Store.Events.Add(local); f.Store.SetCalendarHidden("personal", true); });
        var before = File.ReadAllBytes(Path.Combine(f.Root, "mac-calendars.cache"));
        var result = await f.Store.FindAvailableTimesAsync(proposal.Date, 1, 30); Assert.True(result.Success);
        Assert.DoesNotContain(result.Times, t => t.Start < blocked.End && t.End > blocked.Start);
        Assert.DoesNotContain(result.Times, t => t.Start < local.End && t.End > local.Start);
        Assert.Contains(result.Times, t => t.Start == free.Start); Assert.Contains(result.Times, t => t.Start == allDay.Start);
        var call = Assert.Single(f.Mac.Calls.Where(c => c.Op == "find_time")).Body;
        Assert.Equal(50, call.GetProperty("limit").GetInt32()); Assert.Equal(1, call.GetProperty("days").GetInt32());
        Assert.False(call.TryGetProperty("calendar", out _)); Assert.False(call.TryGetProperty("attendees", out _));
        var supplied = Assert.Single(call.GetProperty("others").EnumerateArray()).GetProperty("busy"); Assert.Single(supplied.EnumerateArray());
        Assert.Equal(local.Start, DateTimeOffset.Parse(supplied[0].GetProperty("start").GetString()!, CultureInfo.InvariantCulture));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(f.Root, "mac-calendars.cache"))); Assert.DoesNotContain(f.Store.Events, e => e.IsMacEvent);
    }

    [Theory]
    [InlineData(401)] [InlineData(403)] [InlineData(503)] [InlineData(504)]
    public async Task FindTimeErrorsNeverReturnFalseFreeTimes(int status)
    {
        using var f = new Fixture(); await f.Load(); f.Mac.FailOp = "find_time"; f.Mac.Failure = status;
        var result = await f.Store.FindAvailableTimesAsync(Day.Date, 5, 30);
        Assert.False(result.Success); Assert.Empty(result.Times); Assert.Contains(Human, result.Message); Assert.Single(f.Mac.Calls.Where(c => c.Op == "find_time"));
        if (status == 401) Assert.False(f.Store.IsPaired);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task OfflineOrIncompleteAvailabilityNeverFallsBackToVisibleEvents(bool incomplete)
    {
        using var f = new Fixture(); await f.Load(); f.Mac.BadAvailability = incomplete; f.Mac.Offline = !incomplete;
        var result = await f.Store.FindAvailableTimesAsync(Day.Date, 5, 30); Assert.False(result.Success); Assert.Empty(result.Times);
        if (!incomplete)
        {
            int calls = f.Mac.Calls.Count; result = await f.Store.FindAvailableTimesAsync(Day.Date, 5, 30);
            Assert.False(result.Success); Assert.Empty(result.Times); Assert.Equal(calls, f.Mac.Calls.Count);
        }
    }

    [Fact]
    public async Task BusyListCapCannotSilentlyTruncateAndOverlapsMergeBeforeLimit()
    {
        using var f = new Fixture(); await f.Load();
        f.UI(() => f.Store.Events.AddRange(Enumerable.Range(0, 2001).Select(i => new CalEvent { Start = Day.AddSeconds(i * 2), End = Day.AddSeconds(i * 2 + 1), CalendarID = "personal" })));
        var result = await f.Store.FindAvailableTimesAsync(Day.Date, 1, 30); Assert.False(result.Success); Assert.Empty(result.Times); Assert.Contains("2000", result.Message); Assert.DoesNotContain(f.Mac.Calls, c => c.Op == "find_time");
        f.UI(() => { f.Store.Events.Clear(); f.Store.Events.AddRange(Enumerable.Range(0, 2100).Select(i => new CalEvent { Start = Day.AddHours(9), End = Day.AddHours(10), CalendarID = "personal" })); });
        result = await f.Store.FindAvailableTimesAsync(Day.Date, 1, 30); Assert.True(result.Success);
        var call = Assert.Single(f.Mac.Calls.Where(c => c.Op == "find_time")).Body; Assert.Single(call.GetProperty("others")[0].GetProperty("busy").EnumerateArray());
    }

    [Fact]
    public async Task MacHoldCreatesRealIdsSequentiallyReloadsEachAndNeverStoresFakeEventsOrAttendees()
    {
        using var f = new Fixture(); await f.Load(); var before = File.ReadAllText(Path.Combine(f.Root, "store.json"));
        Assert.Equal(MacId, f.Store.MacDefaultCalendarId);
        var result = await f.UI(() => f.Store.CreateHoldsAsync("Meeting", [Slot(), Slot(2)], f.Calendar, ["not-invited@example.com"], "Room"));
        Assert.True(result.Success); Assert.Equal(2, result.Created); Assert.Equal(2, f.Mac.Creates);
        foreach (var create in f.Mac.Calls.Where(c => c.Op == "create"))
        {
            var fields = create.Body.GetProperty("fields"); Assert.Equal(MacId, fields.GetProperty("calendar").GetString()); Assert.Equal("Hold: Meeting", fields.GetProperty("title").GetString());
            Assert.False(fields.GetProperty("allDay").GetBoolean()); Assert.False(fields.TryGetProperty("attendees", out _)); Assert.DoesNotContain("proposal:", fields.GetProperty("notes").GetString());
        }
        var ops = f.Mac.Calls.Select(c => c.Op).ToArray(); var writes = ops.Select((op, index) => (op, index)).Where(c => c.op == "create").ToArray();
        Assert.Contains("find", ops[(writes[0].index + 1)..writes[1].index]); Assert.Contains("find", ops[(writes[1].index + 1)..]);
        Assert.Equal(before, File.ReadAllText(Path.Combine(f.Root, "store.json"))); Assert.All(f.Store.Events, e => Assert.True(e.IsMacEvent));
        Assert.DoesNotContain(f.Store.Events, e => e.Attendees.Count > 0); Assert.DoesNotContain(f.Mac.Calls, c => c.Op is "delete" or "update");
    }

    [Theory]
    [InlineData(401)] [InlineData(403)] [InlineData(503)] [InlineData(504)]
    public async Task MultiHoldPartialSuccessStopsAtFirstFailureNoRetryRollbackOrInventedAtomicity(int status)
    {
        using var f = new Fixture(); await f.Load(); f.Mac.FailOp = "create"; f.Mac.Failure = status; f.Mac.FailCreateAt = 2;
        var result = await f.UI(() => f.Store.CreateHoldsAsync("Partial", [Slot(), Slot(2), Slot(4)], f.Calendar, [], ""));
        Assert.False(result.Success); Assert.Equal(1, result.Created); Assert.Equal(3, result.Requested); Assert.Contains("1 of 3", result.Message); Assert.Contains(Human, result.Message); Assert.Contains("not rolled back", result.Message);
        Assert.Equal(2, f.Mac.Creates); Assert.Single(f.Mac.Events); Assert.DoesNotContain(f.Mac.Calls, c => c.Op is "delete" or "update");
    }

    [Fact]
    public async Task SuccessfulHoldWithFailedReloadStopsNextWriteAndReportsAcknowledgedPartialCount()
    {
        using var f = new Fixture(); await f.Load();
        f.Mac.Before = op => { if (op == "create") f.Mac.FailReload = true; return Task.CompletedTask; };
        var result = await f.UI(() => f.Store.CreateHoldsAsync("No reload", [Slot(), Slot(2)], f.Calendar, [], ""));
        Assert.False(result.Success); Assert.Equal(1, result.Created); Assert.Equal(1, f.Mac.Creates); Assert.False(f.Store.MacOnline); Assert.Empty(f.Store.Events);
    }

    [Fact]
    public async Task StaleMacPickerCannotCreateLocalEventsAfterUnpairAndLocalHoldsStillResolveSafely()
    {
        using var f = new Fixture(); await f.Load(); var calendar = f.Calendar; await f.Store.UnpairAsync();
        var stale = await f.UI(() => f.Store.CreateHoldsAsync("Stale", [Slot()], calendar, [], "")); Assert.False(stale.Success); Assert.Empty(f.Store.Events); Assert.Equal(0, f.Mac.Creates);
        var local = f.Store.Calendars.First(c => c.Writable && c.SourceID != "mac");
        var result = await f.UI(() => f.Store.CreateHoldsAsync("Local", [Slot(), Slot(2)], local, ["local@example.com"], "Room")); Assert.True(result.Success);
        var hold = f.Store.Events.First(); var marked = hold with { IsMacEvent = true };
        f.UI(() => f.Store.Events.Add(marked)); Assert.False(f.UI(() => f.Store.ResolveProposal(marked, true)));
        Assert.True(f.UI(() => f.Store.ResolveProposal(hold, true))); Assert.Contains(marked, f.Store.Events); Assert.Single(f.Store.Events.Where(e => !e.IsMacEvent));
    }

    [Fact]
    public async Task ListTruncationDoesNotPublishPartialExtendedRange()
    {
        using var f = new Fixture(); f.Mac.Events = [Raw("complete", Day.AddDays(20))];
        using var vm = f.UI(() => new MainViewModel(f.Store)); f.UI(() => vm.SelectDate(Day.Date, "List")); await vm.MacRefreshTask;
        var cache = File.ReadAllBytes(Path.Combine(f.Root, "mac-calendars.cache"));
        f.Mac.DenseFind = true; f.UI(vm.ExtendList); await vm.MacRefreshTask;
        Assert.False(f.Store.MacOnline); Assert.Contains("completely", f.Store.MacStatus); Assert.Equal(60, vm.ListSpan);
        Assert.Equal("complete", f.Store.GetMacSnapshot(Assert.Single(f.Store.Events))!.Id);
        Assert.Equal(cache, File.ReadAllBytes(Path.Combine(f.Root, "mac-calendars.cache")));
    }

    [Fact]
    public async Task LocalBusyChangedDuringAvailabilityRejectsOldAnswerAndBoundaryConflictsAreSupplied()
    {
        using var f = new Fixture(); await f.Load();
        var boundary = new CalEvent { Start = Day.AddHours(-2), End = Day.AddHours(-1), CalendarID = "personal" };
        f.UI(() => f.Store.Events.Add(boundary));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Mac.Before = async op => { if (op == "find_time") { entered.SetResult(); await release.Task; } };
        var pending = f.Store.FindAvailableTimesAsync(Day.Date, 1, 30); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.UI(() => f.Store.Events.Add(new CalEvent { Start = Day.AddHours(9), End = Day.AddHours(10), CalendarID = "personal" }));
        release.SetResult(); var result = await pending; Assert.False(result.Success); Assert.Empty(result.Times); Assert.Contains("changed", result.Message);
        var request = Assert.Single(f.Mac.Calls.Where(c => c.Op == "find_time")).Body;
        var supplied = Assert.Single(request.GetProperty("others")[0].GetProperty("busy").EnumerateArray());
        Assert.Equal(boundary.Start, DateTimeOffset.Parse(supplied.GetProperty("start").GetString()!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task StaleUnauthorizedQueryCannotRevokeCurrentSuccessfulSearch()
    {
        using var f = new Fixture(); await f.Load();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Mac.Before = async op => { if (op == "search" && f.Mac.Calls.Last().Body.GetProperty("query").GetString() == "old") { entered.SetResult(); await release.Task; f.Mac.FailOp = "search"; f.Mac.Failure = 401; } };
        f.Mac.Search = query => new { ok = true, upcoming = new[] { Raw(query, Day, query) }, past = Array.Empty<MacCalendarEvent>(), totalUpcoming = 1, totalPast = 0 };
        using var vm = f.UI(() => new MainViewModel(f.Store)); f.UI(() => vm.SearchText = "old"); var old = vm.SearchTask;
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); f.UI(() => vm.SearchText = "new"); await vm.SearchTask; release.SetResult(); await old;
        Assert.True(f.Store.IsPaired); Assert.True(f.Store.MacOnline); Assert.Equal("new", Assert.Single(f.UI(() => vm.SearchResults).Upcoming).Title);
    }

    [Fact]
    public async Task OfflineSearchIsExplicitAndDoesNotDisplayRetainedRemoteHitsAsCurrent()
    {
        using var f = new Fixture(); f.Mac.Events = [Raw("outside", Day.AddDays(70))]; await f.Load();
        using var vm = f.UI(() => new MainViewModel(f.Store)); f.UI(() => vm.SearchText = "needle"); await vm.SearchTask;
        Assert.Single(f.UI(() => vm.SearchResults).Upcoming); f.Mac.Offline = true; await f.Store.RefreshMacCalendarsAsync();
        Assert.Empty(f.UI(() => vm.SearchResults).Upcoming); Assert.Contains("unavailable", vm.SearchStatus);
        f.UI(() => vm.SearchText = "another"); await vm.SearchTask; Assert.Contains("unavailable", vm.SearchStatus);
    }

    [Fact]
    public async Task BatchUnpairDuringFirstWriteStopsRemainingCreatesAndNeverReaddsSource()
    {
        using var f = new Fixture(); await f.Load();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Mac.Before = async op => { if (op == "create") { entered.SetResult(); await release.Task; } };
        var pending = f.UI(() => f.Store.CreateHoldsAsync("In flight", [Slot(), Slot(2)], f.Calendar, [], ""));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); await f.Store.UnpairAsync(); release.SetResult(); var result = await pending;
        Assert.False(result.Success); Assert.Equal(0, result.Created); Assert.Equal(1, f.Mac.Creates); Assert.Single(f.Mac.Events);
        Assert.Empty(f.Store.Events); Assert.False(File.Exists(Path.Combine(f.Root, "mac-calendars.cache"))); Assert.DoesNotContain(f.Mac.Calls, c => c.Op == "delete");
    }

    [Fact]
    public async Task UnpairedAvailabilityStaysLocalAndRespectsLocalHiddenBusyFreeAndAllDay()
    {
        using var f = new Fixture(); await f.Store.UnpairAsync();
        f.UI(() => { f.Store.Events.AddRange([
            new() { Start = Day.AddHours(9), End = Day.AddHours(10), CalendarID = "personal" },
            new() { Start = Day.AddHours(10), End = Day.AddHours(11), CalendarID = "personal", IsFree = true },
            new() { Start = Day.AddHours(11), End = Day.AddHours(12), CalendarID = "personal", IsAllDay = true }]); f.Store.SetCalendarHidden("personal", true); });
        var result = await f.Store.FindAvailableTimesAsync(Day.Date, 1, 30); Assert.True(result.Success); Assert.Contains("local calendars only", result.Message);
        Assert.DoesNotContain(result.Times, t => t.Start < Day.AddHours(10) && t.End > Day.AddHours(9));
        Assert.Contains(result.Times, t => t.Start == Day.AddHours(10)); Assert.Contains(result.Times, t => t.Start == Day.AddHours(11)); Assert.Empty(f.Mac.Calls);
    }

    [Fact]
    public void RealUiRoutesSearchColourListAndAvailabilityAndDoesNotOfferRemoteProposalResolution()
    {
        string Source(string relative) => File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Almanac.App", relative)));
        var dialog = Source("Views/FindTimeDialog.cs"); Assert.Contains("await _store.FindAvailableTimesAsync", dialog); Assert.Contains("await _store.CreateHoldsAsync", dialog); Assert.Contains("store.MacDefaultCalendarId", dialog);
        Assert.Contains("request.IsCancellationRequested", dialog); Assert.Contains("_availabilityEpoch!=_store.MacSourceEpoch", dialog); Assert.DoesNotContain("var busy=_store.Events", dialog); Assert.DoesNotContain("))Hide()", dialog);
        Assert.Contains("model.SearchStatus", Source("Views/SearchResultsView.cs")); Assert.Contains("model.Store.EventColor(item)", Source("Views/ThemeRendering.cs")); Assert.Contains("!item.IsMacEvent && Proposal.IdInNotes", Source("Views/CalendarElements.cs"));
        Assert.Contains("ExtendList", Source("Views/AgendaView.cs")); Assert.Contains("StartMacRangeRefresh", Source("ViewModels/MainViewModel.cs"));
    }
}
