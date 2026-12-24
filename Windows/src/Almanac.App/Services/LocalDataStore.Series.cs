using Almanac.Core;

namespace Almanac.App;

/// <summary>Repeating events: views see generated occurrences, storage keeps one event per series.</summary>
internal sealed partial class LocalDataStore
{
    internal const string SeriesChangedMessage = "This repeating event changed or was removed. Reopen it before editing.";

    public IEnumerable<CalEvent> EventsBetween(DateTimeOffset from, DateTimeOffset to) =>
        Events.SelectMany(e => LocalRecurrence.IsSeries(e) ? LocalRecurrence.Between(e, from, to) : [e]);

    public bool IsStored(CalEvent item) => item.Series is { } series
        ? Events.Any(e => ReferenceEquals(e, series)) : Events.Contains(item);

    /// <summary>True when "this and future" covers everything that is left of the series.</summary>
    public static bool IsWholeSeries(CalEvent occurrence, MacCalendarScope scope) => scope == MacCalendarScope.Future &&
        !LocalRecurrence.HasOccurrenceBefore(occurrence.Series!, occurrence.OccurrenceDate!.Value);

    public bool DeleteOccurrence(CalEvent occurrence, MacCalendarScope scope) => ChangeSeries(occurrence, () =>
    {
        if (!TakeOut(occurrence, scope)) return false;
        var key = occurrence.SyncKey;
        if (!Events.Any(e => e.SyncKey == key)) Travel.Remove(key);
        return true;
    });

    public CalEvent? ReplaceOccurrence(CalEvent occurrence, MacCalendarScope scope, CalEvent replacement)
    {
        CalEvent? saved = null;
        return ChangeSeries(occurrence, () =>
        {
            saved = StageReplacement(occurrence, scope, replacement);
            if (saved is null) return false;
            if (saved.SyncKey != occurrence.SyncKey && Travel.TryGetValue(occurrence.SyncKey, out var travel))
                Travel[saved.SyncKey] = travel with { };
            return true;
        }) ? saved : null;
    }

    /// <summary>Changes Events in memory only. The caller saves, or restores its own copy of the list.</summary>
    internal CalEvent? StageReplacement(CalEvent occurrence, MacCalendarScope scope, CalEvent replacement)
    {
        var series = occurrence.Series;
        if (series is null || occurrence.OccurrenceDate is not { } date) return null;
        var whole = IsWholeSeries(occurrence, scope);
        if (!TakeOut(occurrence, scope)) return null;
        var repeats = scope == MacCalendarScope.Future && replacement.Recurrence is not (null or Recurrence.None);
        // Removed dates and an end date belong to the pattern, so they travel with it to a new day.
        var shift = (LocalRecurrence.StartDate(replacement) - date).Days;
        var item = replacement with
        {
            ItemID = whole ? series.ItemID : replacement.ItemID == series.ItemID ? Guid.NewGuid().ToString() : replacement.ItemID,
            Series = null, OccurrenceDate = null,
            Recurrence = repeats ? replacement.Recurrence : null, IsRecurring = repeats,
            SkippedDates = repeats ? series.SkippedDates.Where(d => d > date).Select(d => d.AddDays(shift)).ToList() : [],
            RepeatUntil = repeats ? series.RepeatUntil?.AddDays(shift) : null
        };
        Events.Add(item);
        return item;
    }

    internal void RestoreEvents(List<CalEvent> previous) => Events = previous;

    private bool TakeOut(CalEvent occurrence, MacCalendarScope scope)
    {
        var index = Events.FindIndex(e => ReferenceEquals(e, occurrence.Series));
        if (index < 0 || occurrence.OccurrenceDate is not { } date) return false;
        var series = Events[index];
        // Replace rather than mutate, so an earlier copy of the list is a complete rollback.
        var remaining = scope == MacCalendarScope.Occurrence
            ? series with { SkippedDates = [.. series.SkippedDates, date] } : series with { RepeatUntil = date };
        if (LocalRecurrence.HasAny(remaining)) Events[index] = remaining; else Events.RemoveAt(index);
        return true;
    }

    private bool ChangeSeries(CalEvent occurrence, Func<bool> change)
    {
        var events = Events.ToList();
        var travel = new Dictionary<string, TravelSetting>(Travel, StringComparer.Ordinal);
        if (!Calendars.Any(c => c.Id == occurrence.CalendarID && c.Writable)) { SetError("This calendar is read-only."); return false; }
        if (change() && TrySave()) return true;
        if (LastError is null) SetError(SeriesChangedMessage);
        Events = events;
        Travel = travel;
        Changed?.Invoke(this, EventArgs.Empty);
        return false;
    }

    /// <summary>Files belong to a series. An event split from it keeps its own copies.</summary>
    internal void CopyAttachments(string from, string to)
    {
        if (from == to) return;
        var existing = Attachments.List(to).Select(a => (a.FileName, a.ByteCount)).ToHashSet();
        foreach (var file in Attachments.List(from).Where(a => !existing.Contains((a.FileName, a.ByteCount))))
        {
            using var input = File.OpenRead(Attachments.GetFilePath(from, file.Id));
            Attachments.Add(to, file.FileName, input, file.ContentType);
        }
    }
}
