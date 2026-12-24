using Almanac.Core;
using System.Text.Json;
namespace Almanac.Core.Tests;
public class ModelAndDemoTests
{
    [Fact] public void TravelWireValuesMatchMacProtocol()
    {var text=JsonSerializer.Serialize(new TravelSetting{Mode=TravelMode.Automatic,Transport=Transport.Transit},new JsonSerializerOptions(JsonSerializerDefaults.Web));using var d=JsonDocument.Parse(text);Assert.Equal("automatic",d.RootElement.GetProperty("mode").GetString());Assert.Equal("transit",d.RootElement.GetProperty("transport").GetString());Assert.Equal(TravelMode.Automatic,JsonSerializer.Deserialize<TravelSetting>(text,new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Mode);}
    [Fact] public void EventIdUsesSwiftReferenceEpochNotUnixEpoch()
    {var e=new CalEvent{ItemID="a",Start=new DateTimeOffset(2001,1,1,0,0,0,TimeSpan.Zero)};Assert.Equal("a|0.0",e.Id);}
    [Fact] public void DemoMatchesReferenceContentsIncludingOffsiteAndTravelSettings()
    {var tz=TimeZoneInfo.FindSystemTimeZoneById("America/New_York");var p=new DemoProvider(new DateTimeOffset(2030,3,4,12,0,0,TimeSpan.FromHours(-5)),tz);var es=p.GetEvents(new DateTimeOffset(2030,3,1,0,0,0,TimeSpan.Zero),new DateTimeOffset(2030,4,1,0,0,0,TimeSpan.Zero));Assert.Equal(23,es.Count);Assert.Equal(10,es.Count(e=>e.ItemID=="standup"));var offsite=Assert.Single(es.Where(e=>e.ItemID=="offsite"));Assert.Equal(2*86400-1,(offsite.End-offsite.Start).TotalSeconds);Assert.Equal(4,p.GetReminders().Count);Assert.False(p.Calendars.Single(c=>c.Id=="demo-holidays").Writable);Assert.Equal(20,DemoProvider.TravelSettings["lunch-sam@demo"].FixedMinutes);Assert.Equal(45,DemoProvider.TravelSettings["dentist@demo"].FixedMinutes);}
}
