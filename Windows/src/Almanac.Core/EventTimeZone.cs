namespace Almanac.Core;
public record ZoneChoice(string? Id, string Label) { public override string ToString() => Label; }
public static class EventTimeZone
{
    public static IReadOnlyList<ZoneChoice> Common { get; } = [
        new("Pacific/Honolulu", "Honolulu"),
        new("America/Anchorage", "Anchorage"),
        new("America/Los_Angeles", "Los Angeles"),
        new("America/Denver", "Denver"),
        new("America/Phoenix", "Phoenix"),
        new("America/Chicago", "Chicago"),
        new("America/New_York", "New York"),
        new("America/Puerto_Rico", "San Juan"),
        new("America/Halifax", "Halifax"),
        new("America/Mexico_City", "Mexico City"),
        new("America/Bogota", "Bogotá"),
        new("America/Sao_Paulo", "São Paulo"),
        new("America/Argentina/Buenos_Aires", "Buenos Aires"),
        new("Atlantic/Reykjavik", "Reykjavík"),
        new("Europe/London", "London"),
        new("Europe/Lisbon", "Lisbon"),
        new("Europe/Madrid", "Madrid"),
        new("Europe/Paris", "Paris"),
        new("Europe/Berlin", "Berlin"),
        new("Europe/Rome", "Rome"),
        new("Europe/Athens", "Athens"),
        new("Africa/Cairo", "Cairo"),
        new("Africa/Johannesburg", "Johannesburg"),
        new("Africa/Lagos", "Lagos"),
        new("Europe/Istanbul", "Istanbul"),
        new("Europe/Moscow", "Moscow"),
        new("Asia/Dubai", "Dubai"),
        new("Asia/Kolkata", "Mumbai / Delhi"),
        new("Asia/Bangkok", "Bangkok"),
        new("Asia/Singapore", "Singapore"),
        new("Asia/Shanghai", "Shanghai"),
        new("Asia/Hong_Kong", "Hong Kong"),
        new("Asia/Manila", "Manila"),
        new("Asia/Seoul", "Seoul"),
        new("Asia/Tokyo", "Tokyo"),
        new("Australia/Perth", "Perth"),
        new("Australia/Sydney", "Sydney"),
        new("Pacific/Auckland", "Auckland"),
        new("UTC", "UTC")
    ];
    public static string LocalId => TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id,out var id) ? id : TimeZoneInfo.Local.Id;
    public static TimeZoneInfo? Resolve(string? id)
    {
        if(string.IsNullOrEmpty(id)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch(TimeZoneNotFoundException) { if(TimeZoneInfo.TryConvertIanaIdToWindowsId(id,out var win)) try {return TimeZoneInfo.FindSystemTimeZoneById(win);}catch(TimeZoneNotFoundException) {} }
        catch(InvalidTimeZoneException) { }
        return null;
    }
    public static bool IsIana(string? id) => id is not null && (id == "UTC" || id.Contains('/')) && Resolve(id) is not null;
    public static string City(string id) => Common.FirstOrDefault(z=>z.Id==id)?.Label ?? id.Split('/')[^1].Replace('_',' ');
    public static bool NeedsLabel(string? eventZone, TimeZoneInfo viewer, DateTimeOffset at) => Resolve(eventZone) is {} z && z.GetUtcOffset(at)!=viewer.GetUtcOffset(at);
    // Calendar.date(from:) preserves the minute within a skipped hour and selects the earlier repeated instant.
    public static DateTimeOffset FromWall(DateTime wall, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        wall=DateTime.SpecifyKind(wall,DateTimeKind.Unspecified);
        if(zone.IsInvalidTime(wall))
        {
            var before=wall; var after=wall;
            while(zone.IsInvalidTime(before)) before=before.AddMinutes(-1);
            while(zone.IsInvalidTime(after)) after=after.AddMinutes(1);
            wall=wall.Add(zone.GetUtcOffset(after)-zone.GetUtcOffset(before));
        }
        var offset=zone.IsAmbiguousTime(wall)?zone.GetAmbiguousTimeOffsets(wall).Max():zone.GetUtcOffset(wall);
        return new(wall,offset);
    }
    public static DateTimeOffset KeepWallClock(DateTimeOffset date, TimeZoneInfo from, TimeZoneInfo to) => FromWall(CalendarMath.Wall(date,from),to);
    public static string OffsetLabel(TimeZoneInfo zone, DateTimeOffset at)
    {
        var offset=zone.GetUtcOffset(at); if(offset==TimeSpan.Zero) return "UTC";
        var absolute=offset.Duration();
        return "UTC"+(offset<TimeSpan.Zero?"−":"+")+(int)absolute.TotalHours+(absolute.Minutes==0?"":":"+absolute.Minutes.ToString("00"));
    }
    public static string OwnTime(CalEvent e, TimeZoneInfo? viewer = null) => !e.IsAllDay && NeedsLabel(e.TimeZoneID,viewer??TimeZoneInfo.Local,e.Start)
        ? Fmt.Time(e.Start,Resolve(e.TimeZoneID))+" – "+Fmt.Time(e.End,Resolve(e.TimeZoneID))+" "+OffsetLabel(Resolve(e.TimeZoneID)!,e.Start)+" · "+City(e.TimeZoneID!)+" time" : "";
    public static IReadOnlyList<ZoneChoice> Choices(string? current, DateTimeOffset at)
    {
        var choices=new List<ZoneChoice> { new(LocalId,"This PC ("+City(LocalId)+")"),new(null,"Floating") };
        if(current is not null && current!=LocalId && Common.All(c=>c.Id!=current)) choices.Add(new(current,City(current)));
        choices.AddRange(Common.Select(c=>new ZoneChoice(c.Id,c.Label+" ("+OffsetLabel(Resolve(c.Id)!,at)+")")));
        return choices;
    }
}
