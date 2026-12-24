using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Almanac.App;
using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class MacReminderTests
{
    private const string Human = "  Exact Mac reminder error.\nKeep this message.  ";
    private static readonly DateTimeOffset Day = DateTimeOffset.Parse("2026-11-02T00:00:00-05:00", CultureInfo.InvariantCulture);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static MacCalendarReminder Raw(string id = "EK/original:提醒 | id", string title = "  Reviewed Café 提醒  ", string list = "Private Tasks") =>
        new() { Id = id, Title = title, List = list, Color = "#123456", Notes = "Private reminder notes" };
    private static MacCalendarEvent Event(string title = "Mac event") => new()
    {
        Id = "event", Occurrence = "2026-11-02T09:00:00.123-05:00", Title = title,
        RawStart = "2026-11-02T09:00:00.123-05:00", RawEnd = "2026-11-02T10:00:00.456-05:00",
        CalendarId = "mac-calendar", Calendar = "Mac Calendar", Color = "#123456", Editable = true
    };
    private static HttpResponseMessage Reply(object value, int status = 200) => new((HttpStatusCode)status)
    { Content = new StringContent(JsonSerializer.Serialize(value, Web), Encoding.UTF8, "application/json") };
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed class Protector : ITokenProtector
    {
        public readonly List<byte[]> Buffers = [];
        public byte[] Protect(byte[] clear) { Buffers.Add(clear); return clear.Select(b => (byte)(b ^ 0xB7)).ToArray(); }
        public byte[] Unprotect(byte[] cipher) { var clear = cipher.Select(b => (byte)(b ^ 0xB7)).ToArray(); Buffers.Add(clear); return clear; }
    }
    private sealed class FakeMac
    {
        public MacCalendarReminder[] Reminders = [Raw()];
        public MacCalendarEvent Current = Event();
        public int? Total;
        public int ReminderError, WriteError;
        public bool Offline, WriteOffline, BadCompletion, FailReload;
        public string ReminderCode = "no_access";
        public Func<Task>? BeforeWrite, BeforeReminders;
        public readonly ConcurrentQueue<(string Op, JsonElement Body)> Calls = new();
        public IEnumerable<(string Op, JsonElement Body)> Writes => Calls.Where(c => c.Op == "complete_reminder");
        public HttpClient Client() => new(new LocalDataStoreTests.Handler(async (request, ct) =>
        {
            Assert.Equal("fake.invalid", request.RequestUri!.Host);
            if (Offline) throw new HttpRequestException("Fake offline");
            if (request.RequestUri.AbsolutePath == "/v1/health")
            {
                Calls.Enqueue(("health", default));
                return Reply(new { ok = true, protocolVersion = 1, serverTime = 0, serverName = "Fake Mac", features = new[] { "calendar" } });
            }
            if (request.RequestUri.AbsolutePath == "/v1/changes")
            {
                if (request.Method == HttpMethod.Get) return Reply(new ChangesResponse([], 0, false));
                var push = JsonSerializer.Deserialize<PushRequest>(await request.Content!.ReadAsStringAsync(ct), Web)!;
                return Reply(new PushResponse(push.Records, []));
            }
            Assert.Equal("/v1/calendar", request.RequestUri.AbsolutePath);
            Assert.Equal("Bearer fake-token", request.Headers.Authorization?.ToString());
            var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            var op = body.GetProperty("op").GetString()!;
            Calls.Enqueue((op, body));
            if (op == "complete_reminder")
            {
                if (BeforeWrite is not null) await BeforeWrite(); // Deliberately uncancellable for reset-race tests.
                if (WriteOffline) throw new HttpRequestException("Fake write offline");
                if (WriteError != 0) return Reply(new { ok = false, code = WriteError == 409 ? "changed" : "failure", message = Human }, WriteError);
                var id = body.GetProperty("id").GetString();
                var item = Reminders.Single(r => r.Id == id);
                if (item.Title != body.GetProperty("expectTitle").GetString()) return Reply(new { ok = false, code = "changed", message = Human }, 409);
                Reminders = Reminders.Where(r => r.Id != id).ToArray();
                if (FailReload) Offline = true;
                // The real completion response guarantees only these three fields (no due/colour/notes).
                return Reply(new { ok = true, completed = new { id = BadCompletion ? "wrong-id" : item.Id, title = item.Title, list = item.List } });
            }
            if (op == "calendars") return Reply(new { ok = true, @default = "Mac Calendar", calendars = new[] { new { id = "mac-calendar", title = "Mac Calendar", color = "#123456", writable = true, account = "Fake" } } });
            if (op == "find") return Reply(new { ok = true, events = new[] { Current }, total = 1, truncated = false });
            if (op == "reminders")
            {
                Assert.Equal(200, body.GetProperty("limit").GetInt32());
                Assert.Equal(new[] { "limit", "op" }, body.EnumerateObject().Select(p => p.Name).Order().ToArray());
                if (BeforeReminders is not null) await BeforeReminders();
                if (ReminderError != 0) return Reply(new { ok = false, code = ReminderCode, message = Human }, ReminderError);
                var result = Reminders.Take(200).ToArray();
                return Reply(new { ok = true, reminders = result, total = Total ?? Reminders.Length });
            }
            if (op == "update")
            {
                Current = Current with { Title = body.GetProperty("fields").GetProperty("title").GetString()! };
                Reminders = [Raw(title: "Reminder refreshed after event edit")];
                return Reply(new { ok = true, @event = Current });
            }
            throw new InvalidOperationException("Unsupported fake operation: " + op);
        }));
    }
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "mac-reminder-tests", Guid.NewGuid().ToString("N"));
        public readonly StoreTestDispatcher Dispatcher = new();
        public readonly Protector Protector = new();
        public readonly FakeMac Mac = new();
        public readonly HttpClient Http;
        public readonly LocalDataStore Store;
        public string Cache => Path.Combine(Root, "mac-calendars.cache");
        public Fixture()
        {
            Http = Mac.Client();
            Store = Create();
            UI(() => { Store.ServerUrl = "http://fake.invalid"; Store.SaveSyncToken("fake-token"); Store.SetSyncDeviceId("fake-device"); });
        }
        public LocalDataStore Create() => UI(() => new LocalDataStore(false, Root, Http, Dispatcher, Protector, startScheduler: false));
        public T UI<T>(Func<T> call) => Dispatcher.Invoke(call);
        public void UI(Action call) => UI(() => { call(); return true; });
        public Task Load() => Store.SetMacVisibleRangeAsync(Day, Day.AddDays(7), true);
        public ReminderItem Item => Store.Reminders.Single(r => r.IsMacReminder);
        public MainViewModel Main() => UI(() => new MainViewModel(Store));
        public void Dispose() { Store.Dispose(); Http.Dispose(); Dispatcher.Dispose(); if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }

    [Fact]
    public async Task RealHandlerShapesOptionalDueAndAbsentDueProjectWithoutInventedDatesOrColoursAndGroupByList()
    {
        using var f = new Fixture();
        f.Mac.Reminders = [Raw("none"), Raw("date") with { Due = "2026-11-02", DueHasTime = false },
            Raw("time", list: "Private Work") with { Due = "2026-11-02T15:03:12.123400+02:00", DueHasTime = true },
            Raw("minimal", list: "Private Work") with { Color = null, Notes = null }];
        await f.Load();
        var none = f.Store.Reminders.Single(r => f.Store.GetMacReminderSnapshot(r)?.Id == "none");
        Assert.Null(none.Due); Assert.False(none.DueHasTime);
        var date = f.Store.Reminders.Single(r => f.Store.GetMacReminderSnapshot(r)?.Id == "date");
        Assert.Equal(new DateTime(2026, 11, 2), date.Due!.Value.LocalDateTime); Assert.False(date.DueHasTime);
        var timed = f.Store.Reminders.Single(r => r.DueHasTime);
        Assert.Equal(DateTimeOffset.Parse("2026-11-02T15:03:12.123400+02:00", CultureInfo.InvariantCulture), timed.Due);
        Assert.Equal("2026-11-02T15:03:12.123400+02:00", f.Store.GetMacReminderSnapshot(timed)!.Due);
        var minimal = f.Store.Reminders.Single(r => f.Store.GetMacReminderSnapshot(r)?.Id == "minimal");
        Assert.Equal("", minimal.ColorHex); Assert.Null(minimal.Due); Assert.Null(minimal.Notes);
        Assert.Equal(new[] { "Private Tasks", "Private Work" }, f.Store.MacReminderGroups.Select(g => g.Title));
        Assert.All(f.Store.MacReminderGroups, g => Assert.Equal(2, g.Items.Count));
        Assert.All(f.Store.ReminderLists, l => { Assert.Equal("mac-reminders", l.SourceID); Assert.False(l.Writable); });
        Assert.Equal("Private Work", f.Store.ReminderListTitle(timed));
        Assert.All(f.Store.Reminders, r => { Assert.True(r.IsMacReminder); Assert.True(f.Store.CanCompleteMacReminder(r)); });
        Assert.DoesNotContain("IsMacReminder", JsonSerializer.Serialize(none));
        Assert.True((none with { Title = "clone" }).IsMacReminder);
        Assert.Null(f.Store.GetMacReminderSnapshot(none with { })); // A forged clone cannot acquire the raw reviewed snapshot.
    }

    [Fact]
    public async Task ExistingRound2PlacementHandlesUndatedDateOnlyTimedAndOverdueMacReminders()
    {
        using var f = new Fixture();
        f.Mac.Reminders = [Raw("none"), Raw("today") with { Due = "2026-11-02", DueHasTime = false },
            Raw("past") with { Due = "2026-11-01", DueHasTime = false },
            Raw("past-time") with { Due = "2026-11-02T08:00:00Z", DueHasTime = true },
            Raw("time") with { Due = "2026-11-02T15:00:00Z", DueHasTime = true }];
        await f.Load(); using var vm = f.Main();
        var now = CalendarMath.Local(new DateTime(2026, 11, 2, 10, 0, 0));
        var placements = vm.CalendarRemindersOn(now.Date, now).ToArray();
        Assert.Equal(4, placements.Length); Assert.Equal(3, placements.Count(p => p.IsAllDay));
        Assert.Equal(2, placements.Count(p => p.IsOverdue));
        var timed = Assert.Single(placements.Where(p => !p.IsAllDay));
        Assert.Equal(TimeZoneInfo.ConvertTime(DateTimeOffset.Parse("2026-11-02T15:00:00Z"), TimeZoneInfo.Local).TimeOfDay.TotalMinutes, timed.StartMinute);
        Assert.Equal(ReminderPlacement.VisualMinutes, timed.EndMinute - timed.StartMinute);
        Assert.DoesNotContain(placements, p => f.Store.GetMacReminderSnapshot(p.Reminder)!.Id == "none");
        f.UI(() => vm.ShowCalendarReminders = false); Assert.Empty(vm.CalendarRemindersOn(now.Date, now));
    }

    [Fact]
    public async Task CompletionUsesOriginalRawIdAndExactlyLastReviewedTitleDespiteRefreshAndNeverLocalSave()
    {
        using var f = new Fixture(); await f.Load(); var reviewed = f.Item; var original = f.Store.GetMacReminderSnapshot(reviewed)!;
        using var vm = f.Main();
        f.UI(() => f.Store.Save());
        await f.Store.SyncNowAsync(); var timeout = f.Http.Timeout; // Already-used borrowed transport must remain usable.
        var plaintext = File.ReadAllText(Path.Combine(f.Root, "store.json"));
        f.Mac.Reminders = [Raw() with { Notes = "Background notes changed" }];
        await f.Store.RefreshMacCalendarsAsync();
        Assert.True(await f.UI(() => vm.CompleteReminderAsync(reviewed)));
        var sent = Assert.Single(f.Mac.Writes).Body;
        Assert.Equal(original.Id, sent.GetProperty("id").GetString());
        Assert.Equal(original.Title, sent.GetProperty("expectTitle").GetString());
        Assert.Equal(new[] { "expectTitle", "id", "op" }, sent.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Empty(f.Store.Reminders); Assert.True(f.Store.MacRemindersOnline);
        Assert.Equal(timeout, f.Http.Timeout); Assert.Equal(plaintext, File.ReadAllText(Path.Combine(f.Root, "store.json")));
        Assert.Equal(3, f.Mac.Calls.Count(c => c.Op == "reminders"));
        using var response = await f.Http.GetAsync("http://fake.invalid/v1/health"); Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Stale409UsesOldReviewedTitleReloadsLatestAndNeverRetriesCompletion()
    {
        using var f = new Fixture(); await f.Load(); var reviewed = f.Item;
        f.Mac.Reminders = [Raw(title: "New title on Mac")]; await f.Store.RefreshMacCalendarsAsync();
        var result = await f.Store.CompleteMacReminderAsync(reviewed);
        Assert.False(result.Success); Assert.Equal(409, result.Status);
        Assert.Equal(LocalDataStore.MacReminderChangedMessage + "\n" + Human, result.Message);
        Assert.Equal(Raw().Title, Assert.Single(f.Mac.Writes).Body.GetProperty("expectTitle").GetString());
        Assert.Equal("New title on Mac", f.Item.Title); Assert.False(f.Item.IsCompleted);
        Assert.Equal(Raw().Title, f.Store.GetMacReminderSnapshot(reviewed)!.Title);
        Assert.Equal(3, f.Mac.Calls.Count(c => c.Op == "reminders"));
        Assert.True((await f.Store.CompleteMacReminderAsync(f.Item)).Success); // A later explicit review/action can complete.
        Assert.Equal(2, f.Mac.Writes.Count());
    }

    [Theory]
    [InlineData(403)] [InlineData(503)] [InlineData(504)]
    public async Task CompletionFailuresKeepReminderAndPreserveExactHumanMessage(int status)
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item; using var vm = f.Main(); f.Mac.WriteError = status;
        Assert.False(await f.UI(() => vm.CompleteReminderAsync(item)));
        Assert.Single(f.Mac.Writes); Assert.False(f.Item.IsCompleted); Assert.Equal(item.Title, f.Item.Title);
        Assert.Contains(Human, vm.ErrorMessage);
        if (status == 504) { Assert.Contains(LocalDataStore.MacUncertainMessage, vm.ErrorMessage); Assert.Equal(2, f.Mac.Calls.Count(c => c.Op == "reminders")); }
        else { Assert.Equal(Human, vm.ErrorMessage); Assert.Equal(1, f.Mac.Calls.Count(c => c.Op == "reminders")); }
        if (status == 503) { Assert.False(f.Store.MacOnline); Assert.False(f.Store.CanCompleteMacReminder(item)); }
    }

    [Fact]
    public async Task OfflineSnapshotNeverCallsCompletionAndWriteConnectionFailureDoesNotHideReminder()
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item;
        f.Mac.WriteOffline = true;
        // The connection is lost during dispatch and remains down for the mandatory read reload.
        f.Mac.BeforeWrite = () => { f.Mac.Offline = true; return Task.CompletedTask; };
        var failed = await f.Store.CompleteMacReminderAsync(item);
        Assert.Contains(LocalDataStore.MacUncertainMessage, failed.Message);
        Assert.False(failed.Success); Assert.Single(f.Mac.Writes); Assert.False(f.Store.MacOnline); Assert.False(f.Item.IsCompleted);
        int calls = f.Mac.Calls.Count;
        Assert.False((await f.Store.CompleteMacReminderAsync(item)).Success); Assert.Equal(calls, f.Mac.Calls.Count);
        Assert.Contains("isn't reachable", f.Store.MacOfflineBanner);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task UnauthorizedReadOrCompletionEvictsBothCachesAndPairingAndRetainedReviews(bool read)
    {
        using var f = new Fixture(); await f.Load(); await f.Store.RefreshMacCalendarsAsync(); var item = f.Item;
        Assert.True(File.Exists(f.Cache + ".bak"));
        if (read) { f.Mac.ReminderError = 401; await f.Store.RefreshMacCalendarsAsync(); }
        else { f.Mac.WriteError = 401; var result = await f.Store.CompleteMacReminderAsync(item); Assert.Contains(Human, result.Message); Assert.Contains("Pair this device again.", f.Store.LastError); }
        Assert.False(f.Store.IsPaired); Assert.Empty(f.Store.Reminders); Assert.Empty(f.Store.Events);
        Assert.False(File.Exists(f.Cache)); Assert.False(File.Exists(f.Cache + ".bak"));
        Assert.Null(f.Store.GetMacReminderSnapshot(item));
        int calls = f.Mac.Calls.Count; Assert.False((await f.Store.CompleteMacReminderAsync(item)).Success); await f.Store.RefreshMacCalendarsAsync(); Assert.Equal(calls, f.Mac.Calls.Count);
        using var restart = f.Create(); Assert.False(restart.IsPaired); Assert.Empty(restart.Reminders);
    }

    [Fact]
    public async Task ReminderPermission503DoesNotDiscardOrDisableMacEventsButRemovesInaccessibleReminders()
    {
        using var f = new Fixture(); await f.Load(); var old = f.Item;
        f.Mac.Current = Event("Refreshed event despite reminders permission"); f.Mac.ReminderError = 503;
        await f.Store.RefreshMacCalendarsAsync();
        Assert.True(f.Store.MacOnline); Assert.False(f.Store.MacRemindersOnline);
        Assert.Empty(f.Store.Reminders); Assert.Equal(Human, f.Store.MacReminderStatus); Assert.Contains(Human, f.Store.MacStatus);
        var ev = Assert.Single(f.Store.Events); Assert.Equal(f.Mac.Current.Title, ev.Title); Assert.True(f.Store.CanEditMac(ev));
        int calls = f.Mac.Calls.Count; Assert.False((await f.Store.CompleteMacReminderAsync(old)).Success); Assert.Equal(calls, f.Mac.Calls.Count);
        using var restart = f.Create(); Assert.Single(restart.Events); Assert.Empty(restart.Reminders); Assert.Equal(Human, restart.MacReminderStatus);
    }

    [Theory]
    [InlineData(201, 201, 200)] [InlineData(3, 7, 3)]
    public async Task ActualLimit200AndAnyLargerTotalAlwaysShowExplicitUnpaginatedIncompleteWarning(int count, int total, int returned)
    {
        using var f = new Fixture(); f.Mac.Reminders = Enumerable.Range(0, count).Select(i => Raw("r" + i)).ToArray(); f.Mac.Total = total;
        await f.Load();
        Assert.Equal(returned, f.Store.Reminders.Count); Assert.Equal(total, f.Store.MacRemindersTotal);
        Assert.Contains($"Showing {returned} of {total}", f.Store.MacReminderStatus);
        Assert.Contains("at most 200", f.Store.MacReminderStatus); Assert.Contains("does not support pagination", f.Store.MacReminderStatus); Assert.Contains("incomplete", f.Store.MacStatus);
        Assert.Single(f.Mac.Calls.Where(c => c.Op == "reminders"));
        using var restart = f.Create(); Assert.Equal(f.Store.MacReminderStatus, restart.MacReminderStatus); Assert.Equal(total, restart.MacRemindersTotal);
    }

    [Fact]
    public async Task CacheRoundtripKeepsRawReminderPayloadEncryptedAndAutomaticExportsExcludeItButExplicitPrintIncludesIt()
    {
        using var f = new Fixture(); f.Mac.Reminders = [Raw() with { Due = "2026-11-02T08:03:12.123400-05:00", DueHasTime = true }];
        var local = new ReminderItem("local", "Local stays", Day.AddHours(7), true, "personal", "#123456");
        f.UI(() => f.Store.Reminders.Add(local)); await f.Load(); await f.Store.RefreshMacCalendarsAsync();
        var item = f.Item;
        f.UI(() => { f.Store.Save(); f.Store.Save(); });
        foreach (var path in new[] { f.Cache, f.Cache + ".bak" })
        {
            var text = Encoding.UTF8.GetString(File.ReadAllBytes(path)); Assert.DoesNotContain("Private", text); Assert.DoesNotContain("Reviewed", text);
            Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(File.ReadAllBytes(path)));
        }
        foreach (var path in new[] { Path.Combine(f.Root, "store.json"), Path.Combine(f.Root, "store.json.bak") })
        {
            var text = File.ReadAllText(path); Assert.Contains("Local stays", text);
            foreach (var secret in new[] { "Private", "Reviewed", "reminder notes", "EK/original", "mac-reminder", "RemindersTotal", "IsMacReminder" }) Assert.DoesNotContain(secret, text);
        }
        var widget = WidgetSnapshot.Make([], f.Store.Reminders, [], Day.AddHours(10));
        Assert.Equal("Local stays", Assert.Single(widget.Reminders).Title);
        var widgetPath = Path.Combine(f.Root, "widget.json"); Assert.True(widget.Write(widgetPath)); Assert.DoesNotContain("Reviewed", File.ReadAllText(widgetPath));
        var html = PrintHtml.Render(new(PrintLayout.Agenda, Day.Date, Day.AddDays(1).Date, "Privacy"), [], f.Store.Reminders, []);
        Assert.Contains("Local stays", html); Assert.Contains("Reviewed", html);
        using var restart = f.Create(); var restored = restart.Reminders.Single(r => r.IsMacReminder);
        Assert.Equal(f.Store.GetMacReminderSnapshot(item), restart.GetMacReminderSnapshot(restored));
        Assert.False(restart.MacRemindersOnline); Assert.False(restart.CanCompleteMacReminder(restored));
        int calls = f.Mac.Calls.Count; Assert.False((await restart.CompleteMacReminderAsync(restored)).Success); Assert.Equal(calls, f.Mac.Calls.Count);
        Assert.All(f.Protector.Buffers, b => Assert.All(b, value => Assert.Equal(0, value)));
    }

    [Fact]
    public async Task OlderEncryptedV1CacheWithoutReminderFieldsLoadsAndUpgradesWithoutLosingEvents()
    {
        using var f = new Fixture(); await f.Load();
        var old = new { Version = 1, PairingIdentity = "http://fake.invalid\nfake-device", ServerName = "Fake Mac", SavedAt = Day,
            RangeStart = Day, RangeEnd = Day.AddDays(7), Calendars = new MacCalendarCalendarsResponse(), Events = new[] { Event() } };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(old);
        try { File.WriteAllBytes(f.Cache, f.Protector.Protect(bytes)); } finally { CryptographicOperations.ZeroMemory(bytes); }
        using var restart = f.Create(); Assert.Single(restart.Events); Assert.Empty(restart.Reminders); Assert.False(restart.MacRemindersOnline);
        await restart.SetMacVisibleRangeAsync(Day, Day.AddDays(7)); Assert.Single(restart.Reminders); Assert.True(restart.MacRemindersOnline);
    }

    [Fact]
    public void ActualWindowsDpapiProtectsReminderContentAndPreservesExactDueSnapshot()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new Fixture();
        var cache = new MacCalendarCache(f.Cache, new DpapiTokenProtector());
        var raw = Raw() with { Due = "2026-11-02T08:03:12.123400-05:00", DueHasTime = true };
        cache.Save(new() { PairingIdentity = "dpapi-test", Reminders = [raw], RemindersTotal = 1, RemindersAvailable = true });
        Assert.DoesNotContain("Private", Encoding.UTF8.GetString(File.ReadAllBytes(f.Cache)));
        Assert.Equal(raw, Assert.Single(cache.Load("dpapi-test")!.Reminders));
    }

    [Fact]
    public async Task ProviderMarkerAndLocalTargetFiltersPreventCollisionsAndLocalMutationPathsCannotTouchMacReminders()
    {
        using var f = new Fixture(); await f.Load(); var mac = f.Item; using var vm = f.Main();
        var local = new ReminderItem(mac.Id, "Local collision", null, false, "personal", "#123456");
        f.UI(() => f.Store.Reminders.Insert(0, local));
        Assert.False(f.UI(() => vm.UpdateReminder(mac with { Title = "Forbidden" })));
        Assert.False(f.UI(() => vm.DeleteReminder(mac))); Assert.False(f.UI(() => vm.CompleteReminder(mac)));
        Assert.False((await f.Store.CompleteMacReminderAsync(mac with { })).Success); Assert.Empty(f.Mac.Writes);
        Assert.True(f.UI(() => vm.UpdateReminder(local with { Title = "Local edit" })));
        Assert.Equal(mac, f.Store.Reminders.Single(r => r.IsMacReminder));
        Assert.True(await f.UI(() => vm.CompleteReminderAsync(local))); Assert.True(f.Store.Reminders.Single(r => !r.IsMacReminder).IsCompleted);
        Assert.True(f.UI(() => vm.DeleteReminder(local))); Assert.Same(mac, Assert.Single(f.Store.Reminders));
        Assert.True(await f.UI(() => vm.CompleteReminderAsync(mac))); Assert.Empty(f.Store.Reminders); Assert.Single(f.Mac.Writes);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task UnpairDuringUncancellableFetchOrCompletionNeverResurrectsRemindersOrCache(bool completion)
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item;
        var entered = Signal(); var release = Signal();
        Func<Task> pause = async () => { entered.TrySetResult(); await release.Task; };
        Task pending;
        if (completion) { f.Mac.BeforeWrite = pause; pending = f.Store.CompleteMacReminderAsync(item); }
        else { f.Mac.BeforeReminders = pause; pending = f.Store.RefreshMacCalendarsAsync(); }
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (completion) { Assert.False((await f.Store.CompleteMacReminderAsync(item)).Success); Assert.Single(f.Mac.Writes); }
        await f.Store.UnpairAsync(); release.SetResult(); await pending;
        Assert.False(f.Store.IsPaired); Assert.Empty(f.Store.Reminders); Assert.Empty(f.Store.Events); Assert.False(f.Store.MacWriting);
        Assert.Null(f.Store.GetMacReminderSnapshot(item)); Assert.False(File.Exists(f.Cache)); Assert.False(File.Exists(f.Cache + ".bak"));
    }

    [Fact]
    public async Task DisableSourceRemovesOnlyMacRemindersAndInvalidatesRetainedSnapshots()
    {
        using var f = new Fixture(); await f.Load(); var mac = f.Item;
        var local = new ReminderItem("local", "Keep local", null, false, "personal", "#123456");
        f.UI(() => { f.Store.Reminders.Add(local); f.Store.UseMacCalendars = false; });
        Assert.Same(local, Assert.Single(f.Store.Reminders)); Assert.Null(f.Store.GetMacReminderSnapshot(mac)); Assert.False(File.Exists(f.Cache));
        int calls = f.Mac.Calls.Count; await f.Store.RefreshMacCalendarsAsync(); Assert.False((await f.Store.CompleteMacReminderAsync(mac)).Success); Assert.Equal(calls, f.Mac.Calls.Count);
    }

    [Fact]
    public async Task SuccessfulEventEditRefreshesRemindersToo()
    {
        using var f = new Fixture(); await f.Load(); var ev = Assert.Single(f.Store.Events);
        Assert.True((await f.Store.UpdateMacEventAsync(ev, f.Store.GetMacSnapshot(ev)!, new() { Title = "Edited event" })).Success);
        Assert.Equal("Reminder refreshed after event edit", f.Item.Title); Assert.Equal(2, f.Mac.Calls.Count(c => c.Op == "reminders"));
    }

    [Fact]
    public async Task UncertainCompletionWithFailedReloadRemainsDisabledAndDoesNotRetryOrDisappear()
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item;
        f.Mac.WriteError = 504;
        f.Mac.BeforeWrite = () => { f.Mac.Offline = true; return Task.CompletedTask; };
        var result = await f.Store.CompleteMacReminderAsync(item);
        Assert.False(result.Success); Assert.Contains(Human, result.Message); Assert.Contains(LocalDataStore.MacUncertainMessage, result.Message);
        Assert.False(f.Store.MacOnline); Assert.False(f.Store.CanCompleteMacReminder(item)); Assert.Same(item, f.Item); Assert.False(item.IsCompleted);
        int calls = f.Mac.Calls.Count;
        Assert.False((await f.Store.CompleteMacReminderAsync(item)).Success); Assert.Single(f.Mac.Writes); Assert.Equal(calls, f.Mac.Calls.Count);
    }

    [Theory]
    [InlineData(403)] [InlineData(503)] [InlineData(504)]
    public async Task NonPermissionReminderReadFailuresPreserveLastAnswerAndDisableCompletion(int status)
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item; var ev = Assert.Single(f.Store.Events);
        f.Mac.ReminderError = status; f.Mac.ReminderCode = "failure";
        await f.Store.RefreshMacCalendarsAsync();
        Assert.False(f.Store.MacOnline); Assert.Same(item, f.Item); Assert.Same(ev, Assert.Single(f.Store.Events));
        if (status != 504) Assert.Equal(Human, f.Store.MacStatus);
        else Assert.Contains("isn't reachable", f.Store.MacOfflineBanner);
        int calls = f.Mac.Calls.Count; Assert.False((await f.Store.CompleteMacReminderAsync(item)).Success); Assert.Equal(calls, f.Mac.Calls.Count);
    }

    [Fact]
    public async Task SuccessWithFailedReloadDoesNotOptimisticallyRemoveReminderAndBadResponseIsUncertain()
    {
        using var f = new Fixture(); await f.Load(); var item = f.Item; f.Mac.FailReload = true;
        Assert.True((await f.Store.CompleteMacReminderAsync(item)).Success);
        Assert.Same(item, f.Item); Assert.False(item.IsCompleted); Assert.False(f.Store.MacOnline); Assert.Single(f.Mac.Writes);
        f.Mac.Offline = false; f.Mac.FailReload = false; f.Mac.Reminders = [Raw()]; await f.Store.RefreshMacCalendarsAsync();
        f.Mac.BadCompletion = true; var result = await f.Store.CompleteMacReminderAsync(f.Item);
        Assert.False(result.Success); Assert.Contains(LocalDataStore.MacUncertainMessage, result.Message); Assert.False(f.Store.MacOnline); Assert.False(f.Item.IsCompleted);
    }

    [Fact]
    public void BothRealUiCompletionPathsAwaitAsyncRouterAndMacDetailsAreReadOnlyWithoutOptimisticFade()
    {
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "Almanac.sln"))) repo = Directory.GetParent(repo)!.FullName;
        string Source(string path) => File.ReadAllText(Path.Combine(repo, "src", "Almanac.App", path));
        var pane = Source("Views/RemindersPane.xaml.cs"); var chips = Source("Views/CalendarElements.cs");
        Assert.Contains("MacReminderGroups", pane); Assert.Contains("MacReminderStatus", pane); Assert.Contains("await _model.CompleteReminderAsync(reminder)", pane);
        Assert.DoesNotContain("_model.CompleteReminder(", pane);
        Assert.Contains("await model.CompleteReminderAsync(item)", chips); Assert.DoesNotContain("model.CompleteReminder(", chips);
        Assert.Contains("if (!item.IsMacReminder) await FadeReminder(root)", chips);
        Assert.Contains("ShowMacReminderDetails(model, snapshot", chips); Assert.Contains("IsReadOnly = true", chips);
        Assert.Contains("Content = \"Edit\", IsEnabled = false", chips); Assert.Contains("Content = \"Delete\", IsEnabled = false", chips);
        Assert.Contains("Where(r => !r.IsMacReminder)", Source("MainWindow.xaml.cs"));
    }
}
