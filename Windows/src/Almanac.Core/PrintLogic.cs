using System.Globalization;
using System.Net;
using System.Text;
namespace Almanac.Core;
public enum PrintLayout {Agenda,Month}
public record PrintPlan(PrintLayout Layout,DateTime Start,DateTime End,string Title)
{
    public static PrintPlan Make(string mode,DateTime selected,IReadOnlyList<DateTime> visibleDays,int listSpan)
    {
        if(mode is "Month" or "Year") {var month=new DateTime(selected.Year,selected.Month,1);return new(PrintLayout.Month,month,month.AddMonths(1),month.ToString("MMMM yyyy",CultureInfo.InvariantCulture));}
        var start=mode=="List"?selected.Date:visibleDays.FirstOrDefault(selected).Date;
        var end=mode=="List"?start.AddDays(Math.Max(1,listSpan)):visibleDays.LastOrDefault(selected).Date.AddDays(1);
        string title=end==start.AddDays(1)?start.ToString("dddd, MMMM d, yyyy",CultureInfo.InvariantCulture):start.ToString("MMM d",CultureInfo.InvariantCulture)+" – "+end.AddDays(-1).ToString("MMM d, yyyy",CultureInfo.InvariantCulture);
        return new(PrintLayout.Agenda,start,end,title);
    }
}
public record PrintBlock(DateTime Day,bool Continued,IReadOnlyList<CalEvent> Events,IReadOnlyList<ReminderItem> Reminders);
public record PrintPage(IReadOnlyList<PrintBlock> Blocks);
public static class PrintPagination
{
    public const int LinesPerPage=46;
    public static IReadOnlyList<PrintPage> Pages(IEnumerable<AgendaDay> days,int linesPerPage=LinesPerPage)
    {
        if(linesPerPage<4)throw new ArgumentOutOfRangeException(nameof(linesPerPage));
        var pages=new List<PrintPage>();var current=new List<PrintBlock>();int used=0;
        void Flush(){if(current.Count>0){pages.Add(new(current.ToArray()));current.Clear();used=0;}}
        foreach(var day in days)
        {
            var items=new Queue<(CalEvent? Event,ReminderItem? Reminder,int Cost)>(day.Events.Select(e=>(Event:(CalEvent?)e,Reminder:(ReminderItem?)null,Cost:string.IsNullOrEmpty(e.Location)?1:2))
                .Concat(day.Reminders.Select(r=>(Event:(CalEvent?)null,Reminder:(ReminderItem?)r,Cost:1))));
            bool continued=false;
            while(items.Count>0)
            {
                if(used+2+Math.Min(items.Peek().Cost,3)>linesPerPage)Flush();
                used+=2;var events=new List<CalEvent>();var reminders=new List<ReminderItem>();
                while(items.TryPeek(out var first) && (used+first.Cost<=linesPerPage || events.Count+reminders.Count==0))
                {
                    if(first.Event is {} e)events.Add(e);if(first.Reminder is {} r)reminders.Add(r);used+=first.Cost;items.Dequeue();
                }
                current.Add(new(day.Day,continued,events,reminders));
                if(items.Count>0){Flush();continued=true;}
            }
        }
        Flush();if(pages.Count==0)pages.Add(new PrintPage([]));return pages;
    }
}
/// <summary>Self-contained, script-free user content. Only the fixed onload handler invokes print.</summary>
public static class PrintHtml
{
    public static string Render(PrintPlan plan,IEnumerable<CalEvent> events,IEnumerable<ReminderItem> reminders,IEnumerable<CalendarInfo> calendars,
        DayOfWeek firstDay=DayOfWeek.Sunday,TimeZoneInfo? zone=null)
    {
        var evs=events.Where(e=>e.Overlaps(CalendarMath.Local(plan.Start,zone),CalendarMath.Local(plan.End,zone))).ToArray();
        var colors=calendars.ToDictionary(c=>c.Id,c=>ThemeColor.TryParse(c.ColorHex,out _)?c.ColorHex[..7]:"#64748B");
        var b=new StringBuilder("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>Almanac — "+E(plan.Title)+"</title><style>");
        b.Append("@page{size:letter "+(plan.Layout==PrintLayout.Month?"landscape":"portrait")+";margin:0.5in}*{box-sizing:border-box}body{background:white;color:black;font:10pt Arial,sans-serif;margin:0}.page{break-after:page}.page:last-child{break-after:auto}h1{font-size:18pt;margin:0 0 10pt;border-bottom:1px solid black;padding-bottom:5pt}h2{font-size:11pt;height:28pt;line-height:14pt;margin:0;padding-top:10pt}.event,.reminder{height:14pt;line-height:14pt;overflow:hidden;white-space:nowrap;text-overflow:ellipsis;break-inside:avoid}.event.location{height:28pt}.bar{display:inline-block;width:3pt;height:10pt;background:var(--color);margin-right:7pt;print-color-adjust:exact;-webkit-print-color-adjust:exact}.time{display:inline-block;width:86pt}.location-text{padding-left:96pt;display:block;color:#444;overflow:hidden;text-overflow:ellipsis}table{border-collapse:collapse;width:100%;table-layout:fixed}th{height:20pt}td{border:1px solid #888;height:70pt;vertical-align:top;padding:3pt;overflow:hidden}.cell-event{font-size:7.5pt;line-height:10pt;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}.outside{color:#777}footer{font-size:8pt;margin-top:8pt}@media screen{body{max-width:11in;margin:24px auto;padding:24px}.page{margin-bottom:30px}}@media print{.print-button{display:none}}");
        b.Append("</style></head><body onload=\"window.print()\"><button class=\"print-button\" onclick=\"window.print()\">Print / Save as PDF</button>");
        if(plan.Layout==PrintLayout.Month)
        {
            b.Append("<section class=\"page\"><h1>"+E(plan.Title)+"</h1><table><thead><tr>");
            for(int i=0;i<7;i++) b.Append("<th>"+CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[((int)firstDay+i)%7]+"</th>");
            b.Append("</tr></thead><tbody>");
            var begin=plan.Start.AddDays(-((7+(int)plan.Start.DayOfWeek-(int)firstDay)%7));
            for(int i=0;i<42;i++)
            {
                var day=begin.AddDays(i);if(i%7==0)b.Append("<tr>");
                b.Append("<td"+(day.Month!=plan.Start.Month?" class=\"outside\"":"")+"><strong>"+day.Day+"</strong>");
                var onDay=evs.Where(e=>e.Overlaps(CalendarMath.Local(day,zone),CalendarMath.Local(day.AddDays(1),zone))).OrderByDescending(e=>e.IsAllDay).ThenBy(e=>e.Start).ToArray();
                int shown=onDay.Length>5?4:Math.Min(5,onDay.Length);
                foreach(var e in onDay.Take(shown))b.Append("<div class=\"cell-event\">"+Bar(e)+E((e.IsAllDay?"":Fmt.Time(e.Start,zone)+" ")+e.Title)+"</div>");
                if(onDay.Length>shown)b.Append("<div class=\"cell-event\">+"+(onDay.Length-shown)+" more</div>");
                b.Append("</td>");if(i%7==6)b.Append("</tr>");
            }
            b.Append("</tbody></table></section>");
        }
        else
        {
            var days=Agenda.Days(evs,reminders,plan.Start,(plan.End-plan.Start).Days,zone);
            var pages=PrintPagination.Pages(days);int number=0;
            foreach(var page in pages)
            {
                b.Append("<section class=\"page\"><h1>"+E(plan.Title)+"</h1>");
                if(page.Blocks.Count==0)b.Append("<p>Nothing scheduled.</p>");
                foreach(var block in page.Blocks)
                {
                    b.Append("<h2>"+E(block.Day.ToString("dddd, MMMM d, yyyy",CultureInfo.InvariantCulture))+(block.Continued?" (continued)":"")+"</h2>");
                    foreach(var e in block.Events)
                    {
                        bool location=!string.IsNullOrEmpty(e.Location);
                        b.Append("<div class=\"event"+(location?" location":"")+"\"><span class=\"time\">"+E(Agenda.TimeLabel(e,block.Day,zone))+"</span>"+Bar(e)+E(e.Title.Length==0?"Untitled":e.Title)+(e.IsAllDay || e.Start < CalendarMath.Local(block.Day.Date,zone)?"":" — "+E(Fmt.Time(e.End,zone))));
                        if(location)b.Append("<span class=\"location-text\">"+E(e.Location!)+"</span>");b.Append("</div>");
                    }
                    foreach(var r in block.Reminders)b.Append("<div class=\"reminder\"><span class=\"time\">"+(r.DueHasTime&&r.Due is {} due?E(Fmt.Time(due,zone)):"")+"</span>□ "+E(r.Title)+"</div>");
                }
                b.Append("<footer>Almanac · Page "+(++number)+" of "+pages.Count+"</footer></section>");
            }
        }
        return b.Append("</body></html>").ToString();
        string Bar(CalEvent e)=>"<span class=\"bar\" style=\"--color:"+colors.GetValueOrDefault(e.CalendarID,"#64748B")+"\"></span>";
    }
    private static string E(string text)=>WebUtility.HtmlEncode(text);
}
