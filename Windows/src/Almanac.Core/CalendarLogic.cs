using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
namespace Almanac.Core;

public static class CalendarMath
{
    public static DateTimeOffset Local(DateTime value, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        value = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        // Like Calendar.nextTime, advance nonexistent spring-forward wall times.
        while (zone.IsInvalidTime(value)) value = value.AddMinutes(1);
        return new DateTimeOffset(value, zone.GetUtcOffset(value));
    }
    public static DateTime Wall(DateTimeOffset value, TimeZoneInfo? zone = null) => TimeZoneInfo.ConvertTime(value, zone ?? TimeZoneInfo.Local).DateTime;
    public static DateTimeOffset StartOfWeek(DateTimeOffset value, TimeZoneInfo? zone = null, DayOfWeek first = DayOfWeek.Sunday)
    { var d = Wall(value, zone).Date; return Local(d.AddDays(-((7 + (int)d.DayOfWeek - (int)first) % 7)), zone); }
    public static DateTimeOffset[] MonthGrid(DateTimeOffset value, TimeZoneInfo? zone = null, DayOfWeek first = DayOfWeek.Sunday)
    { var d=Wall(value,zone); var s=Wall(StartOfWeek(Local(new DateTime(d.Year,d.Month,1),zone),zone,first),zone); return Enumerable.Range(0,42).Select(i=>Local(s.AddDays(i),zone)).ToArray(); }
}
public record LayoutSlot(int Column, int ColumnCount);
public static class EventLayout
{
    public static LayoutSlot[] Columns(IReadOnlyList<(double Start,double End)> intervals)
    {
        var result=Enumerable.Repeat(new LayoutSlot(0,1),intervals.Count).ToArray();
        var ends=new List<double>(); var cluster=new List<(int Index,int Column)>(); double clusterEnd=double.NegativeInfinity;
        void Flush() { foreach(var c in cluster) result[c.Index]=new(c.Column,Math.Max(1,ends.Count)); cluster.Clear(); ends.Clear(); }
        foreach(int i in Enumerable.Range(0,intervals.Count).OrderBy(i=>intervals[i].Start).ThenByDescending(i=>intervals[i].End))
        {
            var iv=intervals[i]; if(iv.Start>=clusterEnd) { Flush(); clusterEnd=double.NegativeInfinity; }
            int col=ends.FindIndex(e=>e<=iv.Start); if(col<0){col=ends.Count;ends.Add(iv.End);}else ends[col]=iv.End;
            cluster.Add((i,col)); clusterEnd=Math.Max(clusterEnd,iv.End);
        }
        Flush();return result;
    }
}
public record FreeSlot(DateTimeOffset Start, DateTimeOffset End);
public static class Availability
{
    public static List<FreeSlot> FreeSlots(IEnumerable<FreeSlot> busy, IEnumerable<DateTimeOffset> days,int startHour,int endHour,int minimumMinutes,DateTimeOffset now,TimeZoneInfo? timeZone=null)
    {
        var result=new List<FreeSlot>();var sorted=busy.OrderBy(x=>x.Start).ToArray();
        foreach(var day in days)
        {
            var d=CalendarMath.Wall(day,timeZone).Date;var cursor=CalendarMath.Local(d.AddHours(startHour),timeZone);var end=CalendarMath.Local(d.AddHours(endHour),timeZone);
            if(end<=cursor)continue;
            if(now>cursor)cursor=DateTimeOffset.FromUnixTimeSeconds((long)(Math.Ceiling((now.ToUnixTimeMilliseconds()/1000.0)/900)*900));
            if(cursor>=end)continue;
            foreach(var b in sorted.Where(b=>b.End>cursor && b.Start<end))
            { if(b.Start>cursor && (b.Start-cursor).TotalMinutes>=minimumMinutes)result.Add(new(cursor,b.Start));if(b.End>cursor)cursor=b.End;if(cursor>=end)break; }
            if(cursor<end && (end-cursor).TotalMinutes>=minimumMinutes)result.Add(new(cursor,end));
        }
        return result;
    }
    public static string Format(IEnumerable<FreeSlot> slots,TimeZoneInfo? timeZone=null)
    { var list=slots.ToArray();return list.Length==0?"No free time in this range.":string.Join("\n",list.GroupBy(s=>CalendarMath.Wall(s.Start,timeZone).Date).Select(g=>$"{Fmt.Day(g.First().Start,timeZone)}: "+string.Join(", ",g.Select(s=>$"{Fmt.Time(s.Start,timeZone)} – {Fmt.Time(s.End,timeZone)}")))); }
}
public static class Fmt
{
    public static string Time(DateTimeOffset d,TimeZoneInfo? tz=null)=>CalendarMath.Wall(d,tz).ToString("h:mm tt",CultureInfo.InvariantCulture);
    public static string Day(DateTimeOffset d,TimeZoneInfo? tz=null)=>CalendarMath.Wall(d,tz).ToString("ddd, MMM d",CultureInfo.InvariantCulture);
    public static string Range(DateTimeOffset start,DateTimeOffset end,bool allDay,TimeZoneInfo? timeZone=null)
    {
        var last=allDay && end>start?end.AddSeconds(-1):end;
        bool same=CalendarMath.Wall(start,timeZone).Date==CalendarMath.Wall(last,timeZone).Date;
        if(allDay)return (same?Day(start,timeZone):$"{Day(start,timeZone)} – {Day(last,timeZone)}")+" · All day";
        return same?$"{Day(start,timeZone)} · {Time(start,timeZone)} – {Time(end,timeZone)}":$"{Day(start,timeZone)} {Time(start,timeZone)} – {Day(end,timeZone)} {Time(end,timeZone)}";
    }
}
public static class DragMath
{
    public static int SnappedMinutes(double raw,int step=15)=>step>0?(int)Math.Round(raw/step,MidpointRounding.AwayFromZero)*step:throw new ArgumentOutOfRangeException(nameof(step));
    public static (DateTimeOffset Start,DateTimeOffset End) Moved(DateTimeOffset start,DateTimeOffset end,int minutes,int days,TimeZoneInfo? timeZone=null)
    {var s=CalendarMath.Local(CalendarMath.Wall(start,timeZone).AddDays(days),timeZone).AddMinutes(minutes);return(s,s+(end-start));}
    public static DateTimeOffset Resized(DateTimeOffset start,DateTimeOffset end,int minutes,int minimum=15)=>EventResize.EndAt(start,end.AddMinutes(minutes),minimum);
    public static (DateTimeOffset Start,DateTimeOffset End) MovedToDay(DateTimeOffset start,DateTimeOffset end,DateTimeOffset day,TimeZoneInfo? timeZone=null)=>Moved(start,end,0,(CalendarMath.Wall(day,timeZone).Date-CalendarMath.Wall(start,timeZone).Date).Days,timeZone);
}
public static class TravelPlanner
{
    static readonly string[] VirtualHints=["zoom","teams","meet.google","webex","facetime","online","virtual","remote","http://","https://"];
    public static bool LooksVirtual(string location)=>VirtualHints.Any(h=>location.Contains(h,StringComparison.OrdinalIgnoreCase));
    public static bool NeedsTravel(CalEvent e)=>!e.IsAllDay && !string.IsNullOrWhiteSpace(e.Location) && !LooksVirtual(e.Location);
    public static string? Origin(CalEvent e,IEnumerable<CalEvent> dayEvents,string? home,double maxGapHours=3)
    {var prior=dayEvents.Where(p=>p.Id!=e.Id && NeedsTravel(p) && p.End<=e.Start && (e.Start-p.End).TotalHours<=maxGapHours).MaxBy(p=>p.End);if(prior!=null)return string.Equals(prior.Location,e.Location,StringComparison.OrdinalIgnoreCase)?null:prior.Location;return string.IsNullOrWhiteSpace(home)?null:home.Trim();}
    public static DateTimeOffset LeaveBy(CalEvent e,int minutes)=>e.Start.AddMinutes(-minutes);
}
public record ConferenceLink(string Service, Uri Url);
public static class Conferencing
{
    static readonly (string Domain,string Name)[] Services=[("zoom.us","Zoom"),("meet.google.com","Google Meet"),("teams.microsoft.com","Microsoft Teams"),("teams.live.com","Microsoft Teams"),("webex.com","Webex"),("facetime.apple.com","FaceTime"),("whereby.com","Whereby"),("gotomeeting.com","GoTo Meeting"),("chime.aws","Amazon Chime"),("discord.gg","Discord")];
    public static ConferenceLink? Detect(IEnumerable<string?> texts)
    {
        foreach(var text in texts.Where(t=>t!=null))foreach(Match m in Regex.Matches(text!,@"(?:https?://)?(?:[a-z0-9-]+\.)+[a-z]{2,}(?::\d+)?(?:/[^\s<>""\[\]]*)?",RegexOptions.IgnoreCase))
        {var raw=m.Value.TrimEnd('.',',',')',';');if(!Uri.TryCreate(raw.Contains("://")?raw:"https://"+raw,UriKind.Absolute,out var url))continue;foreach(var s in Services)if(url.Host.Equals(s.Domain,StringComparison.OrdinalIgnoreCase)||url.Host.EndsWith("."+s.Domain,StringComparison.OrdinalIgnoreCase))return new(s.Name,url);}
        return null;
    }
}
public static class ICS
{
    public static string Escape(string s)=>s.Replace("\\","\\\\").Replace(";","\\;").Replace(",","\\,").Replace("\r\n","\\n").Replace("\n","\\n");
    public static string Fold(string line)
    {var b=new StringBuilder();int n=0;var graphemes=StringInfo.GetTextElementEnumerator(line);while(graphemes.MoveNext()){var s=graphemes.GetTextElement();int bytes=Encoding.UTF8.GetByteCount(s);if(n+bytes>75){b.Append("\r\n ");n=1;}b.Append(s);n+=bytes;}return b.ToString();}
    public static string Utc(DateTimeOffset d)=>d.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'",CultureInfo.InvariantCulture);
    public static string DateOnly(DateTimeOffset d,TimeZoneInfo? timeZone=null)=>CalendarMath.Wall(d,timeZone).ToString("yyyyMMdd",CultureInfo.InvariantCulture);
    public static string Invitation(string uid,string title,DateTimeOffset start,DateTimeOffset end,bool allDay,string? location=null,string? notes=null,Uri? url=null,string? organizerName=null,string? organizerEmail=null,IEnumerable<string>? attendees=null,DateTimeOffset? now=null,TimeZoneInfo? timeZone=null)
    {
        var lines=new List<string>{"BEGIN:VCALENDAR","VERSION:2.0","PRODID:-//Almanac//Personal Calendar//EN","CALSCALE:GREGORIAN","METHOD:REQUEST","BEGIN:VEVENT",$"UID:{uid}",$"DTSTAMP:{Utc(now??DateTimeOffset.UtcNow)}","SEQUENCE:0","STATUS:CONFIRMED"};
        if(allDay){var s=CalendarMath.Wall(start,timeZone).Date;var last=CalendarMath.Wall(end.AddSeconds(-1),timeZone).Date;if(last<s)last=s;lines.Add($"DTSTART;VALUE=DATE:{s:yyyyMMdd}");lines.Add($"DTEND;VALUE=DATE:{last.AddDays(1):yyyyMMdd}");}else{lines.Add("DTSTART:"+Utc(start));lines.Add("DTEND:"+Utc(end));}
        lines.Add("SUMMARY:"+Escape(title));if(!string.IsNullOrEmpty(location))lines.Add("LOCATION:"+Escape(location));if(!string.IsNullOrEmpty(notes))lines.Add("DESCRIPTION:"+Escape(notes));if(url!=null)lines.Add("URL:"+url.AbsoluteUri);
        if(!string.IsNullOrEmpty(organizerEmail))lines.Add("ORGANIZER"+(organizerName!=null?";CN=\""+organizerName.Replace('"','\'')+"\"":"")+":mailto:"+organizerEmail);
        foreach(var a in attendees??[])if(a.Contains('@'))lines.Add("ATTENDEE;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:"+a);
        lines.AddRange(["END:VEVENT","END:VCALENDAR"]);return string.Join("\r\n",lines.Select(Fold))+"\r\n";
    }
}
