using Almanac.Core;
namespace Almanac.Core.Tests;
public class ProposalStoreTests
{
    [Fact] public void HoldsConfirmCancelAndReadOnlyProtection()
    {
        using var files=new LocalDataStoreTests.Fixture();using var store=files.Create(new HttpClient(),demo:true);
        files.Dispatcher.Invoke(()=>{
            var calendar=store.Calendars.First(c=>c.Writable);int count=store.Events.Count;
            var s=DateTimeOffset.Parse("2026-11-03T14:00Z");var times=new[]{new FreeSlot(s,s.AddMinutes(30)),new FreeSlot(s.AddDays(1),s.AddDays(1).AddMinutes(30))};
            Assert.False(store.CreateHolds("Sync",times,store.Calendars.First(c=>!c.Writable),[],""));Assert.Equal(count,store.Events.Count);
            Assert.True(store.CreateHolds("Sync",times,calendar,["ana@example.com"],"Room"));Assert.Equal(count+2,store.Events.Count);
            var hold=store.Events.First(e=>Proposal.IdInNotes(e.Notes)!=null);Assert.True(store.ResolveProposal(hold,true));
            Assert.Equal(count+1,store.Events.Count);var confirmed=store.Events.Last();Assert.Equal("Sync",confirmed.Title);Assert.Null(confirmed.Notes);Assert.False(confirmed.IsFree);Assert.Contains("ana@example.com",confirmed.AttendeeEmails);
            Assert.True(store.CreateHolds("Cancel",times,calendar,[],""));hold=store.Events.First(e=>Proposal.IdInNotes(e.Notes)!=null);
            Assert.True(store.ResolveProposal(hold,false));Assert.Equal(count+1,store.Events.Count);return true;
        });
    }
}
