using Almanac.Core;
namespace Almanac.Core.Tests;
public class Round3FailureTests
{
    [Fact] public void FailedHoldOrTemplateSaveLeavesNoPartialItems()
    {
        using var f=new LocalDataStoreTests.Fixture();using var store=f.Create(new HttpClient());
        Directory.CreateDirectory(Path.Combine(f.Root,"store.json")); // A directory prevents atomic store replacement.
        f.Dispatcher.Invoke(()=>{
            var s=DateTimeOffset.Parse("2026-11-03T14:00Z");
            var slots=new[]{new FreeSlot(s,s.AddMinutes(30)),new FreeSlot(s.AddDays(1),s.AddDays(1).AddMinutes(30))};
            Assert.False(store.CreateHolds("Rollback",slots,store.Calendars.First(c=>c.Writable),[],""));Assert.Empty(store.Events);Assert.NotNull(store.LastError);
            Assert.False(store.SaveTemplate(new EventTemplate {Name="Rollback",Title="Rollback"}));Assert.Empty(store.Templates);return true;
        });
    }
}
