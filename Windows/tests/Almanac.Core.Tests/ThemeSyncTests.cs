using System.Net;
using System.Text;
using System.Text.Json;
using Almanac.Core;

namespace Almanac.Core.Tests;

public class ThemeSyncTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request);
    }
    private static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value, Json), Encoding.UTF8, "application/json") };
    private static SyncRecord Remote(string payload, long time = 1000, string device = "mac", bool deleted = false) => new()
        { Id = "prefs:theme", Type = "theme", Payload = payload, UpdatedAt = time, DeviceId = device, Deleted = deleted };

    [Fact]
    public void FreshSelectionIsAbsentUntilUserExplicitlyChoosesEvenDefaultAndNullIsEncoded()
    {
        var data = new AlmanacSyncData();
        Assert.DoesNotContain("prefs:theme", AlmanacSyncAdapter.Collect(data).Keys);
        data.ThemeSelection = new();
        var item = AlmanacSyncAdapter.Collect(data)["prefs:theme"];
        Assert.Equal("theme", item.Type);
        Assert.Equal("{\"accentOverride\":null,\"appearance\":\"auto\",\"themeId\":\"classic\"}", item.Payload);
    }

    [Fact]
    public void RoundTripCanonicalCopyRetainsRawSelectionAndAppliesDisplayFallbackOnlyWhenResolving()
    {
        var data = new AlmanacSyncData();
        const string payload = "{\"themeId\":\"future-theme\",\"appearance\":\"future-mode\",\"accentOverride\":\"#ff2d55\"}";
        var canonical = AlmanacSyncAdapter.Apply(data, Remote(payload));
        Assert.Equal(new("future-theme", "#ff2d55", "future-mode"), data.ThemeSelection);
        Assert.Equal(SyncDiff.CanonicalJson(payload), canonical);
        Assert.Equal(canonical, AlmanacSyncAdapter.Collect(data)["prefs:theme"].Payload);
        var resolved = ThemeResolver.Resolve(data.ThemeSelection!, true);
        Assert.Equal("classic", resolved.Definition.Id);
        Assert.Equal("dark", resolved.Mode);
        Assert.Equal("#FF2D55", resolved.Accent);
        Assert.Equal("future-theme", data.ThemeSelection!.ThemeId);
    }

    [Fact]
    public void MissingOptionalFieldsReencodeWithDefaultsAndTombstoneDoesNotRecreateTheme()
    {
        var data = new AlmanacSyncData();
        Assert.Equal("{\"accentOverride\":null,\"appearance\":\"auto\",\"themeId\":\"paper\"}",
            AlmanacSyncAdapter.Apply(data, Remote("{\"themeId\":\"paper\"}")));
        Assert.Equal("", AlmanacSyncAdapter.Apply(data, Remote("", deleted: true)));
        Assert.Null(data.ThemeSelection);
        Assert.DoesNotContain("prefs:theme", AlmanacSyncAdapter.Collect(data).Keys);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"themeId\":123}")]
    [InlineData("{\"accentOverride\":false}")]
    [InlineData("not-json")]
    public void MalformedThemeCannotReplaceExistingSelection(string payload)
    {
        var data = new AlmanacSyncData { ThemeSelection = new("forest") };
        Assert.Throws<InvalidDataException>(() => AlmanacSyncAdapter.Apply(data, Remote(payload)));
        Assert.Equal("forest", data.ThemeSelection.ThemeId);
    }

    [Fact]
    public async Task FakeHttpRemoteAlwaysAppliesCanonicalNoEchoAndUnknownThemeIdsAreRetained()
    {
        var data = new AlmanacSyncData();
        var state = new SyncState();
        var pushes = new List<SyncRecord>();
        var pulls = 0;
        using var http = new HttpClient(new Handler(async request =>
        {
            Assert.Equal("fake.invalid", request.RequestUri!.Host);
            if (request.Method == HttpMethod.Post)
            {
                var records = JsonSerializer.Deserialize<PushRequest>(await request.Content!.ReadAsStringAsync(), Json)!.Records;
                pushes.AddRange(records);
                return Reply(new PushResponse(records, []));
            }
            return Reply(++pulls == 1 ? new ChangesResponse([
                Remote("{ \"themeId\":\"paper\", \"appearance\":\"dark\" }"),
                Remote("{\"future\":true}") with { Id = "prefs:future-theme" },
                new() { Id = "future:item", Type = "future", Payload = "{\"data\":42}", DeviceId = "mac", UpdatedAt = 1000 }
            ], 3, false) : new ChangesResponse([], 3, false));
        }));
        var client = new SyncClient(http, new Uri("http://fake.invalid"), "pc", "fake-only");
        Task Cycle(long time) => AlmanacSyncAdapter.SynchronizeAsync(client, state, () => AlmanacSyncAdapter.Collect(data),
            r => AlmanacSyncAdapter.Apply(data, r), _ => { }, DateTimeOffset.FromUnixTimeMilliseconds(time));
        await Cycle(10);
        Assert.DoesNotContain(pushes, r => r.Type == "theme");
        Assert.Equal(new("paper", null, "dark"), data.ThemeSelection);
        Assert.Contains("\"accentOverride\":null", state.Synced["prefs:theme"].Payload);
        Assert.Contains("prefs:future-theme", state.Synced.Keys);
        Assert.Contains("future:item", state.Synced.Keys);
        var count = pushes.Count;
        await Cycle(2000);
        Assert.Equal(count, pushes.Count);
        data.ThemeSelection = new("ocean", "#112233", "auto");
        await Cycle(3000);
        var outgoing = Assert.Single(pushes.Where(r => r.Id == "prefs:theme"));
        Assert.Equal(3000, outgoing.UpdatedAt);
        Assert.False(outgoing.Deleted);
        Assert.DoesNotContain(pushes, r => r.Id is "prefs:future-theme" or "future:item");
    }

    [Fact]
    public async Task PushConflictAppliesRemoteCanonicalAndNextCycleDoesNotEcho()
    {
        var data = new AlmanacSyncData { ThemeSelection = new("forest") };
        var state = new SyncState();
        var pushes = 0;
        using var http = new HttpClient(new Handler(async request =>
        {
            if (request.Method == HttpMethod.Get) return Reply(new ChangesResponse([], 2, false));
            var records = JsonSerializer.Deserialize<PushRequest>(await request.Content!.ReadAsStringAsync(), Json)!.Records;
            pushes++;
            return Reply(new PushResponse(records.Where(r => r.Type != "theme").ToArray(), [Remote("{\"themeId\":\"midnight\"}")]));
        }));
        var client = new SyncClient(http, new Uri("http://fake.invalid"), "pc", "fake-only");
        Task Cycle() => AlmanacSyncAdapter.SynchronizeAsync(client, state, () => AlmanacSyncAdapter.Collect(data),
            r => AlmanacSyncAdapter.Apply(data, r), _ => { }, DateTimeOffset.FromUnixTimeMilliseconds(10));
        await Cycle();
        Assert.Equal(new("midnight"), data.ThemeSelection);
        await Cycle();
        Assert.Equal(1, pushes);
    }

    [Fact]
    public async Task StaleAndOwnPullsAreSkippedTieUsesOrdinalAndDeletionHasNoEcho()
    {
        var data = new AlmanacSyncData { ThemeSelection = new("paper") };
        var current = AlmanacSyncAdapter.Collect(data);
        var state = new SyncState { Synced = current.ToDictionary(k => k.Key, k => new SyncRecord
            { Id = k.Key, Type = k.Value.Type, Payload = k.Value.Payload, UpdatedAt = 1000, DeviceId = "m" }) };
        var remote = new Queue<SyncRecord[]>([
            [Remote("{\"themeId\":\"ocean\"}", 999, "z"), Remote("{\"themeId\":\"ocean\"}", 1000, "a"), Remote("{\"themeId\":\"ocean\"}", 2000, "pc")],
            [Remote("{\"themeId\":\"forest\"}", 1000, "z")],
            [Remote("", 2001, "z", deleted: true)], []]);
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method); // Any echo fails.
            return Task.FromResult(Reply(new ChangesResponse(remote.Dequeue(), 5, false)));
        }));
        var client = new SyncClient(http, new Uri("http://fake.invalid"), "pc", "fake-only");
        Task Cycle() => AlmanacSyncAdapter.SynchronizeAsync(client, state, () => AlmanacSyncAdapter.Collect(data),
            r => AlmanacSyncAdapter.Apply(data, r), _ => { });
        await Cycle();
        Assert.Equal("paper", data.ThemeSelection!.ThemeId);
        await Cycle();
        Assert.Equal("forest", data.ThemeSelection!.ThemeId);
        await Cycle();
        Assert.Null(data.ThemeSelection);
        Assert.True(state.Synced["prefs:theme"].Deleted);
        await Cycle();
    }
}
