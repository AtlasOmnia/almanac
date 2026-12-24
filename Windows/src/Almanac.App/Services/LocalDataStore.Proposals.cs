using Almanac.Core;
namespace Almanac.App;
internal sealed partial class LocalDataStore
{
    public bool CreateHolds(string title,IReadOnlyList<FreeSlot> times,CalendarInfo? calendar,IEnumerable<string> people,string location)
    {
        if(calendar is null || calendar.SourceID == "mac" || IsMacCalendar(calendar.Id) || !Calendars.Any(c=>c.Id==calendar.Id&&c.Writable)) {SetError("No writable local calendar — use Copy times instead.");return false;}
        if(times.Count is <1 or >GroupScheduling.MaxProposedTimes || times.Any(t=>t.End<=t.Start)) {SetError("Pick 1–6 valid times.");return false;}
        var previous=Events.ToList();var id=Guid.NewGuid();var attendees=people.ToList();
        Events.AddRange(times.Select(t=>new CalEvent {Title=Proposal.HoldTitle(title.Trim()),Start=t.Start,End=t.End,CalendarID=calendar.Id,Notes=Proposal.HoldNotes(id,times.Count),
            Attendees=attendees.ToList(),AttendeeEmails=attendees.Where(a=>a.Contains('@')).ToList(),Location=location,TimeZoneID=EventTimeZone.LocalId,IsFree=false}));
        if(TrySave())return true;Events=previous;return false;
    }
    public bool ResolveProposal(CalEvent hold,bool confirm)
    {
        if (hold.IsMacEvent) { SetError("Manage Mac holds individually; automatic proposal resolution is local-only."); return false; }
        var id=Proposal.IdInNotes(hold.Notes);
        if(id is null || !Events.Contains(hold)) {SetError("This proposal is no longer available.");return false;}
        var holds=Events.Where(e=>!e.IsMacEvent&&Proposal.IdInNotes(e.Notes)==id).ToArray();
        if(holds.Any(e=>!e.Editable||!Calendars.Any(c=>c.Id==e.CalendarID&&c.Writable))) {SetError("A proposal calendar is read-only. No holds were changed.");return false;}
        var previous=Events.ToList();Events.RemoveAll(e=>!e.IsMacEvent&&Proposal.IdInNotes(e.Notes)==id);
        if(confirm) Events.Add(hold with {Title=hold.Title.StartsWith(Proposal.HoldPrefix,StringComparison.Ordinal)?hold.Title[Proposal.HoldPrefix.Length..]:hold.Title,Notes=null,IsFree=false});
        if(TrySave())return true;Events=previous;return false;
    }
}
