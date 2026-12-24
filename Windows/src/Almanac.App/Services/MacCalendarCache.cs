using System.Security.Cryptography;
using System.Text.Json;
using Almanac.Core;

namespace Almanac.App.Services;

// All provider data, including account/calendar names and raw optimistic-concurrency snapshots,
// stays inside this encrypted envelope. The normal local store contains none of it.
internal sealed record MacCalendarCacheData
{
    public int Version { get; init; } = 1;
    public string PairingIdentity { get; init; } = "";
    public string ServerName { get; init; } = "";
    public DateTimeOffset SavedAt { get; init; }
    public DateTimeOffset RangeStart { get; init; }
    public DateTimeOffset RangeEnd { get; init; }
    public MacCalendarCalendarsResponse Calendars { get; init; } = new();
    public MacCalendarEvent[] Events { get; init; } = [];
    // Additive v1 fields: pre-reminder encrypted caches deserialize to an empty, unavailable source.
    public MacCalendarReminder[] Reminders { get; init; } = [];
    public int RemindersTotal { get; init; }
    public bool RemindersAvailable { get; init; }
    public string RemindersWarning { get; init; } = "";
}

internal sealed class MacCalendarCache(string path, ITokenProtector protector)
{
    public void Save(MacCalendarCacheData data)
    {
        var clear = JsonSerializer.SerializeToUtf8Bytes(data);
        try { AtomicFile.Write(path, protector.Protect(clear)); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public MacCalendarCacheData? Load(string pairingIdentity)
    {
        if (!File.Exists(path)) return null;
        var clear = protector.Unprotect(File.ReadAllBytes(path));
        try
        {
            var data = JsonSerializer.Deserialize<MacCalendarCacheData>(clear)
                ?? throw new InvalidDataException("Empty Mac calendar cache.");
            if (data.Version != 1) throw new InvalidDataException("Unsupported Mac calendar cache.");
            return data.PairingIdentity == pairingIdentity ? data : null;
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public void Delete()
    {
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
    }
}

/// <summary>A fresh 35-second outer client can borrow an already-used injected transport without
/// changing its timeout or disposing it. Clone requests: HttpClient rejects resending the same instance.</summary>
internal sealed class BorrowedHttpClientHandler(HttpClient transport) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var copy = new HttpRequestMessage(request.Method, request.RequestUri)
        { Version = request.Version, VersionPolicy = request.VersionPolicy };
        foreach (var header in request.Headers) copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
        if (request.Content is not null)
        {
            copy.Content = new ByteArrayContent(await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
            foreach (var header in request.Content.Headers) copy.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        return await transport.SendAsync(copy, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }
}
