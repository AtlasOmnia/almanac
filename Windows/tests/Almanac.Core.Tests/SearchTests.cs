using System.Text.Json;
using Almanac.Core;
namespace Almanac.Core.Tests;
public class SearchTests
{
    [Fact] public void EverySharedSearchCase()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","search-cases.json")));
        var events = doc.RootElement.GetProperty("events").EnumerateObject().Select(p => (p.Name,
            Event: new CalEvent { Title=p.Value.GetProperty("title").GetString()!, Location=p.Value.GetProperty("location").GetString(), Notes=p.Value.GetProperty("notes").GetString(), Attendees=p.Value.GetProperty("attendees").EnumerateArray().Select(a=>a.GetString()!).ToList() }, Calendar:p.Value.GetProperty("calendar").GetString()!)).ToArray();
        foreach(var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var q=new SearchQuery(c.GetProperty("query").GetString()!);
            Assert.Equal(c.GetProperty("matches").EnumerateArray().Select(x=>x.GetString()).OrderBy(x=>x), events.Where(e=>q.Matches(e.Event,e.Calendar)).Select(e=>e.Name).OrderBy(x=>x));
        }
    }
    [Fact] public void ParsingWidthEmailAndEmpty()
    {
        Assert.Equal(new[]{"one","two words","three","four"},new SearchQuery("""one "two words" "three four""").Terms);
        Assert.True(new SearchQuery("cafe").Matches(new CalEvent {Title="Ｃａｆé"}));
        Assert.True(new SearchQuery("example.com").Matches(new CalEvent {AttendeeEmails=["a@example.com"]}));
        Assert.False(new SearchQuery("").Matches(new CalEvent()));
    }
    [Fact] public void WindowOrderingAndLimits()
    {
        var now=DateTimeOffset.Parse("2026-11-03T12:00:00Z");
        var range=SearchWindow.Range(now,TimeZoneInfo.Utc);
        Assert.Equal(now.Date.AddDays(-365),range.Start.Date); Assert.Equal(now.Date.AddDays(730),range.End.Date);
        var past=new CalEvent {Title="match",Start=now.AddHours(-2),End=now};
        var future=new CalEvent {Title="match",Start=now.AddHours(1),End=now.AddHours(2)};
        Assert.Equal(new[]{future,past},SearchWindow.Order(new[]{past,future},now));
        var result=SearchWindow.Find("match",Enumerable.Range(0,400).Select(i=>future with {ItemID=i.ToString()}),[],[],now);
        Assert.Equal(300,result.Upcoming.Count); Assert.Empty(result.Past);
    }
}
