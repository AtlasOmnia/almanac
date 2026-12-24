using System.Text.Json;
using Almanac.Core;
namespace Almanac.Core.Tests;
public class Round3EdgeTests
{
    [Fact] public void CaseFoldingListNamesAndSearchBounds()
    {
        Assert.True(new SearchQuery("STRASSE").Matches(new CalEvent {Title="Straße"}));
        Assert.True(new SearchQuery("Σ").Matches(new CalEvent {Title="ς"}));
        var now=DateTimeOffset.Parse("2026-11-03T12:00Z");var (start,end)=SearchWindow.Range(now,TimeZoneInfo.Utc);
        var e=new CalEvent {Title="Match",Start=start.AddMinutes(-1),End=start};
        var r=new ReminderItem("r","Milk",null,false,"list-id","#FFFFFF");
        var list=new CalendarInfo("list-id","Groceries","#FFFFFF","local","Local",true);
        Assert.Single(SearchWindow.Find("groceries",[],new[]{r},new[]{list},now).Reminders);
        Assert.Empty(SearchWindow.Find("match",new[]{e,e with {Start=end,End=end.AddHours(1)}},[],[],now,TimeZoneInfo.Utc).Upcoming);
        Assert.Empty(SearchWindow.Find("match",new[]{e},[],[],now,TimeZoneInfo.Utc).Past);
    }
    [Fact] public void FloatingClockSurvivesSerializationAndViewerZoneChanges()
    {
        var e=new CalEvent {Start=DateTimeOffset.Parse("2026-11-10T14:00Z"),End=DateTimeOffset.Parse("2026-11-10T15:00Z"),FloatingStart=new DateTime(2026,11,10,9,0,0),FloatingEnd=new DateTime(2026,11,10,10,0,0)};
        var copy=JsonSerializer.Deserialize<CalEvent>(JsonSerializer.Serialize(e))!;
        foreach(var id in new[]{"America/New_York","America/Los_Angeles","Asia/Tokyo"})
        {
            var zone=EventTimeZone.Resolve(id)!;var times=copy.InViewerZone(zone);
            Assert.Equal(9,CalendarMath.Wall(times.Start,zone).Hour);Assert.Equal(10,CalendarMath.Wall(times.End,zone).Hour);
        }
        Assert.NotEqual(copy.InViewerZone(EventTimeZone.Resolve("Asia/Tokyo")!).Start,copy.InViewerZone(EventTimeZone.Resolve("America/New_York")!).Start);
    }
    [Fact] public void TemplateIdentityIanaSanitizeAndGapUsesNextValidTime()
    {
        Assert.Throws<InvalidDataException>(()=>new EventTemplate {Id="not-a-uuid"}.Sanitize());
        Assert.Null(new EventTemplate {TimeZoneID="Eastern Standard Time"}.Sanitize().TimeZoneID);
        var zone=EventTimeZone.Resolve("America/New_York")!;
        var t=new EventTemplate {StartTime="02:30",TimeZoneID="America/New_York"};
        var times=t.Times(DateTimeOffset.Parse("2026-03-08T05:00Z"),false,DateTimeOffset.Parse("2026-03-07T15:00Z"));
        Assert.Equal(new TimeSpan(3,0,0),CalendarMath.Wall(times.Start,zone).TimeOfDay);
        Assert.Equal(new TimeSpan(3,30,0),CalendarMath.Wall(EventTimeZone.FromWall(new DateTime(2026,3,8,2,30,0),zone),zone).TimeOfDay);
    }
    [Fact] public void RemoteTemplateUpdateRetainsMenuOrder()
    {
        var first=new EventTemplate {Name="First"};var second=new EventTemplate {Name="Second"};
        var data=new AlmanacSyncData {Templates=[first,second]};
        AlmanacSyncAdapter.Apply(data,new SyncRecord {Id="template:"+first.Id,Type="template",Payload=AlmanacSyncAdapter.Encode(first.Payload with {Name="Renamed"})});
        Assert.Equal(new[]{first.Id,second.Id},data.Templates.Select(t=>t.Id));Assert.Equal("Renamed",data.Templates[0].Name);
    }
}
