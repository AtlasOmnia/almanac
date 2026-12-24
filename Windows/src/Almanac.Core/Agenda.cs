using System.Globalization;
namespace Almanac.Core;
public record AgendaDay(DateTime Day, IReadOnlyList<CalEvent> Events, IReadOnlyList<ReminderItem> Reminders);
public static class Agenda
{
    public const int DefaultSpan = 30, MaxSpan = 365;
    public static int ClampSpan(int span) => Math.Clamp(span, 1, MaxSpan);
    public static IReadOnlyList<AgendaDay> Days(IEnumerable<CalEvent> events, IEnumerable<ReminderItem> reminders,
        DateTime from, int span, TimeZoneInfo? zone = null)
    {
        var evs = events.ToArray(); var rems = reminders.Where(r => !r.IsCompleted).ToArray();
        var result = new List<AgendaDay>();
        for (int i = 0; i < ClampSpan(span); i++)
        {
            var day = from.Date.AddDays(i);
            var start = CalendarMath.Local(day, zone); var end = CalendarMath.Local(day.AddDays(1), zone);
            var e = evs.Where(e => e.Overlaps(start,end)).OrderByDescending(e=>e.IsAllDay).ThenBy(e=>e.Start).ThenBy(e=>e.Title,StringComparer.Ordinal).ToArray();
            var r = rems.Where(r=>r.Due is {} due && due>=start && due<end).OrderBy(r=>r.Due).ThenBy(r=>r.Title,StringComparer.Ordinal).ToArray();
            if(e.Length+r.Length>0) result.Add(new(day,e,r));
        }
        return result;
    }
    public static string Heading(DateTime day, DateTime now) => (day.Date-now.Date).Days switch
    {
        0=>"Today",1=>"Tomorrow",-1=>"Yesterday",
        _=>day.ToString(day.Year==now.Year?"dddd, MMMM d":"dddd, MMMM d, yyyy",CultureInfo.InvariantCulture)
    };
    public static string TimeLabel(CalEvent e, DateTime day, TimeZoneInfo? zone = null)
    {
        if(e.IsAllDay) return "All day";
        if(e.Start>=CalendarMath.Local(day.Date,zone)) return Fmt.Time(e.Start,zone);
        return e.End<=CalendarMath.Local(day.Date.AddDays(1),zone)?"until "+Fmt.Time(e.End,zone):"All day";
    }
}
