using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class MacCalendarClientTests
{
    private const string Start = "2026-11-01T01:30:00.125-04:00";
    private const string End = "2026-11-01T01:45:00.250-05:00";
    private static readonly MacCalendarEventReference Reference = new("event-1", Start);
    private static readonly MacCalendarExpect Expect = new("Review café", Start, End);
    private static readonly MacCalendarFields AllFields = new()
    {
        Title = "New", Start = "2026-11-02T09:00:00-05:00", End = "2026-11-02T10:00:00-05:00",
        DurationMinutes = 60, AllDay = false, Location = "Desk", Notes = "Line 1\nLine 2", Url = "https://example.invalid/agenda",
        Calendar = "Home", AlertMinutes = 10, Recurrence = "weekly", TimeZone = "America/New_York"
    };
    private const string FullFieldsJson = """
        {"title":"New","start":"2026-11-02T09:00:00-05:00","end":"2026-11-02T10:00:00-05:00","durationMinutes":60,"allDay":false,"location":"Desk","notes":"Line 1\nLine 2","url":"https://example.invalid/agenda","calendar":"Home","alertMinutes":10,"recurrence":"weekly","timeZone":"America/New_York"}
        """;
    private const string ReferenceJson = """{"id":"event-1","occurrence":"2026-11-01T01:30:00.125-04:00"}""";
    private const string ExpectJson = """{"title":"Review café","start":"2026-11-01T01:30:00.125-04:00","end":"2026-11-01T01:45:00.250-05:00"}""";

    // These are the thirteen (not fourteen) operations allowed by CalendarGateway.swift.
    [Theory]
    [InlineData("status")]
    [InlineData("calendars")]
    [InlineData("find")]
    [InlineData("get")]
    [InlineData("search")]
    [InlineData("reminders")]
    [InlineData("templates")]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("delete")]
    [InlineData("complete_reminder")]
    [InlineData("apply_template")]
    [InlineData("find_time")]
    public async Task Every_operation_sends_exact_gateway_JSON_and_reads_its_real_response_shape(string operation)
    {
        var expected = operation switch
        {
            "status" => """{"op":"status"}""",
            "calendars" => """{"op":"calendars"}""",
            "find" => """{"op":"find","start":"2026-10-31","end":"2026-11-02","query":"review","calendar":"Work","limit":2000}""",
            "get" => "{\"op\":\"get\",\"event\":" + ReferenceJson + "}",
            "search" => """{"op":"search","query":"café \"exact phrase\"","limit":300}""",
            "reminders" => """{"op":"reminders","query":"call","limit":200}""",
            "templates" => """{"op":"templates"}""",
            "create" => "{\"op\":\"create\",\"fields\":" + FullFieldsJson + "}",
            "update" => "{\"op\":\"update\",\"event\":" + ReferenceJson + ",\"fields\":{\"title\":\"Moved\",\"start\":\"2026-11-02T09:00:00-05:00\"},\"scope\":\"future\",\"expect\":" + ExpectJson + "}",
            "delete" => "{\"op\":\"delete\",\"event\":" + ReferenceJson + ",\"scope\":\"future\",\"expect\":" + ExpectJson + "}",
            "complete_reminder" => """{"op":"complete_reminder","id":"r1","expectTitle":"Call Pat"}""",
            "apply_template" => """{"op":"apply_template","template":"Focus","fields":{"start":"2026-11-02"}}""",
            "find_time" => """{"op":"find_time","durationMinutes":30,"start":"2026-11-02","days":5,"includeWeekends":false,"startHour":9,"endHour":17,"limit":4,"title":"Meet","others":[{"who":"Pat","busy":[{"start":"2026-11-02T10:00:00Z","end":"2026-11-02T11:00:00Z"}]}]}""",
            _ => throw new InvalidOperationException(operation)
        };
        using var handler = new FakeHandler(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://mac.invalid/v1/calendar", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer test-pair-token", request.Headers.Authorization?.ToString());
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            Assert.Equal("utf-8", request.Content.Headers.ContentType.CharSet);
            Assert.True(token.CanBeCanceled);
            AssertJson(expected, await request.Content.ReadAsStringAsync(token));
            return Json(200, Fixture(operation));
        });
        using var http = new HttpClient(handler);
        var client = new MacCalendarClient(http, new Uri("https://mac.invalid/ignored/base"), "test-pair-token");
        Assert.Equal(TimeSpan.FromSeconds(35), http.Timeout);
        Assert.Equal(http.Timeout, MacCalendarClient.RequestTimeout);
        MacCalendarResponse response = operation switch
        {
            "status" => await client.StatusAsync(),
            "calendars" => await client.CalendarsAsync(),
            "find" => await client.FindAsync(new() { Start = "2026-10-31", End = "2026-11-02", Query = "review", Calendar = "Work", Limit = 2000 }),
            "get" => await client.GetAsync(Reference),
            "search" => await client.SearchAsync("café \"exact phrase\"", 300),
            "reminders" => await client.RemindersAsync("call", 200),
            "templates" => await client.TemplatesAsync(),
            "create" => await client.CreateAsync(AllFields),
            "update" => await client.UpdateAsync(Reference, new() { Title = "Moved", Start = "2026-11-02T09:00:00-05:00" }, Expect, MacCalendarScope.Future),
            "delete" => await client.DeleteAsync(Reference, Expect, MacCalendarScope.Future),
            "complete_reminder" => await client.CompleteReminderAsync("r1", "Call Pat"),
            "apply_template" => await client.ApplyTemplateAsync("Focus", "2026-11-02"),
            "find_time" => await client.FindTimeAsync(new() { DurationMinutes = 30, Start = "2026-11-02", Days = 5, IncludeWeekends = false,
                StartHour = 9, EndHour = 17, Limit = 4, Title = "Meet", Others = [new("Pat", [new("2026-11-02T10:00:00Z", "2026-11-02T11:00:00Z")])] }),
            _ => throw new InvalidOperationException(operation)
        };
        Assert.True(response.Ok);
        Assert.Equal(1, handler.Calls);
        AssertResponse(operation, response);
    }

    private static void AssertResponse(string operation, MacCalendarResponse response)
    {
        switch (operation)
        {
            case "status":
                var status = Assert.IsType<MacCalendarStatusResponse>(response);
                Assert.True(status.CalendarAccess); Assert.False(status.ReminderAccess); Assert.Equal("1.4.0", status.Version);
                break;
            case "calendars":
                var calendars = Assert.IsType<MacCalendarCalendarsResponse>(response);
                Assert.Equal("Work", calendars.Default); Assert.Equal(2, calendars.Calendars.Length);
                Assert.Equal("cal-1", calendars.Calendars[0].Id); Assert.Equal("Work", calendars.Calendars[0].Title);
                Assert.Equal("Exchange", calendars.Calendars[0].Account); Assert.Equal("#123456", calendars.Calendars[0].Color);
                Assert.False(calendars.Calendars[0].Writable); Assert.True(calendars.Calendars[1].Writable);
                break;
            case "find":
                var find = Assert.IsType<MacCalendarFindResponse>(response);
                Assert.Equal(9, find.Total); Assert.True(find.Truncated);
                Assert.Equal(TimeSpan.FromHours(-4), find.Start.Offset); Assert.Equal(TimeSpan.FromHours(-5), find.End.Offset);
                AssertSummary(Assert.Single(find.Events));
                break;
            case "get":
                var get = Assert.IsType<MacCalendarEventResponse>(response);
                Assert.Null(get.Before); AssertSummary(get.Event);
                Assert.Equal("First line\nSecond line", get.Event.Notes); Assert.Equal("https://example.invalid/agenda", get.Event.Url);
                Assert.Equal(new[] { "Pat", "Lee" }, get.Event.Attendees); Assert.Equal(new[] { 10, 30 }, get.Event.AlertMinutes);
                Assert.Equal("weekly", get.Event.Recurrence);
                break;
            case "search":
                var search = Assert.IsType<MacCalendarSearchResponse>(response);
                Assert.Equal(22, search.TotalUpcoming); Assert.Equal(33, search.TotalPast);
                var upcoming = Assert.Single(search.Upcoming); var past = Assert.Single(search.Past);
                Assert.Equal("u1", upcoming.Id); Assert.Equal("p1", past.Id); Assert.Null(upcoming.TimeZone);
                Assert.Null(upcoming.Location); Assert.Null(upcoming.Notes); Assert.Null(upcoming.Attendees); Assert.Null(upcoming.AlertMinutes);
                Assert.Equal("Asia/Kolkata", past.TimeZone); Assert.Equal(TimeSpan.FromMinutes(330), past.Start.Offset);
                Assert.Equal(TimeSpan.Zero, upcoming.Start.Offset); Assert.True(search.Start < search.End);
                break;
            case "reminders":
                var reminders = Assert.IsType<MacCalendarRemindersResponse>(response);
                Assert.Equal(7, reminders.Total); Assert.Equal(3, reminders.Reminders.Length);
                var none = reminders.Reminders[0]; Assert.Equal("r1", none.Id); Assert.Equal("Tasks", none.List);
                Assert.Equal("#112233", none.Color); Assert.Equal("Remember this", none.Notes);
                Assert.Null(none.Due); Assert.Null(none.DueHasTime); Assert.Null(none.DueDate); Assert.Null(none.DueTime);
                var day = reminders.Reminders[1]; Assert.False(day.DueHasTime); Assert.Equal("2026-11-01", day.Due);
                Assert.Equal(new DateOnly(2026, 11, 1), day.DueDate); Assert.Null(day.DueTime); Assert.Null(day.Notes);
                var timed = reminders.Reminders[2]; Assert.True(timed.DueHasTime); Assert.Equal(new DateOnly(2026, 11, 1), timed.DueDate);
                Assert.Equal(TimeSpan.FromHours(-5), timed.DueTime!.Value.Offset);
                break;
            case "templates":
                var templates = Assert.IsType<MacCalendarTemplatesResponse>(response);
                Assert.Equal(2, templates.Templates.Length); var template = templates.Templates[0];
                Assert.Equal("Focus", template.Name); Assert.Equal("Focus block", template.Title); Assert.Equal(45, template.DurationMinutes);
                Assert.False(template.AllDay); Assert.Equal("Desk", template.Location); Assert.Equal("Home", template.Calendar);
                Assert.Equal("09:30", template.StartTime); Assert.Equal(5, template.AlertMinutes); Assert.Equal("America/New_York", template.TimeZone);
                Assert.True(templates.Templates[1].AllDay); Assert.Null(templates.Templates[1].AlertMinutes); Assert.Null(templates.Templates[1].StartTime);
                break;
            case "create":
                var created = Assert.IsType<MacCalendarEventResponse>(response);
                Assert.Equal("new-1", created.Event.Id); Assert.Equal("New", created.Event.Title); Assert.True(created.Event.Editable);
                Assert.Null(created.Before);
                break;
            case "update":
                var updated = Assert.IsType<MacCalendarEventResponse>(response);
                Assert.NotNull(updated.Before); Assert.Equal("Review café", updated.Before.Title); Assert.Equal(Start, updated.Before.RawStart);
                Assert.Equal("Moved", updated.Event.Title); Assert.Equal("Home", updated.Event.Calendar);
                Assert.Equal("2026-11-02T09:00:00-05:00", updated.Event.RawStart);
                break;
            case "delete":
                var deleted = Assert.IsType<MacCalendarDeleteResponse>(response);
                Assert.Equal("event-1", deleted.Deleted.Id); Assert.Equal("future", deleted.Scope); Assert.Equal(2, deleted.AttachmentsKept);
                Assert.Equal("Attached files were kept on the Mac; Almanac can remove them.", deleted.AttachmentsNote);
                break;
            case "complete_reminder":
                var complete = Assert.IsType<MacCalendarCompleteReminderResponse>(response);
                Assert.Equal("r1", complete.Completed.Id); Assert.Equal("Call Pat", complete.Completed.Title); Assert.Equal("Tasks", complete.Completed.List);
                Assert.Null(complete.Completed.Color); Assert.Null(complete.Completed.Due);
                break;
            case "apply_template":
                var applied = Assert.IsType<MacCalendarApplyTemplateResponse>(response);
                Assert.Equal("Focus", applied.Template); Assert.Equal("Focus block", applied.Fields.Title);
                Assert.Equal("2026-11-02T09:30:00-05:00", applied.Fields.Start); Assert.Equal("2026-11-02T10:15:00-05:00", applied.Fields.End);
                Assert.False(applied.Fields.AllDay); Assert.Equal("Desk", applied.Fields.Location); Assert.Equal("Do not disturb", applied.Fields.Notes);
                Assert.Equal("https://example.invalid/focus", applied.Fields.Url); Assert.Equal("Home", applied.Fields.Calendar);
                Assert.Equal(5, applied.Fields.AlertMinutes); Assert.Equal("America/New_York", applied.Fields.TimeZone);
                break;
            case "find_time":
                var times = Assert.IsType<MacCalendarFindTimeResponse>(response);
                Assert.Equal(24, times.Total); Assert.Equal(new[] { "me", "Pat" }, times.People);
                Assert.Equal("9:00–17:00", times.WorkingHours); Assert.Equal("Proposed times:\nMonday at 9", times.Text);
                var time = Assert.Single(times.Times); Assert.Equal("2026-11-02T09:00:00-05:00", time.RawStart);
                Assert.Equal(TimeSpan.FromMinutes(30), time.End - time.Start);
                break;
        }
    }

    private static void AssertSummary(MacCalendarEvent item)
    {
        Assert.Equal("event-1", item.Id); Assert.Equal(Start, item.Occurrence); Assert.Equal("Review café", item.Title);
        Assert.Equal(Start, item.RawStart); Assert.Equal(End, item.RawEnd); Assert.Equal(item.Start, item.OccurrenceTime);
        Assert.Equal(TimeSpan.FromHours(-4), item.Start.Offset); Assert.Equal(TimeSpan.FromHours(-5), item.End.Offset);
        Assert.Equal(TimeSpan.FromMinutes(75) + TimeSpan.FromMilliseconds(125), item.End - item.Start);
        Assert.False(item.AllDay); Assert.Equal("Work", item.Calendar); Assert.Equal("cal-1", item.CalendarId);
        Assert.Equal("#123456", item.Color); Assert.Equal("Exchange", item.Account); Assert.False(item.Editable);
        Assert.True(item.Recurring); Assert.Equal(2, item.Attachments); Assert.Equal("Room 2", item.Location);
        Assert.Equal("America/New_York", item.TimeZone);
        Assert.Equal(Reference, item.ToReference()); Assert.Equal(Expect, item.ToExpect());
    }

    [Theory]
    [InlineData("find")]
    [InlineData("find_time")]
    [InlineData("reminders")]
    [InlineData("search")]
    [InlineData("apply_template")]
    public async Task Optional_arguments_are_omitted_not_null_or_extra_keys(string operation)
    {
        var expected = operation switch
        {
            "search" => """{"op":"search","query":"a"}""",
            "find" => """{"op":"find","limit":2000}""",
            "apply_template" => """{"op":"apply_template","template":"Focus"}""",
            _ => "{\"op\":\"" + operation + "\"}"
        };
        using var handler = new FakeHandler(async (request, token) =>
        {
            AssertJson(expected, await request.Content!.ReadAsStringAsync(token)); return Json(200, Fixture(operation));
        });
        using var http = new HttpClient(handler); var client = Client(http);
        switch (operation)
        {
            case "find": await client.FindAsync(); break;
            case "find_time": await client.FindTimeAsync(); break;
            case "reminders": await client.RemindersAsync(); break;
            case "search": await client.SearchAsync("a"); break;
            case "apply_template": await client.ApplyTemplateAsync("Focus"); break;
        }
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("default", null)]
    [InlineData("null-options", null)]
    [InlineData("options", null)]
    [InlineData("options", 1)]
    [InlineData("options", 25)]
    [InlineData("options", 137)]
    [InlineData("options", 2000)]
    [InlineData("options", 0)]
    public async Task Find_always_sends_default_limit_without_changing_explicit_limits(string mode, int? limit)
    {
        using var handler = new FakeHandler(async (request, token) =>
        {
            AssertJson("{\"op\":\"find\",\"limit\":" + (limit ?? 2000) + "}", await request.Content!.ReadAsStringAsync(token));
            return Json(200, Fixture("find"));
        });
        using var http = new HttpClient(handler); var client = Client(http);
        var options = new MacCalendarFindOptions { Limit = limit };
        if (mode == "default") await client.FindAsync();
        else if (mode == "null-options") await client.FindAsync(null);
        else await client.FindAsync(options);
        Assert.Equal(limit, options.Limit); Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Reviewed_raw_timestamps_round_trip_in_get_update_delete_without_timezone_reformatting()
    {
        MacCalendarEvent? reviewed = null;
        using var handler = new FakeHandler(async (request, token) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var root = body.RootElement; var op = root.GetProperty("op").GetString()!;
            if (op is "get" or "update" or "delete") AssertJson(ReferenceJson, root.GetProperty("event").GetRawText());
            if (op is "update" or "delete")
            {
                AssertJson(ExpectJson, root.GetProperty("expect").GetRawText());
                Assert.Equal("occurrence", root.GetProperty("scope").GetString());
                Assert.Equal(op == "update" ? 5 : 4, root.EnumerateObject().Count());
            }
            return Json(200, Fixture(op));
        });
        using var http = new HttpClient(handler); var client = Client(http);
        reviewed = Assert.Single((await client.FindAsync()).Events);
        await client.GetAsync(reviewed.ToReference());
        await client.UpdateAsync(reviewed.ToReference(), new() { Title = "Moved" }, reviewed.ToExpect());
        await client.DeleteAsync(reviewed.ToReference(), reviewed.ToExpect());
        Assert.Equal(4, handler.Calls);
    }

    [Fact]
    public async Task Date_only_and_explicit_empty_false_zero_fields_are_not_lost()
    {
        using var handler = new FakeHandler(async (request, token) =>
        {
            AssertJson("""{"op":"create","fields":{"title":"Off","start":"2026-11-02","end":"2026-11-03","allDay":true,"location":"","notes":"","url":"","alertMinutes":0,"timeZone":""}}""",
                await request.Content!.ReadAsStringAsync(token));
            return Json(200, Fixture("create"));
        });
        using var http = new HttpClient(handler);
        await Client(http).CreateAsync(new() { Title = "Off", Start = "2026-11-02", End = "2026-11-03", AllDay = true,
            Location = "", Notes = "", Url = "", AlertMinutes = 0, TimeZone = "" });
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("get", "{\"ok\":true,\"event\":{\"start\":\"2026-11-01T00:00:00Z\",\"end\":\"2026-11-02T00:00:00Z\",\"allDay\":true}}")]
    [InlineData("find", "{\"ok\":true,\"events\":[],\"total\":0,\"truncated\":false,\"start\":\"2026-11-01T00:00:00Z\",\"end\":\"2026-11-02T00:00:00Z\"}")]
    [InlineData("search", "{\"ok\":true,\"upcoming\":[],\"past\":[],\"totalUpcoming\":0,\"totalPast\":0}")]
    [InlineData("reminders", "{\"ok\":true,\"reminders\":[],\"total\":0}")]
    [InlineData("templates", "{\"ok\":true,\"templates\":[]}")]
    [InlineData("find_time", "{\"ok\":true,\"times\":[],\"total\":0}")]
    [InlineData("delete", "{\"ok\":true,\"deleted\":{\"id\":\"gone\"},\"scope\":\"occurrence\"}")]
    [InlineData("apply_template", "{\"ok\":true,\"template\":\"Off\",\"fields\":{\"title\":\"Off\",\"allDay\":true,\"start\":\"2026-11-01\",\"end\":\"2026-11-01\"}}")]
    public async Task Minimal_optional_response_shapes_are_supported(string operation, string result)
    {
        using var handler = new FakeHandler((_, _) => Task.FromResult(Json(200, result)));
        using var http = new HttpClient(handler); var client = Client(http);
        switch (operation)
        {
            case "get": var e = (await client.GetAsync(Reference)).Event; Assert.True(e.AllDay); Assert.True(e.End > e.Start); break;
            case "find": Assert.Empty((await client.FindAsync()).Events); break;
            case "search": var s = await client.SearchAsync("x"); Assert.Empty(s.Upcoming); Assert.Empty(s.Past); break;
            case "reminders": Assert.Empty((await client.RemindersAsync()).Reminders); break;
            case "templates": Assert.Empty((await client.TemplatesAsync()).Templates); break;
            case "find_time": var t = await client.FindTimeAsync(); Assert.Empty(t.Times); Assert.Empty(t.People); Assert.Null(t.Text); break;
            case "delete": var d = await client.DeleteAsync(Reference, Expect); Assert.Null(d.AttachmentsKept); Assert.Null(d.AttachmentsNote); break;
            case "apply_template": var a = await client.ApplyTemplateAsync("Off"); Assert.True(a.Fields.AllDay); Assert.Equal("2026-11-01", a.Fields.Start); break;
        }
    }

    [Theory]
    [InlineData("2026-11-01T01:30:00.1234567-04:00", -240)]
    [InlineData("2026-11-01T01:30:00-05:00", -300)]
    [InlineData("2026-11-01T09:00:00Z", 0)]
    [InlineData("2026-11-01T09:00:00+05:30", 330)]
    [InlineData("2026-11-01T09:00:00+05:45", 345)]
    public void DateTimeOffset_parsing_is_culture_independent_and_retains_original_strings(string raw, int offsetMinutes)
    {
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var item = new MacCalendarEvent { Id = "i", Title = "t", Occurrence = raw, RawStart = raw, RawEnd = raw };
            Assert.Equal(TimeSpan.FromMinutes(offsetMinutes), item.Start.Offset); Assert.Equal(item.Start, item.End);
            Assert.Equal(item.Start, item.OccurrenceTime); Assert.Equal(raw, item.ToReference().Occurrence);
            Assert.Equal(raw, item.ToExpect().Start); Assert.Equal(raw, item.ToExpect().End);
            Assert.Equal(DateTimeOffset.Parse(raw, CultureInfo.InvariantCulture), item.Start);
        }
        finally { CultureInfo.CurrentCulture = oldCulture; }
    }

    [Theory]
    [InlineData(401, "not_paired", "Pair this device first.")]
    [InlineData(403, "read_only", "That calendar is read-only.")]
    [InlineData(404, "not_found", "That event or reminder wasn't found.")]
    [InlineData(409, "changed", "The event changed after it was reviewed. Nothing was changed; look it up again.")]
    [InlineData(422, "bad_request", "Template fields take start only.")]
    [InlineData(422, "unknown_template", "No template named \"missing\".")]
    [InlineData(422, "unknown_calendar", "No calendar matches \"missing\".")]
    [InlineData(503, "no_access", "Almanac doesn't have calendar access. Open Almanac on the Mac and allow access to Calendars.")]
    [InlineData(503, "not_installed", "Almanac isn't installed on the Mac.")]
    [InlineData(504, "timeout", "Almanac on the Mac didn't answer within 30 seconds. The change may or may not have been made; reload before retrying.")]
    [InlineData(501, "not_enabled", "Calendar access isn't enabled on this Mac.")]
    [InlineData(502, "no_result", "Almanac on the Mac exited without a result.")]
    [InlineData(413, "too_large", "The answer was too large; narrow the range.")]
    public async Task Server_errors_preserve_code_status_and_message_verbatim_without_retry(int status, string code, string message)
    {
        using var handler = new FakeHandler((_, _) => Task.FromResult(Json(status, JsonSerializer.Serialize(new { ok = false, code, message }))));
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MacCalendarException>(() => Client(http).UpdateAsync(Reference, new() { Title = "Moved" }, Expect));
        Assert.Equal(code, error.Code); Assert.Equal(status, error.Status); Assert.Equal(message, error.Message);
        Assert.Equal(status is 504 or 502 or 413, error.IsUncertain); Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(401, "{\"error\":{\"message\":\"Pair this device first.\"}}", "not_paired", "Pair this device first.")]
    [InlineData(401, "{\"error\":\"Revoked.\"}", "not_paired", "Revoked.")]
    [InlineData(401, "{\"code\":\"unauthorized\",\"message\":\"Revoked.\"}", "not_paired", "Revoked.")]
    [InlineData(409, "{\"message\":\"  Changed.\\nReload!  \"}", "changed", "  Changed.\nReload!  ")]
    [InlineData(403, "{\"message\":\"Read only\"}", "read_only", "Read only")]
    [InlineData(503, "{\"message\":\"Unavailable\"}", "service_unavailable", "Unavailable")]
    [InlineData(504, "{\"message\":\"Uncertain\"}", "timeout", "Uncertain")]
    [InlineData(200, "{\"ok\":false,\"code\":\"changed\",\"error\":\"Old runner error\"}", "changed", "Old runner error")]
    [InlineData(503, "{\"code\":\"no_access\",\"message\":\"\"}", "no_access", "")]
    [InlineData(503, "{\"code\":\"no_access\",\"message\":\"primary\",\"error\":\"secondary\"}", "no_access", "primary")]
    public async Task Error_envelopes_include_Hummingbird_and_legacy_shapes(int status, string body, string code, string message)
    {
        using var handler = new FakeHandler((_, _) => Task.FromResult(Json(status, body))); using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MacCalendarException>(() => Client(http).StatusAsync());
        Assert.Equal(code, error.Code); Assert.Equal(status, error.Status); Assert.Equal(message, error.Message); Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(401, "not_paired")]
    [InlineData(403, "read_only")]
    [InlineData(404, "not_found")]
    [InlineData(409, "changed")]
    [InlineData(422, "bad_request")]
    [InlineData(501, "not_enabled")]
    [InlineData(503, "service_unavailable")]
    [InlineData(504, "timeout")]
    [InlineData(500, "http_error")]
    public async Task Non_JSON_HTTP_errors_still_have_stable_status_codes(int status, string code)
    {
        using var handler = new FakeHandler((_, _) => Task.FromResult(Json(status, "<html>error</html>"))); using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MacCalendarException>(() => Client(http).StatusAsync());
        Assert.Equal(code, error.Code); Assert.Equal(status, error.Status); Assert.Equal($"Server returned {status}.", error.Message);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"ok\":\"true\"}")]
    [InlineData("{\"ok\":true,\"calendarAccess\":\"wrong type\"}")]
    public async Task Invalid_success_payload_is_not_reported_as_offline_or_success(string body)
    {
        using var handler = new FakeHandler((_, _) => Task.FromResult(Json(200, body))); using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MacCalendarException>(() => Client(http).StatusAsync());
        Assert.Equal("bad_response", error.Code); Assert.Equal(200, error.Status); Assert.True(error.IsUncertain);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unreachable_and_client_timeout_are_distinct_and_never_retried(bool timeout)
    {
        using var handler = new FakeHandler((_, _) => throw (timeout ? (Exception)new TaskCanceledException("fake timeout") : new HttpRequestException("fake connection failure")));
        using var http = new HttpClient(handler); var client = Client(http);
        var error = await Assert.ThrowsAsync<MacCalendarException>(() => client.CreateAsync(AllFields));
        Assert.Equal(timeout ? "timeout" : "offline", error.Code); Assert.Equal(timeout ? 504 : 0, error.Status);
        Assert.True(error.IsUncertain); Assert.NotNull(error.InnerException); Assert.Equal(1, handler.Calls);
        if (timeout) Assert.Contains("may or may not have been made; reload before retrying", error.Message);
    }

    [Fact]
    public async Task Caller_cancellation_propagates_without_offline_or_uncertain_error()
    {
        using var source = new CancellationTokenSource();
        using var handler = new FakeHandler(async (_, token) =>
        {
            source.Cancel(); await Task.Delay(Timeout.InfiniteTimeSpan, token); return Json(200, Fixture("create"));
        });
        using var http = new HttpClient(handler); var client = Client(http);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CreateAsync(AllFields, source.Token));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Precancelled_request_never_reaches_handler()
    {
        using var handler = new FakeHandler((_, _) => throw new InvalidOperationException("No requests expected"));
        using var http = new HttpClient(handler); var client = Client(http);
        using var source = new CancellationTokenSource(); source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.StatusAsync(source.Token)); Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Missing_pairing_token_fails_locally_without_network(string? token)
    {
        using var handler = new FakeHandler((_, _) => throw new InvalidOperationException("No requests expected")); using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<MacCalendarException>(() => new MacCalendarClient(http, new Uri("http://mac.invalid"), token).StatusAsync());
        Assert.Equal("not_paired", error.Code); Assert.Equal(401, error.Status); Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Client_does_not_mutate_shared_default_authorization_or_dispose_caller_HttpClient()
    {
        using var handler = new FakeHandler((request, _) =>
        {
            Assert.Equal("Bearer test-pair-token", request.Headers.Authorization!.ToString()); return Task.FromResult(Json(200, Fixture("status")));
        });
        using var http = new HttpClient(handler); http.DefaultRequestHeaders.Authorization = new("Basic", "fake-existing");
        var client = Client(http); await client.StatusAsync(); await client.StatusAsync();
        Assert.Equal("Basic fake-existing", http.DefaultRequestHeaders.Authorization.ToString()); Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Required_review_inputs_and_invalid_scope_are_rejected_before_network()
    {
        using var handler = new FakeHandler((_, _) => throw new InvalidOperationException("No requests expected")); using var http = new HttpClient(handler); var client = Client(http);
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.GetAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetAsync(new("i", "")));
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.CreateAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.UpdateAsync(Reference, new(), null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.DeleteAsync(Reference, new(null!, Start, End)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.DeleteAsync(Reference, Expect, (MacCalendarScope)42));
        await Assert.ThrowsAsync<ArgumentException>(() => client.CompleteReminderAsync("r", ""));
        await Assert.ThrowsAsync<ArgumentException>(() => client.CreateAsync(new() { Notes = new string('x', 256 * 1024) }));
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData("ftp://mac.invalid")]
    [InlineData("/relative")]
    public void Invalid_base_address_rejected(string address)
    {
        using var http = new HttpClient();
        Assert.Throws<ArgumentException>(() => new MacCalendarClient(http, new Uri(address, UriKind.RelativeOrAbsolute), "fake"));
    }

    [Fact]
    public void Public_surface_exposes_only_gateway_operations_and_fields_not_paths_or_attachment_operations()
    {
        var methods = typeof(MacCalendarClient).GetMethods().Where(m => m.DeclaringType == typeof(MacCalendarClient) && m.Name.EndsWith("Async")).Select(m => m.Name).Order().ToArray();
        Assert.Equal(new[] { "StatusAsync", "CalendarsAsync", "FindAsync", "GetAsync", "SearchAsync", "RemindersAsync", "TemplatesAsync", "CreateAsync", "UpdateAsync", "DeleteAsync", "CompleteReminderAsync", "ApplyTemplateAsync", "FindTimeAsync" }.Order(), methods);
        Assert.Equal(new[] { "Title", "Start", "End", "DurationMinutes", "AllDay", "Location", "Notes", "Url", "Calendar", "AlertMinutes", "Recurrence", "TimeZone" }.Order(),
            typeof(MacCalendarFields).GetProperties().Select(p => p.Name).Order());
        using var fixtures = JsonDocument.Parse(File.ReadAllText(FixturePath));
        Assert.Equal(methods.Length, fixtures.RootElement.EnumerateObject().Count());
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(",\"features\":null", null)]
    [InlineData(",\"features\":[]", "")]
    [InlineData(",\"features\":[\"calendar\",\"future-feature\"]", "calendar,future-feature")]
    public async Task Health_features_are_optional_and_existing_constructor_and_deconstruction_remain_compatible(string features, string? expected)
    {
        using var handler = new FakeHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method); Assert.Equal("/v1/health", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(200, "{\"ok\":true,\"protocolVersion\":1,\"serverTime\":123,\"serverName\":\"Fake Mac\"" + features + "}"));
        });
        using var http = new HttpClient(handler);
        var health = await new SyncClient(http, new Uri("http://mac.invalid")).HealthAsync();
        Assert.Equal(expected, health.Features is null ? null : string.Join(",", health.Features));
        var (ok, version, time, name) = health; Assert.True(ok); Assert.Equal(1, version); Assert.Equal(123, time); Assert.Equal("Fake Mac", name);
        Assert.Null(new HealthResponse(true, 1, 123, "old client").Features);
    }

    private static MacCalendarClient Client(HttpClient http) => new(http, new Uri("https://mac.invalid"), "test-pair-token");
    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "fixtures", "mac-calendar-responses.json");
    private static string Fixture(string operation)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(FixturePath)); return document.RootElement.GetProperty(operation).GetRawText();
    }
    private static void AssertJson(string expected, string actual) => Assert.Equal(SyncDiff.CanonicalJson(expected), SyncDiff.CanonicalJson(actual));
    private static HttpResponseMessage Json(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++; return respond(request, cancellationToken);
        }
    }
}
