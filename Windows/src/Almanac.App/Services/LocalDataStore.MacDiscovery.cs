using System.Globalization;
using Almanac.App.Services;
using Almanac.Core;

namespace Almanac.App;

internal sealed record MacSearchResult(IReadOnlyList<CalEvent> Events, string Message = "", bool Success = false);
internal sealed record AvailabilityResult(bool Success, IReadOnlyList<FreeSlot> Times, string Message, int Total = 0);
internal sealed record HoldResult(bool Success, int Created, int Requested, string Message);

internal sealed partial class LocalDataStore
{
    public long MacSourceEpoch => _macEditEpoch;
    public bool NeedsMacAvailability => !_demo && IsPaired && UseMacCalendars && MacSupported != false;
    public string EventColor(CalEvent item) => GetMacSnapshot(item)?.Color ??
        Calendars.FirstOrDefault(c => c.Id == item.CalendarID)?.ColorHex ?? "#64748B";

    // Discovery reads never change the visible interval, Events, plaintext storage, or encrypted range cache.
    private MacEditSetup? DiscoverySetup() => Dispatch(() =>
    {
        if (_disposed || !NeedsMacAvailability || !MacOnline) return null;
        var token = LoadSyncToken();
        if (string.IsNullOrEmpty(token)) { RevokeMacPairing(); return null; }
        return new MacEditSetup(_macEditEpoch, MacPairingIdentity(), ValidateServer(ServerUrl), token);
    });
    private bool DiscoveryCurrent(MacEditSetup setup) => !_disposed && IsPaired && UseMacCalendars &&
        setup.Epoch == _macEditEpoch && setup.Identity == MacPairingIdentity();
    private string DiscoveryError(Exception error, MacEditSetup setup) => Dispatch(() =>
    {
        if (!DiscoveryCurrent(setup)) return "The Mac source changed. Refresh before trying again.";
        if (error is MacCalendarException { Status: 401 }) { RevokeMacPairing(); SetError(error.Message + "\nPair this device again."); }
        else if (error is MacCalendarException { Status: 0 or 504 }) SetMacOffline();
        else if (error is MacCalendarException { Status: 503 }) { MacOnline = false; MacStatus = error.Message; }
        Changed?.Invoke(this, EventArgs.Empty);
        return error.Message;
    });

    public async Task<MacSearchResult> SearchMacAsync(string query, CancellationToken cancellationToken = default)
    {
        if (new SearchQuery(query).IsEmpty) return new([], Success: true);
        var setup = DiscoverySetup();
        if (setup is null) return new([], NeedsMacAvailability ? "Mac search unavailable. Connect and refresh your Mac calendars; local results are still shown." : "");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            using var http = new HttpClient(new BorrowedHttpClientHandler(_macTransport));
            var response = await new MacCalendarClient(http, setup.Server, setup.Token)
                .SearchAsync(query, limit: 300, cancellationToken: lifetime.Token).ConfigureAwait(false);
            lifetime.Token.ThrowIfCancellationRequested();
            if (response.Upcoming.Length > 300 || response.Past.Length > 300 ||
                response.TotalUpcoming < response.Upcoming.Length || response.TotalPast < response.Past.Length)
                throw new InvalidDataException("The Mac returned an invalid search answer.");
            var rawEvents = response.Upcoming.Concat(response.Past).ToArray();
            foreach (var raw in rawEvents) ValidateMacEvent(raw);
            // Keep the server's matching (including fields absent from summary JSON), then apply Windows
            // visibility/window/order while merging. Exact raw associations make details/edits safe.
            return Dispatch(() =>
            {
                if (!DiscoveryCurrent(setup) || lifetime.IsCancellationRequested) return new MacSearchResult([]);
                var items = rawEvents.DistinctBy(e => (e.Id, e.Occurrence)).Select(ProjectMacReview).ToArray();
                string message = response.TotalUpcoming > response.Upcoming.Length || response.TotalPast > response.Past.Length
                    ? $"Mac search limited to 300 per section (Mac totals: {response.TotalUpcoming} upcoming, {response.TotalPast} past). Hidden calendars can reduce shown results; no pagination is available."
                    : "Mac and local results · at most 300 per section.";
                return new MacSearchResult(items, message, true);
            });
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
        catch (Exception e) { lifetime.Token.ThrowIfCancellationRequested(); return new([], "Mac search unavailable: " + DiscoveryError(e, setup)); }
    }

