using System.Text.Json;
using System.Text.Json.Serialization;

namespace Almanac.Core;

/// <summary>Exact v1 application mapping, usable without WinUI or a real HTTP connection.</summary>
public static class AlmanacSyncAdapter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static IReadOnlyDictionary<string, LocalItem> Collect(AlmanacSyncData data)
    {
        var items = new Dictionary<string, LocalItem>(StringComparer.Ordinal)
        {
            ["prefs:shared"] = new("prefs", Encode(data.Preferences)),
            ["prefs:hiddenCalendars"] = new("hiddenCalendars", Encode(Sorted(data.HiddenCalendarKeys)))
        };
        if (data.ThemeSelection is not null)
            items["prefs:theme"] = new("theme", Encode(data.ThemeSelection));
        foreach (var template in data.Templates)
            if(!items.TryAdd("template:" + Guid.ParseExact(template.Id,"D").ToString("D"), new("template", Encode(template.Payload))))
                throw new InvalidDataException("Duplicate template UUID.");
        foreach (var set in data.CalendarSets)
        {
            var id = CalendarSetId(set.Id);
            if (!items.TryAdd(id, new("calendarSet", Encode(new
                { name = set.Name, calendarKeys = Sorted(set.CalendarKeys) }))))
                throw new InvalidDataException("Duplicate calendar-set UUID.");
        }
        foreach (var (key, travel) in data.Travel)
        {
            if (string.IsNullOrEmpty(key)) throw new InvalidDataException("Travel requires an event iCalendar UID.");
            items["travel:" + key] = new("travel", Encode(travel));
        }
        return items;
    }

    public static string CalendarSetId(string uuid) => Guid.TryParseExact(uuid, "D", out var id)
        ? "calendarSet:" + id.ToString("D").ToLowerInvariant()
        : throw new InvalidDataException("Calendar-set identity must be a UUID.");

    public static bool Supports(SyncRecord record) => record.Type switch
    {
        "prefs" => record.Id == "prefs:shared",
        "hiddenCalendars" => record.Id == "prefs:hiddenCalendars",
        "theme" => record.Id == "prefs:theme",
        "template" => record.Id.StartsWith("template:", StringComparison.Ordinal) && Guid.TryParseExact(record.Id[9..],"D",out _),
        "calendarSet" => record.Id.StartsWith("calendarSet:", StringComparison.Ordinal)
            && Guid.TryParseExact(record.Id[12..], "D", out _),
        "travel" => record.Id.StartsWith("travel:", StringComparison.Ordinal) && record.Id.Length > 7,
        _ => false
    };

    /// <summary>Apply one remote value and return its model-encoded canonical copy for SyncSession.</summary>
    public static string Apply(AlmanacSyncData data, SyncRecord record)
    {
        if (!Supports(record)) return record.Payload; // Unknown records must never mutate local data.
        try
        {
            switch (record.Type)
            {
                case "template":
                    var templateId = Guid.ParseExact(record.Id[9..],"D").ToString("D");
                    var template = record.Deleted ? null : EventTemplate.FromPayload(templateId, record.Payload);
                    int templateIndex=data.Templates.FindIndex(t=>t.Id==templateId);
                    if(template is null) data.Templates.RemoveAll(t=>t.Id==templateId);
                    else if(templateIndex>=0) data.Templates[templateIndex]=template;
                    else data.Templates.Add(template);
                    break;
                case "theme":
                    data.ThemeSelection = record.Deleted ? null : Decode<ThemeSelection>(record.Payload);
                    break;
                case "prefs":
                    data.Preferences = record.Deleted ? new() : Decode<SharedPreferences>(record.Payload);
                    break;
                case "hiddenCalendars":
                    data.HiddenCalendarKeys = record.Deleted ? new(StringComparer.Ordinal)
                        : new(Decode<string[]>(record.Payload), StringComparer.Ordinal);
                    break;
                case "calendarSet":
                    var id = Guid.Parse(record.Id[12..]).ToString("D");
                    var set = record.Deleted ? null : Decode<SyncedCalendarSet>(record.Payload);
                    if (set is not null) set.CalendarKeys = Sorted(set.CalendarKeys).ToList();
                    data.CalendarSets.RemoveAll(s => Guid.Parse(s.Id).ToString("D") == id);
                    if (set is not null)
                    {
                        set.Id = id;
                        data.CalendarSets.Add(set);
                    }
                    break;
                case "travel":
                    var key = record.Id[7..];
                    if (record.Deleted) data.Travel.Remove(key);
                    else
                    {
                        var setting = Decode<TravelSetting>(record.Payload);
                        if (!Enum.IsDefined(setting.Mode) || !Enum.IsDefined(setting.Transport))
                            throw new JsonException("Unknown travel mode or transport.");
                        data.Travel[key] = setting;
                    }
                    break;
            }
            if (record.Deleted) return "";
            var canonicalId = record.Type == "calendarSet" ? CalendarSetId(record.Id[12..]) : record.Id;
            if (record.Type == "template") canonicalId = "template:" + Guid.ParseExact(record.Id[9..],"D").ToString("D");
            return Collect(data)[canonicalId].Payload;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or NullReferenceException)
        {
            throw new InvalidDataException($"Invalid {record.Type} record ({record.Id}); sync cursor was not advanced.", e);
        }
    }

    /// <summary>
    /// Bind SyncSession to the application. Dispatch callbacks to the owning UI thread; apply returns
    /// its canonical payload in the SAME callback so an intervening UI edit cannot enter the ledger.
    /// Unsupported IDs with known types are carried unchanged, not inferred to be deletions.
    /// </summary>
    public static Task SynchronizeAsync(SyncClient client, SyncState state,
        Func<IReadOnlyDictionary<string, LocalItem>> snapshot, Func<SyncRecord, string> apply,
        Action<SyncState> persist, DateTimeOffset? now = null, CancellationToken cancellationToken = default)
    {
        var canonical = new Dictionary<string, string>(StringComparer.Ordinal);
        IReadOnlyDictionary<string, LocalItem> Snapshot()
        {
            var current = new Dictionary<string, LocalItem>(snapshot(), StringComparer.Ordinal);
            foreach (var (id, record) in state.Synced)
                if (!Supports(record) && !record.Deleted && SyncSession.KnownTypes.Contains(record.Type))
                    current.TryAdd(id, new(record.Type, record.Payload));
            return current;
        }
        void ApplyRecord(SyncRecord record) => canonical[record.Id] = Supports(record) ? apply(record) : record.Payload;
        return new SyncSession(client, state).SynchronizeAsync(Snapshot, ApplyRecord,
            r => canonical[r.Id], persist, now, cancellationToken);
    }

    public static string Encode<T>(T value) => SyncDiff.CanonicalJson(JsonSerializer.Serialize(value, Json));
    private static T Decode<T>(string value) => JsonSerializer.Deserialize<T>(value, Json)
        ?? throw new JsonException("Null sync payload.");
    private static string[] Sorted(IEnumerable<string> values) => values.Distinct(StringComparer.Ordinal)
        .OrderBy(x => x, StringComparer.Ordinal).ToArray();
}
