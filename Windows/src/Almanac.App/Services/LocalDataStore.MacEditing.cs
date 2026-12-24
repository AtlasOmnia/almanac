using Almanac.Core;
using Almanac.App.Services;

namespace Almanac.App;

internal sealed record MacEditResult(bool Success, string Message = "", int Status = 0, MacCalendarEvent? Event = null);

internal sealed partial class LocalDataStore
{
    public const string MacReadOnlyMessage = "Change this in its own app (for example Outlook).";
    public const string MacChangedMessage = "This event changed on your Mac. Here's the latest version.";
    public const string MacUncertainMessage = "The change may or may not have happened on your Mac. Reload before trying again.";
    private long _macEditEpoch;
    private bool _macWriting;
    public bool MacWriting => _macWriting;
    public event EventHandler? MacEventMutationReloaded;
    public string? MacDefaultCalendarId => MacCalendars.FirstOrDefault(c => c.Writable &&
        string.Equals(c.Title, MacDefaultCalendarTitle, StringComparison.Ordinal))?.Id;
    public bool CanCreateMac => !_disposed && IsPaired && UseMacCalendars && MacOnline && !_macWriting;

    public string MacEditBlockReason(CalEvent item)
    {
        var raw = GetMacSnapshot(item);
        if (raw is null || !raw.Editable || !MacCalendars.Any(c => c.Id == raw.CalendarId && c.Writable))
            return MacReadOnlyMessage;
        return !IsPaired ? "Pair this device again to change Mac events." : !MacOnline || !UseMacCalendars
            ? (MacStatus.Length > 0 ? MacStatus : "The Mac isn't reachable.") : _macWriting ? "A Mac change is already in progress." : "";
    }

    public Task<MacEditResult> GetMacDetailAsync(CalEvent item, CancellationToken cancellationToken = default)
    {
        var raw = Dispatch(() => GetMacSnapshot(item));
        if (raw is null) return Task.FromResult(new MacEditResult(false, MacReadOnlyMessage));
        return RunMacEditAsync(item, raw, null, false,
            async (client, ct) => (await client.GetAsync(raw.ToReference(), ct).ConfigureAwait(false)).Event, cancellationToken);
    }

    // A detail read is a new visible review, not a replacement of old projections' expectations.
    // This detached provider projection is never inserted into local Events or persisted.
    public CalEvent? ReviewMacDetail(CalEvent original, MacCalendarEvent raw) => Dispatch<CalEvent?>(() =>
    {
        if (_disposed || !IsPaired || !UseMacCalendars || !MacOnline || GetMacSnapshot(original) is not { } associated || associated.Id != raw.Id) return null;
        ValidateMacEvent(raw);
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
    });

    private static bool MacTitleTooLong(string? title) => title is not null && System.Globalization.StringInfo.ParseCombiningCharacters(title).Length > 500;
    private const string MacTitleLimitMessage = "Mac event titles support at most 500 characters. Shorten the title before saving.";
    internal const string MacCreateRecurrenceMessage = "Mac calendars support only no repeat, daily, weekly, monthly, or yearly recurrence. Choose a supported repeat or a local calendar. Nothing was sent to the Mac.";
    public Task<MacEditResult> CreateMacEventAsync(MacCalendarFields fields, CancellationToken cancellationToken = default) =>
        MacTitleTooLong(fields.Title) ? Task.FromResult(new MacEditResult(false, MacTitleLimitMessage)) :
        // Swift uses exact raw-value matching and silently ignores any other recurrence string.
        fields.Recurrence is not (null or "daily" or "weekly" or "monthly" or "yearly")
            ? Task.FromResult(new MacEditResult(false, MacCreateRecurrenceMessage)) :
        RunMacEditAsync(null, null, fields.Calendar, true,
            async (client, ct) => (await client.CreateAsync(fields, ct).ConfigureAwait(false)).Event, cancellationToken);

    public Task<MacEditResult> UpdateMacEventAsync(CalEvent item, MacCalendarEvent reviewed, MacCalendarFields fields,
        MacCalendarScope? scope = null, CancellationToken cancellationToken = default)
    {
        if (MacTitleTooLong(fields.Title)) return Task.FromResult(new MacEditResult(false, MacTitleLimitMessage));
        if (reviewed.Recurring && scope is null)
            return Task.FromResult(new MacEditResult(false, "Choose This event or This and future events."));
        return RunMacEditAsync(item, reviewed, fields.Calendar, true,
            async (client, ct) => (await client.UpdateAsync(reviewed.ToReference(), fields, reviewed.ToExpect(),
                scope ?? MacCalendarScope.Occurrence, ct).ConfigureAwait(false)).Event, cancellationToken);
    }

    public Task<MacEditResult> DeleteMacEventAsync(CalEvent item, MacCalendarEvent reviewed, MacCalendarScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        if (reviewed.Recurring && scope is null)
            return Task.FromResult(new MacEditResult(false, "Choose This event or This and future events."));
        return RunMacEditAsync(item, reviewed, null, true, async (client, ct) =>
        {
            var result = await client.DeleteAsync(reviewed.ToReference(), reviewed.ToExpect(),
                scope ?? MacCalendarScope.Occurrence, ct).ConfigureAwait(false);
            return result.Deleted;
        }, cancellationToken);
    }

