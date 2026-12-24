using System.Globalization;
using System.Text.RegularExpressions;

namespace Almanac.Core;

/// <summary>Deterministic, injectable calendar-style natural language parser.</summary>
public sealed class NaturalLanguageParser
{
    private readonly DateTimeOffset _now;
    private readonly TimeZoneInfo _zone;
    private static readonly RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly string[] MonthFormats = ["MMM d", "MMMM d", "MMM d yyyy", "MMMM d yyyy", "d MMM", "d MMMM", "d MMM yyyy", "d MMMM yyyy"];
    public NaturalLanguageParser(DateTimeOffset? now = null, TimeZoneInfo? timeZone = null)
    { _now = now ?? DateTimeOffset.Now; _zone = timeZone ?? TimeZoneInfo.Local; }

    public ParsedItem Parse(string input, ItemKind? forcedKind = null)
    {
        var text = " " + (input ?? string.Empty).Trim() + " ";
        var item = new ParsedItem();
        var lead = Regex.Match(text, @"^\s*(?:remind me to |remind me |reminder |todo |to do |task )", Options);
        if (lead.Success) { item.Kind = ItemKind.Reminder; text = text.Remove(lead.Index, lead.Length); }
        if (forcedKind.HasValue) item.Kind = forcedKind.Value;
        var url = Take(text, @"https?://[^\s]+", out text);
        if (url != null && Uri.TryCreate(url.TrimEnd('.', ',', ')'), UriKind.Absolute, out var uri)) item.Url = uri;
        item.CalendarHint = TakeGroup(text, @"(?<=\s)[/#]([\p{L}\p{N}_-]+)", out text);
        var alert = TakeGroups(text, @"\b(?:alert|remind(?:er)?)\s+(?:me\s+)?(\d+)\s*(minutes?|mins?|m|hours?|hrs?|h|days?|d)\b(?:\s+(?:before|early|ahead))?", out text);
        if (alert != null && int.TryParse(alert[1], out var nAlert)) item.AlertMinutes = nAlert * UnitMinutes(alert[2]);
        var weekdayRecurrence = TakeGroup(text, @"\bevery\s+(sunday|monday|tuesday|wednesday|thursday|friday|saturday)s?\b", out text);
        if (weekdayRecurrence != null) item.Recurrence = Recurrence.Weekly;
        else
        {
            var recurrence = TakeGroups(text, @"\b(?:every\s+(day|week|month|year|weekdays?)|(daily|weekly|monthly|yearly|annually|weekdays?))\b", out text);
            if (recurrence != null) item.Recurrence = (recurrence[1].Length > 0 ? recurrence[1] : recurrence[2]).ToLowerInvariant() switch
            { "day" or "daily" => Recurrence.Daily, "week" or "weekly" => Recurrence.Weekly, "weekdays" or "weekday" => Recurrence.Weekdays, "month" or "monthly" => Recurrence.Monthly, _ => Recurrence.Yearly };
        }
        double? duration = null;
        if (Take(text, @"\bfor\s+half\s+an?\s+hour\b", out text) != null) duration = 30;
        else if (Take(text, @"\bfor\s+(?:an|one)\s+hour\b", out text) != null) duration = 60;
        else
        {
            var d = TakeGroups(text, @"\bfor\s+(\d+(?:\.\d+)?)\s*(hours?|hrs?|h|minutes?|mins?|m|days?|d)\b", out text);
            if (d != null && double.TryParse(d[1], CultureInfo.InvariantCulture, out var amount)) duration = amount * UnitMinutes(d[2]);
        }

        var today = Wall(_now).Date;
        DateTime? day = weekdayRecurrence == null ? null : ResolveDate(weekdayRecurrence), startWall = null, endWall = null;
        bool hasTime = false;
        var relative = TakeGroups(text, @"\bin\s+(\d+(?:\.\d+)?)\s*(minutes?|mins?|hours?|hrs?|h|days?|d|weeks?|w)\b", out text);
        if (relative != null && double.TryParse(relative[1], CultureInfo.InvariantCulture, out var relativeAmount))
        {
            var unit = relative[2].ToLowerInvariant();
            if (unit.StartsWith("m") || unit.StartsWith("h")) { startWall = Wall(_now).AddMinutes(relativeAmount * UnitMinutes(unit)); hasTime = true; }
            else { var count = (int)Math.Round(relativeAmount, MidpointRounding.AwayFromZero); day = today.AddDays(unit.StartsWith("w") ? count * 7 : count); }
        }
        if (day == null && startWall == null)
        {
            var date = Take(text, @"\b(?:today|tomorrow|tonight|this\s+evening|yesterday|next\s+week|next\s+month|next\s+year|(?:next\s+)?(?:sun|mon|tues|wed|thurs|fri|satur)day|\d{4}-\d{1,2}-\d{1,2}|\d{1,2}/\d{1,2}(?:/\d{2,4})?|(?:Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|Jun(?:e)?|Jul(?:y)?|Aug(?:ust)?|Sep(?:tember)?|Oct(?:ober)?|Nov(?:ember)?|Dec(?:ember)?)\s+\d{1,2}(?:st|nd|rd|th)?(?:,?\s+\d{4})?|\d{1,2}(?:st|nd|rd|th)?\s+(?:Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|Jun(?:e)?|Jul(?:y)?|Aug(?:ust)?|Sep(?:tember)?|Oct(?:ober)?|Nov(?:ember)?|Dec(?:ember)?)(?:\s+\d{4})?)\b", out text);
            if (date != null) day = ResolveDate(date);
        }
        bool eveningDefault = day != null && Regex.IsMatch(input ?? string.Empty, @"\b(?:tonight|this\s+evening)\b", Options);

        var range = TakeGroups(text, @"\b(?:from\s+)?(\d{1,2})(?::(\d{2}))?\s*(a\.?m\.?|p\.?m\.?)?\s*(?:-|–|to)\s*(\d{1,2})(?::(\d{2}))?\s*(a\.?m\.?|p\.?m\.?)\b", out text);
        if (range != null)
        {
            int h1 = int.Parse(range[1]), m1 = ParseInt(range[2]), h2 = int.Parse(range[4]), m2 = ParseInt(range[5]);
            var mer1 = range[3].Length == 0 ? range[6] : range[3];
            if (mer1.StartsWith("p", StringComparison.OrdinalIgnoreCase) && h1 < 12) h1 += 12;
            if (mer1.StartsWith("a", StringComparison.OrdinalIgnoreCase) && h1 == 12) h1 = 0;
            if (range[6].StartsWith("p", StringComparison.OrdinalIgnoreCase) && h2 < 12) h2 += 12;
            if (range[6].StartsWith("a", StringComparison.OrdinalIgnoreCase) && h2 == 12) h2 = 0;
            if (range[3].Length == 0 && h1 is >= 1 and <= 6) h1 += 12;
            startWall = (day ?? today).AddHours(h1).AddMinutes(m1); endWall = (day ?? today).AddHours(h2).AddMinutes(m2);
            if (endWall <= startWall) endWall = endWall.Value.AddDays(1);
            hasTime = true;
        }
        else if (startWall == null)
        {
            var clock = TakeGroups(text, @"\b(?:at\s*)?(\d{1,2})(?::(\d{2}))?\s*(a\.?m\.?|p\.?m\.?)\b|\b(?:at\s*)?(\d{1,2}):(\d{2})\b|\b(?:at\s+)(\d{1,2})\b|\b(noon|midnight|morning|afternoon|evening|tonight)\b", out text);
            if (clock != null)
            {
                int h, minute = 0; string mer = "";
                if (clock[1].Length > 0) { h = int.Parse(clock[1]); minute = ParseInt(clock[2]); mer = clock[3]; }
                else if (clock[4].Length > 0) { h = int.Parse(clock[4]); minute = ParseInt(clock[5]); }
                else if (clock[6].Length > 0) h = int.Parse(clock[6]);
                else { var w = clock[7].ToLowerInvariant(); h = w == "noon" ? 12 : w == "midnight" ? 0 : w == "morning" ? 9 : w == "afternoon" ? 15 : 18; }
                if (mer.StartsWith("p", StringComparison.OrdinalIgnoreCase) && h < 12) h += 12;
                if (mer.StartsWith("a", StringComparison.OrdinalIgnoreCase) && h == 12) h = 0;
                if (mer.Length == 0 && h is >= 1 and <= 6) h += 12;
                startWall = (day ?? today).AddHours(h).AddMinutes(minute); hasTime = true;
            }
        }
        if (startWall == null && eveningDefault) { startWall = day!.Value.AddHours(18); hasTime = true; }
        if (day != null && startWall == null) startWall = day;
        DateTimeOffset? start = startWall == null ? null : InZone(startWall.Value);
        DateTimeOffset? end = endWall == null ? null : InZone(endWall.Value);
        var people = TakeGroup(text, @"\bwith\s+(.+?)(?=\s+(?:at|@)\s+|\s*$)", out text);
        if (people != null) item.Attendees = Regex.Split(Regex.Replace(people, @"\s+and\s+|\s*&\s*", ",", Options), @"\s*,\s*").Where(x => x.Length > 0).ToList();
        var place = TakeGroup(text, @"\s(?:at|@)\s+((?:(?!\s(?:at|@)\s).)+?)\s*$", out text) ?? TakeGroup(text, @"\s[Ii]n\s+(\p{Lu}.*?)\s*$", out text);
        item.Location = place?.Trim();
        var title = Regex.Replace(text, @"\s+", " ").Trim();
        if (Regex.IsMatch(title, @"^(?:on|at|by|due|from|starting|for)$", Options)) title = string.Empty;
        for (var previous = ""; previous != title;) { previous = title; title = Regex.Replace(title, @"^(?:on|at|by|due|from|starting|for)\s+|\s+(?:on|at|by|due|from|starting|for)$", "", Options).Trim(' ', ',', '-', '–', '.'); }
        item.Title = title.Length == 0 ? (item.Kind == ItemKind.Event ? "New Event" : "New Reminder") : title;
        item.Start = start;
        if (item.Kind == ItemKind.Event)
        {
            if (item.Start == null) { var now = Wall(_now); item.Start = InZone(now.Date.AddHours(now.Hour + 1)); hasTime = true; }
            if (hasTime) item.End = end ?? item.Start!.Value.AddMinutes(duration ?? 60);
            else { item.IsAllDay = true; var first = InZone(Wall(item.Start!.Value).Date); item.Start = first; item.End = InZone(Wall(first).AddDays(Math.Max(1, (int)Math.Ceiling((duration ?? 0) / 1440)))); }
        }
        else if (item.Start != null && !hasTime) item.Start = InZone(Wall(item.Start.Value).Date);
        item.HasTime=hasTime;
        return item;
    }

