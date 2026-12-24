using Almanac.App;
using Almanac.App.ViewModels;
using Almanac.Core;
namespace Almanac.App.Tests;
public class ListAndSearchTests
{
    [Fact] public void ListPagingResetAndSearchVisibility()
    {
        using var files=new Almanac.Core.Tests.LocalDataStoreTests.Fixture();
        using var store=files.Create(new HttpClient(),demo:true);
        files.Dispatcher.Invoke(() => {
        using var vm=new MainViewModel(store);
        vm.Mode="List";vm.SelectDate(new DateTime(2026,11,3));vm.ExtendList();Assert.Equal(60,vm.ListSpan);
        for(int i=0;i<20;i++) vm.ExtendList();Assert.Equal(365,vm.ListSpan);
        vm.NextCommand.Execute(null);Assert.Equal(new DateTime(2026,12,3),vm.SelectedDate);Assert.Equal(30,vm.ListSpan);
        vm.PreviousCommand.Execute(null);Assert.Equal(new DateTime(2026,11,3),vm.SelectedDate);
        vm.SearchText="no-such-event";Assert.Empty(vm.SearchResults.Upcoming);Assert.Empty(vm.SearchResults.Past);
        vm.ShowCalendarReminders=false;Assert.All(vm.AgendaDays,d=>Assert.Empty(d.Reminders));
        return true; });
    }
}
