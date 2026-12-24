using System.Net;
using System.Text;
using System.Text.Json;
using Almanac.Core;

namespace Almanac.Core.Tests;

public class SyncAdapterTests
{
    private const string Uuid = "AF12AB34-1234-5678-ABCD-123456789ABC";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request);
    }
    private static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value, Json), Encoding.UTF8, "application/json") };
    private static SyncRecord Record(string id, string type, string payload, long time = 1000, bool deleted = false) =>
        new() { Id = id, Type = type, Payload = payload, UpdatedAt = time, DeviceId = "mac", Deleted = deleted };

    [Fact]
    public void CollectUsesExactIdsTypesSortedStableKeysLowercaseUuidAndUidTravel()
    {
        var data = new AlmanacSyncData
        {
            HiddenCalendarKeys = ["Google/Work", "iCloud/Family"],
            CalendarSets = [new() { Id = Uuid, Name = "Work", CalendarKeys = ["iCloud/Personal", "Google/Work", "Google/Work"] }],
            Travel = new() { ["event-uid@icloud"] = new() { Mode = TravelMode.Fixed, FixedMinutes = 20, LeaveAlarmMinutes = 25, BlockEventItemID = "block" } }
        };
        var items = AlmanacSyncAdapter.Collect(data);
        Assert.Equal(4, items.Count);
        Assert.Equal("prefs", items["prefs:shared"].Type);
        Assert.Equal("hiddenCalendars", items["prefs:hiddenCalendars"].Type);
        Assert.Equal("calendarSet", items["calendarSet:" + Uuid.ToLowerInvariant()].Type);
        Assert.Equal("travel", items["travel:event-uid@icloud"].Type);
        Assert.Equal("{\"calendarKeys\":[\"Google/Work\",\"iCloud/Personal\"],\"name\":\"Work\"}", items["calendarSet:" + Uuid.ToLowerInvariant()].Payload);
        Assert.Contains("\"mode\":\"fixed\"", items["travel:event-uid@icloud"].Payload);
        Assert.Contains("\"leaveAlarmMinutes\":25", items["travel:event-uid@icloud"].Payload);
        Assert.DoesNotContain("activeSet", items["prefs:shared"].Payload);
        Assert.DoesNotContain("event", items.Keys.Where(k => k.StartsWith("event", StringComparison.Ordinal)));
    }

    [Fact]
    public void AllSharedPreferenceFieldsAndNewerFieldsSurviveModelRoundTrip()
    {
        const string payload = """
            {"weatherCity":"Toronto","useFahrenheit":false,"secondaryTimeZoneID":"Europe/London",
             "workdayStartHour":7,"workdayEndHour":16,"minimumSlotMinutes":45,"includeWeekends":true,
             "homeAddress":"Home","defaultTransport":"walking","autoTravelForLocations":true,
             "leaveBufferMinutes":12,"myName":"Alex","myEmail":"alex@example.invalid","futurePreference":{"x":1}}
            """;
        var data = new AlmanacSyncData();
        var canonical = AlmanacSyncAdapter.Apply(data, Record("prefs:shared", "prefs", payload));
        using var d = JsonDocument.Parse(canonical);
        Assert.Equal(14, d.RootElement.EnumerateObject().Count());
        Assert.Equal("Toronto", data.Preferences.WeatherCity);
        Assert.False(data.Preferences.UseFahrenheit);
        Assert.Equal("walking", data.Preferences.DefaultTransport);
        Assert.Equal(45, data.Preferences.MinimumSlotMinutes);
        Assert.Equal("alex@example.invalid", data.Preferences.MyEmail);
        Assert.Equal(SyncDiff.CanonicalJson(payload), canonical);
    }

    [Fact]
    public void ApplyCalendarSetRenameAndTombstonePreserveIdentityAndTravelOptionals()
    {
        var data = new AlmanacSyncData();
        var id = "calendarSet:" + Uuid.ToLowerInvariant();
        AlmanacSyncAdapter.Apply(data, Record(id, "calendarSet", "{\"name\":\"One\",\"calendarKeys\":[\"Mac Account/Work\"]}"));
        AlmanacSyncAdapter.Apply(data, Record(id, "calendarSet", "{\"name\":\"Renamed\",\"calendarKeys\":[\"Mac Account/Work\"]}"));
        Assert.Equal("Renamed", Assert.Single(data.CalendarSets).Name);
        Assert.Equal(Uuid.ToLowerInvariant(), data.CalendarSets[0].Id);
        AlmanacSyncAdapter.Apply(data, Record("travel:uid", "travel", "{\"mode\":\"automatic\",\"fixedMinutes\":42,\"transport\":\"transit\",\"leaveAlert\":false,\"blockInCalendar\":true,\"blockEventItemID\":\"block\",\"leaveAlarmMinutes\":47}"));
        Assert.Equal("block", data.Travel["uid"].BlockEventItemID);
        Assert.Equal(47, data.Travel["uid"].LeaveAlarmMinutes);
        Assert.Equal("", AlmanacSyncAdapter.Apply(data, Record(id, "calendarSet", "", deleted: true)));
        AlmanacSyncAdapter.Apply(data, Record("travel:uid", "travel", "", deleted: true));
        Assert.Empty(data.CalendarSets);
        Assert.Empty(data.Travel);
    }

    [Fact]
    public async Task FakeHttpSessionReencodesModelsDoesNotEchoAndRetainsUnknownRecords()
    {
        var data = new AlmanacSyncData();
        var state = new SyncState();
        var pushed = new List<SyncRecord>();
        int pulls = 0;
        using var http = new HttpClient(new Handler(async request =>
        {
            Assert.Equal("Bearer fake-only", request.Headers.Authorization?.ToString());
            if (request.Method == HttpMethod.Post)
            {
                var body = JsonSerializer.Deserialize<PushRequest>(await request.Content!.ReadAsStringAsync(), Json)!;
                pushed.AddRange(body.Records);
                return Reply(new PushResponse(body.Records, []));
            }
            Assert.Contains(pulls == 0 ? "since=0" : "since=9", request.RequestUri!.Query);
            return Reply(++pulls == 1 ? new ChangesResponse([
                Record("prefs:shared", "prefs", "{\"weatherCity\":\"Paris\",\"useFahrenheit\":false}"),
                Record("calendarSet:" + Uuid.ToLowerInvariant(), "calendarSet", "{\"name\":\"Work\",\"calendarKeys\":[\"z/Work\",\"a/Home\"]}"),
                Record("travel:uid", "travel", "{\"mode\":\"fixed\"}"),
                Record("future:opaque", "future", "{\"new\":true}"),
                Record("prefs:future-id", "prefs", "{\"preserve\":true}")], 9, false) : new ChangesResponse([], 9, false));
        }));
        var client = new SyncClient(http, new Uri("http://fake.invalid"), "pc", "fake-only");
        int persists = 0;
        Task Cycle(long time) => AlmanacSyncAdapter.SynchronizeAsync(client, state,
            () => AlmanacSyncAdapter.Collect(data), r => AlmanacSyncAdapter.Apply(data, r), _ => persists++, DateTimeOffset.FromUnixTimeMilliseconds(time));
        await Cycle(100);
        Assert.Equal(9, state.Cursor);
        Assert.Equal("Paris", data.Preferences.WeatherCity);
        Assert.Contains("fixedMinutes", state.Synced["travel:uid"].Payload);
        Assert.Contains("a/Home", data.CalendarSets[0].CalendarKeys);
        Assert.Equal(2, pushed.Count);
        await Cycle(2000);
        Assert.Equal(2, pushed.Count); // Defaults + key ordering + optional fields cause no echo.
        Assert.Contains("future:opaque", state.Synced.Keys);
        Assert.Contains("prefs:future-id", state.Synced.Keys);
        Assert.Equal(3, persists);
    }

    [Fact]
    public async Task AdapterBatchesMoreThan500AndSendsDeletionWithMonotonicTime()
    {
        var data = new AlmanacSyncData();
        for (var i = 0; i < 505; i++) data.Travel["uid-" + i] = new();
        var state = new SyncState { Synced = new() { ["travel:removed"] = Record("travel:removed", "travel", "{}", 5000) } };
        var sizes = new List<int>();
        using var http = new HttpClient(new Handler(async request =>
        {
            if (request.Method == HttpMethod.Get) return Reply(new ChangesResponse([], 0, false));
            var batch = JsonSerializer.Deserialize<PushRequest>(await request.Content!.ReadAsStringAsync(), Json)!.Records;
            sizes.Add(batch.Length);
            if (batch.Any(r => r.Deleted)) Assert.Equal(5001, batch.Single(r => r.Deleted).UpdatedAt);
            return Reply(new PushResponse(batch, []));
        }));
        await AlmanacSyncAdapter.SynchronizeAsync(new SyncClient(http, new Uri("http://fake.invalid"), "pc", "fake"), state,
            () => AlmanacSyncAdapter.Collect(data), r => AlmanacSyncAdapter.Apply(data, r), _ => { }, DateTimeOffset.FromUnixTimeMilliseconds(10));
        Assert.Equal(new[] { 500, 8 }, sizes);
    }

    [Fact]
    public async Task InvalidRemotePayloadDoesNotAdvanceCursorOrSilentlyDeleteLocalTravel()
    {
        var data = new AlmanacSyncData { Travel = new() { ["uid"] = new() { Mode = TravelMode.Fixed, FixedMinutes = 25 } } };
        var state = new SyncState { Cursor = 7 };
        using var http = new HttpClient(new Handler(async request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                var sent = JsonSerializer.Deserialize<PushRequest>(await request.Content!.ReadAsStringAsync(), Json)!.Records;
                return Reply(new PushResponse(sent, []));
            }
            return Reply(new ChangesResponse([Record("travel:uid", "travel", "{\"mode\":99}")], 99, false));
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => AlmanacSyncAdapter.SynchronizeAsync(
            new SyncClient(http, new Uri("http://fake.invalid"), "pc", "fake-only"), state,
            () => AlmanacSyncAdapter.Collect(data), r => AlmanacSyncAdapter.Apply(data, r), _ => { }, DateTimeOffset.FromUnixTimeMilliseconds(10)));
        Assert.Equal(7, state.Cursor);
        Assert.Equal(25, data.Travel["uid"].FixedMinutes);
    }

    [Fact]
    public void InvalidPayloadAndUuidAreNotSilentlyApplied()
    {
        Assert.Throws<InvalidDataException>(() => AlmanacSyncAdapter.CalendarSetId("not-a-uuid"));
        var data = new AlmanacSyncData();
        Assert.Throws<InvalidDataException>(() => AlmanacSyncAdapter.Apply(data, Record("travel:uid", "travel", "{\"mode\":\"not-a-mode\"}")));
        Assert.Empty(data.Travel);
        var before = AlmanacSyncAdapter.Collect(data)["prefs:shared"];
        AlmanacSyncAdapter.Apply(data, Record("prefs:other", "prefs", "{}"));
        Assert.Equal(before, AlmanacSyncAdapter.Collect(data)["prefs:shared"]);
    }
}
