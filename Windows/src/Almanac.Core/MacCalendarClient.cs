using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Almanac.Core;

public sealed class MacCalendarException(string code, string message, int status, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
    /// <summary>HTTP status, or zero when the Mac could not be reached.</summary>
    public int Status { get; } = status;
    /// <summary>These failures cannot establish that a dispatched mutation did not commit. Reload before another human write; never retry automatically.</summary>
    public bool IsUncertain => Status == 0 || (Status >= 500 && Status is not (501 or 503)) || Code is "timeout" or "bad_response" or "no_result" or "bad_result" or "too_large";
}

/// <summary>CalendarGateway client. Uses an existing pairing token; never signs in, pairs, or retries.
/// Supply a dedicated HttpClient (or a fake-handler HttpClient for tests); the caller owns its lifetime.</summary>
public sealed class MacCalendarClient
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(35);
    private readonly HttpClient _http;
    private readonly string? _token;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    public Uri BaseAddress { get; }

    public MacCalendarClient(HttpClient httpClient, Uri baseAddress, string? token = null)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        BaseAddress = baseAddress ?? throw new ArgumentNullException(nameof(baseAddress));
        if (!baseAddress.IsAbsoluteUri || (baseAddress.Scheme != "http" && baseAddress.Scheme != "https"))
            throw new ArgumentException("An absolute HTTP or HTTPS address is required.", nameof(baseAddress));
        _http.Timeout = RequestTimeout;
        _token = token;
    }

    public Task<MacCalendarStatusResponse> StatusAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MacCalendarStatusResponse>(new { op = "status" }, cancellationToken);
    public Task<MacCalendarCalendarsResponse> CalendarsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MacCalendarCalendarsResponse>(new { op = "calendars" }, cancellationToken);
    /// <summary>Always sends a limit; omitted limits default to the gateway's maximum of 2000.</summary>
    public Task<MacCalendarFindResponse> FindAsync(MacCalendarFindOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new();
        return SendAsync<MacCalendarFindResponse>(new { op = "find", options.Start, options.End, options.Query, options.Calendar, Limit = options.Limit ?? 2000 }, cancellationToken);
    }
    public Task<MacCalendarEventResponse> GetAsync(MacCalendarEventReference eventReference, CancellationToken cancellationToken = default)
    {
        ValidateReference(eventReference);
        return SendAsync<MacCalendarEventResponse>(new { op = "get", @event = eventReference }, cancellationToken);
    }
    public Task<MacCalendarSearchResponse> SearchAsync(string query, int? limit = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return SendAsync<MacCalendarSearchResponse>(new { op = "search", query, limit }, cancellationToken);
    }
    public Task<MacCalendarRemindersResponse> RemindersAsync(string? query = null, int? limit = null, CancellationToken cancellationToken = default) =>
        SendAsync<MacCalendarRemindersResponse>(new { op = "reminders", query, limit }, cancellationToken);
    public Task<MacCalendarTemplatesResponse> TemplatesAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MacCalendarTemplatesResponse>(new { op = "templates" }, cancellationToken);
    public Task<MacCalendarEventResponse> CreateAsync(MacCalendarFields fields, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return SendAsync<MacCalendarEventResponse>(new { op = "create", fields }, cancellationToken);
    }
    public Task<MacCalendarEventResponse> UpdateAsync(MacCalendarEventReference eventReference, MacCalendarFields fields,
        MacCalendarExpect expect, MacCalendarScope scope = MacCalendarScope.Occurrence, CancellationToken cancellationToken = default)
    {
        ValidateReference(eventReference);
        ArgumentNullException.ThrowIfNull(fields);
        ValidateExpect(expect);
        return SendAsync<MacCalendarEventResponse>(new { op = "update", @event = eventReference, fields, scope = ScopeName(scope), expect }, cancellationToken);
    }
    public Task<MacCalendarDeleteResponse> DeleteAsync(MacCalendarEventReference eventReference, MacCalendarExpect expect,
        MacCalendarScope scope = MacCalendarScope.Occurrence, CancellationToken cancellationToken = default)
    {
        ValidateReference(eventReference);
        ValidateExpect(expect);
        return SendAsync<MacCalendarDeleteResponse>(new { op = "delete", @event = eventReference, scope = ScopeName(scope), expect }, cancellationToken);
    }
    public Task<MacCalendarCompleteReminderResponse> CompleteReminderAsync(string id, string expectTitle, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(expectTitle);
        return SendAsync<MacCalendarCompleteReminderResponse>(new { op = "complete_reminder", id, expectTitle }, cancellationToken);
    }
    /// <summary>Read-only expansion. The gateway permits only start in template fields; call CreateAsync after review.</summary>
    public Task<MacCalendarApplyTemplateResponse> ApplyTemplateAsync(string template, string? start = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        return SendAsync<MacCalendarApplyTemplateResponse>(new { op = "apply_template", template, fields = start is null ? null : new { start } }, cancellationToken);
    }
    public Task<MacCalendarFindTimeResponse> FindTimeAsync(MacCalendarFindTimeOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new();
        return SendAsync<MacCalendarFindTimeResponse>(new { op = "find_time", options.DurationMinutes, options.Start, options.Days,
            options.IncludeWeekends, options.StartHour, options.EndHour, options.Limit, options.Title, options.Others }, cancellationToken);
    }

    private static void ValidateReference(MacCalendarEventReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrEmpty(reference.Id);
        ArgumentException.ThrowIfNullOrEmpty(reference.Occurrence);
    }
    private static void ValidateExpect(MacCalendarExpect expect)
    {
        ArgumentNullException.ThrowIfNull(expect);
        ArgumentNullException.ThrowIfNull(expect.Title);
        ArgumentNullException.ThrowIfNull(expect.Start);
        ArgumentNullException.ThrowIfNull(expect.End);
    }
    private static string ScopeName(MacCalendarScope scope) => scope switch
    {
        MacCalendarScope.Occurrence => "occurrence", MacCalendarScope.Future => "future",
        _ => throw new ArgumentOutOfRangeException(nameof(scope))
    };

    private async Task<T> SendAsync<T>(object body, CancellationToken cancellationToken) where T : MacCalendarResponse
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(_token)) throw new MacCalendarException("not_paired", "Pair this device first.", 401);
        var text = JsonSerializer.Serialize(body, Json);
        if (Encoding.UTF8.GetByteCount(text) > 256 * 1024) throw new ArgumentException("Calendar request exceeds 256 KiB.", nameof(body));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseAddress, "/v1/calendar"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        request.Content = new StringContent(text, Encoding.UTF8, "application/json");
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var result = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            JsonDocument document;
            try { document = JsonDocument.Parse(result); }
            catch (JsonException ex)
            {
                if (!response.IsSuccessStatusCode) throw new MacCalendarException(DefaultCode(status), $"Server returned {status}.", status, ex);
                throw new MacCalendarException("bad_response", "Almanac returned an invalid calendar response.", status, ex);
            }
            using (document)
            {
                var root = document.RootElement;
                if (!response.IsSuccessStatusCode || root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
                {
                    var code = ReadString(root, "code") ?? DefaultCode(status);
                    if (status == 401) code = "not_paired";
                    var message = ReadString(root, "message") ?? ReadString(root, "error");
                    if (message is null && root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error))
                        message = ReadString(error, "message"); // Hummingbird authentication/network errors
                    throw new MacCalendarException(response.IsSuccessStatusCode && code == "http_error" ? "bad_response" : code,
                        message ?? $"Server returned {status}.", status);
                }
                try { return root.Deserialize<T>(Json) ?? throw new JsonException("Empty result."); }
                catch (JsonException ex) { throw new MacCalendarException("bad_response", "Almanac returned an invalid calendar response.", status, ex); }
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MacCalendarException("timeout", "Almanac on the Mac didn't answer within 35 seconds. The change may or may not have been made; reload before retrying.", 504, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new MacCalendarException("offline", "The Mac could not be reached. Check that it is awake and Almanac Sync is running.", 0, ex);
        }
    }

    private static string? ReadString(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static string DefaultCode(int status) => status switch
    {
        401 => "not_paired", 403 => "read_only", 404 => "not_found", 409 => "changed", 422 => "bad_request",
        501 => "not_enabled", 503 => "service_unavailable", 504 => "timeout", _ => "http_error"
    };
}
