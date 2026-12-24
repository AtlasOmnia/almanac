using System.Globalization;
using System.Text;

namespace Almanac.Core;

public interface ICalendarProvider
{
    IReadOnlyList<CalendarInfo> Calendars { get; }
    IReadOnlyList<CalendarInfo> ReminderLists { get; }
    IReadOnlyList<CalEvent> GetEvents(DateTimeOffset from, DateTimeOffset to);
    IReadOnlyList<ReminderItem> GetReminders(DateTimeOffset? from = null, DateTimeOffset? to = null);
}

/// <summary>In-memory translation of the reference Swift DemoData bundle; it never accesses system calendars.</summary>
public sealed class DemoProvider : ICalendarProvider
{
    public static IReadOnlyDictionary<string,TravelSetting> TravelSettings => new Dictionary<string,TravelSetting>
    {
        ["lunch-sam@demo"]=new(){Mode=TravelMode.Fixed,FixedMinutes=20,Transport=Transport.Driving,LeaveAlert=true},
        ["dentist@demo"]=new(){Mode=TravelMode.Fixed,FixedMinutes=45,Transport=Transport.Transit,LeaveAlert=true}
    };
    private readonly DateTimeOffset _now;
    private readonly TimeZoneInfo _zone;
    public IReadOnlyList<CalendarInfo> Calendars { get; } =
    [
        new("demo-work", "Work", "#3B82F6", "demo-icloud", "iCloud (Demo)", true),
        new("demo-personal", "Personal", "#22C55E", "demo-icloud", "iCloud (Demo)", true),
        new("demo-family", "Family", "#F97316", "demo-google", "Google (Demo)", true),
        new("demo-holidays", "US Holidays", "#EF4444", "demo-subscribed", "Subscribed (Demo)", false)
    ];
    public IReadOnlyList<CalendarInfo> ReminderLists { get; } =
    [
        new("demo-reminders", "Reminders", "#F59E0B", "demo-icloud", "iCloud (Demo)", true),
        new("demo-groceries", "Groceries", "#A855F7", "demo-icloud", "iCloud (Demo)", true)
    ];
    private readonly List<CalEvent> _events;
    private readonly List<ReminderItem> _reminders;

