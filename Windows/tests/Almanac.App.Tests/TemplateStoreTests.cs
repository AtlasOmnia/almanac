using Almanac.App.ViewModels;
using Almanac.Core;
namespace Almanac.Core.Tests;
public class TemplateStoreTests
{
    [Fact] public void TemplateDraftIsDetachedUntilSaveAndStoreCRUD()
    {
        using var files=new LocalDataStoreTests.Fixture();using var store=files.Create(new HttpClient(),demo:true);
        files.Dispatcher.Invoke(()=>{
            var t=new EventTemplate {Name="Review",Title="Review",StartTime="09:00",TimeZoneID="Asia/Tokyo",CalendarKey="missing"};
            Assert.True(store.SaveTemplate(t));Assert.Single(store.Templates);
            var draft=t.Draft(DateTimeOffset.Parse("2026-11-05T05:00Z"),false,DateTimeOffset.Now,store.Calendars);
            int count=store.Events.Count;var editor=new EventEditorViewModel(store,null,DateTime.Today);editor.ApplyTemplate(draft);
            Assert.Equal(count,store.Events.Count);Assert.Equal(TimeSpan.FromHours(9),editor.StartTime);Assert.Equal("Asia/Tokyo",editor.TimeZoneID);
            Assert.Null(editor.Calendar);Assert.False(editor.TrySave());Assert.Equal(count,store.Events.Count);
            editor.Calendar=editor.Calendars.First(c=>c.Writable);
            Assert.True(editor.TrySave(),editor.Error);Assert.Equal(count+1,store.Events.Count);
            Assert.True(store.SaveTemplate(t with {Name="Renamed"}));Assert.Equal("Renamed",Assert.Single(store.Templates).Name);
            Assert.True(store.DeleteTemplate(t.Id));Assert.Empty(store.Templates);return true;
        });
    }
}