    private DateTime ResolveDate(string raw)
    {
        var today = Wall(_now).Date; var s = raw.Trim().ToLowerInvariant();
        if (s == "today") return today;
        if (s is "tomorrow" or "tonight" or "this evening") return today.AddDays(s == "tomorrow" ? 1 : 0);
        if (s == "yesterday") return today.AddDays(-1);
        if (s == "next week") return today.AddDays(7);
        if (s == "next month") return today.AddMonths(1);
        if (s == "next year") return today.AddYears(1);
        if (DateTime.TryParseExact(raw, ["yyyy-M-d", "M/d/yyyy", "M/d/yy", "M/d"], CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var parsed))
            return new DateTime(Regex.IsMatch(raw, @"\b\d{4}\b") ? parsed.Year : today.Year, parsed.Month, parsed.Day);
        var cleaned = Regex.Replace(raw, @"(?<=\d)(st|nd|rd|th)\b", "", Options).Replace(",", "");
        foreach (var format in MonthFormats)
            if (DateTime.TryParseExact(cleaned, format, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.NoCurrentDateDefault, out parsed))
                return new DateTime(Regex.IsMatch(raw, @"\b\d{4}\b") ? parsed.Year : today.Year, parsed.Month, parsed.Day);
        var match = Regex.Match(s, @"^(next\s+)?(sun|mon|tues|wed|thurs|fri|satur)(?:day)?$", Options);
        if (match.Success)
        {
            string key = match.Groups[2].Value; var target = key.StartsWith("sun") ? DayOfWeek.Sunday : key.StartsWith("mon") ? DayOfWeek.Monday : key.StartsWith("tues") ? DayOfWeek.Tuesday : key.StartsWith("wed") ? DayOfWeek.Wednesday : key.StartsWith("thurs") ? DayOfWeek.Thursday : key.StartsWith("fri") ? DayOfWeek.Friday : DayOfWeek.Saturday;
            int delta = ((int)target - (int)today.DayOfWeek + 7) % 7; if (delta == 0) delta = 7;
            return today.AddDays(delta);
        }
        return today;
    }
    private DateTime Wall(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, _zone).DateTime;
    private DateTimeOffset InZone(DateTime wall)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        while (_zone.IsInvalidTime(wall)) wall = wall.AddMinutes(1);
        var offset = _zone.IsAmbiguousTime(wall) ? _zone.GetAmbiguousTimeOffsets(wall).Max() : _zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset);
    }
    private static int UnitMinutes(string u) => u.StartsWith("h", StringComparison.OrdinalIgnoreCase) ? 60 : u.StartsWith("d", StringComparison.OrdinalIgnoreCase) ? 1440 : 1;
    private static int ParseInt(string s) => int.TryParse(s, out var n) ? n : 0;
    private static string? Take(string s, string p, out string rest) { var m = Regex.Match(s, p, Options); rest = m.Success ? s.Remove(m.Index, m.Length) : s; return m.Success ? m.Value : null; }
    private static string? TakeGroup(string s, string p, out string rest) { var m = Regex.Match(s, p, Options); rest = m.Success ? s.Remove(m.Index, m.Length) : s; return m.Success ? m.Groups[1].Value : null; }
    private static string[]? TakeGroups(string s, string p, out string rest) { var m = Regex.Match(s, p, Options); rest = m.Success ? s.Remove(m.Index, m.Length) : s; return m.Success ? Enumerable.Range(0, m.Groups.Count).Select(i => m.Groups[i].Value).ToArray() : null; }
}