    public DemoProvider(DateTimeOffset? now = null, TimeZoneInfo? timeZone = null)
    {
        _zone = timeZone ?? TimeZoneInfo.Local;
        _now = TimeZoneInfo.ConvertTime(now ?? DateTimeOffset.Now, _zone);
        var today = StartDay(_now);
        var week = StartWeek(today);
        DateTimeOffset Day(int n, DateTimeOffset basis) => ShiftDays(basis,n);
        DateTimeOffset At(DateTimeOffset d, int hour, int minute = 0) => d.AddHours(hour).AddMinutes(minute);
        CalEvent Ev(string id, string title, DateTimeOffset start, DateTimeOffset end, string calendar,
            bool allDay = false, string? location = null, string? notes = null, string? url = null,
            string[]? people = null, string[]? emails = null, Recurrence? recurrence = null, bool free = false, bool editable = true) => new()
        {
            ItemID = id, ExternalID = id + "@demo", Title = title, Start = start, End = end, IsAllDay = allDay,
            Location = location, Notes = notes, Url = url is null ? null : new Uri(url), CalendarID = calendar,
            Attendees = people?.ToList() ?? [], AttendeeEmails = emails?.ToList() ?? [], IsRecurring = recurrence.HasValue,
            IsFree = free, Editable = editable, Recurrence = recurrence
        };
        _events = [];
        for (var offset = 0; offset < 14; offset++)
        {
            var date = Day(offset, week);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            _events.Add(Ev("standup", "Standup", At(date, 9, 30), At(date, 9, 45), "demo-work",
                notes: "Join: https://meet.google.com/abc-defg-hij", recurrence: Recurrence.Daily));
        }
        var monday = week;
        _events.AddRange([
            Ev("design-review", "Design review", At(monday, 11), At(monday, 12), "demo-work", url: "https://us02web.zoom.us/j/1234567890", people: ["Priya Shah", "Alex Kim"], emails: ["priya@example.com", "alex@example.com"]),
            Ev("one-on-one", "1:1 with Sam", At(monday, 11, 30), At(monday, 12, 15), "demo-work", location: "Room 4B"),
            Ev("lunch-sam", "Lunch with Sam", At(ShiftDays(monday,1), 12, 30), At(ShiftDays(monday,1), 13, 30), "demo-personal", location: "Ferry Building, San Francisco", people: ["Sam"]),
            Ev("dentist", "Dentist", At(ShiftDays(monday,2), 14), At(ShiftDays(monday,2), 15), "demo-personal", location: "Apple Park Visitor Center, Cupertino"),
            Ev("family-dinner", "Dinner with family", At(ShiftDays(monday,3), 18, 30), At(ShiftDays(monday,3), 20), "demo-family", location: "Nobu Palo Alto"),
            Ev("offsite", "Company offsite", ShiftDays(monday,4), ShiftDays(monday,6).AddSeconds(-1), "demo-work", true, "Half Moon Bay"),
            Ev("focus", "Focus time", At(today, 15), At(today, 16), "demo-work", free: true),
            Ev("gym", "Gym", At(today, 17, 30), At(today, 18, 30), "demo-personal", location: "Equinox Palo Alto"),
            Ev("teams-sync", "Vendor sync", At(today, 13), At(today, 13, 30), "demo-work", notes: "https://teams.microsoft.com/l/meetup-join/19%3ameeting"),
            Ev("holiday", "Demo Holiday", ShiftDays(monday,7), ShiftDays(monday,8).AddSeconds(-1), "demo-holidays", true, editable: false),
            Ev("planning", "Quarterly planning", At(ShiftDays(monday,9), 10), At(ShiftDays(monday,9), 12), "demo-work"),
            Ev("birthday", "Mom’s birthday", ShiftDays(monday,12), ShiftDays(monday,13).AddSeconds(-1), "demo-family", true),
            Ev("haircut", "Haircut", At(ShiftDays(monday,16), 10), At(ShiftDays(monday,16), 10, 45), "demo-personal", location: "Main St Barbers")
        ]);
        _reminders =
        [
            new("r1", "Renew passport", ShiftDays(today,-1), false, "demo-reminders", "#F59E0B"),
            new("r2", "Pay rent", At(today, 9), true, "demo-reminders", "#F59E0B"),
            new("r3", "Call Mom", At(ShiftDays(today,2), 17), true, "demo-reminders", "#F59E0B"),
            new("r4", "Buy milk", null, false, "demo-groceries", "#A855F7")
        ];
    }

    public IReadOnlyList<CalEvent> GetEvents(DateTimeOffset from, DateTimeOffset to) => _events.Where(e => e.Overlaps(from, to)).ToArray();
    public IReadOnlyList<ReminderItem> GetReminders(DateTimeOffset? from = null, DateTimeOffset? to = null) => _reminders.Where(r => r.Due is null || ((!from.HasValue || r.Due.Value >= from.Value) && (!to.HasValue || r.Due.Value <= to.Value))).ToArray();
    private DateTimeOffset ShiftDays(DateTimeOffset value,int days)=>CalendarMath.Local(CalendarMath.Wall(value,_zone).AddDays(days),_zone);
    private DateTimeOffset StartDay(DateTimeOffset value) => CalendarMath.Local(CalendarMath.Wall(value,_zone).Date,_zone);
    private DateTimeOffset StartWeek(DateTimeOffset value)
    {
        var daysSinceMonday = ((int)value.DayOfWeek + 6) % 7;
        return ShiftDays(value,-daysSinceMonday);
    }
}

/// <summary>Read-only RFC 5545 subscription reader; supports common RRULE frequencies and EXDATE exclusions.</summary>
public sealed class IcsSubscriptionProvider : ICalendarProvider
{
    private sealed record Property(string Name, Dictionary<string, string> Parameters, string Value);
    private readonly string _icsText;
    private readonly TimeZoneInfo _defaultZone;
    public IReadOnlyList<CalendarInfo> Calendars { get; }
    public IReadOnlyList<CalendarInfo> ReminderLists { get; } = [];

