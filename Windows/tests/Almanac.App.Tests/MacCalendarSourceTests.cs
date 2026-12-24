using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Almanac.App;
using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class MacCalendarSourceTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-11-01T00:00:00-05:00", CultureInfo.InvariantCulture);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static MacCalendarEvent Event(string id = "private-event", string? occurrence = null, bool editable = true) => new()
    {
        Id = id, Occurrence = occurrence ?? "2026-11-02T09:00:00.123-05:00", Title = "Private Mac appointment",
        RawStart = "2026-11-02T09:00:00.123-05:00", RawEnd = "2026-11-02T10:00:00.456-05:00",
        Calendar = "Private calendar title", CalendarId = "original-mac-calendar-id", Account = "Private account",
        Color = "#123456", Editable = editable, Recurring = true, Attachments = 2, TimeZone = "America/New_York",
        Notes = "Private notes", Location = "Private location", Url = "https://private.invalid/meeting",
        Attendees = ["Private attendee"], AlertMinutes = [5]
    };
    private static object FindResult(MacCalendarEvent[] events, int? total = null, bool truncated = false) =>
        new { ok = true, events, total = total ?? events.Length, truncated };
    private static HttpResponseMessage Reply(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value, Web), Encoding.UTF8, "application/json") };
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Protector : ITokenProtector
    {
        public List<byte[]> ClearBuffers { get; } = [];
        public bool FailProtect;
        public byte[] Protect(byte[] clear)
        {
            if (FailProtect) throw new CryptographicException("fake protection failure");
            ClearBuffers.Add(clear);
            return clear.Select(b => (byte)(b ^ 0xA5)).ToArray();
        }
        public byte[] Unprotect(byte[] cipher)
        {
            var bytes = cipher.Select(b => (byte)(b ^ 0xA5)).ToArray();
            ClearBuffers.Add(bytes);
            return bytes;
        }
    }
    private sealed class FakeMac
    {
        public readonly ConcurrentQueue<(string Path, string Operation, JsonElement Body)> Calls = new();
        public readonly List<SyncRecord> Pushed = [];
        public string HealthFeatures = ",\"features\":[\"calendar\"]";
        public bool Offline, Sync401, Push401;
        public string? UnauthorizedPath;
        public int CalendarError;
        public Func<JsonElement, CancellationToken, Task<HttpResponseMessage>>? Find;
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Pull;
        public MacCalendarEvent[] Events = [Event()];
        public int FindCalls => Calls.Count(c => c.Operation == "find");
        public HttpClient Client() => new(new LocalDataStoreTests.Handler(async (request, ct) =>
        {
            Assert.Equal("fake.invalid", request.RequestUri!.Host);
            string path = request.RequestUri.AbsolutePath;
            var body = request.Content is null ? default : JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync(ct));
            string op = path == "/v1/calendar" ? body.GetProperty("op").GetString()! : request.Method.Method;
            Calls.Enqueue((path, op, body));
            if (Offline) throw new HttpRequestException("fake offline");
            if (UnauthorizedPath == path || (Sync401 && path == "/v1/changes") || (Push401 && path == "/v1/changes" && request.Method == HttpMethod.Post))
                return Reply(new { ok = false, code = "not_paired", message = "Pair this device first." }, HttpStatusCode.Unauthorized);
            if (path == "/v1/health")
            {
                Assert.Null(request.Headers.Authorization);
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true,\"protocolVersion\":1,\"serverTime\":0,\"serverName\":\"Fake Mac\"" + HealthFeatures + "}") };
            }
            if (path == "/v1/pair") return Reply(new PairResponse("fake-device", "fake-token-only", "Fake Mac"));
            Assert.Equal("Bearer fake-token-only", request.Headers.Authorization?.ToString());
            if (path == "/v1/changes")
            {
                if (request.Method == HttpMethod.Get) return Pull is not null ? await Pull(request, ct) : Reply(new ChangesResponse([], 0, false));
                var records = body.Deserialize<PushRequest>(Web)!.Records;
                Pushed.AddRange(records);
                return Reply(new PushResponse(records, []));
            }
            Assert.Equal("/v1/calendar", path);
            if (CalendarError != 0) return Reply(new { ok = false, code = "no_access", message = "Exact human-readable Mac error." }, (HttpStatusCode)CalendarError);
            if (op == "calendars") return Reply(new
            {
                ok = true, @default = "Private calendar title", calendars = new[]
                {
                    new { id = "original-mac-calendar-id", title = "Private calendar title", account = "Private account", color = "#123456", writable = true },
                    new { id = "readonly-mac", title = "Locked calendar", account = "Work account", color = "#654321", writable = false }
                }
            });
            if (op == "reminders") return Reply(new { ok = true, reminders = Array.Empty<MacCalendarReminder>(), total = 0 });
            Assert.Equal("find", op); // No mutations, search, or scheduling during source refresh.
            Assert.Equal(2000, body.GetProperty("limit").GetInt32());
            var from = DateTimeOffset.Parse(body.GetProperty("start").GetString()!, CultureInfo.InvariantCulture);
            var to = DateTimeOffset.Parse(body.GetProperty("end").GetString()!, CultureInfo.InvariantCulture);
            Assert.InRange(to - from, TimeSpan.FromTicks(1), TimeSpan.FromDays(400));
            return Find is not null ? await Find(body, ct) : Reply(FindResult(Events));
        }));
    }
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "mac-source-test-data", Guid.NewGuid().ToString("N"));
        public readonly StoreTestDispatcher Dispatcher = new();
        public readonly Protector Protector = new();
        public readonly SyncSchedulerTests.ManualClock Clock = new();
        public string CachePath => Path.Combine(Root, "mac-calendars.cache");
        public T OnUI<T>(Func<T> action) => Dispatcher.Invoke(action);
        public void OnUI(Action action) => Dispatcher.Invoke(() => { action(); return true; });
        public LocalDataStore Create(HttpClient http, bool paired = true, bool demo = false)
        {
            var store = OnUI(() => new LocalDataStore(demo, Root, http, Dispatcher, Protector, Clock, startScheduler: false));
            if (paired && !demo && !store.IsPaired) OnUI(() =>
            {
                store.ServerUrl = "http://fake.invalid";
                store.SaveSyncToken("fake-token-only");
                store.SetSyncDeviceId("fake-device");
            });
            return store;
        }
        public Task Load(LocalDataStore store) => store.SetMacVisibleRangeAsync(Start, Start.AddDays(7));
        public void Dispose()
        {
            Dispatcher.Dispose();
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }

    [Fact]
    public async Task PairedSourceUsesBorrowedUsedTransportAndKeepsOriginalCalendarIdentity()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client();
        using var store = f.Create(http);
        await store.SyncNowAsync(); // HttpClient was used already. Setting its Timeout again would fail.
        var originalTimeout = http.Timeout;
        await f.Load(store);
        Assert.True(store.MacSupported); Assert.True(store.MacOnline); Assert.False(store.MacBusy);
        Assert.Equal(originalTimeout, http.Timeout);
        Assert.Equal("Connected to Fake Mac: 2 calendars (1 you can change)", store.MacStatus);
        var ev = Assert.Single(store.Events);
        Assert.True(store.IsMacEvent(ev)); Assert.True(store.CanEditMac(ev)); Assert.False(ev.Editable);
        Assert.Equal("original-mac-calendar-id", ev.CalendarID);
        Assert.Equal(Event().Start, ev.Start); Assert.Equal(Event().End, ev.End);
        var raw = store.GetMacSnapshot(ev)!;
        Assert.Equal(Event().ToExpect(), raw.ToExpect()); Assert.Equal(Event().ToReference(), raw.ToReference());
        raw.Attendees![0] = "changed detached snapshot";
        Assert.Equal("Private attendee", store.GetMacSnapshot(ev)!.Attendees![0]);
        var calendars = store.Calendars.Where(c => c.SourceID == "mac").ToArray();
        Assert.Equal(2, calendars.Length);
        Assert.Equal("Mac calendars · Private account", calendars[0].SourceTitle);
        Assert.Equal("#123456", calendars[0].ColorHex); Assert.True(calendars[0].Writable);
        Assert.Equal("Mac calendars · Work account", calendars[1].SourceTitle); Assert.False(calendars[1].Writable);
        Assert.Equal("Private calendar title", store.MacDefaultCalendarTitle);
        var find = Assert.Single(server.Calls.Where(c => c.Operation == "find")).Body;
        Assert.Equal(Start.AddDays(-7), DateTimeOffset.Parse(find.GetProperty("start").GetString()!));
        Assert.Equal(Start.AddDays(14), DateTimeOffset.Parse(find.GetProperty("end").GetString()!));
        f.OnUI(() => store.SetCalendarHidden(ev.CalendarID, true));
        Assert.Contains(ev.CalendarID, store.HiddenCalendars);
        Assert.DoesNotContain("Mac calendars · Private account/Private calendar title", store.HiddenCalendars);
        Assert.False(store.IsCalendarVisible(ev));
        await store.SyncNowAsync();
        Assert.Equal("[\"original-mac-calendar-id\"]", server.Pushed.Last(r => r.Type == "hiddenCalendars").Payload);
        store.Dispose();
        using var response = await http.GetAsync("http://fake.invalid/v1/health"); // Borrower must not dispose injection.
        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task EncryptedCacheRoundTripRetainsRawSnapshotsAndNoProviderPayloadEntersPlaintextStoreOrBackup()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client();
        using (var store = f.Create(http))
        {
            f.OnUI(() => { store.Events.Add(new() { Title = "Local stays local" }); store.Reminders.Add(new("local-r", "Local reminder", null, false, "personal", "#123456")); });
            await f.Load(store); await store.RefreshMacCalendarsAsync();
            f.OnUI(() => { store.Save(); store.Save(); });
            Assert.True(File.Exists(f.CachePath + ".bak"));
            foreach (var path in new[] { f.CachePath, f.CachePath + ".bak" })
            {
                Assert.DoesNotContain("Private", Encoding.UTF8.GetString(File.ReadAllBytes(path)));
                Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(File.ReadAllBytes(path)));
            }
            foreach (var path in new[] { Path.Combine(f.Root, "store.json"), Path.Combine(f.Root, "store.json.bak") })
            {
                var text = File.ReadAllText(path);
                Assert.Contains("Local stays local", text); Assert.Contains("Local reminder", text);
                foreach (var secret in new[] { "Private", "private-event", "original-mac-calendar-id", "readonly-mac", "Fake Mac", "fake-token-only", "MacSnapshot", "Occurrence", "mac:" }) Assert.DoesNotContain(secret, text);
                using var json = JsonDocument.Parse(text);
                Assert.Single(json.RootElement.GetProperty("Events").EnumerateArray());
            }
            Assert.Empty(Directory.GetFiles(f.Root, "*.tmp"));
        }
        server.Offline = true;
        using var restarted = f.Create(http);
        var ev = Assert.Single(restarted.Events.Where(restarted.IsMacEvent));
        Assert.Equal(Event().ToExpect(), restarted.GetMacSnapshot(ev)!.ToExpect());
        Assert.Equal(2, restarted.GetMacSnapshot(ev)!.Attachments);
        Assert.All(f.Protector.ClearBuffers, buffer => Assert.All(buffer, b => Assert.Equal(0, b)));
    }

    [Fact]
    public void ActualWindowsDpapiEncryptsAndDecryptsCacheAndDeletesBothCopies()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new Fixture();
        var data = new MacCalendarCacheData { PairingIdentity = "test-pair", SavedAt = Start, RangeStart = Start, RangeEnd = Start.AddDays(1), Events = [Event()] };
        var cache = new MacCalendarCache(f.CachePath, new DpapiTokenProtector());
        cache.Save(data); cache.Save(data);
        Assert.DoesNotContain("Private", Encoding.UTF8.GetString(File.ReadAllBytes(f.CachePath)));
        var loaded = cache.Load("test-pair")!;
        Assert.Equal(Event().ToExpect(), Assert.Single(loaded.Events).ToExpect());
        Assert.Equal(Start, loaded.SavedAt); Assert.Null(cache.Load("different-pair"));
        cache.Delete(); Assert.False(File.Exists(f.CachePath)); Assert.False(File.Exists(f.CachePath + ".bak"));
    }

    [Fact]
    public async Task OfflineRestartDisplaysExactTimestampBannerAndDisablesAllLocalEdits()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client();
        using (var initial = f.Create(http)) await f.Load(initial);
        server.Offline = true;
        using var store = f.Create(http);
        Assert.False(store.MacOnline);
        await f.Load(store);
        Assert.Equal($"Showing your Mac's calendars from {store.MacLastLoaded!.Value.ToLocalTime():g}. The Mac isn't reachable.", store.MacOfflineBanner);
        Assert.Equal(store.MacOfflineBanner, store.MacStatus);
        var ev = Assert.Single(store.Events); Assert.False(store.CanEditMac(ev)); Assert.False(ev.Editable);
        f.OnUI(() =>
        {
            using var model = new MainViewModel(store);
            Assert.True(model.HasMacOfflineBanner); Assert.Equal(store.MacOfflineBanner, model.MacOfflineBanner);
            Assert.False(model.CanEdit(ev)); Assert.Single(model.VisibleEvents);
            var before = ev with { };
            model.MoveOrResize(ev, 30, 1, false); model.Delete(ev);
            Assert.Equal(before, ev); Assert.Contains(ev, store.Events);
            var editor = new EventEditorViewModel(store, ev, ev.Start.LocalDateTime) { Title = "Don't save locally" };
            Assert.False(editor.TrySave()); Assert.False(new EventDetailViewModel(store, ev).CanEdit);
            return true;
        });
        Assert.DoesNotContain(server.Calls, c => c.Operation is "create" or "update" or "delete");
        server.Offline = false; await store.RefreshMacCalendarsAsync();
        Assert.True(store.MacOnline); Assert.Empty(store.MacOfflineBanner); Assert.True(store.CanEditMac(Assert.Single(store.Events)));
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"features\":null")]
    [InlineData(",\"features\":[]")]
    [InlineData(",\"features\":[\"Calendar\"]")]
    public async Task OldOrDisabledHealthDropsCachedSourceAndShowsUpdateMessage(string features)
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        await f.Load(store); server.HealthFeatures = features;
        await store.RefreshMacCalendarsAsync();
        Assert.False(store.MacSupported); Assert.False(store.MacOnline); Assert.Empty(store.MacCalendars); Assert.Empty(store.Events);
        Assert.Equal(LocalDataStore.MacUpdateMessage, store.MacStatus); Assert.False(File.Exists(f.CachePath));
        Assert.Equal(1, server.FindCalls); Assert.True(store.IsPaired);
    }

    [Fact]
    public async Task DemoUnpairedAndOptOutNeverLoadProviderOrCacheAndOptOutPersists()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client();
        using (var unpaired = f.Create(http, paired: false)) { await f.Load(unpaired); Assert.Empty(server.Calls); }
        using (var store = f.Create(http))
        {
            Assert.True(store.UseMacCalendars); await f.Load(store);
            f.OnUI(() => store.UseMacCalendars = false);
            int calls = server.Calls.Count; await store.RefreshMacCalendarsAsync();
            Assert.Equal(calls, server.Calls.Count); Assert.Empty(store.MacCalendars); Assert.Empty(store.Events); Assert.False(File.Exists(f.CachePath));
        }
        using (var restarted = f.Create(http)) { Assert.False(restarted.UseMacCalendars); await f.Load(restarted); Assert.Empty(restarted.Events); }
        using var demo = f.Create(http, demo: true);
        int beforeDemo = server.Calls.Count;
        await f.Load(demo); await demo.RefreshMacCalendarsAsync(); f.OnUI(() => { demo.SetMacWindowVisible(true); demo.UseMacCalendars = true; });
        f.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(demo.MacCalendars); Assert.DoesNotContain(demo.Events, demo.IsMacEvent); Assert.Equal(beforeDemo, server.Calls.Count);
    }

    [Theory]
    [InlineData("/v1/health")]
    [InlineData("/v1/calendar")]
    [InlineData("sync-get")]
    [InlineData("sync-post")]
    public async Task AnyUnauthorizedResponseRemovesSourceTokenAndBothEncryptedCacheCopies(string path)
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        await f.Load(store); await store.RefreshMacCalendarsAsync();
        Assert.True(File.Exists(f.CachePath + ".bak"));
        if (path.StartsWith("sync"))
        {
            server.Sync401 = path == "sync-get"; server.Push401 = path == "sync-post";
            f.OnUI(() => store.WeatherCity = "Trigger push");
            await store.SyncNowAsync();
        }
        else { server.UnauthorizedPath = path; await store.RefreshMacCalendarsAsync(); }
        Assert.False(store.IsPaired); Assert.False(store.HasSyncToken); Assert.Empty(store.Events); Assert.Empty(store.MacCalendars);
        Assert.False(File.Exists(f.CachePath)); Assert.False(File.Exists(f.CachePath + ".bak")); Assert.Equal("Pair again", store.SyncStatus);
        int calls = server.Calls.Count; await store.RefreshMacCalendarsAsync(); Assert.Equal(calls, server.Calls.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnpairOrSync401DuringUncancellableFindPreventsInFlightResurrection(bool sync401)
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        await f.Load(store); await store.RefreshMacCalendarsAsync();
        var started = Signal(); var release = Signal();
        server.Find = async (_, _) => { started.SetResult(); await release.Task; return Reply(FindResult([Event("stale-private")])); };
        var refresh = store.RefreshMacCalendarsAsync(); await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (sync401) { server.Sync401 = true; await store.SyncNowAsync(); }
        else await store.UnpairAsync();
        Assert.Empty(store.Events); Assert.Empty(store.MacCalendars); Assert.False(File.Exists(f.CachePath));
        release.SetResult(); await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(store.Events); Assert.Empty(store.MacCalendars); Assert.False(File.Exists(f.CachePath)); Assert.False(store.IsPaired); Assert.False(store.MacBusy);
    }

    [Fact]
    public async Task UnpairInvalidatesMacImmediatelyEvenWhileWaitingForExistingSyncGate()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        await f.Load(store);
        var started = Signal(); var release = Signal();
        server.Pull = async (_, _) => { started.SetResult(); await release.Task; return Reply(new ChangesResponse([], 0, false)); };
        var sync = store.SyncNowAsync(); await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var unpair = store.UnpairAsync();
        Assert.False(unpair.IsCompleted); Assert.Empty(store.Events); Assert.False(store.IsPaired); Assert.False(File.Exists(f.CachePath));
        release.SetResult(); await sync; await unpair;
        Assert.False(store.IsPaired); Assert.False(store.HasSyncToken); Assert.Empty(store.MacCalendars);
    }

    [Fact]
    public async Task LatestNavigationWinsOverOlderInflightRangeAndOptOutAlsoInvalidatesInflight()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        await f.Load(store);
        var started = Signal(); var release = Signal(); int sequence = 0;
        server.Find = async (_, _) =>
        {
            if (Interlocked.Increment(ref sequence) == 1) { started.SetResult(); await release.Task; return Reply(FindResult([Event("old")])); }
            return Reply(FindResult([Event("new")]));
        };
        var old = store.RefreshMacCalendarsAsync(); await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await store.SetMacVisibleRangeAsync(Start.AddDays(7), Start.AddDays(14));
        release.SetResult(); await old;
        Assert.Equal("new", store.GetMacSnapshot(Assert.Single(store.Events))!.Id);
        started = Signal(); release = Signal(); sequence = 0;
        var pending = store.RefreshMacCalendarsAsync(); await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.OnUI(() => store.UseMacCalendars = false); release.SetResult(); await pending;
        Assert.Empty(store.Events); Assert.False(File.Exists(f.CachePath));
    }

    [Fact]
    public async Task SplitsRecursivelyAndDeduplicatesIdPlusOccurrenceWithoutKeepingTruncatedParents()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        server.Find = (body, _) =>
        {
            var from = DateTimeOffset.Parse(body.GetProperty("start").GetString()!);
            var to = DateTimeOffset.Parse(body.GetProperty("end").GetString()!);
            return Task.FromResult(to - from > TimeSpan.FromDays(3)
                ? Reply(FindResult([Event("discard-truncated-parent")], 2001, true))
                : Reply(FindResult([Event(), Event(occurrence: from.ToString("O", CultureInfo.InvariantCulture))])));
        };
        await f.Load(store);
        int leafCalls = server.Calls.Count(c => c.Operation == "find" &&
            DateTimeOffset.Parse(c.Body.GetProperty("end").GetString()!) - DateTimeOffset.Parse(c.Body.GetProperty("start").GetString()!) <= TimeSpan.FromDays(3));
        Assert.True(leafCalls > 2); Assert.Equal(leafCalls + 1, store.Events.Count);
        Assert.DoesNotContain(store.Events, e => store.GetMacSnapshot(e)!.Id == "discard-truncated-parent");
        Assert.Equal(store.Events.Count, store.Events.Select(e => store.GetMacSnapshot(e)!.ToReference()).Distinct().Count());
        Assert.True(store.MacOnline); Assert.True(File.Exists(f.CachePath));
    }

    [Fact]
    public async Task TotalMismatchTriggersSplitEvenWithoutFlagAndUnsplittableDensityFailsVisiblyPreservingLastCompleteCache()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        int sequence = 0;
        server.Find = (_, _) => Task.FromResult(++sequence == 1 ? Reply(FindResult([], 2001)) : Reply(FindResult([Event()])));
        await f.Load(store); Assert.Equal(3, server.FindCalls); Assert.Single(store.Events);
        var bytes = File.ReadAllBytes(f.CachePath);
        server.Find = (_, _) => Task.FromResult(Reply(FindResult([Event("partial")], 2001, true)));
        await store.RefreshMacCalendarsAsync();
        Assert.Contains("could not be loaded completely", store.MacStatus);
        Assert.False(store.MacOnline); Assert.Empty(store.MacOfflineBanner); Assert.Single(store.Events);
        Assert.Equal("private-event", store.GetMacSnapshot(Assert.Single(store.Events))!.Id);
        Assert.Equal(bytes, File.ReadAllBytes(f.CachePath)); Assert.InRange(server.FindCalls, 4, 30);
    }

    [Fact]
    public async Task MoreThan2000RealOccurrencesLoadCompletelyAcrossSplitAndOverlapBoundaries()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        var all = Enumerable.Range(0, 2501).Select(i => Event("many-" + i) with
        {
            RawStart = Start.AddMinutes(i * 5).ToString("O"), RawEnd = Start.AddMinutes(i * 5 + 30).ToString("O"),
            Occurrence = Start.AddMinutes(i * 5).ToString("O")
        }).ToArray();
        server.Find = (body, _) =>
        {
            var from = DateTimeOffset.Parse(body.GetProperty("start").GetString()!);
            var to = DateTimeOffset.Parse(body.GetProperty("end").GetString()!);
            var found = all.Where(e => e.Start < to && e.End > from).ToArray();
            return Task.FromResult(Reply(FindResult(found.Take(2000).ToArray(), found.Length, found.Length > 2000)));
        };
        await f.Load(store);
        Assert.True(store.MacOnline); Assert.Equal(2501, store.Events.Count); Assert.Equal(3, server.FindCalls);
        Assert.Equal(2501, store.Events.Select(e => store.GetMacSnapshot(e)!.ToReference()).Distinct().Count());
        var cache = new MacCalendarCache(f.CachePath, f.Protector).Load("http://fake.invalid\nfake-device")!;
        Assert.Equal(2501, cache.Events.Length);
    }

    [Fact]
    public async Task ReviewedSnapshotStaysAttachedToExactProjectionAcrossRefreshAndIsForgottenOnUnpair()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        await f.Load(store); var old = Assert.Single(store.Events); var expected = store.GetMacSnapshot(old)!.ToExpect();
        server.Events = [Event() with { Title = "Changed on Mac" }];
        await store.RefreshMacCalendarsAsync(); var latest = Assert.Single(store.Events);
        Assert.NotSame(old, latest); Assert.Equal(expected, store.GetMacSnapshot(old)!.ToExpect());
        Assert.Equal("Changed on Mac", store.GetMacSnapshot(latest)!.Title);
        Assert.True(store.CanEditMac(old)); // A later write must send the older expect and let the Mac reject a conflict.
        Assert.Null(store.GetMacSnapshot(old with { })); // Unknown clones cannot accidentally acquire a new expect.
        await store.UnpairAsync(); Assert.Null(store.GetMacSnapshot(old)); Assert.Null(store.GetMacSnapshot(latest));
    }

    [Fact]
    public async Task UnpairRestartNeverLoadsCacheAndAnOfflineFirstLoadHasExplicitEmptyStatus()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client();
        using (var store = f.Create(http)) { await f.Load(store); await store.UnpairAsync(); }
        int calls = server.Calls.Count;
        using (var restarted = f.Create(http, paired: false))
        {
            Assert.False(restarted.IsPaired); Assert.Empty(restarted.Events); await f.Load(restarted); Assert.Equal(calls, server.Calls.Count);
        }
        server.Offline = true;
        using var fresh = f.Create(http); await f.Load(fresh);
        Assert.False(fresh.MacOnline); Assert.Empty(fresh.Events); Assert.Empty(fresh.MacOfflineBanner);
        Assert.Equal("The Mac isn't reachable. No cached Mac calendars are available.", fresh.MacStatus);
    }

    [Fact]
    public async Task RangeGuardRejectsOver400DaysIncludingPaddingBeforeSendingAnything()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = store.SetMacVisibleRangeAsync(Start, Start.AddDays(387)); });
        Assert.Throws<ArgumentException>(() => { _ = store.SetMacVisibleRangeAsync(Start, Start); });
        Assert.Empty(server.Calls);
        await store.SetMacVisibleRangeAsync(Start, Start.AddDays(386)); Assert.True(store.MacOnline);
    }

    [Theory]
    [InlineData("Day", 1)]
    [InlineData("Week", 7)]
    [InlineData("Days", 9)]
    [InlineData("Month", 42)]
    [InlineData("Year", 366)]
    [InlineData("List", 30)]
    public async Task EveryViewNavigatesVisibleRangeAndRenderOrChangedNeverLoops(string mode, int days)
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        using var model = f.OnUI(() => new MainViewModel(store));
        f.OnUI(() => { model.DaysCount = 9; model.SelectDate(new DateTime(2028, 2, 15), mode); });
        await model.MacRefreshTask;
        var range = f.OnUI(() => model.MacVisibleRange);
        Assert.Equal(days, (range.End.Date - range.Start.Date).TotalDays);
        var last = server.Calls.Last(c => c.Operation == "find").Body;
        Assert.Equal(range.Start.AddDays(-7), DateTimeOffset.Parse(last.GetProperty("start").GetString()!));
        Assert.Equal(range.End.AddDays(7), DateTimeOffset.Parse(last.GetProperty("end").GetString()!));
        int calls = server.FindCalls;
        f.OnUI(() => { model.Refresh(); store.Save(); model.ShowReminders = true; model.SearchText = "Private"; });
        Assert.Equal(calls, server.FindCalls);
        await f.OnUI(() => model.RefreshCommand.ExecuteAsync(null)); Assert.Equal(calls + 1, server.FindCalls);
        f.OnUI(() => model.NextCommand.Execute(null)); await model.MacRefreshTask; Assert.Equal(calls + 2, server.FindCalls);
        if (mode == "List") { f.OnUI(model.ExtendList); await model.MacRefreshTask; Assert.Equal(60, model.ListSpan); Assert.Equal(calls + 3, server.FindCalls); }
    }

    [Fact]
    public async Task RefreshTimerRunsAtTwoMinutesOnlyWhileVisibleAndStopsOnDispose()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        await f.Load(store); int calls = server.FindCalls;
        f.Clock.Advance(TimeSpan.FromMinutes(10)); Assert.Equal(calls, server.FindCalls);
        f.OnUI(() => store.SetMacWindowVisible(true));
        f.Clock.Advance(TimeSpan.FromSeconds(119)); Assert.Equal(calls, server.FindCalls);
        var finished = Signal();
        store.ErrorChanged += (_, _) => { if (!store.MacBusy && server.FindCalls > calls) finished.TrySetResult(); };
        f.Clock.Advance(TimeSpan.FromSeconds(1)); await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(calls + 1, server.FindCalls);
        f.OnUI(() => store.SetMacWindowVisible(false));
        f.Clock.Advance(TimeSpan.FromMinutes(10)); Assert.Equal(calls + 1, server.FindCalls);
        f.OnUI(() => store.SetMacWindowVisible(true)); store.Dispose();
        f.Clock.Advance(TimeSpan.FromMinutes(10)); Assert.Equal(calls + 1, server.FindCalls);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(503)]
    public async Task ServerErrorsAreShownVerbatimAndNeverEnableCachedEdits(int status)
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        await f.Load(store); server.CalendarError = status;
        await store.RefreshMacCalendarsAsync();
        Assert.Equal("Exact human-readable Mac error.", store.MacStatus); Assert.False(store.MacOnline);
        Assert.False(store.CanEditMac(Assert.Single(store.Events))); Assert.Empty(store.MacOfflineBanner);
    }

    [Fact]
    public async Task CorruptCacheReportsFailureAndRecoversOnRefreshWithoutExposingData()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client();
        using (var store = f.Create(http)) await f.Load(store);
        File.WriteAllBytes(f.CachePath, [1, 2, 3]);
        using var restarted = f.Create(http);
        Assert.Empty(restarted.Events); Assert.Contains("cache could not be opened", restarted.MacStatus);
        await f.Load(restarted); Assert.True(restarted.MacOnline); Assert.Single(restarted.Events);
    }

    [Fact]
    public async Task CacheProtectionFailureIsVisibleButDoesNotClaimMacIsOffline()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        f.Protector.FailProtect = true; await f.Load(store);
        Assert.True(store.MacOnline); Assert.Single(store.Events); Assert.Contains("cache could not be saved", store.MacStatus);
        Assert.Empty(store.MacOfflineBanner); Assert.False(File.Exists(f.CachePath));
    }

    [Fact]
    public async Task ReadOnlyAndAllDayProjectionPreserveAccessAndExclusiveMacDates()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http);
        server.Events = [Event(editable: false) with { AllDay = true, RawStart = "2026-11-02T00:00:00+14:00", RawEnd = "2026-11-04T00:00:00+14:00" }];
        await f.Load(store);
        var ev = Assert.Single(store.Events); Assert.False(store.CanEditMac(ev));
        Assert.Equal(new DateTime(2026, 11, 2), ev.Start.LocalDateTime); Assert.Equal(new DateTime(2026, 11, 4), ev.End.LocalDateTime);
        Assert.Equal("2026-11-02T00:00:00+14:00", store.GetMacSnapshot(ev)!.RawStart);
        f.OnUI(() =>
        {
            var editor = new EventEditorViewModel(store, null, Start.LocalDateTime);
            Assert.DoesNotContain(editor.Calendars, c => c.SourceID == "mac");
            Assert.False(store.CreateHolds("Hold", [new(Start, Start.AddHours(1))], store.Calendars.First(c => c.SourceID == "mac"), [], ""));
        });
    }

    [Fact]
    public async Task PairingAfterUnpairedNavigationLoadsSourceAndUnpairPreservesLocalItems()
    {
        using var f = new Fixture(); var server = new FakeMac(); using var http = server.Client(); using var store = f.Create(http, paired: false);
        f.OnUI(() => store.Events.Add(new() { Title = "Local" }));
        await f.Load(store); Assert.Empty(server.Calls);
        await store.PairAsync("http://fake.invalid", "FAKECODE");
        Assert.True(store.MacOnline); Assert.Equal(2, store.Events.Count);
        f.OnUI(store.Unpair);
        Assert.Equal("Local", Assert.Single(store.Events).Title); Assert.Empty(store.MacCalendars); Assert.False(File.Exists(f.CachePath));
    }
}
