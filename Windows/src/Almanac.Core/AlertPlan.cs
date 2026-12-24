using System.Security.Cryptography;
using System.Text;

namespace Almanac.Core;

/// <summary>One notification to hand to Windows. Key changes whenever anything the user would see changes.</summary>
public sealed record PlannedAlert(string Key, DateTimeOffset At, string Title, string Detail);

public static class AlertPlan
{
    public const int HorizonDays = 60;
    // Windows accepts 4096 scheduled notifications per app; the nearest ones matter most.
    public const int Maximum = 1000;
    private const int LimitMinutes = 366 * 24 * 60;

    public static IReadOnlyList<PlannedAlert> Make(IEnumerable<CalEvent> events, IEnumerable<ReminderItem> reminders, DateTimeOffset now)
    {
        var horizon = now.AddDays(HorizonDays);
        var alerts = new List<PlannedAlert>();
        foreach (var stored in events)
        {
            var minutes = stored.AlarmMinutes.Where(m => Math.Abs((long)m) <= LimitMinutes).Distinct().ToArray();
            if (minutes.Length == 0 || stored.IsMacEvent) continue;
            // An alert can fire long before its event, or after it when negative.
            var from = now.AddMinutes(Math.Min(0, minutes.Min())) - (stored.End - stored.Start);
            var to = horizon.AddMinutes(Math.Max(0, minutes.Max())).AddMinutes(1);
            foreach (var item in LocalRecurrence.IsSeries(stored) ? LocalRecurrence.Between(stored, from, to) : [stored])
                foreach (var before in minutes)
                    Add(item.Id + "|" + before, item.Start.AddMinutes(-before), item.Title, Describe(item));
        }
        foreach (var reminder in reminders.Where(r => r is { IsCompleted: false, DueHasTime: true, IsMacReminder: false }))
            if (reminder.Due is { } due) Add("reminder|" + reminder.Id, due, reminder.Title, "Reminder · " + Fmt.Day(due) + " " + Fmt.Time(due));
        return alerts.OrderBy(a => a.At).ThenBy(a => a.Key, StringComparer.Ordinal).Take(Maximum).ToArray();

        void Add(string id, DateTimeOffset at, string title, string detail)
        {
            if (at <= now || at > horizon) return;
            title = string.IsNullOrWhiteSpace(title) ? "Untitled event" : title.Trim();
            var content = string.Join('\n', id, at.UtcTicks, title, detail);
            alerts.Add(new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..32], at, title, detail));
        }
    }

    private static string Describe(CalEvent item) =>
        (item.IsAllDay ? Fmt.Day(item.Start) + " · All day" : Fmt.Range(item.Start, item.End, false)) +
        (string.IsNullOrWhiteSpace(item.Location) ? "" : "\n" + item.Location.Trim());
}
