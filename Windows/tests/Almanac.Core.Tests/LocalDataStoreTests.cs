#if STORE_TESTS
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Almanac.App;
using Almanac.App.Services;
using Almanac.Core;

namespace Almanac.App.Services
{
    // Headless compile replaces ONLY the WinUI dispatcher; the app build compiles the real source.
    internal static class StoreDispatcher
    {
        public static IStoreDispatcher Capture() => throw new InvalidOperationException("Tests must inject a dispatcher.");
    }
}

namespace Almanac.Core.Tests
{
    public sealed class StoreTestDispatcher : IStoreDispatcher, IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new();
        private readonly Thread _thread;
        public int ThreadId => _thread.ManagedThreadId;
        public StoreTestDispatcher()
        {
            _thread = new Thread(() => { foreach (var action in _queue.GetConsumingEnumerable()) action(); }) { IsBackground = true };
            _thread.Start();
        }
        public T Invoke<T>(Func<T> action)
        {
            if (Environment.CurrentManagedThreadId == ThreadId) return action();
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add(() => { try { completion.SetResult(action()); } catch (Exception e) { completion.SetException(e); } });
            return completion.Task.GetAwaiter().GetResult();
        }
        public void Dispose() { _queue.CompleteAdding(); _thread.Join(); _queue.Dispose(); }
    }

    public class LocalDataStoreTests
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        internal sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request, cancellationToken);
        }
        internal static HttpResponseMessage Reply(object obj, HttpStatusCode status = HttpStatusCode.OK) => new(status)
            { Content = new StringContent(JsonSerializer.Serialize(obj, Json), Encoding.UTF8, "application/json") };
        internal sealed class FakeProtector : ITokenProtector
        {
            public byte[]? LastClear;
            public byte[] Protect(byte[] clear) { LastClear = clear; return clear.Select(b => (byte)(b ^ 0xA5)).ToArray(); }
            public byte[] Unprotect(byte[] cipher) => cipher.Select(b => (byte)(b ^ 0xA5)).ToArray();
        }
        internal sealed class Fixture : IDisposable
        {
            public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "store-test-data", Guid.NewGuid().ToString("N"));
            public StoreTestDispatcher Dispatcher { get; } = new();
            public FakeProtector Protector { get; } = new();
            public LocalDataStore Create(HttpClient http, bool demo = false, TimeProvider? clock = null, bool start = false) =>
                Dispatcher.Invoke(() => new LocalDataStore(demo, Root, http, Dispatcher, Protector, clock, start));
            public void Dispose() { Dispatcher.Dispose(); if (Directory.Exists(Root)) Directory.Delete(Root, true); }
        }
        internal sealed class FakeServer
        {
            public List<SyncRecord> Pushed { get; } = [];
            public Queue<SyncRecord[]> Pulls { get; } = new();
            public List<long> Cursors { get; } = [];
            private long _cursor;
            public bool Revoked;
            public HttpClient Client() => new(new Handler(async (r, ct) =>
            {
                Assert.Equal("fake.invalid", r.RequestUri!.Host);
                if (r.RequestUri.AbsolutePath == "/v1/health")
                {
                    Assert.Null(r.Headers.Authorization);
                    return Reply(new HealthResponse(true, 1, 0, "Fake Mac")); // Older sync-only Mac.
                }
                if (r.RequestUri.AbsolutePath == "/v1/pair")
                {
                    var pair = JsonSerializer.Deserialize<PairRequest>(await r.Content!.ReadAsStringAsync(ct), Json)!;
                    Assert.Equal("windows", pair.Platform);
                    Assert.Equal("ABCDEFGH", pair.Code);
                    Assert.Null(r.Headers.Authorization);
                    return Reply(new PairResponse("pc-test", "dummy-test-only-token", "Fake Mac"));
                }
                Assert.Equal("Bearer dummy-test-only-token", r.Headers.Authorization?.ToString());
                if (Revoked) return Reply(new { error = new { message = "revoked" } }, HttpStatusCode.Unauthorized);
                if (r.Method == HttpMethod.Post)
                {
                    var batch = JsonSerializer.Deserialize<PushRequest>(await r.Content!.ReadAsStringAsync(ct), Json)!.Records;
                    Pushed.AddRange(batch);
                    return Reply(new PushResponse(batch.Select(record => record with { Seq = ++_cursor }).ToArray(), []));
                }
                Cursors.Add(long.Parse(r.RequestUri.Query.Split("since=")[1].Split('&')[0]));
                var records = Pulls.Count == 0 ? [] : Pulls.Dequeue();
                if (records.Length > 0) _cursor += records.Length;
                return Reply(new ChangesResponse(records, _cursor, false));
            }));
        }
        internal static SyncRecord Remote(string id, string type, string payload, bool deleted = false) => new()
            { Id = id, Type = type, Payload = payload, UpdatedAt = 9_000_000_000_000, DeviceId = "mac-test", Deleted = deleted };

        [Fact]
        public async Task FreshAndLegacyThemeDefaultNeverPushesUntilExplicitChoiceAndRestartsPreserveIntent()
        {
            using var f = new Fixture();
            var server = new FakeServer();
            using var http = server.Client();
            using (var store = f.Create(http))
            {
                Assert.Equal(new ThemeSelection(), store.ThemeSelection);
                await store.PairAsync("http://fake.invalid", "ABCDEFGH");
                f.Dispatcher.Invoke(() => { store.Save(); return true; });
                await store.SyncNowAsync();
                Assert.DoesNotContain(server.Pushed, r => r.Type == "theme");
            }
            using (var restarted = f.Create(http))
            {
                await restarted.SyncNowAsync();
                Assert.DoesNotContain(server.Pushed, r => r.Type == "theme");
                int changes = 0;
                restarted.Changed += (_, _) => changes++;
                f.Dispatcher.Invoke(() => { restarted.SetThemeSelection(new()); return true; });
                Assert.Equal(1, changes);
                f.Dispatcher.Invoke(() => { restarted.SetThemeSelection(new()); return true; });
                Assert.Equal(1, changes); // An identical selection is a no-op.
                await restarted.SyncNowAsync();
                Assert.Equal("{\"accentOverride\":null,\"appearance\":\"auto\",\"themeId\":\"classic\"}",
                    Assert.Single(server.Pushed.Where(r => r.Type == "theme")).Payload);
            }
            using var explicitDefault = f.Create(http);
            await explicitDefault.SyncNowAsync();
            Assert.Single(server.Pushed.Where(r => r.Type == "theme"));
        }

        [Fact]
        public async Task RemoteThemeAppliesPersistsCanonicalCopyAndTombstoneNeverEchoes()
        {
            using var f = new Fixture();
            var server = new FakeServer();
            server.Pulls.Enqueue([Remote("prefs:theme", "theme", "{\"themeId\":\"paper\",\"appearance\":\"dark\"}")]);
            using var http = server.Client();
            using (var store = f.Create(http))
            {
                int changed = 0;
                store.Changed += (_, _) => { Assert.Equal(f.Dispatcher.ThreadId, Environment.CurrentManagedThreadId); changed++; };
                await store.PairAsync("http://fake.invalid", "ABCDEFGH");
                Assert.Equal(new ThemeSelection("paper", null, "dark"), store.ThemeSelection);
                Assert.True(changed > 0);
                await store.SyncNowAsync();
                Assert.DoesNotContain(server.Pushed, r => r.Type == "theme");
                using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(f.Root, "store.json")));
                Assert.Contains("\"accentOverride\":null", file.RootElement.GetProperty("Sync").GetProperty("Synced").GetProperty("prefs:theme").GetProperty("Payload").GetString());
            }
            using (var restarted = f.Create(http))
            {
                Assert.Equal("paper", restarted.ThemeSelection.ThemeId);
                await restarted.SyncNowAsync();
                Assert.DoesNotContain(server.Pushed, r => r.Type == "theme");
                server.Pulls.Enqueue([Remote("prefs:theme", "theme", "", deleted: true) with { UpdatedAt = 9_000_000_000_001 }]);
                await restarted.SyncNowAsync();
                Assert.Equal(new ThemeSelection(), restarted.ThemeSelection);
                await restarted.SyncNowAsync();
            }
            using var afterDeletion = f.Create(http);
            Assert.Equal(new ThemeSelection(), afterDeletion.ThemeSelection);
            await afterDeletion.SyncNowAsync();
            Assert.DoesNotContain(server.Pushed, r => r.Type == "theme");
        }

        [Fact]
        public async Task RemoteThemeAlwaysWinsOverSelectionChangedDuringHttpAndDoesNotEcho()
        {
            using var f = new Fixture();
            var pendingPull = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishPull = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pushes = new List<SyncRecord>();
            var pulls = 0;
            using var http = new HttpClient(new Handler(async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/v1/pair") return Reply(new PairResponse("pc-test", "fake-only", "Fake Mac"));
                if (request.RequestUri.AbsolutePath == "/v1/health") return Reply(new HealthResponse(true, 1, 0, "Fake Mac"));
                if (request.Method == HttpMethod.Post)
                {
                    var records = JsonSerializer.Deserialize<PushRequest>(await request.Content!.ReadAsStringAsync(ct), Json)!.Records;
                    pushes.AddRange(records);
                    return Reply(new PushResponse(records, []));
                }
                if (++pulls == 1)
                {
                    pendingPull.SetResult();
                    await finishPull.Task.WaitAsync(ct);
                    return Reply(new ChangesResponse([Remote("prefs:theme", "theme", "{\"themeId\":\"midnight\"}")], 1, false));
                }
                return Reply(new ChangesResponse([], 1, false));
            }));
            using var store = f.Create(http);
            var pair = store.PairAsync("http://fake.invalid", "ABCDEFGH");
            await pendingPull.Task.WaitAsync(TimeSpan.FromSeconds(5));
            f.Dispatcher.Invoke(() => { store.SetThemeSelection(new("forest", "#FF2D55", "light")); return true; });
            finishPull.SetResult();
            await pair;
            Assert.Equal(new ThemeSelection("midnight"), store.ThemeSelection);
            await store.SyncNowAsync();
            Assert.DoesNotContain(pushes, r => r.Type == "theme");
        }

        [Fact]
        public async Task ThemeSelectionSchedulesDebouncedSync()
        {
            using var f = new Fixture();
            var clock = new SyncSchedulerTests.ManualClock();
            var themePushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var syncFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pulls = 0;
            using var http = new HttpClient(new Handler(async (request, ct) =>
            {
                if (request.RequestUri!.AbsolutePath == "/v1/pair") return Reply(new PairResponse("pc-test", "fake-only", "Fake Mac"));
                if (request.RequestUri.AbsolutePath == "/v1/health") return Reply(new HealthResponse(true, 1, 0, "Fake Mac"));
                if (request.Method == HttpMethod.Post)
                {
                    var records = JsonSerializer.Deserialize<PushRequest>(await request.Content!.ReadAsStringAsync(ct), Json)!.Records;
                    if (records.Any(r => r.Type == "theme")) themePushed.TrySetResult();
                    return Reply(new PushResponse(records, []));
                }
                Interlocked.Increment(ref pulls);
                return Reply(new ChangesResponse([], 0, false));
            }));
            using var store = f.Create(http, clock: clock);
            await store.PairAsync("http://fake.invalid", "ABCDEFGH");
            store.ErrorChanged += (_, _) => { if (!store.SyncBusy && themePushed.Task.IsCompleted) syncFinished.TrySetResult(); };
            f.Dispatcher.Invoke(() => { store.SetThemeSelection(new("ocean")); return true; });
            clock.Advance(TimeSpan.FromMilliseconds(1499));
            Assert.False(themePushed.Task.IsCompleted);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            await themePushed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await syncFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, pulls);
        }

        [Fact]
        public async Task DemoLoadsTravelAndDoesNotReadWriteOrConnect()
        {
            using var f = new Fixture();
            using var http = new HttpClient(new Handler((_, _) => throw new Exception("No HTTP in demo")));
            using var store = f.Create(http, demo: true);
            Assert.NotEmpty(store.Events);
            Assert.Equal(20, store.Travel["lunch-sam@demo"].FixedMinutes);
            Assert.Equal(45, store.Travel["dentist@demo"].FixedMinutes);
            await store.PairAsync("http://fake.invalid", "ABCDEFGH");
            await store.SyncNowAsync();
            f.Dispatcher.Invoke(() => { store.Save(); store.Unpair(); return true; });
            Assert.False(Directory.Exists(f.Root));
            Assert.Equal("Off in demo mode", store.SyncStatus);
        }

        [Fact]
        public void AtomicStoreRoundTripsEventsRemindersTravelAndAllPreferencesWithOneBackup()
        {
            using var f = new Fixture();
            using var http = new HttpClient(new Handler((_, _) => throw new Exception("No HTTP")));
            using (var store = f.Create(http))
            {
                f.Dispatcher.Invoke(() =>
                {
                    store.Events.Add(new() { ItemID = "local", ExternalID = "uid", Title = "Local", Start = DateTimeOffset.UtcNow, End = DateTimeOffset.UtcNow.AddHours(1) });
                    store.Reminders.Add(new("r1", "Reminder", null, false, "local", "#000000"));
                    store.Travel["uid"] = new() { Mode = TravelMode.Fixed, FixedMinutes = 25, LeaveAlarmMinutes = 35, BlockEventItemID = "block" };
                    store.Sets.Add(new() { Name = "Work", Calendars = ["work", "Mac Account/Work"] });
                    store.ActiveSet = store.Sets[0].Id;
                    store.HiddenCalendars.Add("personal");
                    store.WeatherCity = "Toronto";
                    store.UseFahrenheit = false;
                    store.SecondTimeZone = "Europe/London";
                    store.WorkStartHour = 7;
                    store.WorkEndHour = 16;
                    store.MinimumSlotMinutes = 45;
                    store.IncludeWeekends = true;
                    store.HomeAddress = "Home";
                    store.DefaultTransport = "walking";
                    store.AutomaticTravel = true;
                    store.TravelBuffer = 12;
                    store.MyName = "Alex";
                    store.MyEmail = "alex@example.invalid";
                    store.Save();
                    store.Save();
                    store.Save();
                    return true;
                });
            }
            using var loaded = f.Create(http);
            Assert.Equal("Local", Assert.Single(loaded.Events).Title);
            Assert.Single(loaded.Reminders);
            Assert.Equal(35, loaded.Travel["uid"].LeaveAlarmMinutes);
            Assert.Equal("block", loaded.Travel["uid"].BlockEventItemID);
            Assert.Equal("Toronto", loaded.WeatherCity);
            Assert.False(loaded.UseFahrenheit);
            Assert.Equal("Europe/London", loaded.SecondTimeZone);
            Assert.Equal(7, loaded.WorkStartHour);
            Assert.Equal(16, loaded.WorkEndHour);
            Assert.Equal(45, loaded.MinimumSlotMinutes);
            Assert.True(loaded.IncludeWeekends);
            Assert.Equal("Home", loaded.HomeAddress);
            Assert.Equal("walking", loaded.DefaultTransport);
            Assert.True(loaded.AutomaticTravel);
            Assert.Equal(12, loaded.TravelBuffer);
            Assert.Equal("Alex", loaded.MyName);
            Assert.Equal("alex@example.invalid", loaded.MyEmail);
            Assert.Equal(loaded.Sets[0].Id, loaded.ActiveSet);
            Assert.Equal(2, Directory.GetFiles(f.Root).Length);
            Assert.True(File.Exists(Path.Combine(f.Root, "store.json.bak")));
            Assert.Empty(Directory.GetFiles(f.Root, "*.tmp"));
        }

        [Fact]
        public async Task PairPullCanonicalizePersistRestartUnpairUsingOnlyFakeHttp()
        {
            using var f = new Fixture();
            var server = new FakeServer();
            const string uuid = "af12ab34-1234-5678-abcd-123456789abc";
            server.Pulls.Enqueue([
                Remote("prefs:shared", "prefs", "{\"weatherCity\":\"Paris\",\"myName\":\"Alex\",\"minimumSlotMinutes\":45,\"futureField\":42}"),
                Remote("prefs:hiddenCalendars", "hiddenCalendars", "[\"On this device/Personal\",\"Mac Account/Only\"]"),
                Remote("calendarSet:" + uuid, "calendarSet", "{\"name\":\"Mixed\",\"calendarKeys\":[\"On this device/Work\",\"Mac Account/Work\"]}"),
                Remote("travel:icloud-uid", "travel", "{\"mode\":\"fixed\",\"fixedMinutes\":25,\"blockEventItemID\":\"block\",\"leaveAlarmMinutes\":30}")]);
            using var http = server.Client();
            int changed = 0, statusChanges = 0;
            using (var store = f.Create(http))
            {
                store.Changed += (_, _) => { Assert.Equal(f.Dispatcher.ThreadId, Environment.CurrentManagedThreadId); changed++; };
                store.ErrorChanged += (_, _) => { Assert.Equal(f.Dispatcher.ThreadId, Environment.CurrentManagedThreadId); statusChanges++; };
                await store.PairAsync("http://fake.invalid", "ABCDEFGH");
                Assert.True(store.IsPaired);
                Assert.False(store.SyncBusy);
                Assert.NotNull(store.LastSync);
                Assert.Equal("Paris", store.WeatherCity);
                Assert.Equal("Alex", store.MyName);
                Assert.True(store.IsCalendarHidden("personal"));
                Assert.Contains("Mac Account/Only", store.HiddenCalendars);
                Assert.Contains("work", store.Sets[0].Calendars);
                Assert.Contains("Mac Account/Work", store.Sets[0].Calendars);
                Assert.Equal(30, store.Travel["icloud-uid"].LeaveAlarmMinutes);
                Assert.Equal(2, server.Pushed.Count);
                await store.SyncNowAsync();
                Assert.Equal(2, server.Pushed.Count);
                Assert.True(changed > 0);
                Assert.True(statusChanges > 0);
                Assert.All(f.Protector.LastClear!, b => Assert.Equal(0, b));
                Assert.DoesNotContain("dummy-test-only-token", File.ReadAllText(Path.Combine(f.Root, "store.json")));
                Assert.Contains("futureField", File.ReadAllText(Path.Combine(f.Root, "store.json")));
            }
            using var restarted = f.Create(http);
            Assert.True(restarted.IsPaired);
            Assert.Equal("Paris", restarted.WeatherCity);
            await restarted.SyncNowAsync();
            Assert.Equal(2, server.Pushed.Count);
            Assert.True(server.Cursors.Last() > 0);
            f.Dispatcher.Invoke(() => { restarted.SaveSyncToken("dummy-test-only-token"); return true; });
            Assert.True(File.Exists(Path.Combine(f.Root, "sync-token.dpapi.bak")));
            await restarted.UnpairAsync();
            Assert.False(restarted.IsPaired);
            Assert.False(restarted.HasSyncToken);
            Assert.False(File.Exists(Path.Combine(f.Root, "sync-token.dpapi.bak")));
            Assert.Equal("Not set up", restarted.SyncStatus);
            Assert.Equal("Paris", restarted.WeatherCity);
        }

        [Fact]
        public async Task OutgoingMapsDeviceIdsToAccountCalendarKeysAndSetRenameKeepsUuid()
        {
            using var f = new Fixture();
            var server = new FakeServer();
            using var http = server.Client();
            using var store = f.Create(http);
            f.Dispatcher.Invoke(() =>
            {
                store.Sets.Add(new() { Name = "One", Calendars = ["work", "Mac Account/Unavailable"] });
                store.HiddenCalendars.Add("personal");
                store.Events.Add(new() { Title = "Not syncable" });
                store.Reminders.Add(new("r", "Not syncable", null, false, "local", "#000000"));
                store.Save();
                return true;
            });
            await store.PairAsync("http://fake.invalid", "ABCDEFGH");
            var setRecord = server.Pushed.Single(r => r.Type == "calendarSet");
            Assert.Equal("calendarSet:" + store.Sets[0].Id, setRecord.Id);
            Assert.Contains("On this device/Work", setRecord.Payload);
            Assert.Contains("Mac Account/Unavailable", setRecord.Payload);
            Assert.Equal("[\"On this device/Personal\"]", server.Pushed.Single(r => r.Type == "hiddenCalendars").Payload);
            Assert.DoesNotContain(server.Pushed, r => r.Type is "event" or "reminder");
            f.Dispatcher.Invoke(() => { store.Sets[0].Name = "Renamed"; store.ActiveSet = store.Sets[0].Id; store.Save(); return true; });
            await store.SyncNowAsync();
            Assert.Equal(setRecord.Id, server.Pushed.Last().Id);
            Assert.False(server.Pushed.Last().Deleted);
            Assert.DoesNotContain("activeSet", string.Join("", server.Pushed.Select(r => r.Payload)));
            Assert.True(store.IsCalendarVisible(new() { CalendarID = "work" }));
            Assert.False(store.IsCalendarVisible(new() { CalendarID = "family" }));
        }

        [Fact]
        public async Task UnauthorizedClearsTokenAndShowsPairAgain()
        {
            using var f = new Fixture();
            var server = new FakeServer();
            using var http = server.Client();
            using var store = f.Create(http);
            await store.PairAsync("http://fake.invalid", "ABCDEFGH");
            server.Revoked = true;
            await store.SyncNowAsync();
            Assert.Equal("Pair again", store.SyncStatus);
            Assert.False(store.SyncBusy);
            Assert.False(store.IsPaired);
            Assert.False(store.HasSyncToken);
            Assert.Contains("Pair it again", store.LastError);
        }

        [Fact]
        public void CorruptPrimaryRecoversBackupAndUnreadableStoreNeverOverwritesData()
        {
            using var f = new Fixture();
            using var http = new HttpClient(new Handler((_, _) => throw new Exception("No HTTP")));
            using (var store = f.Create(http))
                f.Dispatcher.Invoke(() => { store.WeatherCity = "Good"; store.Save(); store.Save(); return true; });
            var path = Path.Combine(f.Root, "store.json");
            File.WriteAllText(path, "broken-primary");
            using (var recovered = f.Create(http))
            {
                Assert.Equal("Good", recovered.WeatherCity);
                Assert.Contains("Recovered", recovered.LastError);
                f.Dispatcher.Invoke(() => { recovered.Save(); return true; });
                using var doc = JsonDocument.Parse(File.ReadAllText(path + ".bak"));
                Assert.Equal(1, doc.RootElement.GetProperty("Version").GetInt32());
            }
            File.WriteAllText(path, "broken-primary");
            File.WriteAllText(path + ".bak", "broken-backup");
            using var unreadable = f.Create(http);
            f.Dispatcher.Invoke(() => { unreadable.Save(); return true; });
            Assert.Equal("broken-primary", File.ReadAllText(path));
            Assert.Contains("could not be saved", unreadable.LastError);
        }

        [Fact]
        public void LegacyFilesMigrateWithoutDiscardingTravelSetsOrPreferences()
        {
            using var f = new Fixture();
            Directory.CreateDirectory(f.Root);
            File.WriteAllText(Path.Combine(f.Root, "calendar.json"), "[{\"Title\":\"Legacy\",\"ItemID\":\"local\"}]");
            File.WriteAllText(Path.Combine(f.Root, "preferences.json"), """
                {"Travel":{"uid":{"mode":"fixed","fixedMinutes":25}},"HiddenCalendars":["work"],
                 "Sets":[{"Name":"Legacy set","Calendars":["work"]}],"ActiveSet":"Legacy set",
                 "HomeAddress":"Legacy Home","AutomaticTravel":true,"TravelBuffer":10,"WorkStartHour":8,"WorkEndHour":16}
                """);
            using var http = new HttpClient(new Handler((_, _) => throw new Exception("No HTTP")));
            using var store = f.Create(http);
            Assert.Equal("Legacy", Assert.Single(store.Events).Title);
            Assert.Equal("Legacy Home", store.HomeAddress);
            Assert.Equal(25, store.Travel["uid"].FixedMinutes);
            Assert.Equal(8, store.WorkStartHour);
            Assert.Equal(16, store.WorkEndHour);
            Assert.True(Guid.TryParse(store.Sets[0].Id, out _));
            Assert.True(store.IsCalendarVisible(new() { CalendarID = "work" }) == false); // Hidden takes priority.
            f.Dispatcher.Invoke(() => { store.Save(); return true; });
            Assert.True(File.Exists(Path.Combine(f.Root, "store.json")));
            Assert.Equal(new ThemeSelection(), store.ThemeSelection);
            using var migrated = JsonDocument.Parse(File.ReadAllText(Path.Combine(f.Root, "store.json")));
            Assert.Equal(JsonValueKind.Null, migrated.RootElement.GetProperty("Preferences").GetProperty("ThemeSelection").ValueKind);
        }
    }
}
#endif
