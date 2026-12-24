using Almanac.Core;
namespace Almanac.Core.Tests;
public class PrintTests
{
    private static readonly DateTime Day=new(2026,11,3);
    private static CalEvent Ev(int i,int d=0,bool location=false)=>new(){ItemID=i.ToString(),Title="Event "+i,Start=CalendarMath.Local(Day.AddDays(d).AddHours(6).AddMinutes(i)),End=CalendarMath.Local(Day.AddDays(d).AddHours(6).AddMinutes(i+1)),Location=location?"Room":null};
    [Theory] [InlineData("Day")] [InlineData("Week")] [InlineData("Days")] [InlineData("List")] [InlineData("Month")] [InlineData("Year")]
    public void PlanPerMode(string mode)
    {
        var visible=mode=="Day"?new[]{Day}:Enumerable.Range(0,7).Select(i=>Day.AddDays(i)).ToArray();
        var p=PrintPlan.Make(mode,Day,visible,60);
        if(mode is "Month" or "Year") {Assert.Equal(PrintLayout.Month,p.Layout);Assert.Equal(new DateTime(2026,11,1),p.Start);Assert.Equal(new DateTime(2026,12,1),p.End);}
        else {Assert.Equal(PrintLayout.Agenda,p.Layout);Assert.Equal(Day,p.Start);Assert.Equal(Day.AddDays(mode=="List"?60:visible.Length),p.End);}
    }
    [Fact] public void EmptyAndShortRangeOnePage()
    {
        Assert.Single(PrintPagination.Pages([]));
        var days=Agenda.Days(new[]{Ev(0),Ev(1,1,true)},[],Day,7);var p=Assert.Single(PrintPagination.Pages(days));Assert.Equal(2,p.Blocks.Count);
    }
    [Fact] public void LongDayContinuesNoLostOrDuplicateEventsOrReminders()
    {
        var events=Enumerable.Range(0,60).Select(i=>Ev(i,0,i%3==0)).ToArray();
        var reminders=Enumerable.Range(0,10).Select(i=>new ReminderItem("r"+i,"Reminder",CalendarMath.Local(Day),false,"list","#FFFFFF")).ToArray();
        var pages=PrintPagination.Pages(Agenda.Days(events,reminders,Day,1));
        Assert.True(pages.Count>1);Assert.False(pages[0].Blocks[0].Continued);Assert.True(pages[1].Blocks[0].Continued);
        Assert.Equal(events.Select(e=>e.ItemID).OrderBy(s=>s),pages.SelectMany(p=>p.Blocks).SelectMany(b=>b.Events).Select(e=>e.ItemID).OrderBy(s=>s));
        Assert.Equal(10,pages.SelectMany(p=>p.Blocks).SelectMany(b=>b.Reminders).Count());
        Assert.All(pages,p=>Assert.True(p.Blocks.Sum(b=>2+b.Events.Sum(e=>string.IsNullOrEmpty(e.Location)?1:2)+b.Reminders.Count)<=46));
    }
    [Theory] [InlineData(40,1)] [InlineData(42,2)]
    public void DayStartRule(int count,int expectedPages)
    {
        var days=Agenda.Days(Enumerable.Range(0,count).Select(i=>Ev(i)).Append(Ev(500,1)),[],Day,2);
        var pages=PrintPagination.Pages(days);Assert.Equal(expectedPages,pages.Count);Assert.False(pages[^1].Blocks[^1].Continued);
    }
    [Fact] public void RealHtmlArtifactEscapesUntrustedTextAndShowsMonthOverflow()
    {
        var events=Enumerable.Range(0,8).Select(i=>Ev(i) with {Title="Unique-"+i+" <script>alert(1)</script>"}).ToArray();
        var plan=PrintPlan.Make("Day",Day,new[]{Day},30);
        var html=PrintHtml.Render(plan,events,[],[]);
        Assert.Contains("window.print()",html);Assert.Contains("size:letter portrait",html);Assert.DoesNotContain("<script>",html);Assert.Contains("&lt;script&gt;",html);
        foreach(var e in events)Assert.Equal(1,html.Split("Unique-"+e.ItemID+" ").Length-1);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"round3-print-agenda.html"),html);
        html=PrintHtml.Render(PrintPlan.Make("Month",Day,[],30),events,[],[]);
        Assert.Contains("size:letter landscape",html);Assert.Contains("+4 more",html);Assert.Equal(42,html.Split("<td").Length-1);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"round3-print-month.html"),html);
    }
}