    // One gateway for editor, details, quick-add and drag. Never Save(), mutate Events/Travel, or retry a write.
    private async Task<MacEditResult> RunMacEditAsync(CalEvent? item, MacCalendarEvent? reviewed, string? destination,
        bool write, Func<MacCalendarClient, CancellationToken, Task<MacCalendarEvent>> action, CancellationToken cancellationToken)
    {
        string blocked = "";
        var setup = Dispatch(() =>
        {
            if (_disposed || _demo || !IsPaired || !UseMacCalendars || !MacOnline || _macWriting)
                blocked = item is not null ? MacEditBlockReason(item) : "The Mac must be connected before creating events.";
            if ((_disposed || _demo) && blocked.Length == 0) blocked = "The Mac source is not available.";
            if (blocked.Length == 0 && item is not null && ((write && !CanEditMac(item)) || reviewed is null || (write && !reviewed.Editable) ||
                (GetMacSnapshot(item) is not { } associated || associated.ToReference() != reviewed.ToReference() || associated.ToExpect() != reviewed.ToExpect()) ||
                (write && !MacCalendars.Any(c => c.Id == reviewed.CalendarId && c.Writable)))) blocked = MacReadOnlyMessage;
            else if (blocked.Length == 0 && write && (item is null || destination is not null) &&
                !MacCalendars.Any(c => c.Id == destination && c.Writable)) blocked = "Choose a writable Mac calendar.";
            if (blocked.Length > 0) return null;
            var token = LoadSyncToken();
            if (string.IsNullOrEmpty(token)) { RevokeMacPairing(); blocked = "Pair this device again to change Mac events."; return null; }
            if (write) _macWriting = true;
            ErrorChanged?.Invoke(this, EventArgs.Empty);
            return new MacEditSetup(_macEditEpoch, MacPairingIdentity(), ValidateServer(ServerUrl), token);
        });
        if (setup is null) return new(false, blocked);
        bool Current() => !_disposed && setup.Epoch == _macEditEpoch && IsPaired && UseMacCalendars && setup.Identity == MacPairingIdentity();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        MacEditResult result;
        try
        {
            using var http = new HttpClient(new BorrowedHttpClientHandler(_macTransport));
            var client = new MacCalendarClient(http, setup.Server, setup.Token);
            var raw = await action(client, lifetime.Token).ConfigureAwait(false);
            ValidateMacEvent(raw);
            if (!write && reviewed is not null && raw.Id != reviewed.Id)
                throw new InvalidDataException("Almanac returned detail for a different event. Reload before editing.");
            if (!Dispatch(Current)) return new(false, "The Mac source changed. Reload before trying again.");
            result = new(true, Event: raw);
            if (write) await RefreshMacCalendarsAsync(lifetime.Token).ConfigureAwait(false);
        }
        catch (MacCalendarException e)
        {
            if (!Dispatch(Current)) return new(false, "The Mac source changed. Reload before trying again.");
            bool uncertain = write && e.IsUncertain;
            string message = e.Status == 409 ? MacChangedMessage + "\n" + e.Message :
                uncertain ? e.Message + "\n" + MacUncertainMessage : e.Message;
            Dispatch(() =>
            {
                if (!Current()) return false;
                if (e.Status == 401) RevokeMacPairing();
                else if (e.Status == 0 && !uncertain) SetMacOffline();
                else if (e.Status == 503 || uncertain) { MacOnline = false; MacStatus = message; }
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            });
            // An indeterminate mutation must complete a READ reload before another human write. Failed reload remains disabled.
            if (e.Status == 409 || uncertain) await RefreshMacCalendarsAsync(lifetime.Token).ConfigureAwait(false);
            Dispatch(() => { if (Current() || e.Status == 401) SetError(e.Status == 401 ? message + "\nPair this device again." : message); return true; });
            result = new(false, message, e.Status);
        }
        catch (OperationCanceledException)
        {
            if (write) Dispatch(() => { if (Current()) { MacOnline = false; MacStatus = MacUncertainMessage; Changed?.Invoke(this, EventArgs.Empty); } return true; });
            result = new(false, write ? MacUncertainMessage : "Loading the Mac event was cancelled.");
        }
        catch (Exception e)
        {
            // Invalid write responses are uncertain too; never allow a blind second submission.
            if (write) Dispatch(() => { if (Current()) { MacOnline = false; MacStatus = MacUncertainMessage; Changed?.Invoke(this, EventArgs.Empty); } return true; });
            result = new(false, e.Message + (write ? "\n" + MacUncertainMessage : ""));
        }
        finally
        {
            if (!_disposed) Dispatch(() => { if (write && setup.Epoch == _macEditEpoch) _macWriting = false; ErrorChanged?.Invoke(this, EventArgs.Empty); return true; });
        }
        if (write && !_disposed) Dispatch(() => { if (Current()) MacEventMutationReloaded?.Invoke(this, EventArgs.Empty); return true; });
        return result;
    }
    private sealed record MacEditSetup(long Epoch, string Identity, Uri Server, string Token);
}