    private CalEvent ProjectMacReview(MacCalendarEvent raw)
    {
        var item = new CalEvent
        {
            IsMacEvent = true, Editable = false, ItemID = MacProjectionId(raw), Title = raw.Title,
            Start = raw.AllDay ? CalendarMath.Local(raw.Start.Date) : raw.Start,
            End = raw.AllDay ? CalendarMath.Local(raw.End.Date) : raw.End,
            IsAllDay = raw.AllDay, TimeZoneID = raw.TimeZone, CalendarID = raw.CalendarId,
            Location = raw.Location, Notes = raw.Notes, Url = Uri.TryCreate(raw.Url, UriKind.Absolute, out var url) ? url : null,
            IsRecurring = raw.Recurring, Attendees = raw.Attendees?.ToList() ?? [], AlarmMinutes = raw.AlertMinutes?.ToList() ?? []
        };
        _macReviewedSnapshots.Add(item, raw);
        return item;
    }

    public async Task<AvailabilityResult> FindAvailableTimesAsync(DateTime selectedDate, int days, int durationMinutes,
        CancellationToken cancellationToken = default)
    {
        if (days is < 1 or > 14 || durationMinutes is < 5 or > 480)
            return new(false, [], "Choose 1–14 days and a duration of 5–480 minutes.");
        var today = _clock.GetLocalNow().Date;
        var start = CalendarMath.Local(selectedDate.Date < today ? today : selectedDate.Date);
        // Include the entire possible Mac working-day horizon, not the currently rendered interval.
        var end = start.AddDays(days * 2 + 4);
        // The Mac starts at midnight in ITS zone. Include boundary days on both sides so Windows
        // conflicts cannot disappear when Mac/Windows date boundaries differ.
        FreeSlot[] ReadLocalBusy() => GroupScheduling.Merge(EventsBetween(start.AddDays(-1), end.AddDays(1)).Where(e => !e.IsMacEvent && !e.IsAllDay && !e.IsFree &&
            e.End > e.Start && e.Overlaps(start.AddDays(-1), end.AddDays(1))).Select(e => new FreeSlot(e.Start, e.End))).ToArray();
        var localBusy = Dispatch(ReadLocalBusy);
        bool needsMac = Dispatch(() => NeedsMacAvailability);
        if (!needsMac)
        {
            var dates = Enumerable.Range(0, days * 2 + 4).Select(i => start.AddDays(i))
                .Where(d => IncludeWeekends || d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).Take(days);
            var all = GroupScheduling.Candidates([new("me", localBusy)], dates, WorkStartHour, WorkEndHour, durationMinutes, _clock.GetUtcNow());
            return new(true, all, "Availability from local calendars only.", all.Count);
        }
        var setup = DiscoverySetup();
        if (setup is null) return new(false, [], "Mac availability unavailable. Connect and refresh your Mac calendars before proposing times.");
        // find_time caps EACH supplied person's busy list at 2000; never silently omit local conflicts.
        if (localBusy.Length > 2000) return new(false, [], "Availability is incomplete: more than 2000 local busy intervals. Choose fewer days.");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            using var http = new HttpClient(new BorrowedHttpClientHandler(_macTransport));
            var response = await new MacCalendarClient(http, setup.Server, setup.Token).FindTimeAsync(new()
            {
                Start = start.ToString("O", CultureInfo.InvariantCulture), Days = days, DurationMinutes = durationMinutes,
                IncludeWeekends = IncludeWeekends, StartHour = WorkStartHour, EndHour = WorkEndHour, Limit = 50,
                Others = [new("Windows calendars", localBusy.Select(t => new MacCalendarBusyInterval(
                    t.Start.ToString("O", CultureInfo.InvariantCulture), t.End.ToString("O", CultureInfo.InvariantCulture))).ToArray())]
            }, lifetime.Token).ConfigureAwait(false);
            lifetime.Token.ThrowIfCancellationRequested();
            var times = response.Times.Select(t => new FreeSlot(t.Start, t.End)).OrderBy(t => t.Start).ToArray();
            if (times.Length > 50 || response.Total < times.Length || times.Any(t => t.End <= t.Start ||
                t.Start < start.AddDays(-1) || t.End > end.AddDays(1) ||
                Math.Abs((t.End - t.Start).TotalMinutes - durationMinutes) > 0.01 ||
                localBusy.Any(b => b.Start < t.End && b.End > t.Start)))
                throw new InvalidDataException("The Mac returned incomplete or invalid availability. No times can be proposed.");
            return Dispatch(() => DiscoveryCurrent(setup) && !lifetime.IsCancellationRequested && localBusy.SequenceEqual(ReadLocalBusy())
                ? new AvailabilityResult(true, times, $"Mac availability includes hidden calendars and Windows busy times. Up to 50 suggestions from {response.Total} candidates; working days and times use the Mac's time zone.", response.Total)
                : new AvailabilityResult(false, [], "Calendar availability changed while loading. Refresh availability."));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
        catch (Exception e) { lifetime.Token.ThrowIfCancellationRequested(); return new(false, [], "Mac availability unavailable: " + DiscoveryError(e, setup)); }
    }

