using System.Text.Json;
using Almanac.Core;
namespace Almanac.Core.Tests;
public class SchedulingTests
{
    [Fact] public void EverySharedSchedulingCase()
    {
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","scheduling-cases.json")));
        var f=doc.RootElement;var zone=EventTimeZone.Resolve(f.GetProperty("zone").GetString())!;
        DateTimeOffset At(string s)=>EventTimeZone.FromWall(DateTime.Parse(s,System.Globalization.CultureInfo.InvariantCulture),zone);
        var day=f.GetProperty("day").GetString()!;
        foreach(var c in f.GetProperty("candidates").EnumerateArray())
        {
            var people=c.GetProperty("people").EnumerateArray().Select(p=>new PersonBusy(p.GetProperty("who").GetString()!,p.GetProperty("busy").EnumerateArray().Select(b=>new FreeSlot(At(day+" "+b[0].GetString()),At(day+" "+b[1].GetString()))).ToArray())).ToArray();
            int length=c.GetProperty("durationMinutes").GetInt32();
            var result=GroupScheduling.Candidates(people,new[]{At(day)},9,17,length,DateTimeOffset.Parse(f.GetProperty("now").GetString()!),zone);
            string HM(FreeSlot t)=>CalendarMath.Wall(t.Start,zone).ToString("HH:mm");
            if(c.TryGetProperty("expect",out var expected))Assert.Equal(expected.EnumerateArray().Select(x=>x.GetString()),result.Select(HM));
            else {Assert.Equal(c.GetProperty("expectCount").GetInt32(),result.Count);Assert.Equal(c.GetProperty("expectFirst").GetString(),HM(result[0]));Assert.Equal(c.GetProperty("expectLast").GetString(),HM(result[^1]));}
            Assert.All(result,t=>Assert.Equal(length,(t.End-t.Start).TotalMinutes));
        }
        foreach(var c in f.GetProperty("suggest").EnumerateArray())
        {
            var slots=c.GetProperty("slots").EnumerateArray().Select(s=>new FreeSlot(At(s.GetString()!),At(s.GetString()!).AddMinutes(30))).ToArray();
            Assert.Equal(c.GetProperty("expect").EnumerateArray().Select(s=>At(s.GetString()!)),GroupScheduling.Suggest(slots,c.GetProperty("limit").GetInt32(),zone).Select(t=>t.Start));
        }
    }
    [Fact] public void MergeNotesAndProposalText()
    {
        var s=DateTimeOffset.Parse("2026-11-03T14:00Z");
        Assert.Equal(new[]{new FreeSlot(s,s.AddHours(2))},GroupScheduling.Merge(new[]{new FreeSlot(s.AddHours(1),s.AddHours(2)),new FreeSlot(s,s.AddHours(1))}));
        var id=Guid.NewGuid();Assert.Equal(id,Proposal.IdInNotes(Proposal.HoldNotes(id,3)));Assert.Null(Proposal.IdInNotes("proposal:bad"));Assert.Equal("Hold: Meeting",Proposal.HoldTitle(""));
        var text=GroupScheduling.ProposalText("Sync",new[]{new FreeSlot(s,s.AddMinutes(30))},EventTimeZone.Resolve("America/New_York"));
        Assert.Equal("Proposed times for Sync (EST):\n• Tue, Nov 3, 2026, 9:00 AM – 9:30 AM\nLet me know which works.",text);
    }
}
