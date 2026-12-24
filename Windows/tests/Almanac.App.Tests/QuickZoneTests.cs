using Almanac.App.ViewModels;
using Almanac.Core;
namespace Almanac.Core.Tests;
public class QuickZoneTests
{
    [Fact] public void QuickAddUsesSelectedZoneAndFloatingWallComponents()
    {
        using var f=new LocalDataStoreTests.Fixture();using var store=f.Create(new HttpClient(),demo:true);
        f.Dispatcher.Invoke(()=>{
            using var vm=new MainViewModel(store);vm.QuickZone=vm.QuickZoneChoices.First(c=>c.Id=="Asia/Tokyo");
            vm.QuickText="Zone probe November 10 2026 at 9am for 30 minutes";Assert.Contains("Tokyo",vm.Preview);vm.AddQuickCommand.Execute(null);
            var e=store.Events.Last();Assert.Equal("Asia/Tokyo",e.TimeZoneID);Assert.Equal(9,CalendarMath.Wall(e.Start,EventTimeZone.Resolve("Asia/Tokyo")).Hour);
            vm.QuickZone=vm.QuickZoneChoices.First(c=>c.Id is null);vm.QuickText="Floating probe November 10 2026 at 9am for 30 minutes";vm.AddQuickCommand.Execute(null);
            e=store.Events.Last();Assert.Null(e.TimeZoneID);Assert.Equal(9,e.FloatingStart!.Value.Hour);Assert.Equal(9,CalendarMath.Wall(e.InViewerZone(EventTimeZone.Resolve("Asia/Tokyo")!).Start,EventTimeZone.Resolve("Asia/Tokyo")).Hour);
            return true;
        });
    }
}
