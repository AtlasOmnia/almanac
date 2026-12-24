using System.Globalization;
using System.Text.Json;
namespace Almanac.Core;
public record TemplatePayload
{
    public string Name {get;set;}="";
    public string Title {get;set;}="";
    public int DurationMinutes {get;set;}=60;
    public bool AllDay {get;set;}
    public string Location {get;set;}="";
    public string Notes {get;set;}="";
    public string Url {get;set;}="";
    public string? CalendarKey {get;set;}
    public int? AlertMinutes {get;set;}
    public string? StartTime {get;set;}
    public string? TimeZoneID {get;set;}
}
public record EventTemplate : TemplatePayload
{
    public string Id {get;set;}=Guid.NewGuid().ToString("D");
    public const int MaxDurationMinutes=20160;
    public EventTemplate Sanitize()
    {
        if(!Guid.TryParseExact(Id,"D",out var id)) throw new InvalidDataException("Template identity must be a UUID.");
        Id=id.ToString("D");
        Name=Limit((Name??"").Trim(),80);Title??="";
        if(Name.Length==0) Name=Title.Length==0?"Template":Limit(Title,80);
        DurationMinutes=Math.Clamp(DurationMinutes,5,MaxDurationMinutes);
        if(AlertMinutes is <0 or >40320) AlertMinutes=null;
        if(ParseTime(StartTime) is null) StartTime=null;
        if(!EventTimeZone.IsIana(TimeZoneID)) TimeZoneID=null;
        Location??="";Notes??="";Url??="";
        return this;
    }
    // Swift prefixes by extended grapheme cluster, not UTF-16 code unit.
    private static string Limit(string s,int n)
    {
        var starts=StringInfo.ParseCombiningCharacters(s);return starts.Length<=n?s:s[..starts[n]];
    }
    public static TimeSpan? ParseTime(string? text) => text is {Length:5} && text[2]==':' &&
        int.TryParse(text[..2],NumberStyles.None,CultureInfo.InvariantCulture,out var h) && h<24 &&
        int.TryParse(text[3..],NumberStyles.None,CultureInfo.InvariantCulture,out var m) && m<60 ? new TimeSpan(h,m,0) : null;
    [System.Text.Json.Serialization.JsonIgnore]
    public TemplatePayload Payload => new() {Name=Name,Title=Title,DurationMinutes=DurationMinutes,AllDay=AllDay,Location=Location,Notes=Notes,Url=Url,CalendarKey=CalendarKey,AlertMinutes=AlertMinutes,StartTime=StartTime,TimeZoneID=TimeZoneID};
    public static EventTemplate FromPayload(string id,string json)
    {
        var p=JsonSerializer.Deserialize<EventTemplate>(json,new JsonSerializerOptions(JsonSerializerDefaults.Web))??throw new JsonException("Null template payload");
        p.Id=Guid.ParseExact(id,"D").ToString("D");return p.Sanitize();
    }
    public (DateTimeOffset Start,DateTimeOffset End) Times(DateTimeOffset anchor,bool anchorHasTime,DateTimeOffset now,TimeZoneInfo? baseZone=null)
    {
        var zone=EventTimeZone.Resolve(TimeZoneID)??baseZone??TimeZoneInfo.Local;
        var day=CalendarMath.Wall(anchor,zone).Date;
        if(AllDay) return (EventTimeZone.FromWall(day,zone),EventTimeZone.FromWall(day.AddDays(Math.Max(1,(int)Math.Ceiling(DurationMinutes/1440.0))),zone));
        DateTimeOffset start;
        if(ParseTime(StartTime) is {} clock) start=CalendarMath.Local(day.Add(clock),zone);
        else if(anchorHasTime) start=anchor;
        else if(day==CalendarMath.Wall(now,zone).Date)
        {
            var wall=CalendarMath.Wall(now,zone);
            // Add an absolute hour to the start of the current occurrence of this hour.
            start=now.AddTicks(-(wall.TimeOfDay.Ticks%TimeSpan.TicksPerHour)).AddHours(1);
        }
        else start=EventTimeZone.FromWall(day.AddHours(9),zone);
        return(start,start.AddMinutes(DurationMinutes));
    }
    public static EventTemplate From(CalEvent e,string? calendarKey,TimeZoneInfo? baseZone=null)
    {
        var zone=EventTimeZone.Resolve(e.TimeZoneID)??baseZone??TimeZoneInfo.Local;
        var start=CalendarMath.Wall(e.Start,zone);var end=CalendarMath.Wall(e.End,zone);
        return new EventTemplate {Name=e.Title,Title=e.Title,DurationMinutes=e.IsAllDay?Math.Max(1,(end.Date-start.Date).Days)*1440:(int)(e.End-e.Start).TotalMinutes,
            AllDay=e.IsAllDay,Location=e.Location??"",Notes=e.Notes??"",Url=e.Url?.AbsoluteUri??"",CalendarKey=calendarKey,
            AlertMinutes=e.AlarmMinutes.Count>0?e.AlarmMinutes[0]:null,StartTime=e.IsAllDay?null:start.ToString("HH:mm"),TimeZoneID=e.IsAllDay?null:e.TimeZoneID}.Sanitize();
    }
    public CalEvent Draft(DateTimeOffset anchor,bool anchorHasTime,DateTimeOffset now,IEnumerable<CalendarInfo> calendars)
    {
        var (start,end)=Times(anchor,anchorHasTime,now);
        // No explicit destination means the initialized editor keeps its current default.
        // An unavailable explicit key must require a human choice, never fall back to local.
        var calendar=CalendarKey is null ? null : calendars.FirstOrDefault(c=>c.Writable &&
            (c.StableKey==CalendarKey || c.SourceID=="mac" && c.Id==CalendarKey));
        Uri.TryCreate(Url,UriKind.Absolute,out var url);
        return new CalEvent {Title=Title,Start=start,End=end,IsAllDay=AllDay,Location=Location,Notes=Notes,Url=url,
            CalendarID=calendar?.Id??CalendarKey??"",AlarmMinutes=AlertMinutes is {} a?[a]:[],TimeZoneID=AllDay?null:TimeZoneID??EventTimeZone.LocalId};
    }
}
