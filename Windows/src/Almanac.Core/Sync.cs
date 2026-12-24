using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Almanac.Core;

public sealed record SyncRecord
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "";
    public string Payload { get; init; } = "";
    public long UpdatedAt { get; init; }
    public string DeviceId { get; init; } = "";
    public bool Deleted { get; init; }
    public long? Seq { get; init; }

    public bool Wins(SyncRecord other) => UpdatedAt != other.UpdatedAt
        ? UpdatedAt > other.UpdatedAt
        : string.CompareOrdinal(DeviceId, other.DeviceId) > 0;

    public static long NowMillis(DateTimeOffset? now = null) => (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
}

public static class SyncProtocol
{
    public const int Version = 1;
    public const int DefaultPort = 47600;
    public const int MaxPayloadBytes = 64 * 1024;
    public const int MaxBatch = 500;
}

public sealed record LocalItem(string Type, string Payload);
public sealed record HealthResponse(bool Ok, int ProtocolVersion, long ServerTime, string ServerName)
{
    public string[]? Features { get; init; }
}
public sealed record PairRequest(string? Code, string DeviceName, string Platform);
public sealed record PairResponse(string DeviceId, string Token, string ServerName);
public sealed record PairCodeResponse(string Code, long ExpiresAt, string[] Addresses);
public sealed record ChangesResponse(SyncRecord[] Records, long Cursor, bool HasMore);
public sealed record PushRequest(SyncRecord[] Records);
public sealed record PushResponse(SyncRecord[] Accepted, SyncRecord[] Conflicts);

public static class SyncDiff
{
    public static string CanonicalJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) WriteCanonical(writer, document.RootElement);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static SyncRecord CanonicalCopy(SyncRecord record) => record with
    {
        Payload = record.Deleted || string.IsNullOrEmpty(record.Payload) ? "" : CanonicalJson(record.Payload)
    };

    public static IReadOnlyList<SyncRecord> Outgoing(IReadOnlyDictionary<string, LocalItem> current,
        IReadOnlyDictionary<string, SyncRecord> synced, string deviceId, long now)
    {
        var result = new List<SyncRecord>();
        foreach (var (id, item) in current.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            synced.TryGetValue(id, out var previous);
            var canonical = CanonicalJson(item.Payload);
            if (previous is { Deleted: false } && CanonicalJson(previous.Payload) == canonical) continue;
            result.Add(new SyncRecord { Id = id, Type = item.Type, Payload = canonical,
                UpdatedAt = Math.Max(now, (previous?.UpdatedAt ?? 0) + 1), DeviceId = deviceId });
        }
        foreach (var (id, previous) in synced.OrderBy(x => x.Key, StringComparer.Ordinal))
            if (!previous.Deleted && !current.ContainsKey(id))
                result.Add(new SyncRecord { Id = id, Type = previous.Type, Payload = "",
                    UpdatedAt = Math.Max(now, previous.UpdatedAt + 1), DeviceId = deviceId, Deleted = true });
        return result;
    }

    public static IReadOnlyList<SyncRecord> Incoming(IEnumerable<SyncRecord> remote, IReadOnlyDictionary<string, SyncRecord> synced) =>
        remote.Where(record => !synced.TryGetValue(record.Id, out var previous) || record.Wins(previous))
            .Select(CanonicalCopy).ToArray();

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                { writer.WritePropertyName(property.Name); WriteCanonical(writer, property.Value); }
                writer.WriteEndObject(); break;
            case JsonValueKind.Array:
                writer.WriteStartArray(); foreach (var item in element.EnumerateArray()) WriteCanonical(writer, item); writer.WriteEndArray(); break;
            case JsonValueKind.Number:
                if (element.TryGetInt64(out var integer)) writer.WriteNumberValue(integer);
                else if (element.TryGetDecimal(out var dec)) writer.WriteNumberValue(dec);
                else writer.WriteNumberValue(element.GetDouble());
                break;
            default: element.WriteTo(writer); break;
        }
    }
}

/// <summary>Protocol v1 client; pass a test handler in tests to guarantee no real endpoint is contacted.</summary>
public sealed class SyncClient
{
    private readonly HttpClient _http;
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    public Uri BaseAddress { get; }
    public string? DeviceId { get; private set; }
    public string? Token { get; private set; }

    public SyncClient(HttpClient httpClient, Uri baseAddress, string? deviceId = null, string? token = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        BaseAddress = baseAddress ?? throw new ArgumentNullException(nameof(baseAddress));
        DeviceId = deviceId; Token = token;
    }

    public Task<HealthResponse> HealthAsync(CancellationToken cancellationToken = default) =>
        SendAsync<HealthResponse>(HttpMethod.Get, "/v1/health", null, false, cancellationToken);

    public Task<PairCodeResponse> PairCodeAsync(CancellationToken cancellationToken = default) =>
        SendAsync<PairCodeResponse>(HttpMethod.Post, "/v1/pair/code", null, false, cancellationToken);

    public async Task<PairResponse> PairAsync(string? code, string deviceName, string platform = "windows", CancellationToken cancellationToken = default)
    {
        var response = await SendAsync<PairResponse>(HttpMethod.Post, "/v1/pair",
            new PairRequest(code, deviceName, platform), false, cancellationToken);
        DeviceId = response.DeviceId; Token = response.Token;
        return response;
    }

    public Task<PushResponse> PushAsync(IEnumerable<SyncRecord> records, CancellationToken cancellationToken = default)
    {
        var batch=records.ToArray();
        if(batch.Length>SyncProtocol.MaxBatch)throw new ArgumentOutOfRangeException(nameof(records),"At most 500 records per request.");
        if(batch.Any(r=>Encoding.UTF8.GetByteCount(r.Payload)>SyncProtocol.MaxPayloadBytes))throw new ArgumentException("Payload exceeds 64 KiB.",nameof(records));
        return SendAsync<PushResponse>(HttpMethod.Post, "/v1/changes", new PushRequest(batch), true, cancellationToken);
    }

    public async Task<IReadOnlyList<SyncRecord>> PullAsync(long since, Action<long>? cursorUpdated = null, CancellationToken cancellationToken = default)
    {
        var all = new List<SyncRecord>();
        var cursor = since;
        while (true)
        {
            var page = await SendAsync<ChangesResponse>(HttpMethod.Get,
                $"/v1/changes?since={cursor}&limit={SyncProtocol.MaxBatch}", null, true, cancellationToken);
            all.AddRange(page.Records.Select(SyncDiff.CanonicalCopy));
            if(page.Cursor<cursor || (page.HasMore && page.Cursor<=cursor))throw new InvalidDataException("Sync cursor did not advance.");
            cursor = page.Cursor;
            cursorUpdated?.Invoke(cursor);
            if (!page.HasMore) return all;
        }
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, bool authenticated, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(BaseAddress, path));
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body, _json), Encoding.UTF8, "application/json");
        if (authenticated && !string.IsNullOrEmpty(Token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var response = await _http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var message = "";
            try { using var doc = JsonDocument.Parse(text); message = doc.RootElement.GetProperty("error").GetProperty("message").GetString() ?? ""; } catch { }
            throw new SyncHttpException((int)response.StatusCode, string.IsNullOrEmpty(message) ? $"Server returned {(int)response.StatusCode}" : message);
        }
        return JsonSerializer.Deserialize<T>(text, _json) ?? throw new InvalidDataException("Empty sync response.");
    }
}

public sealed class SyncHttpException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
