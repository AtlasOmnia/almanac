using System.Text.Json;
using Almanac.Core;
namespace Almanac.Core.Tests;
public class TemplateTests
{
    [Fact] public void EverySharedPayloadAndTimesCase()
    {
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","template-cases.json")));
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach(var c in doc.RootElement.GetProperty("payloads").EnumerateArray())
        {
            var t=EventTemplate.FromPayload(Guid.NewGuid().ToString("D"),c.GetProperty("record").GetRawText());
            var actual=JsonSerializer.SerializeToElement(t.Payload,json);
            foreach(var expected in c.GetProperty("expect").EnumerateObject()) Assert.Equal(expected.Value.GetRawText(),actual.GetProperty(expected.Name).GetRawText());
        }
        var zone=EventTimeZone.Resolve(doc.RootElement.GetProperty("zone").GetString())!;
        var now=DateTimeOffset.Parse(doc.RootElement.GetProperty("now").GetString()!);
        foreach(var c in doc.RootElement.GetProperty("times").EnumerateArray())
        {
            var t=EventTemplate.FromPayload(Guid.NewGuid().ToString("D"),c.GetProperty("template").GetRawText());
            var (start,end)=t.Times(DateTimeOffset.Parse(c.GetProperty("anchor").GetString()!),c.GetProperty("anchorHasTime").GetBoolean(),now,zone);
            Assert.Equal(DateTimeOffset.Parse(c.GetProperty("start").GetString()!),start);Assert.Equal(DateTimeOffset.Parse(c.GetProperty("end").GetString()!),end);
        }
    }
    [Theory] [InlineData("00:00",true)] [InlineData("23:59",true)] [InlineData("9:00",false)] [InlineData("24:00",false)] [InlineData("01:60",false)] [InlineData("-1:00",false)]
    public void ParsesHHmm(string s,bool expected)=>Assert.Equal(expected,EventTemplate.ParseTime(s)!=null);
    [Fact] public void FromEventAndPayloadRoundtripCanonicalNoUnknownKeys()
    {
        var e=new CalEvent {Title="Review",Start=DateTimeOffset.Parse("2026-11-10T17:00Z"),End=DateTimeOffset.Parse("2026-11-10T17:45Z"),TimeZoneID="America/Los_Angeles",Location="Room",AlarmMinutes=[15]};
        var t=EventTemplate.From(e,"Local/Work");Assert.Equal("09:00",t.StartTime);Assert.Equal(45,t.DurationMinutes);
        var data=new AlmanacSyncData {Templates=[t]};var item=AlmanacSyncAdapter.Collect(data)["template:"+t.Id];
        Assert.DoesNotContain("\"id\"",item.Payload);Assert.DoesNotContain("payload",item.Payload);
        var remote=new AlmanacSyncData();var record=new SyncRecord {Id="template:"+t.Id,Type="template",Payload=item.Payload[..^1]+",\"futureField\":true}",UpdatedAt=1,DeviceId="other"};
        Assert.True(AlmanacSyncAdapter.Supports(record));Assert.Equal(item.Payload,AlmanacSyncAdapter.Apply(remote,record));
        Assert.Equal(t.Payload,Assert.Single(remote.Templates).Payload);
        AlmanacSyncAdapter.Apply(remote,record with {Deleted=true,Payload=""});Assert.Empty(remote.Templates);
        Assert.Contains("template",SyncSession.KnownTypes);
    }
}
