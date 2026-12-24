using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace Almanac.Core;

public sealed class SearchQuery
{
    public IReadOnlyList<string> Terms { get; }
    public bool IsEmpty => Terms.Count == 0;
    public SearchQuery(string text)
    {
        var terms = new List<string>();
        int cursor = 0;
        while (text.IndexOf('"', cursor) is var open && open >= 0)
        {
            Words(text[cursor..open]);
            int close = text.IndexOf('"', open + 1);
            if (close < 0) { cursor = open + 1; break; }
            var phrase = Fold(text[(open + 1)..close]).Trim();
            if (phrase.Length > 0) terms.Add(phrase);
            cursor = close + 1;
        }
        Words(text[cursor..]);
        Terms = terms;
        void Words(string s) => terms.AddRange(s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Fold));
    }
    public static string Fold(string text) => new string(text.Normalize(NormalizationForm.FormKD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant().Replace("ß", "ss", StringComparison.Ordinal).Replace('ς', 'σ');
    private bool MatchesFields(params string?[] fields)
    {
        var hay = Fold(string.Join("\n", fields));
        return !IsEmpty && Terms.All(t => hay.Contains(t, StringComparison.Ordinal));
    }
    public bool Matches(CalEvent e, string calendarTitle = "") => MatchesFields(e.Title, e.Location, e.Notes,
        string.Join(" ", e.Attendees), string.Join(" ", e.AttendeeEmails), calendarTitle);
    public bool Matches(ReminderItem r, string listTitle = "") => MatchesFields(r.Title, r.Notes, listTitle);
}
public sealed record SearchResults(IReadOnlyList<CalEvent> Upcoming, IReadOnlyList<CalEvent> Past, IReadOnlyList<ReminderItem> Reminders);
public static class SearchWindow
{
    public static (DateTimeOffset Start, DateTimeOffset End) Range(DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var day = CalendarMath.Wall(now, zone).Date;
        return (CalendarMath.Local(day.AddDays(-365), zone), CalendarMath.Local(day.AddDays(730), zone));
    }
    public static IReadOnlyList<CalEvent> Order(IEnumerable<CalEvent> events, DateTimeOffset now) =>
        events.Where(e => e.End > now).OrderBy(e => e.Start).ThenBy(e => e.Title, StringComparer.Ordinal)
        .Concat(events.Where(e => e.End <= now).OrderByDescending(e => e.Start).ThenByDescending(e => e.Title, StringComparer.Ordinal)).ToArray();
    public static SearchResults Find(string text, IEnumerable<CalEvent> visibleEvents, IEnumerable<ReminderItem> reminders,
        IEnumerable<CalendarInfo> calendars, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var q = new SearchQuery(text);
        var (start, end) = Range(now, zone);
        var names = calendars.ToDictionary(c => c.Id, c => c.Title);
        var matched = Order(visibleEvents.Where(e => e.Overlaps(start, end) && q.Matches(e, names.GetValueOrDefault(e.CalendarID, ""))), now);
        return new(matched.Where(e => e.End > now).Take(300).ToArray(), matched.Where(e => e.End <= now).Take(300).ToArray(),
            reminders.Where(r => !r.IsCompleted && q.Matches(r, names.GetValueOrDefault(r.ListID, r.ListID))).OrderBy(r => r.Due).ThenBy(r => r.Title).Take(300).ToArray());
    }
}
