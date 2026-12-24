using System.Text.Json;
using Almanac.Core;
namespace Almanac.Core.Tests;
public sealed class ParserTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
    private static readonly DateTimeOffset DefaultNow = new(2030, 3, 4, 12, 0, 0, TimeSpan.FromHours(-5));
    public sealed class Case
    {
        public string Input { get; set; } = ""; public string? ForcedKind { get; set; } public string Kind { get; set; } = "Event"; public string Title { get; set; } = "";
        public string? Date { get; set; } public int? Hour { get; set; } public int? Minute { get; set; } public int? EndHour { get; set; } public int? EndMinute { get; set; }
        public bool? AllDay { get; set; } public double? DurationMinutes { get; set; } public string? Recurrence { get; set; } public int? AlertMinutes { get; set; }
        public string? CalendarHint { get; set; } public string? Location { get; set; } public string[]? Attendees { get; set; } public string? UrlHost { get; set; }
        public bool? StartNull { get; set; } public string? Now { get; set; } public string? Offset { get; set; }
    }
    public sealed class Fixture
    {
        public string Input { get; set; } = "";
        public string Now { get; set; } = "";
        public string Timezone { get; set; } = "";
        public string? ForcedKind { get; set; }
        public Case Expected { get; set; } = new();
        public override string ToString() => Input;
    }
    public static IEnumerable<object[]> Cases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "parser-cases.json");
        var cases = JsonSerializer.Deserialize<Fixture[]>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        foreach (var c in cases) yield return [c];
    }
    [Theory]
    [MemberData(nameof(Cases))]
    public void FixtureGrammar(Fixture fixture)
    {
        var c=fixture.Expected;
        var zone=TimeZoneInfo.FindSystemTimeZoneById(fixture.Timezone);
        ItemKind? forced = fixture.ForcedKind == null ? null : Enum.Parse<ItemKind>(fixture.ForcedKind);
        var parser = new NaturalLanguageParser(DateTimeOffset.Parse(fixture.Now), zone);
        var p = parser.Parse(fixture.Input, forced);
        var start = p.Start == null ? (DateTime?)null : TimeZoneInfo.ConvertTime(p.Start.Value, zone).DateTime;
        var end = p.End == null ? (DateTime?)null : TimeZoneInfo.ConvertTime(p.End.Value, zone).DateTime;
        Assert.Equal(Enum.Parse<ItemKind>(c.Kind), p.Kind); Assert.Equal(c.Title, p.Title);
        if(p.Kind==ItemKind.Reminder)Assert.Null(p.End);
        if(p.IsAllDay){Assert.False(p.HasTime);Assert.Equal(TimeSpan.Zero,start!.Value.TimeOfDay);Assert.Equal(TimeSpan.Zero,end!.Value.TimeOfDay);}
        if (c.StartNull == true) Assert.Null(p.Start);
        if (c.Date != null) Assert.Equal(DateTime.Parse(c.Date), start!.Value.Date);
        if (c.Hour != null) Assert.Equal(c.Hour, start!.Value.Hour);
        if (c.Minute != null) Assert.Equal(c.Minute, start!.Value.Minute);
        if (c.EndHour != null) Assert.Equal(c.EndHour, end!.Value.Hour);
        if (c.EndMinute != null) Assert.Equal(c.EndMinute, end!.Value.Minute);
        if (c.DurationMinutes != null) Assert.Equal(c.DurationMinutes.Value, (p.End - p.Start)!.Value.TotalMinutes, 5);
        if (c.AllDay != null) Assert.Equal(c.AllDay, p.IsAllDay);
        if (c.Recurrence != null) Assert.Equal(Enum.Parse<Recurrence>(c.Recurrence), p.Recurrence);
        if (c.AlertMinutes != null) Assert.Equal(c.AlertMinutes, p.AlertMinutes);
        if (c.CalendarHint != null) Assert.Equal(c.CalendarHint, p.CalendarHint);
        if (c.Location != null) Assert.Equal(c.Location, p.Location);
        if (c.Attendees != null) Assert.Equal(c.Attendees, p.Attendees);
        if (c.UrlHost != null) Assert.Equal(c.UrlHost, p.Url?.Host);
        if (c.Offset != null) Assert.Equal(TimeSpan.Parse(c.Offset), p.Start!.Value.Offset);
    }
}