    public IcsSubscriptionProvider(string calendarId, string title, string sourceId, string sourceTitle, string icsText, TimeZoneInfo? defaultTimeZone = null)
    {
        Calendars = [new CalendarInfo(calendarId, title, "#64748B", sourceId, sourceTitle, false)];
        _icsText=icsText;
        _defaultZone=defaultTimeZone ?? TimeZoneInfo.Utc;
        // Validate all VEVENT fields immediately, without eagerly expanding unbounded rules.
        _ = Parse(_icsText, calendarId, _defaultZone, DateTimeOffset.MinValue);
    }
    public static async Task<IcsSubscriptionProvider> FetchAsync(string calendarId, string title, string sourceId, string sourceTitle, Uri url, HttpClient? httpClient = null, TimeZoneInfo? defaultTimeZone = null, CancellationToken cancellationToken = default)
    {
        if (url.Scheme is not ("https" or "webcal")) throw new ArgumentException("ICS subscriptions require an HTTPS or webcal URL.", nameof(url));
        var requestUri = url.Scheme == "webcal" ? new UriBuilder(url) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri : url;
        using var owned = httpClient is null ? new HttpClient() : null;
        var text = await (httpClient ?? owned!).GetStringAsync(requestUri, cancellationToken);
        return new IcsSubscriptionProvider(calendarId, title, sourceId, sourceTitle, text, defaultTimeZone);
    }

    public IReadOnlyList<CalEvent> GetEvents(DateTimeOffset from, DateTimeOffset to) => to<=from?[]:Parse(_icsText, Calendars[0].Id, _defaultZone, to).Where(e => e.Overlaps(from, to)).OrderBy(e => e.Start).ToArray();
    public IReadOnlyList<ReminderItem> GetReminders(DateTimeOffset? from = null, DateTimeOffset? to = null) => [];

