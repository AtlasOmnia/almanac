using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class ProviderTests
{
    [Fact]
    public void Ics_subscription_expands_tzid_rrule_and_exdate_and_reads_properties()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "samples", "subscription.ics");
        var provider = new IcsSubscriptionProvider("sub", "Subscription", "feed", "Feed", File.ReadAllText(path));
        var events = provider.GetEvents(DateTimeOffset.Parse("2026-10-25T00:00:00Z"), DateTimeOffset.Parse("2026-11-20T00:00:00Z"));
        var weekly = events.Where(e => e.ExternalID == "weekly@example.test").OrderBy(e => e.Start).ToArray();
        Assert.Equal(3, weekly.Length);
        Assert.Equal("Weekly, planning", weekly[0].Title);
        Assert.Equal("Weekly notes\nbring draft", weekly[0].Notes);
        Assert.Equal("Room 4B", weekly[0].Location);
        Assert.Equal(TimeSpan.FromHours(-7), weekly[0].Start.Offset);
        Assert.Equal(TimeSpan.FromHours(-8), weekly[^1].Start.Offset);
        Assert.DoesNotContain(weekly, e => e.Start.Date == new DateTime(2026, 11, 9));
        Assert.All(weekly, e => { Assert.False(e.Editable); Assert.Equal(Recurrence.Weekly, e.Recurrence); });
        var allDay = events.Single(e => e.ExternalID == "allday@example.test");
        Assert.True(allDay.IsAllDay);
        Assert.Equal(new DateTime(2026, 11, 3), allDay.Start.Date);
        Assert.Single(provider.Calendars);
        Assert.False(provider.Calendars[0].Writable);
    }

    [Fact]
    public void Ics_parser_unfolds_lines_and_handles_utc_nonrecurring_event()
    {
        const string ics = @"BEGIN:VCALENDAR
BEGIN:VEVENT
UID:x
DTSTART:20261101T100000Z
DTEND:20261101T110000Z
SUMMARY:Long
 continuation
END:VEVENT
END:VCALENDAR";
        var provider = new IcsSubscriptionProvider("c", "C", "s", "S", ics);
        var item = Assert.Single(provider.GetEvents(DateTimeOffset.Parse("2026-11-01T00:00:00Z"), DateTimeOffset.Parse("2026-11-02T00:00:00Z")));
        Assert.Equal("Longcontinuation", item.Title);
        Assert.Equal(TimeSpan.Zero, item.Start.Offset);
    }

    [Fact]
    public void Ics_excludes_first_instance_and_expands_ordinal_monthly_byday()
    {
        const string ics = @"BEGIN:VCALENDAR
BEGIN:VEVENT
UID:first
DTSTART;TZID=America/Los_Angeles:20261005T090000
DTEND;TZID=America/Los_Angeles:20261005T100000
RRULE:FREQ=MONTHLY;COUNT=4;BYDAY=1MO
EXDATE;TZID=America/Los_Angeles:20261005T090000
END:VEVENT
END:VCALENDAR";
        var provider = new IcsSubscriptionProvider("c", "C", "s", "S", ics);
        var results = provider.GetEvents(DateTimeOffset.Parse("2026-10-01T00:00:00Z"), DateTimeOffset.Parse("2027-02-01T00:00:00Z"));
        Assert.Equal(new[] { new DateTime(2026, 11, 2), new DateTime(2026, 12, 7), new DateTime(2027, 1, 4) }, results.Select(e => e.Start.Date));
    }

    [Fact]
    public void Ics_unknown_tzid_is_not_silently_treated_as_utc()
    {
        const string ics = @"BEGIN:VCALENDAR
BEGIN:VEVENT
DTSTART;TZID=Not/A_Real_Zone:20261101T100000
END:VEVENT
END:VCALENDAR";
        Assert.Throws<FormatException>(() => new IcsSubscriptionProvider("c", "C", "s", "S", ics));
    }

    [Fact]
    public void Demo_provider_returns_reference_demo_calendars_events_and_reminders()
    {
        var now = new DateTimeOffset(2026, 10, 29, 12, 0, 0, TimeSpan.FromHours(-7));
        var provider = new DemoProvider(now, TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles"));
        Assert.Equal(new[] { "Work", "Personal", "Family", "US Holidays" }, provider.Calendars.Select(c => c.Title));
        Assert.Equal(2, provider.ReminderLists.Count);
        Assert.Contains(provider.GetEvents(now.AddDays(-14), now.AddDays(30)), e => e.Title == "Design review" && e.Attendees.Count == 2);
        Assert.Contains(provider.GetEvents(now.AddDays(-14), now.AddDays(30)), e => e.Title == "Focus time" && e.IsFree);
        Assert.Equal(4, provider.GetReminders().Count);
        Assert.Contains(provider.GetReminders(), r => r.Id == "r4" && r.Due is null);
    }

    [Fact]
    public void OAuth_provider_interfaces_are_explicit_stubs()
    {
        Assert.Throws<NotSupportedException>(() => _ = new GraphCalendarProvider().Calendars);
        Assert.Throws<NotSupportedException>(() => _ = new GoogleCalendarProvider().ReminderLists);
        Assert.Throws<NotSupportedException>(() => new CalDavCalendarProvider().GetEvents(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
    }
}
