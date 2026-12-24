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

public sealed class MacCalendarSettingsTests
{
    private const string Connected = "Connected to Settings Mac: 2 calendars (1 you can change)";
    private const string Human = "Exact Mac calendar permission error.";
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-11-01T00:00:00-05:00", CultureInfo.InvariantCulture);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static HttpResponseMessage Reply(object value, int status = 200) => new((HttpStatusCode)status)
        { Content = new StringContent(JsonSerializer.Serialize(value, Web), Encoding.UTF8, "application/json") };
    private static MacCalendarEvent Event() => new()
    {
        Id = "settings-event", Title = "Mac event", CalendarId = "writable-id", Calendar = "My calendar", Editable = true,
        Occurrence = "2026-11-02T09:00:00-05:00", RawStart = "2026-11-02T09:00:00-05:00", RawEnd = "2026-11-02T10:00:00-05:00"
    };
    private sealed class Mac
    {
        public string Features = ",\"features\":[\"calendar\"]";
        public string ServerName = "Settings Mac";
        public bool ReadOnly;
        public bool Offline, FailSync;
        public int Error;
        public string ErrorPath = "/v1/calendar";
        public Func<Task<HttpResponseMessage>>? Find;
        public Func<Task<HttpResponseMessage>>? Health;
        public ConcurrentQueue<(string Path, string Op, JsonElement Body)> Calls { get; } = new();
        public ConcurrentQueue<SyncRecord> Pushed { get; } = new();
        public int FindCount => Calls.Count(c => c.Op == "find");
        public HttpClient Client() => new(new LocalDataStoreTests.Handler(async (request, ct) =>
        {
            Assert.Equal("settings.invalid", request.RequestUri!.Host);
            var path = request.RequestUri.AbsolutePath;
            var body = request.Content is null ? default : JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync(ct));
            var op = path == "/v1/calendar" ? body.GetProperty("op").GetString()! : request.Method.Method;
            Calls.Enqueue((path, op, body));
            if (Offline) throw new HttpRequestException("synthetic offline");
            if (path == ErrorPath && Error != 0)
                return path == "/v1/health" ? Reply(new { error = new { message = Human } }, Error)
                    : Reply(new { ok = false, code = "no_access", message = Human }, Error);
            if (path == "/v1/health")
            {
                Assert.Equal(HttpMethod.Get, request.Method); Assert.Null(request.Headers.Authorization);
                return Health is not null ? await Health() : new(HttpStatusCode.OK)
                { Content = new StringContent("{\"ok\":true,\"protocolVersion\":1,\"serverTime\":0,\"serverName\":" + JsonSerializer.Serialize(ServerName) + Features + "}") };
            }
            if (path == "/v1/pair")
            {
                Assert.Null(request.Headers.Authorization);
                Assert.Equal(new[] { "code", "deviceName", "platform" }, body.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
                Assert.Equal("ABCDEFGH", body.GetProperty("code").GetString());
                Assert.Equal("windows", body.GetProperty("platform").GetString());
                return Reply(new PairResponse("settings-device", "synthetic-settings-token", "Settings Mac"));
            }
            Assert.Equal("Bearer synthetic-settings-token", request.Headers.Authorization?.ToString());
            if (path == "/v1/changes")
            {
                if (FailSync) throw new HttpRequestException("synthetic metadata sync failure");
                if (request.Method == HttpMethod.Get) return Reply(new ChangesResponse([], 0, false));
                var records = body.Deserialize<PushRequest>(Web)!.Records;
                foreach (var r in records) Pushed.Enqueue(r);
                return Reply(new PushResponse(records, []));
            }
            Assert.Equal("/v1/calendar", path);
            return op switch
            {
                "calendars" => Reply(new { ok = true, @default = "My calendar", calendars = new[]
                {
                    new { id = "writable-id", title = "My calendar", account = "Existing account", color = "#123456", writable = !ReadOnly },
                    new { id = "locked-id", title = "Locked", account = "Existing account", color = "#654321", writable = false }
                } }),
                "find" => Find is not null ? await Find() : Reply(new { ok = true, events = new[] { Event() }, total = 1, truncated = false }),
                "reminders" => Reply(new { ok = true, reminders = new[] { new { id = "reminder-id", title = "Mac reminder", list = "Existing list" } }, total = 1 }),
                _ => throw new InvalidOperationException("Unexpected calendar operation " + op)
            };
        }));
    }
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "mac-settings-tests", Guid.NewGuid().ToString("N"));
        public StoreTestDispatcher Dispatcher { get; } = new();
        public Mac Mac { get; } = new();
        public HttpClient Http { get; }
        public LocalDataStore Store { get; private set; }
        public string Cache => Path.Combine(Root, "mac-calendars.cache");
        public T UI<T>(Func<T> action) => Dispatcher.Invoke(action);
        public void UI(Action action) => Dispatcher.Invoke(() => { action(); return true; });
        public Fixture(bool paired = true, bool demo = false, bool oldPreferences = false)
        {
            Http = Mac.Client();
            if (oldPreferences)
            {
                Directory.CreateDirectory(Root);
                File.WriteAllText(Path.Combine(Root, "preferences.json"), "{\"ServerUrl\":\"http://settings.invalid\"}");
            }
            Store = Create(demo);
            if (paired && !demo) UI(() =>
            {
                Store.ServerUrl = "http://settings.invalid";
                Store.SaveSyncToken("synthetic-settings-token"); Store.SetSyncDeviceId("settings-device");
            });
        }
        private LocalDataStore Create(bool demo = false) => UI(() => new LocalDataStore(demo, Root, Http, Dispatcher,
            new LocalDataStoreTests.FakeProtector(), startScheduler: false));
        public void Restart() { Store.Dispose(); Store = Create(); }
        public SettingsViewModel Settings(bool observe = true) => UI(() =>
        {
            var vm = new SettingsViewModel(Store);
            if (observe) vm.ObserveStore();
            return vm;
        });
        public Task Load() => Store.SetMacVisibleRangeAsync(Start, Start.AddDays(7));
        public async Task Idle()
        {
            var done = Signal();
            EventHandler handler = (_, _) => { if (!Store.MacBusy) done.TrySetResult(); };
            UI(() => { Store.ErrorChanged += handler; if (!Store.MacBusy) done.TrySetResult(); });
            try { await done.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
            finally { UI(() => Store.ErrorChanged -= handler); }
        }
        public void Dispose() { Store.Dispose(); Http.Dispose(); Dispatcher.Dispose(); if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FreshAndOldPreferencesDefaultOnAfterSupportedPair(bool old)
    {
        using var f = new Fixture(paired: false, oldPreferences: old);
        var vm = f.Settings();
        Assert.True(f.Store.UseMacCalendars); Assert.False(vm.UseMacCalendars); Assert.False(vm.CanUseMacCalendars);
        Assert.Contains("Pair this PC", vm.MacCalendarStatus); Assert.False(vm.RefreshMacCalendarsCommand.CanExecute(null));
        f.UI(() => { vm.UseMacCalendars = false; vm.ServerUrl = "http://settings.invalid"; vm.PairingCode = "ABCDEFGH"; });
        Assert.True(f.Store.UseMacCalendars); Assert.Empty(f.Mac.Calls);
        await f.Load(); Assert.Empty(f.Mac.Calls);
        await f.UI(() => vm.PairCommand.ExecuteAsync(null));
        Assert.True(vm.IsPaired); Assert.True(vm.UseMacCalendars); Assert.True(vm.CanUseMacCalendars);
        Assert.Equal(Connected, vm.MacCalendarStatus); Assert.Equal("", vm.PairingCode);
        var find = Assert.Single(f.Mac.Calls.Where(c => c.Op == "find")).Body;
        Assert.Equal(Start.AddDays(-7), DateTimeOffset.Parse(find.GetProperty("start").GetString()!));
        Assert.Equal(Start.AddDays(14), DateTimeOffset.Parse(find.GetProperty("end").GetString()!));
        var calls = f.Mac.Calls.Count; await f.Load(); f.UI(vm.RefreshStatus);
        Assert.Equal(calls, f.Mac.Calls.Count); // Same range and rendering do not refetch.
        Assert.DoesNotContain(f.Mac.Pushed, r => r.Payload.Contains("UseMacCalendars", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PairWithoutNavigationStillProbesHealthThenNavigationLoads()
    {
        using var f = new Fixture(paired: false); var vm = f.Settings();
        await f.Store.PairAsync("http://settings.invalid", "ABCDEFGH");
        Assert.True(f.Store.MacSupported); Assert.True(vm.UseMacCalendars); Assert.True(vm.CanUseMacCalendars);
        Assert.False(f.Store.MacOnline); Assert.Contains("Open a calendar view", vm.MacCalendarStatus);
        Assert.Single(f.Mac.Calls.Where(c => c.Path == "/v1/health")); Assert.Equal(0, f.Mac.FindCount);
        await f.Load(); Assert.Equal(Connected, vm.MacCalendarStatus);
    }

    [Fact]
    public async Task NewPairWithOldMacImmediatelyShowsUpdateWithoutCalendarRequests()
    {
        using var f = new Fixture(paired: false); await f.Load(); f.Mac.Features = "";
        var vm = f.Settings();
        await f.Store.PairAsync("http://settings.invalid", "ABCDEFGH");
        Assert.True(vm.IsPaired); Assert.False(vm.UseMacCalendars); Assert.False(vm.CanUseMacCalendars);
        Assert.Equal(LocalDataStore.MacUpdateMessage, vm.MacCalendarStatus);
        Assert.Equal(0, f.Mac.FindCount); Assert.True(vm.RefreshMacCalendarsCommand.CanExecute(null));
    }

    [Fact]
    public async Task StaleHealthCannotRestoreSupportAfterUnpair()
    {
        using var f = new Fixture(); var entered = Signal(); var release = Signal();
        f.Mac.Health = async () =>
        {
            entered.TrySetResult(); await release.Task;
            return Reply(new { ok = true, protocolVersion = 1, serverTime = 0, serverName = "Stale Mac", features = new[] { "calendar" } });
        };
        var vm = f.Settings(observe: false);
        var pending = f.Store.RefreshMacCalendarSettingsAsync(); f.UI(vm.ObserveStore);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(vm.MacBusy); Assert.False(vm.CanUseMacCalendars);
        await f.Store.UnpairAsync(); release.SetResult(); await pending;
        Assert.False(vm.IsPaired); Assert.False(vm.UseMacCalendars); Assert.Null(f.Store.MacSupported);
        Assert.Equal(0, f.Mac.FindCount); Assert.Empty(f.Store.Events);
    }

    [Fact]
    public async Task SuccessfulPairProbesEvenWhenMetadataSyncFails()
    {
        using var f = new Fixture(paired: false); await f.Load(); f.Mac.FailSync = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => f.Store.PairAsync("http://settings.invalid", "ABCDEFGH"));
        Assert.True(f.Store.IsPaired); Assert.True(f.Store.MacOnline); Assert.Equal(Connected, f.Store.MacStatus);
        Assert.Equal(1, f.Mac.FindCount); Assert.Contains("metadata sync failure", f.Store.LastError);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"features\":null")]
    [InlineData(",\"features\":[]")]
    [InlineData(",\"features\":[\"Calendar\"]")]
    public async Task UnsupportedHealthExactCopyAndExplicitRefreshDetectsUpgrade(string features)
    {
        using var f = new Fixture(); await f.Load(); var vm = f.Settings();
        f.Mac.Features = features;
        await f.UI(() => vm.RefreshMacCalendarsCommand.ExecuteAsync(null));
        Assert.False(vm.UseMacCalendars); Assert.False(vm.CanUseMacCalendars); Assert.True(f.Store.UseMacCalendars);
        Assert.Equal("Update Almanac Sync on your Mac to see its calendars here.", vm.MacCalendarStatus);
        Assert.False(f.Store.MacSupported); Assert.Empty(f.Store.Events); Assert.Empty(f.Store.Reminders);
        Assert.False(File.Exists(f.Cache)); Assert.True(vm.RefreshMacCalendarsCommand.CanExecute(null));
        f.UI(() => vm.UseMacCalendars = false); Assert.True(f.Store.UseMacCalendars);
        f.Mac.Features = ",\"features\":[\"calendar\"]";
        await f.UI(() => vm.RefreshMacCalendarsCommand.ExecuteAsync(null));
        Assert.True(vm.CanUseMacCalendars); Assert.True(vm.UseMacCalendars); Assert.Equal(Connected, vm.MacCalendarStatus);
        Assert.Equal(2, f.Mac.FindCount);
    }

    [Fact]
    public async Task ToggleOffCleansCacheReviewsAndPersistsThenOnReloadsSameRange()
    {
        using var f = new Fixture(); await f.Load(); var vm = f.Settings();
        var old = Assert.Single(f.Store.Events); var reminder = Assert.Single(f.Store.Reminders);
        f.UI(() => f.Store.Events.Add(new() { Title = "Local event" }));
        f.UI(() => vm.UseMacCalendars = false);
        Assert.False(f.Store.UseMacCalendars); Assert.False(vm.UseMacCalendars); Assert.True(vm.CanUseMacCalendars);
        Assert.Contains("off on this PC", vm.MacCalendarStatus); Assert.Equal("Local event", Assert.Single(f.Store.Events).Title);
        Assert.Empty(f.Store.Reminders); Assert.Null(f.Store.GetMacSnapshot(old)); Assert.Null(f.Store.GetMacReminderSnapshot(reminder));
        Assert.False(File.Exists(f.Cache)); Assert.False(File.Exists(f.Cache + ".bak")); Assert.False(f.Store.MacOnline);
        using (var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(f.Root, "store.json"))))
            Assert.False(saved.RootElement.GetProperty("Preferences").GetProperty("UseMacCalendars").GetBoolean());
        await f.Store.SyncNowAsync();
        Assert.DoesNotContain(f.Mac.Pushed, r => r.Payload.Contains("UseMacCalendars", StringComparison.OrdinalIgnoreCase));
        await f.UI(() => vm.RefreshMacCalendarsCommand.ExecuteAsync(null));
        Assert.Equal(1, f.Mac.FindCount); Assert.False(f.Store.UseMacCalendars); // Explicit opt-out refresh is health only.
        f.UI(() => vm.UseMacCalendars = true); await f.Idle();
        Assert.Equal(Connected, vm.MacCalendarStatus); Assert.Equal(2, f.Mac.FindCount); Assert.True(File.Exists(f.Cache));
        f.UI(vm.StopObservingStore); f.Restart();
        Assert.True(f.Store.UseMacCalendars); Assert.False(f.Store.MacOnline); Assert.Single(f.Store.Events.Where(e => e.IsMacEvent));
    }

    [Fact]
    public async Task DisabledRestartCanProbeSupportWithoutLoadingAndThenEnable()
    {
        using var f = new Fixture(); await f.Load(); f.UI(() => f.Store.UseMacCalendars = false); f.Restart();
        Assert.False(f.Store.UseMacCalendars); Assert.Null(f.Store.MacSupported);
        await f.Load(); Assert.Equal(1, f.Mac.FindCount);
        var vm = f.Settings(); await f.Idle();
        Assert.True(vm.CanUseMacCalendars); Assert.False(vm.UseMacCalendars); Assert.Contains("off on this PC", vm.MacCalendarStatus);
        Assert.Equal(1, f.Mac.FindCount); Assert.Empty(f.Store.Events); Assert.False(File.Exists(f.Cache));
        f.UI(() => vm.UseMacCalendars = true); await f.Idle();
        Assert.True(f.Store.MacOnline); Assert.Equal(Connected, vm.MacCalendarStatus); Assert.Equal(2, f.Mac.FindCount);
    }

    [Fact]
    public async Task OptOutSurvivesUnpairAndNewPairButHealthStillProbes()
    {
        using var f = new Fixture(); await f.Load(); var vm = f.Settings(); f.UI(() => vm.UseMacCalendars = false);
        await f.Store.UnpairAsync(); await f.Store.PairAsync("http://settings.invalid", "ABCDEFGH");
        Assert.True(f.Store.MacSupported); Assert.True(vm.CanUseMacCalendars); Assert.False(vm.UseMacCalendars);
        Assert.False(f.Store.MacOnline); Assert.Empty(f.Store.Events); Assert.Equal(1, f.Mac.FindCount);
        f.UI(() => vm.UseMacCalendars = true); await f.Idle(); Assert.Equal(Connected, vm.MacCalendarStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfflineStatusDoesNotInventConnectedCountsAndCachedItemsStayReadOnly(bool cached)
    {
        using var f = new Fixture();
        if (cached) { await f.Load(); f.Restart(); }
        f.Mac.Offline = true; var vm = f.Settings(); await f.Idle(); await f.Load();
        Assert.False(f.Store.MacOnline); Assert.Contains("The Mac isn't reachable.", vm.MacCalendarStatus);
        Assert.DoesNotContain("Connected to", vm.MacCalendarStatus); Assert.True(vm.RefreshMacCalendarsCommand.CanExecute(null));
        if (cached)
        {
            Assert.StartsWith("Showing your Mac's calendars from ", vm.MacCalendarStatus);
            Assert.True(vm.CanUseMacCalendars); Assert.False(f.Store.CanEditMac(Assert.Single(f.Store.Events)));
            Assert.False(f.Store.CanCompleteMacReminder(Assert.Single(f.Store.Reminders)));
        }
        else { Assert.Contains("No cached Mac calendars", vm.MacCalendarStatus); Assert.Empty(f.Store.Events); Assert.False(vm.CanUseMacCalendars); }
        f.Mac.Offline = false; await f.UI(() => vm.RefreshMacCalendarsCommand.ExecuteAsync(null));
        Assert.Equal(Connected, vm.MacCalendarStatus); Assert.True(vm.UseMacCalendars);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task ServerErrorsStayTruthfulAndRefreshRecovers(int status)
    {
        using var f = new Fixture(); await f.Load(); var vm = f.Settings(); f.Mac.Error = status;
        await f.UI(() => vm.RefreshMacCalendarsCommand.ExecuteAsync(null));
        Assert.Equal(Human, vm.MacCalendarStatus); Assert.False(f.Store.MacOnline);
        Assert.False(f.Store.CanEditMac(Assert.Single(f.Store.Events))); Assert.True(vm.RefreshMacCalendarsCommand.CanExecute(null));
        f.Mac.Error = 0; await f.UI(() => vm.RefreshMacCalendarsCommand.ExecuteAsync(null)); Assert.Equal(Connected, vm.MacCalendarStatus);
    }

    [Theory]
    [InlineData("/v1/health")]
    [InlineData("/v1/calendar")]
    public async Task UnauthorizedRevokesSourceAndUpdatesOpenSettings(string path)
    {
        using var f = new Fixture(); await f.Load(); var vm = f.Settings(); f.Mac.Error = 401; f.Mac.ErrorPath = path;
        await f.UI(() => vm.RefreshMacCalendarsCommand.ExecuteAsync(null));
        Assert.False(vm.IsPaired); Assert.False(vm.UseMacCalendars); Assert.False(vm.CanUseMacCalendars);
        Assert.Contains("Pair this PC", vm.MacCalendarStatus); Assert.Contains(Human, vm.Error); Assert.Contains("Pair this device again.", vm.Error);
        Assert.False(vm.RefreshMacCalendarsCommand.CanExecute(null)); Assert.Empty(f.Store.Events); Assert.Empty(f.Store.Reminders);
        Assert.False(File.Exists(f.Cache)); Assert.False(f.Store.HasSyncToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DemoAndUnpairedSettingsCannotFetchOrChangePreference(bool demo)
    {
        using var f = new Fixture(paired: false, demo: demo); var vm = f.Settings();
        Assert.False(vm.CanUseMacCalendars); Assert.False(vm.UseMacCalendars); Assert.False(vm.RefreshMacCalendarsCommand.CanExecute(null));
        f.UI(() => vm.UseMacCalendars = false); await f.Store.RefreshMacCalendarSettingsAsync();
        Assert.True(f.Store.UseMacCalendars); Assert.Empty(f.Mac.Calls);
        Assert.Contains(demo ? "Demo mode" : "Pair this PC", vm.MacCalendarStatus);
    }

    [Fact]
    public async Task OpenSettingsFollowsSourceServerNameAndWritableCountWithoutInitiatingAnotherFetch()
    {
        using var f = new Fixture(); await f.Load(); var vm = f.Settings();
        Assert.Equal(Connected, vm.MacCalendarStatus);
        f.Mac.ServerName = "Renamed Mac"; f.Mac.ReadOnly = true;
        await f.Store.RefreshMacCalendarsAsync();
        Assert.Equal("Connected to Renamed Mac: 2 calendars (0 you can change)", vm.MacCalendarStatus);
        Assert.Equal(2, f.Mac.FindCount);
    }

    [Fact]
    public async Task ChangedAndErrorChangedNotifyOpenSettingsWithoutFetchLoopsAndDetachOnClose()
    {
        using var f = new Fixture(); await f.Load(); var vm = f.Settings();
        var properties = new List<string?>(); f.UI(() => vm.PropertyChanged += (_, e) => properties.Add(e.PropertyName));
        var entered = Signal(); var release = Signal();
        f.Mac.Find = async () => { entered.TrySetResult(); await release.Task; return Reply(new { ok = true, events = new[] { Event() }, total = 1, truncated = false }); };
        var pending = f.Store.RefreshMacCalendarsAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.UI(() => { Assert.True(vm.MacBusy); Assert.Contains(nameof(vm.MacBusy), properties); Assert.Contains(nameof(vm.MacCalendarStatus), properties); properties.Clear(); });
        release.SetResult(); await pending;
        f.UI(() =>
        {
            Assert.False(vm.MacBusy); Assert.Equal(Connected, vm.MacCalendarStatus);
            Assert.Contains(nameof(vm.CanUseMacCalendars), properties); properties.Clear();
            f.Store.UseMacCalendars = false; // Changed, with no fetch.
            Assert.Contains(nameof(vm.UseMacCalendars), properties); Assert.Contains(nameof(vm.MacCalendarStatus), properties);
        });
        var count = f.Mac.Calls.Count;
        f.UI(() => { vm.RefreshStatus(); vm.RefreshStatus(); vm.ObserveStore(); });
        Assert.Equal(count, f.Mac.Calls.Count);
        f.UI(() => { vm.StopObservingStore(); properties.Clear(); f.Store.ClearError(); f.Store.Save(); Assert.Empty(properties); });
    }

    [Theory]
    [InlineData("disable", false)]
    [InlineData("disable", true)]
    [InlineData("unpair", false)]
    [InlineData("unpair", true)]
    [InlineData("repair", false)]
    [InlineData("repair", true)]
    public async Task LateUncancellableResultsNeverRestoreDisabledOrUnpairedSourceOrRevokeNewPair(string action, bool unauthorized)
    {
        using var f = new Fixture(); await f.Load(); var vm = f.Settings();
        var entered = Signal(); var release = Signal();
        f.Mac.Find = async () =>
        {
            entered.TrySetResult(); await release.Task;
            return unauthorized ? Reply(new { ok = false, code = "not_paired", message = "Stale unauthorized" }, 401)
                : Reply(new { ok = true, events = new[] { Event() }, total = 1, truncated = false });
        };
        var pending = f.Store.RefreshMacCalendarsAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (action == "disable") f.UI(() => vm.UseMacCalendars = false);
        else
        {
            await f.Store.UnpairAsync();
            if (action == "repair") { f.Mac.Find = null; await f.Store.PairAsync("http://settings.invalid", "ABCDEFGH"); }
        }
        release.SetResult(); await pending;
        Assert.False(vm.MacBusy);
        if (action == "repair") { Assert.True(vm.IsPaired); Assert.Equal(Connected, vm.MacCalendarStatus); Assert.Single(f.Store.Events); }
        else
        {
            Assert.Empty(f.Store.Events); Assert.Empty(f.Store.Reminders); Assert.False(File.Exists(f.Cache));
            Assert.False(vm.UseMacCalendars); Assert.Equal(action == "disable", vm.IsPaired);
        }
        Assert.DoesNotContain("Stale unauthorized", vm.Error);
    }

    [Fact]
    public async Task OpeningSettingsChecksUnknownHealthOnlyOnceAndCanRefreshUpdatedMacWhileOff()
    {
        using var f = new Fixture(); f.UI(() => f.Store.UseMacCalendars = false); f.Mac.Features = "";
        var vm = f.Settings(); await f.Idle();
        Assert.Equal(LocalDataStore.MacUpdateMessage, vm.MacCalendarStatus); Assert.True(vm.RefreshMacCalendarsCommand.CanExecute(null));
        var count = f.Mac.Calls.Count; f.UI(() => { vm.RefreshStatus(); f.Store.ClearError(); f.Store.Save(); });
        Assert.Equal(count, f.Mac.Calls.Count);
        f.Mac.Features = ",\"features\":[\"calendar\"]";
        await f.UI(() => vm.RefreshMacCalendarsCommand.ExecuteAsync(null));
        Assert.True(vm.CanUseMacCalendars); Assert.False(vm.UseMacCalendars); Assert.Equal(0, f.Mac.FindCount);
    }

    [Fact]
    public void PublicSettingsDoNotOfferTheUnavailableMacSync()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Almanac.App/Views/SettingsPage.xaml"));
        var xaml = XDocument.Load(path); XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var tabs = xaml.Descendants(ui + "TabViewItem").Select(e => (string?)e.Attribute("Header")).ToArray();
        Assert.Equal(["Appearance", "Templates", "General", "Travel", "Subscriptions"], tabs);
        Assert.DoesNotContain("PairCommand", xaml.ToString());
        Assert.DoesNotContain("UseMacCalendars", xaml.ToString());
    }
}
