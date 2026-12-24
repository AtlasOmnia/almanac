using Almanac.Core;
using System.Net;
namespace Almanac.Core.Tests;
public class SubscriptionEdgeTests
{
    static readonly TimeZoneInfo Eastern=TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    static DateTimeOffset D(int y,int m,int d,int h=0)=>CalendarMath.Local(new DateTime(y,m,d,h,0,0),Eastern);
    static IcsSubscriptionProvider P(string lines)=>new("sub","Test","s","Subscribed","BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:test\r\nSUMMARY:Test\r\n"+lines+"\r\nEND:VEVENT\r\nEND:VCALENDAR",Eastern);
    [Fact] public void UtcRecurrencesStayUtcEvenWhenDefaultZoneIsEastern()
    {var p=P("DTSTART:20300309T140000Z\r\nDTEND:20300309T150000Z\r\nRRULE:FREQ=DAILY;COUNT=3");var es=p.GetEvents(D(2030,3,9),D(2030,3,13));Assert.Equal(3,es.Count);Assert.All(es,e=>Assert.Equal(14,e.Start.UtcDateTime.Hour));}
    [Fact] public void FloatingRecurrencesKeepWallClockAcrossDst()
    {var p=P("DTSTART:20300309T090000\r\nDTEND:20300309T100000\r\nRRULE:FREQ=DAILY;COUNT=3");var es=p.GetEvents(D(2030,3,8),D(2030,3,14));Assert.Equal(3,es.Count);var starts=es.Select(e=>e.InViewerZone(Eastern).Start).ToArray();Assert.All(starts,s=>Assert.Equal(9,CalendarMath.Wall(s,Eastern).Hour));Assert.Equal(23,(starts[1]-starts[0]).TotalHours);}
    [Fact] public void UndatedEndAllDayIsOneLocalDayAndRecurrencesStayMidnight()
    {var p=P("DTSTART;VALUE=DATE:20300309\r\nRRULE:FREQ=DAILY;COUNT=3");var es=p.GetEvents(D(2030,3,9),D(2030,3,13));Assert.Equal(3,es.Count);Assert.All(es,e=>Assert.Equal(0,CalendarMath.Wall(e.End,Eastern).Hour));Assert.Equal(23,(es[1].End-es[1].Start).TotalHours);}
    [Fact] public void FirstInstanceExdateStillCountsTowardCount()
    {var p=P("DTSTART;TZID=America/New_York:20300304T090000\r\nDTEND;TZID=America/New_York:20300304T100000\r\nRRULE:FREQ=DAILY;COUNT=2\r\nEXDATE;TZID=America/New_York:20300304T090000");Assert.Equal(D(2030,3,5,9),Assert.Single(p.GetEvents(D(2030,3,1),D(2030,3,10))).Start);}
    [Fact] public void UnboundedRuleExpandsForQueryWithoutTenThousandOccurrenceTruncation()
    {var p=P("DTSTART:20000101T090000Z\r\nDTEND:20000101T100000Z\r\nRRULE:FREQ=DAILY");Assert.Equal(31,p.GetEvents(new DateTimeOffset(2040,1,1,0,0,0,TimeSpan.Zero),new DateTimeOffset(2040,2,1,0,0,0,TimeSpan.Zero)).Count);}
    [Fact] public void YearlyOrdinalBydayIsRelativeToYear()
    {var p=P("DTSTART:20300107T090000Z\r\nDTEND:20300107T100000Z\r\nRRULE:FREQ=YEARLY;BYDAY=1MO;COUNT=3");var es=p.GetEvents(D(2030,1,1),D(2033,1,1));Assert.Equal(new[]{7,6,5},es.Select(e=>e.Start.Day));Assert.Equal(new[]{2030,2031,2032},es.Select(e=>e.Start.Year));}
    [Fact] public void WeeklyIntervalUsesMondayWeekBoundary()
    {var p=P("DTSTART:20300306T090000Z\r\nDTEND:20300306T100000Z\r\nRRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE;COUNT=4");var es=p.GetEvents(D(2030,3,1),D(2030,4,10));Assert.Equal(new[]{6,18,20,1},es.Select(e=>e.Start.Day));}
    [Fact] public void UntilIsInclusive()
    {var p=P("DTSTART:20300304T090000Z\r\nDTEND:20300304T100000Z\r\nRRULE:FREQ=DAILY;UNTIL=20300306T090000Z");Assert.Equal(3,p.GetEvents(D(2030,3,1),D(2030,3,10)).Count);}
    sealed class Handler:HttpMessageHandler
    {public Uri? Seen;protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken c){Seen=r.RequestUri;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:web\nDTSTART;VALUE=DATE:20300304\nSUMMARY:Web\nEND:VEVENT\nEND:VCALENDAR")});}}
    [Fact] public async Task FetchConvertsWebcalToHttpsUsingFakeHandler()
    {var handler=new Handler();using var http=new HttpClient(handler);var p=await IcsSubscriptionProvider.FetchAsync("sub","Web","s","Subscribed",new Uri("webcal://calendar.invalid/feed.ics"),http,Eastern);Assert.Equal("https://calendar.invalid/feed.ics",handler.Seen!.AbsoluteUri);Assert.False(p.Calendars[0].Writable);Assert.Equal("Web",Assert.Single(p.GetEvents(D(2030,3,4),D(2030,3,5))).Title);}
}
