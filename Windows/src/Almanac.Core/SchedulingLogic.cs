using System.Globalization;
namespace Almanac.Core;
public record PersonBusy(string Who,IReadOnlyList<FreeSlot> Busy);
public static class GroupScheduling
{
    public const int MaxProposedTimes=6;
    public static IReadOnlyList<FreeSlot> Merge(IEnumerable<FreeSlot> intervals)
    {
        var result=new List<FreeSlot>();
        foreach(var i in intervals.Where(i=>i.End>=i.Start).OrderBy(i=>i.Start))
            if(result.Count>0 && i.Start<=result[^1].End) result[^1]=new(result[^1].Start,i.End>result[^1].End?i.End:result[^1].End);
            else result.Add(i);
        return result;
    }
    public static IReadOnlyList<FreeSlot> Candidates(IEnumerable<PersonBusy> people,IEnumerable<DateTimeOffset> days,
        int startHour,int endHour,int durationMinutes,DateTimeOffset now,TimeZoneInfo? zone=null,int stepMinutes=30)
    {
        var duration=TimeSpan.FromMinutes(Math.Max(5,durationMinutes));var step=TimeSpan.FromMinutes(Math.Max(5,stepMinutes));
        var free=Availability.FreeSlots(Merge(people.SelectMany(p=>p.Busy)),days,startHour,endHour,Math.Max(5,durationMinutes),now,zone);
        var result=new List<FreeSlot>();
        foreach(var gap in free)
        {
            var dayStart=CalendarMath.Local(CalendarMath.Wall(gap.Start,zone).Date,zone);
            var start=dayStart.AddTicks((long)Math.Ceiling((gap.Start-dayStart).Ticks/(double)step.Ticks)*step.Ticks);
            while(start+duration<=gap.End) {result.Add(new(start,start+duration));start+=step;}
        }
        return result;
    }
    public static IReadOnlyList<FreeSlot> Suggest(IReadOnlyList<FreeSlot> candidates,int limit=MaxProposedTimes,TimeZoneInfo? zone=null)
    {
        var days=candidates.GroupBy(c=>CalendarMath.Wall(c.Start,zone).Date).OrderBy(g=>g.Key).ToArray();
        var picked=new List<FreeSlot>();int round=0;
        while(picked.Count<limit)
        {
            bool added=false;
            foreach(var day in days)
            {
                if(round>=day.Count())continue;
                var earlier=picked.Where(p=>CalendarMath.Wall(p.Start,zone).Date==day.Key).ToArray();
                var next=day.FirstOrDefault(c=>!picked.Contains(c)&&earlier.All(p=>Math.Abs((c.Start-p.Start).TotalHours)>=2));
                if(next is null)continue;picked.Add(next);added=true;if(picked.Count==limit)break;
            }
            round++;if(!added)break;
        }
        foreach(var c in candidates) if(picked.Count<limit&&!picked.Contains(c))picked.Add(c);
        return picked.OrderBy(c=>c.Start).ToArray();
    }
    public static string Abbreviation(TimeZoneInfo zone,DateTimeOffset at)
    {
        // Windows names are not abbreviations. Match Foundation's familiar US/UTC forms; use GMT offsets elsewhere.
        var id=zone.Id; if(!id.Contains('/')) TimeZoneInfo.TryConvertWindowsIdToIanaId(id,out id);
        string? code=id switch {"America/New_York" or "America/Toronto"=>"E","America/Chicago"=>"C","America/Denver"=>"M","America/Los_Angeles"=>"P",_=>null};
        if(code is not null)return code+(zone.IsDaylightSavingTime(at)?"DT":"ST");
        if(zone.GetUtcOffset(at)==TimeSpan.Zero)return id=="Europe/London"?"GMT":"UTC";
        return EventTimeZone.OffsetLabel(zone,at).Replace("UTC","GMT").Replace('−','-');
    }
    public static string ProposalText(string title,IEnumerable<FreeSlot> times,TimeZoneInfo? zone=null)
    {
        zone??=TimeZoneInfo.Local;var list=times.ToArray();
        var lines=list.Select(t=>"• "+CalendarMath.Wall(t.Start,zone).ToString("ddd, MMM d, yyyy",CultureInfo.InvariantCulture)+", "+Fmt.Time(t.Start,zone)+" – "+Fmt.Time(t.End,zone));
        return "Proposed times for "+(title.Length==0?"our meeting":title)+" ("+Abbreviation(zone,list.FirstOrDefault()?.Start??DateTimeOffset.Now)+"):\n"+string.Join("\n",lines)+"\nLet me know which works.";
    }
}
public static class Proposal
{
    public const string HoldPrefix="Hold: ";
    public static string HoldTitle(string title)=>HoldPrefix+(title.Length==0?"Meeting":title);
    public static string HoldNotes(Guid id,int count)=>$"Almanac held time ({count} proposed). Confirm one from its menu and the others are removed.\nproposal:{id:D}";
    public static Guid? IdInNotes(string? notes)
    {
        int index=notes?.IndexOf("proposal:",StringComparison.Ordinal)??-1;
        return index>=0 && notes!.Length>=index+45 && Guid.TryParseExact(notes.Substring(index+9,36),"D",out var id)?id:null;
    }
}
