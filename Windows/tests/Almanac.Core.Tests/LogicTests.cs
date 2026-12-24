using Almanac.Core;
using System.Text;
namespace Almanac.Core.Tests;

// One named test for every LogicTests / Phase1LogicTests test in the Swift reference.
public class LogicTests
{
    static readonly TimeZoneInfo Zone=TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    static DateTimeOffset D(int y,int m,int d,int h=0,int min=0)=>CalendarMath.Local(new DateTime(y,m,d,h,min,0),Zone);
    static CalEvent Ev(string id,DateTimeOffset s,DateTimeOffset e,string? loc=null)=>new(){ItemID=id,Title=id,Start=s,End=e,Location=loc,CalendarID="c"};
    [Fact] public void FreeSlots()
    {
        var slots=Availability.FreeSlots([new(D(2030,3,4,10),D(2030,3,4,11)),new(D(2030,3,4,13),D(2030,3,4,14,30)),new(D(2030,3,4,16,50),D(2030,3,4,17))],[D(2030,3,4)],9,17,30,D(2030,3,4),Zone);
        Assert.Equal(new[]{new FreeSlot(D(2030,3,4,9),D(2030,3,4,10)),new(D(2030,3,4,11),D(2030,3,4,13)),new(D(2030,3,4,14,30),D(2030,3,4,16,50))},slots);
    }
    [Fact] public void FreeSlotsStartAfterNowRoundedToQuarter()=>Assert.Equal(D(2030,3,4,10,15),Availability.FreeSlots([],[D(2030,3,4)],9,17,30,D(2030,3,4,10,7),Zone)[0].Start);
    [Fact] public void OverlapLayout()=>Assert.Equal(new[]{new LayoutSlot(0,2),new(1,2),new(0,2),new(0,1)},EventLayout.Columns([(0,60),(30,90),(60,120),(200,260)]));
    [Fact] public void ConferencingDetection()
    {
        Assert.Equal("Zoom",Conferencing.Detect([null,"Join: https://us02web.zoom.us/j/123456?pwd=abc"])?.Service);
        Assert.Equal("Microsoft Teams",Conferencing.Detect(["https://teams.microsoft.com/l/meetup-join/xyz"])?.Service);
        Assert.Equal("Google Meet",Conferencing.Detect(["meet.google.com/abc-defg-hij"])?.Service);
        Assert.Null(Conferencing.Detect(["https://example.com/zoom.us"]));
    }
    [Fact] public void MonthGridIs42Days(){var grid=CalendarMath.MonthGrid(D(2030,3,4),Zone);Assert.Equal(42,grid.Length);Assert.Equal(DayOfWeek.Sunday,CalendarMath.Wall(grid[0],Zone).DayOfWeek);}
    [Fact] public void SnapToQuarterHour(){Assert.Equal(0,DragMath.SnappedMinutes(7));Assert.Equal(15,DragMath.SnappedMinutes(8));Assert.Equal(-30,DragMath.SnappedMinutes(-23));Assert.Equal(90,DragMath.SnappedMinutes(97));}
    [Fact] public void MoveKeepsDuration(){var(s,e)=DragMath.Moved(D(2030,3,4,10),D(2030,3,4,11,30),45,2,Zone);Assert.Equal(D(2030,3,6,10,45),s);Assert.Equal(D(2030,3,6,12,15),e);}
    [Fact] public void MoveAcrossDSTKeepsWallClock(){var(s,_)=DragMath.Moved(D(2030,3,9,9),D(2030,3,9,10),0,1,Zone);Assert.Equal(9,CalendarMath.Wall(s,Zone).Hour);}
    [Fact] public void ResizeHasMinimum(){var s=D(2030,3,4,10);Assert.Equal(s.AddMinutes(15),DragMath.Resized(s,s.AddHours(1),-90));Assert.Equal(s.AddMinutes(90),DragMath.Resized(s,s.AddHours(1),30));}
    [Fact] public void MoveToDayKeepsTime(){var(s,e)=DragMath.MovedToDay(D(2030,3,4,14,15),D(2030,3,4,15),D(2030,3,20),Zone);Assert.Equal(D(2030,3,20,14,15),s);Assert.Equal(D(2030,3,20,15),e);}
    [Fact] public void VirtualLocationsSkipTravel()
    {Assert.False(TravelPlanner.NeedsTravel(Ev("a",D(2030,1,1,9),D(2030,1,1,10),"Zoom")));Assert.False(TravelPlanner.NeedsTravel(Ev("b",D(2030,1,1,9),D(2030,1,1,10),"https://meet.google.com/x")));Assert.False(TravelPlanner.NeedsTravel(Ev("c",D(2030,1,1,9),D(2030,1,1,10))));Assert.True(TravelPlanner.NeedsTravel(Ev("d",D(2030,1,1,9),D(2030,1,1,10),"Nobu Palo Alto")));}
    [Fact] public void OriginIsPreviousLocationOrHome()
    {var m=Ev("m",D(2030,1,1,9),D(2030,1,1,11),"Office");var l=Ev("l",D(2030,1,1,12),D(2030,1,1,13),"Cafe");var e=Ev("e",D(2030,1,1,19),D(2030,1,1,20),"Theater");CalEvent[] day=[m,l,e];Assert.Equal("Home St",TravelPlanner.Origin(m,day,"Home St"));Assert.Equal("Office",TravelPlanner.Origin(l,day,"Home St"));Assert.Equal("Home St",TravelPlanner.Origin(e,day,"Home St"));Assert.Null(TravelPlanner.Origin(m,day,""));}
    [Fact] public void LeaveBy()=>Assert.Equal(D(2030,1,1,12,5),TravelPlanner.LeaveBy(Ev("x",D(2030,1,1,12,30),D(2030,1,1,13),"Cafe"),25));
    [Fact] public void InvitationContents()
    {
        var ics=ICS.Invitation("abc@x","Lunch, then walk; ok",D(2030,3,4,12),D(2030,3,4,13),false,"Joe's","Line 1\nLine 2",null,"Alex","me@example.com",["sam@example.com","not-an-email"],D(2030,3,1),Zone);
        Assert.StartsWith("BEGIN:VCALENDAR\r\n",ics);Assert.Contains("METHOD:REQUEST\r\n",ics);Assert.Contains("DTSTART:20300304T170000Z\r\n",ics);Assert.Contains("SUMMARY:Lunch\\, then walk\\; ok\r\n",ics);Assert.Contains("DESCRIPTION:Line 1\\nLine 2\r\n",ics);Assert.Contains("ORGANIZER;CN=\"Alex\":mailto:me@example.com",ics);Assert.Contains("ATTENDEE;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:sam@example.com",ics.Replace("\r\n ",""));Assert.DoesNotContain("not-an-email",ics);Assert.EndsWith("END:VCALENDAR\r\n",ics);
    }
    [Fact] public void AllDayInvitationUsesExclusiveEndDate(){var ics=ICS.Invitation("d@x","Offsite",D(2030,3,4),D(2030,3,6).AddSeconds(-1),true,timeZone:Zone);Assert.Contains("DTSTART;VALUE=DATE:20300304",ics);Assert.Contains("DTEND;VALUE=DATE:20300306",ics);}
    [Fact] public void LineFolding(){foreach(var line in ICS.Fold("DESCRIPTION:"+new string('é',60)).Split("\r\n"))Assert.True(Encoding.UTF8.GetByteCount(line)<=75);}
    [Fact] public void ModelsHaveCrossDeviceIdentity(){Assert.Equal("Account/Work",new CalendarInfo("local","Work","#fff","src","Account",true).StableKey);var ev=Ev("id",D(2030,1,1),D(2030,1,2));Assert.StartsWith("id|",ev.Id);Assert.Equal("id",ev.SyncKey);ev.ExternalID="uid";Assert.Equal("uid",ev.SyncKey);}
    [Fact] public void ZeroLengthOverlapMatchesSwift(){var e=Ev("x",D(2030,1,1,10),D(2030,1,1,10));Assert.True(e.Overlaps(e.Start,e.Start.AddHours(1)));Assert.False(e.Overlaps(e.Start.AddHours(-1),e.Start));}
    [Fact] public void FormattingAndEmptyAvailability(){Assert.Equal("No free time in this range.",Availability.Format([],Zone));Assert.Contains("All day",Fmt.Range(D(2030,3,4),D(2030,3,5),true,Zone));Assert.Equal("12:00 PM",Fmt.Time(D(2030,3,4,12),Zone));}
}
