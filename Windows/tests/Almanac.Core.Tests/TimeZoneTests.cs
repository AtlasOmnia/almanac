using System.Text.Json;
using Almanac.Core;
namespace Almanac.Core.Tests;
public class TimeZoneTests
{
    [Fact] public void EverySharedZoneCase()
    {
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","timezone-cases.json")));
        foreach(var c in doc.RootElement.GetProperty("keepWallClock").EnumerateArray())
            Assert.Equal(DateTimeOffset.Parse(c.GetProperty("expect").GetString()!),EventTimeZone.KeepWallClock(DateTimeOffset.Parse(c.GetProperty("utc").GetString()!),EventTimeZone.Resolve(c.GetProperty("from").GetString())!,EventTimeZone.Resolve(c.GetProperty("to").GetString())!));
        foreach(var c in doc.RootElement.GetProperty("needsLabel").EnumerateArray())
            Assert.Equal(c.GetProperty("expect").GetBoolean(),EventTimeZone.NeedsLabel(c.GetProperty("event").GetString(),EventTimeZone.Resolve(c.GetProperty("viewer").GetString())!,DateTimeOffset.Parse(c.GetProperty("utc").GetString()!)));
    }
    [Fact] public void CommonZonesCityOffsetsAndReadOnlyTZID()
    {
        Assert.Equal(39,EventTimeZone.Common.Count);
        Assert.All(EventTimeZone.Common,c=>Assert.NotNull(EventTimeZone.Resolve(c.Id)));
        Assert.Equal("Mumbai / Delhi",EventTimeZone.City("Asia/Kolkata"));
        Assert.Equal("Kathmandu",EventTimeZone.City("Asia/Kathmandu"));
        Assert.Equal("UTC+5:30",EventTimeZone.OffsetLabel(EventTimeZone.Resolve("Asia/Kolkata")!,DateTimeOffset.UtcNow));
        var p=new IcsSubscriptionProvider("ics","Test","src","Source","BEGIN:VEVENT\nUID:zone\nDTSTART;TZID=Asia/Tokyo:20261110T090000\nDTEND;TZID=Asia/Tokyo:20261110T100000\nSUMMARY:Zone\nEND:VEVENT");
        var e=Assert.Single(p.GetEvents(DateTimeOffset.Parse("2026-11-09T00:00Z"),DateTimeOffset.Parse("2026-11-11T00:00Z")));
        Assert.Equal("Asia/Tokyo",e.TimeZoneID);Assert.False(e.Editable);
        Assert.Empty(EventTimeZone.OwnTime(e with {IsAllDay=true}));
    }
}