    private static List<CalEvent> Parse(string text, string calendarId, TimeZoneInfo defaultZone, DateTimeOffset horizon)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var unfolded = new List<string>();
        foreach (var line in lines)
        {
            if (line.StartsWith(' ') || line.StartsWith('\t'))
            { if (unfolded.Count > 0) unfolded[^1] += line[1..]; }
            else unfolded.Add(line);
        }
        var blocks = new List<List<Property>>(); List<Property>? current = null;
        foreach (var line in unfolded)
        {
            if (line == "BEGIN:VEVENT") { current = []; continue; }
            if (line == "END:VEVENT") { if (current is not null) blocks.Add(current); current = null; continue; }
            if (current is null) continue;
            var colon = line.IndexOf(':'); if (colon < 0) continue;
            var left = line[..colon].Split(';'); var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in left.Skip(1)) { var equals = part.IndexOf('='); if (equals > 0) parameters[part[..equals]] = part[(equals + 1)..].Trim('"'); }
            current.Add(new Property(left[0].ToUpperInvariant(), parameters, line[(colon + 1)..]));
        }
        var source = new List<(CalEvent Event, Property? Rule, HashSet<DateTimeOffset> Exdates, string? TimeZoneId)>();
        foreach (var block in blocks)
        {
            Property? One(string name) => block.LastOrDefault(p => p.Name == name);
            var dtStart = One("DTSTART"); if (dtStart is null) continue;
            var start = ParseDate(dtStart, defaultZone); var allDay = dtStart.Parameters.GetValueOrDefault("VALUE") == "DATE" || dtStart.Value.Length == 8;
            var dtEnd = One("DTEND"); var end = dtEnd is null ? (allDay?CalendarMath.Local(start.Date.AddDays(1),defaultZone):start) : ParseDate(dtEnd, defaultZone);
            var rule = One("RRULE");
            var excluded = new HashSet<DateTimeOffset>();
            foreach (var ex in block.Where(p => p.Name == "EXDATE"))
                foreach (var value in ex.Value.Split(',')) excluded.Add(ParseDate(ex with { Value = value }, defaultZone));
            var uid = One("UID")?.Value ?? Guid.NewGuid().ToString("N");
            var summary = Unescape(One("SUMMARY")?.Value ?? "(untitled event)");
            Uri.TryCreate(Unescape(One("URL")?.Value ?? ""), UriKind.Absolute, out var url);
            var eventItem = new CalEvent { ItemID = uid, ExternalID = uid, Title = summary, Start = start, End = end, IsAllDay = allDay,
                Location = One("LOCATION") is { } location ? Unescape(location.Value) : null,
                Notes = One("DESCRIPTION") is { } description ? Unescape(description.Value) : null, Url = url,
                TimeZoneID = allDay ? null : dtStart.Value.EndsWith('Z') ? "UTC" : dtStart.Parameters.GetValueOrDefault("TZID"),
                CalendarID = calendarId, Editable = false, IsRecurring = rule is not null, Recurrence = MapRecurrence(rule) };
            if (!allDay && eventItem.TimeZoneID is null)
            { eventItem.FloatingStart = start.DateTime; eventItem.FloatingEnd = end.DateTime; }
            source.Add((eventItem, rule, excluded, dtStart.Value.EndsWith('Z')?"UTC":dtStart.Parameters.GetValueOrDefault("TZID")));
        }
        var expanded = new List<CalEvent>();
        foreach (var (item, rule, exclusions, timeZoneId) in source)
        {
            if (!exclusions.Contains(item.Start)) expanded.Add(item);
            if (rule is null) continue;
            var fields = rule.Value.Split(';').Select(x => x.Split('=', 2)).Where(x => x.Length == 2).ToDictionary(x => x[0].ToUpperInvariant(), x => x[1], StringComparer.Ordinal);
            var freq = fields.GetValueOrDefault("FREQ", "");
            var interval = int.TryParse(fields.GetValueOrDefault("INTERVAL"), out var iv) ? Math.Max(1, iv) : 1;
            var count = int.TryParse(fields.GetValueOrDefault("COUNT"), out var ct) ? ct : int.MaxValue;
            var zone = timeZoneId is not null ? FindZone(timeZoneId) : defaultZone;
            DateTimeOffset? until = fields.TryGetValue("UNTIL", out var u) ? ParseDate(new Property("UNTIL",[],u), zone) : null;
            var duration = item.End - item.Start;
            var startLocal = DateTime.SpecifyKind(item.Start.DateTime, DateTimeKind.Unspecified);
            var startDay = startLocal.Date;
            var byDayRules = fields.GetValueOrDefault("BYDAY", "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(code => (Day: DayCode(code), Ordinal: int.TryParse(code[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ordinal) ? ordinal : 0))
                .Where(rule => rule.Day.HasValue).ToArray();
            var byDays = byDayRules.Select(rule => rule.Day!.Value).ToHashSet();
            bool HasOrdinalDay(DateTime local) => byDayRules.Any(rule => rule.Day == local.DayOfWeek && (rule.Ordinal == 0 ||
                (rule.Ordinal > 0 ? (local.Day - 1) / 7 + 1 : -((DateTime.DaysInMonth(local.Year, local.Month) - local.Day) / 7 + 1)) == rule.Ordinal));
            DateTimeOffset AtLocal(DateTime local) => CalendarMath.Local(local,zone);
            var firstWeek=startDay.AddDays(-(((int)startDay.DayOfWeek+6)%7));
            bool YearDay(DateTime local)=>byDayRules.Any(r=>r.Day==local.DayOfWeek && (r.Ordinal==0 || (r.Ordinal>0?(local.DayOfYear-1)/7+1:-((DateTime.IsLeapYear(local.Year)?366:365)-local.DayOfYear)/7-1)==r.Ordinal));
            bool Matches(DateTime local, int dayIndex) => freq switch
            {
                "DAILY" => dayIndex % interval == 0 && (byDays.Count == 0 || byDays.Contains(local.DayOfWeek)),
                "WEEKLY" => ((int)(local.Date - firstWeek).TotalDays / 7) % interval == 0 && (byDays.Count == 0 ? local.DayOfWeek == startDay.DayOfWeek : byDays.Contains(local.DayOfWeek)),
                "MONTHLY" => MonthDistance(startDay, local.Date) % interval == 0 && (byDayRules.Length > 0 ? HasOrdinalDay(local) : local.Day == startDay.Day),
                "YEARLY" => (local.Year - startDay.Year) % interval == 0 && (byDayRules.Length > 0 ? YearDay(local) : local.Month == startDay.Month && local.Day == startDay.Day),
                _ => false
            };
            var generated = 1;
            var guard = 0;
            for (var dayOffset = 1; generated < count; dayOffset++)
            {
                if(++guard>365000)throw new InvalidDataException("Recurrence query exceeds 1000-year safety horizon.");
                if(startDay>DateTime.MaxValue.Date.AddDays(-dayOffset))break;
                var candidateLocal = startDay.AddDays(dayOffset).Add(startLocal.TimeOfDay);
                if (AtLocal(candidateLocal)>=horizon) break;
                if (until.HasValue && AtLocal(candidateLocal) > until.Value) break;
                if (!Matches(candidateLocal, dayOffset)) continue;
                var occurrence = AtLocal(candidateLocal);
                generated++;
                if (exclusions.Contains(occurrence)) continue;
                if (freq == "DAILY" && dayOffset % interval != 0) continue;
                expanded.Add(item with { Start = occurrence, End = item.IsAllDay?AtLocal(candidateLocal.AddDays((item.End.Date-item.Start.Date).Days)):occurrence + duration,
                    FloatingStart = item.FloatingStart is not null ? candidateLocal : null,
                    FloatingEnd = item.FloatingEnd is not null ? candidateLocal.Add(duration) : null });
            }
        }
        return expanded;
    }

    private static DateTimeOffset ParseDate(Property property, TimeZoneInfo defaultZone)
    {
        var raw = property.Value;
        if (raw.Length == 8 && DateTime.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Unspecified), defaultZone.GetUtcOffset(date));
        var utc = raw.EndsWith('Z');
        var format = raw.Contains('T') ? (raw.Contains('.') ? "yyyyMMdd'T'HHmmss.FFF'Z'" : "yyyyMMdd'T'HHmmss'Z'") : "yyyyMMdd'T'HHmmss";
        if (!DateTime.TryParseExact(raw.TrimEnd('Z'), format.TrimEnd('Z'), CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            var fmt = raw.Length >= 15 ? "yyyyMMdd'T'HHmmss" : "yyyyMMdd'T'HHmm";
            if (!DateTime.TryParseExact(raw.TrimEnd('Z'), fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out local))
                throw new FormatException($"Invalid iCalendar date-time: {raw}");
        }
        if (utc) return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Utc));
        var zone = property.Parameters.TryGetValue("TZID", out var tzid) ? FindZone(tzid) : defaultZone;
        return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone.GetUtcOffset(local));
    }
    private static TimeZoneInfo FindZone(string id) { try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException e) { throw new FormatException($"Unknown iCalendar TZID: {id}", e); } catch (InvalidTimeZoneException e) { throw new FormatException($"Invalid iCalendar TZID: {id}", e); } }
    private static int MonthDistance(DateTime start, DateTime value) => (value.Year - start.Year) * 12 + value.Month - start.Month;
    private static DayOfWeek? DayCode(string value) => value.Length >= 2 ? value[^2..].ToUpperInvariant() switch
    { "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday, "TH" => DayOfWeek.Thursday, "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, "SU" => DayOfWeek.Sunday, _ => null } : null;
    private static Recurrence? MapRecurrence(Property? rule) => rule?.Value.Split(';').FirstOrDefault(x => x.StartsWith("FREQ=", StringComparison.Ordinal))?[5..] switch
    { "DAILY" => Recurrence.Daily, "WEEKLY" => Recurrence.Weekly, "MONTHLY" => Recurrence.Monthly, "YEARLY" => Recurrence.Yearly, _ => null };
    private static string Unescape(string value) => value.Replace("\\n", "\n", StringComparison.OrdinalIgnoreCase).Replace("\\,", ",", StringComparison.Ordinal).Replace("\\;", ";", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
}

