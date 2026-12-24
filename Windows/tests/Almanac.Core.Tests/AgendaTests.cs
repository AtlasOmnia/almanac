using Almanac.Core;
namespace Almanac.Core.Tests;
public class AgendaTests
{
    [Fact] public void GroupsMultiDaySkipsEmptyAndOrders()
    {
        var day=new DateTime(2026,11,3); var s=CalendarMath.Local(day,TimeZoneInfo.Utc);
        var multi=new CalEvent {Title="Overnight",Start=s.AddHours(22),End=s.AddDays(2).AddHours(2)};
        var all=multi with {Title="All",IsAllDay=true};
        var r=new ReminderItem("r","Due",s.AddDays(1),false,"list","#ffffff");
        var days=Agenda.Days(new[]{multi,all},new[]{r},day,30,TimeZoneInfo.Utc);
        Assert.Equal(3,days.Count); Assert.Equal(all,days[0].Events[0]); Assert.Single(days[1].Reminders);
        Assert.Equal("10:00 PM",Agenda.TimeLabel(multi,day,TimeZoneInfo.Utc));
        Assert.Equal("All day",Agenda.TimeLabel(multi,day.AddDays(1),TimeZoneInfo.Utc));
        Assert.Equal("until 2:00 AM",Agenda.TimeLabel(multi,day.AddDays(2),TimeZoneInfo.Utc));
        Assert.Equal("All day",Agenda.TimeLabel(all,day,TimeZoneInfo.Utc));
        Assert.Empty(Agenda.Days([],new[]{r with {IsCompleted=true}},day,30,TimeZoneInfo.Utc));
    }
    [Fact] public void SpanAndHeadings()
    {
        Assert.Equal(1,Agenda.ClampSpan(-1));Assert.Equal(365,Agenda.ClampSpan(999));
        var d=new DateTime(2026,11,3);
        Assert.Equal("Today",Agenda.Heading(d,d));Assert.Equal("Tomorrow",Agenda.Heading(d.AddDays(1),d));Assert.Equal("Yesterday",Agenda.Heading(d.AddDays(-1),d));
        Assert.Contains("2027",Agenda.Heading(d.AddYears(1),d));Assert.DoesNotContain("2026",Agenda.Heading(d.AddDays(2),d));
    }
}
