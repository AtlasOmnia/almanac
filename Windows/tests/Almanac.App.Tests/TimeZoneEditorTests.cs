using Almanac.App.ViewModels;
using Almanac.Core;
namespace Almanac.Core.Tests;
public class TimeZoneEditorTests
{
    [Fact] public void ChangingZoneKeepsTypedTimesAndPersistsIANA()
    {
        using var files=new LocalDataStoreTests.Fixture();using var store=files.Create(new HttpClient(),demo:true);
        files.Dispatcher.Invoke(()=>{
            var vm=new EventEditorViewModel(store,null,new DateTime(2026,11,10,9,0,0)) {Title="Zone test"};
            vm.TimeZoneID="America/Los_Angeles";
            Assert.Equal(TimeSpan.FromHours(9),vm.StartTime);Assert.True(vm.TrySave(),vm.Error);
            Assert.Equal("America/Los_Angeles",vm.SavedEvent!.TimeZoneID);
            Assert.Equal(DateTimeOffset.Parse("2026-11-10T17:00:00Z"),vm.SavedEvent.Start);
            var edit=new EventEditorViewModel(store,vm.SavedEvent,DateTime.Today);
            Assert.Equal(TimeSpan.FromHours(9),edit.StartTime);Assert.True(edit.TrySave(),edit.Error);
            edit=new EventEditorViewModel(store,edit.SavedEvent,DateTime.Today) {TimeZoneID=null};
            Assert.Equal(TimeSpan.FromHours(9),edit.StartTime);Assert.True(edit.TrySave(),edit.Error);Assert.Null(edit.SavedEvent!.TimeZoneID);
            return true;
        });
    }
}