/// <summary>OAuth placeholder only. Requires an OAuth app registration, client id, redirect URI, and provider scopes before implementation.</summary>
public abstract class OAuthCalendarProvider : ICalendarProvider
{
    protected OAuthCalendarProvider(string name) => ProviderName = name;
    public string ProviderName { get; }
    public IReadOnlyList<CalendarInfo> Calendars => throw new NotSupportedException($"{ProviderName} OAuth integration is not implemented.");
    public IReadOnlyList<CalendarInfo> ReminderLists => throw new NotSupportedException($"{ProviderName} OAuth integration is not implemented.");
    public IReadOnlyList<CalEvent> GetEvents(DateTimeOffset from, DateTimeOffset to) => throw new NotSupportedException($"{ProviderName} OAuth integration is not implemented.");
    public IReadOnlyList<ReminderItem> GetReminders(DateTimeOffset? from = null, DateTimeOffset? to = null) => throw new NotSupportedException($"{ProviderName} OAuth integration is not implemented.");
}
public sealed class GraphCalendarProvider() : OAuthCalendarProvider("Microsoft Graph") { }
public sealed class GoogleCalendarProvider() : OAuthCalendarProvider("Google Calendar") { }
public sealed class CalDavCalendarProvider() : OAuthCalendarProvider("CalDAV") { }
