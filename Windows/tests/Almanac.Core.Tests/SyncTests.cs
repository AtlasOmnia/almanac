using System.Net;
using System.Text;
using System.Text.Json;
using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class SyncTests
{
    private sealed record ConflictCase(string Name, Side A, Side B, bool AWins);
    private sealed record Side(long UpdatedAt, string DeviceId);

    [Fact]
    public void Wins_matches_shared_conflict_fixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "conflict-rule.json");
        var cases = JsonSerializer.Deserialize<ConflictCase[]>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(7, cases.Length);
        foreach (var item in cases)
        {
            var a = new SyncRecord { UpdatedAt = item.A.UpdatedAt, DeviceId = item.A.DeviceId };
            var b = new SyncRecord { UpdatedAt = item.B.UpdatedAt, DeviceId = item.B.DeviceId };
            Assert.Equal(item.AWins, a.Wins(b));
        }
    }

    [Fact]
    public void Incoming_retains_newer_server_revision_even_when_payload_is_unchanged()
    {
        var prior = new SyncRecord { Id = "future", Type = "newType", Payload = "{\"x\":1}", UpdatedAt = 10, DeviceId = "a", Seq = 4 };
        var newer = prior with { UpdatedAt = 11, DeviceId = "b", Seq = 8 };
        var incoming = Assert.Single(SyncDiff.Incoming([newer], new Dictionary<string, SyncRecord> { [prior.Id] = prior }));
        Assert.Equal(11, incoming.UpdatedAt);
        Assert.Equal(8, incoming.Seq);
        Assert.Equal(prior.Payload, incoming.Payload);
        Assert.Equal("newType", incoming.Type);
    }

    [Fact]
    public void Outgoing_is_stably_ordered_and_timestamps_advance()
    {
        var local = new Dictionary<string, LocalItem>
        {
            ["b"] = new("prefs", "{\"x\":2}"), ["a"] = new("prefs", "{\"z\":1}")
        };
        var synced = new Dictionary<string, SyncRecord>
        {
            ["a"] = new() { Id = "a", Type = "prefs", Payload = "{\"z\":1}", UpdatedAt = 10, DeviceId = "pc" },
            ["gone"] = new() { Id = "gone", Type = "travel", Payload = "{}", UpdatedAt = 12, DeviceId = "pc" }
        };
        var records = SyncDiff.Outgoing(local, synced, "device", 10);
        Assert.Equal(new[] { "b", "gone" }, records.Select(x => x.Id));
        // New id has no synced predecessor: max(now=10, 0+1), per PROTOCOL.md.
        Assert.Equal(10, records[0].UpdatedAt);
        Assert.Equal(13, records[1].UpdatedAt);
        Assert.True(records[1].Deleted);
        Assert.Equal("", records[1].Payload);
    }

    [Fact]
    public void Canonical_payload_avoids_echo_and_normalizes_remote_copy()
    {
        var current = new Dictionary<string, LocalItem> { ["p"] = new("prefs", "{ \"z\": 1, \"a\": [3, 2] }") };
        var synced = new Dictionary<string, SyncRecord> { ["p"] = new() { Id = "p", Type = "prefs", Payload = "{\"a\":[3,2],\"z\":1}", UpdatedAt = 5, DeviceId = "other" } };
        Assert.Empty(SyncDiff.Outgoing(current, synced, "mine", 10));
        var incoming = SyncDiff.Incoming([new SyncRecord { Id = "q", Type = "prefs", Payload = "{ \"b\": 2, \"a\": 1 }", UpdatedAt = 6, DeviceId = "other" }], new Dictionary<string, SyncRecord>());
        Assert.Equal("{\"a\":1,\"b\":2}", incoming.Single().Payload);
    }

    [Fact]
    public async Task Client_pairs_pushes_pulls_all_pages_and_sends_bearer_only_after_pairing()
    {
        var handler = new FakeHandler((request, call) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/pair") return Json(HttpStatusCode.OK, "{\"deviceId\":\"d1\",\"token\":\"t1\",\"serverName\":\"local-test\"}");
            Assert.Equal("Bearer t1", request.Headers.Authorization?.ToString());
            if (request.Method == HttpMethod.Post) return Json(HttpStatusCode.OK, "{\"accepted\":[],\"conflicts\":[]}");
            return call == 4
                ? Json(HttpStatusCode.OK, "{\"records\":[{\"id\":\"r2\",\"type\":\"prefs\",\"payload\":\"{\\\"z\\\":1,\\\"a\\\":2}\",\"updatedAt\":2,\"deviceId\":\"other\",\"deleted\":false,\"seq\":2}],\"cursor\":2,\"hasMore\":false}")
                : Json(HttpStatusCode.OK, "{\"records\":[{\"id\":\"r1\",\"type\":\"prefs\",\"payload\":\"{}\",\"updatedAt\":1,\"deviceId\":\"other\",\"deleted\":false,\"seq\":1}],\"cursor\":1,\"hasMore\":true}");
        });
        var client = new SyncClient(new HttpClient(handler), new Uri("http://sync.invalid"));
        var paired = await client.PairAsync("12345678", "Test PC");
        Assert.Equal("d1", paired.DeviceId);
        await client.PushAsync([new SyncRecord { Id = "x", Type = "prefs", Payload = "{}", UpdatedAt = 1, DeviceId = "d1" }]);
        var cursors = new List<long>();
        var pulled = await client.PullAsync(0, cursors.Add);
        Assert.Equal(new long[] { 1, 2 }, cursors);
        Assert.Equal(new[] { "r1", "r2" }, pulled.Select(x => x.Id));
        Assert.Equal("{\"a\":2,\"z\":1}", pulled[1].Payload);
        Assert.Equal(4, handler.Calls);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private sealed class FakeHandler(Func<HttpRequestMessage, int, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(response(request, ++Calls));
    }
}
