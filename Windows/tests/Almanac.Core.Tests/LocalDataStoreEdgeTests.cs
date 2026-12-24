#if STORE_TESTS
using System.Net;
using System.Text;
using System.Text.Json;
using Almanac.App.Services;
using Almanac.Core;
using static Almanac.Core.Tests.LocalDataStoreTests;

namespace Almanac.Core.Tests;

public class LocalDataStoreEdgeTests
{
    [Fact]
    public async Task InflightRemoteChangeDoesNotClobberNewerUiEditAndNextPushIsMonotonic()
    {
        using var f = new Fixture();
        var server = new FakeServer();
        using var initial = server.Client();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool intercept = false;
        var pushes = new List<SyncRecord>();
        using var http = new HttpClient(new Handler(async (r, ct) =>
        {
            if (!intercept) return await initial.SendAsync(Clone(r), ct);
            if (r.Method == HttpMethod.Post)
            {
                var batch = JsonSerializer.Deserialize<PushRequest>(await r.Content!.ReadAsStringAsync(ct), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Records;
                pushes.AddRange(batch);
                return Reply(new PushResponse(batch, []));
            }
            if (pushes.Count == 0)
            {
                blocked.TrySetResult();
                await release.Task.WaitAsync(ct);
                return Reply(new ChangesResponse([Remote("prefs:shared", "prefs", "{\"weatherCity\":\"Remote\"}")], 100, false));
            }
            return Reply(new ChangesResponse([], 100, false));
        }));
        using var store = f.Create(http);
        await store.PairAsync("http://fake.invalid", "ABCDEFGH");
        intercept = true;
        var cycle = store.SyncNowAsync();
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Dispatcher.Invoke(() => { store.WeatherCity = "Local edit during request"; store.Save(); return true; });
        release.SetResult();
        await cycle;
        Assert.Equal("Local edit during request", store.WeatherCity);
        await store.SyncNowAsync();
        var pushed = Assert.Single(pushes);
        Assert.Equal("prefs:shared", pushed.Id);
        Assert.Contains("Local edit during request", pushed.Payload);
        Assert.Equal(9_000_000_000_001, pushed.UpdatedAt);
    }

    private static HttpRequestMessage Clone(HttpRequestMessage source)
    {
        var copy = new HttpRequestMessage(source.Method, source.RequestUri) { Content = source.Content };
        foreach (var h in source.Headers) copy.Headers.TryAddWithoutValidation(h.Key, h.Value);
        return copy;
    }

    [Fact]
    public async Task RemoteSetDeletionClearsDeviceActiveSetAndDoesNotEchoTombstone()
    {
        using var f = new Fixture();
        var server = new FakeServer();
        using var http = server.Client();
        using var store = f.Create(http);
        f.Dispatcher.Invoke(() =>
        {
            store.Sets.Add(new() { Name = "Work", Calendars = ["work"] });
            store.ActiveSet = store.Sets[0].Id;
            store.Save();
            return true;
        });
        await store.PairAsync("http://fake.invalid", "ABCDEFGH");
        var id = "calendarSet:" + store.Sets[0].Id;
        var count = server.Pushed.Count;
        server.Pulls.Enqueue([Remote(id, "calendarSet", "", deleted: true)]);
        await store.SyncNowAsync();
        Assert.Empty(store.Sets);
        Assert.Equal("", store.ActiveSet);
        await store.SyncNowAsync();
        Assert.Equal(count, server.Pushed.Count);
    }

    [Fact]
    public async Task MultipleRemoteRevisionsInOnePullApplyNewestInsteadOfMistakingRemoteForUiEdit()
    {
        using var f = new Fixture();
        var server = new FakeServer();
        using var http = server.Client();
        using var store = f.Create(http);
        await store.PairAsync("http://fake.invalid", "ABCDEFGH");
        server.Pulls.Enqueue([
            Remote("prefs:shared", "prefs", "{\"weatherCity\":\"First\"}"),
            Remote("prefs:shared", "prefs", "{\"weatherCity\":\"Newest\"}") with { UpdatedAt = 9_000_000_000_001 }]);
        await store.SyncNowAsync();
        Assert.Equal("Newest", store.WeatherCity);
        var count = server.Pushed.Count;
        await store.SyncNowAsync();
        Assert.Equal(count, server.Pushed.Count);
    }

    [Fact]
    public async Task SubscriptionUsesCoreProviderReadOnlyEventsCachesWithoutHttpAndCanBeRemoved()
    {
        using var f = new Fixture();
        var start = DateTimeOffset.UtcNow.AddDays(1);
        var ics = $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:subscription-uid\r\nSUMMARY:Subscribed event\r\nDTSTART:{start:yyyyMMdd'T'HHmmss'Z'}\r\nDTEND:{start.AddHours(1):yyyyMMdd'T'HHmmss'Z'}\r\nRRULE:FREQ=DAILY;COUNT=2\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        int requests = 0;
        bool fail = false;
        using var http = new HttpClient(new Handler((r, _) =>
        {
            Assert.Equal("https", r.RequestUri!.Scheme);
            Assert.Null(r.Headers.Authorization);
            requests++;
            if (fail) throw new HttpRequestException("offline fake subscription");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ics, Encoding.UTF8, "text/calendar") });
        }));
        string id;
        using (var store = f.Create(http))
        {
            await store.AddSubscriptionAsync("Read only", "webcal://fake.invalid/calendar.ics");
            id = Assert.Single(store.Subscriptions).Id;
            Assert.False(store.Calendars.Single(c => c.Id == id).Writable);
            Assert.Equal(2, store.Events.Count);
            Assert.All(store.Events, e => { Assert.False(e.Editable); Assert.Equal("subscription-uid", e.SyncKey); });
            fail = true;
            await Assert.ThrowsAsync<HttpRequestException>(() => store.RefreshSubscriptionsAsync());
            Assert.Equal(2, store.Events.Count);
            Assert.Contains("cached events retained", store.LastError);
        }
        var previous = requests;
        using var cached = f.Create(http);
        Assert.Equal(2, cached.Events.Count);
        Assert.Equal(previous, requests); // Constructor reads cache, never downloads.
        f.Dispatcher.Invoke(() => { cached.RemoveSubscription(id); return true; });
        Assert.Empty(cached.Subscriptions);
        Assert.Empty(cached.Events);
        Assert.DoesNotContain(cached.Calendars, c => c.Id == id);
    }

    [Fact]
    public async Task InvalidSubscriptionAndSyncOriginsFailWithoutHttpAndErrorsAreVisible()
    {
        using var f = new Fixture();
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("No HTTP expected")));
        using var store = f.Create(http);
        await Assert.ThrowsAsync<ArgumentException>(() => store.AddSubscriptionAsync("No", "http://fake.invalid/calendar.ics"));
        Assert.Contains("Subscription could not be added", store.LastError);
        await Assert.ThrowsAsync<ArgumentException>(() => store.PairAsync("http://user:password@fake.invalid", "ABCDEFGH"));
        Assert.False(store.IsPaired);
    }

    [Fact]
    public void AtomicWriteFailurePreservesPreviousFileAndRaisesErrorChanged()
    {
        using var f = new Fixture();
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("No HTTP")));
        using var store = f.Create(http);
        int errors = 0;
        store.ErrorChanged += (_, _) => { Assert.Equal(f.Dispatcher.ThreadId, Environment.CurrentManagedThreadId); errors++; };
        f.Dispatcher.Invoke(() => { store.WeatherCity = "Previous"; store.Save(); return true; });
        var path = Path.Combine(f.Root, "store.json");
        var previous = File.ReadAllText(path);
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            f.Dispatcher.Invoke(() => { store.WeatherCity = "New"; store.Save(); return true; });
        Assert.Equal(previous, File.ReadAllText(path));
        Assert.Contains("could not be saved", store.LastError);
        Assert.True(errors > 0);
        Assert.Empty(Directory.GetFiles(f.Root, "*.tmp"));
    }

    [Fact]
    public void RealWindowsDpapiProtectsOnlyDummyTokenAndUnpairDeletesItsBackup()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new Fixture();
        var tokens = new SyncTokenStorage(Path.Combine(f.Root, "dummy-token.dpapi"), new DpapiTokenProtector());
        tokens.Save("known-dummy-not-a-real-secret");
        tokens.Save("known-dummy-not-a-real-secret");
        Assert.Equal("known-dummy-not-a-real-secret", tokens.Load());
        Assert.DoesNotContain("known-dummy-not-a-real-secret", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(f.Root, "dummy-token.dpapi"))));
        tokens.Delete();
        Assert.False(tokens.Exists);
        Assert.False(File.Exists(Path.Combine(f.Root, "dummy-token.dpapi.bak")));
    }

    [Fact]
    public async Task PairedLaunchAndLocalSaveUseInjectedSchedulerAndUnpairedStoreNeverCallsHttp()
    {
        using var f = new Fixture();
        var clock = new SyncSchedulerTests.ManualClock();
        clock.Advance(DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch);
        var server = new FakeServer();
        using var http = server.Client();
        using (var initial = f.Create(http, clock: clock)) await initial.PairAsync("http://fake.invalid", "ABCDEFGH");
        var previous = server.Cursors.Count;
        using var store = f.Create(http, clock: clock, start: true);
        async Task Until(Func<bool> predicate)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!predicate()) await Task.Delay(5, timeout.Token);
        }
        await Until(() => f.Dispatcher.Invoke(() => !store.SyncBusy && server.Cursors.Count > previous));
        f.Dispatcher.Invoke(() => { store.WeatherCity = "Debounced"; store.Save(); return true; });
        var pushed = server.Pushed.Count;
        clock.Advance(TimeSpan.FromMilliseconds(1499));
        Assert.Equal(pushed, server.Pushed.Count);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Until(() => f.Dispatcher.Invoke(() => !store.SyncBusy && server.Pushed.Count > pushed));
        await store.UnpairAsync();
        var pulls = server.Cursors.Count;
        clock.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(30);
        Assert.Equal(pulls, server.Cursors.Count);
    }
}
#endif