    public async Task<HoldResult> CreateHoldsAsync(string title, IReadOnlyList<FreeSlot> times, CalendarInfo? calendar,
        IEnumerable<string> people, string location, CancellationToken cancellationToken = default)
    {
        if (calendar is null || !IsMacCalendar(calendar.Id))
        {
            // A stale provider picker must not fall back to creating Windows events after unpair.
            if (calendar?.SourceID == "mac") return new(false, 0, times.Count, "The Mac calendar is no longer available.");
            bool saved = CreateHolds(title, times, calendar, people, location);
            return new(saved, saved ? times.Count : 0, times.Count, saved ? $"Created {times.Count} local holds." : LastError ?? "Could not create holds.");
        }
        if (times.Count is < 1 or > GroupScheduling.MaxProposedTimes || times.Any(t => t.End <= t.Start))
            return new(false, 0, times.Count, "Pick 1–6 valid times.");
        var identity = Dispatch(() => (Epoch: _macEditEpoch, Identity: MacPairingIdentity()));
        int created = 0;
        foreach (var slot in times)
        {
            if (cancellationToken.IsCancellationRequested || !Dispatch(() => !_disposed && IsPaired && UseMacCalendars &&
                _macEditEpoch == identity.Epoch && MacPairingIdentity() == identity.Identity))
                return new(false, created, times.Count, $"Created {created} of {times.Count} Mac holds. Stopped: source changed or cancelled. Existing holds were not rolled back.");
            // No attendees key/invitations, fake local provider events, or local proposal-resolution marker.
            var result = await CreateMacEventAsync(new()
            {
                Title = Proposal.HoldTitle(title.Trim()), Calendar = calendar.Id, AllDay = false,
                Start = slot.Start.ToString("O", CultureInfo.InvariantCulture), End = slot.End.ToString("O", CultureInfo.InvariantCulture),
                TimeZone = EventTimeZone.LocalId, Location = location,
                Notes = "Proposed time held from Windows. Review or remove this hold individually; no invitations were sent."
            }, cancellationToken).ConfigureAwait(false);
            if (!result.Success) return new(false, created, times.Count,
                $"Created {created} of {times.Count} Mac holds. Stopped: {result.Message}\nExisting holds were not rolled back; a failed or timed-out write may still exist on the Mac. Reload before deciding what to do next.");
            created++;
        }
        return new(true, created, times.Count, $"Created {created} of {times.Count} Mac holds. No invitations sent. Manage each hold individually on the Mac calendar.");
    }
}
