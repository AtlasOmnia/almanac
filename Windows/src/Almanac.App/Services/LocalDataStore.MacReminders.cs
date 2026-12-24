using Almanac.App.Services;
using Almanac.Core;

namespace Almanac.App;

internal sealed record MacReminderGroup(string Title, IReadOnlyList<ReminderItem> Items);

internal sealed partial class LocalDataStore
{
    public const string MacReminderChangedMessage = "This reminder changed on your Mac. Here's the latest version.";
    private readonly HashSet<string> _macReminderIds = new(StringComparer.Ordinal);
    private System.Runtime.CompilerServices.ConditionalWeakTable<ReminderItem, MacCalendarReminder> _macReviewedReminders = new();

    public bool MacRemindersOnline => MacOnline && _macData?.RemindersAvailable == true;
    public string MacReminderStatus => _macData?.RemindersWarning ?? "";
    public int MacRemindersTotal => _macData?.RemindersTotal ?? 0;
    public MacCalendarReminder? GetMacReminderSnapshot(ReminderItem item) => item.IsMacReminder &&
        _macReviewedReminders.TryGetValue(item, out var raw) ? raw with { } : null;
    public string ReminderListTitle(ReminderItem item) => item.IsMacReminder
        ? GetMacReminderSnapshot(item)?.List ?? "" : ReminderLists.FirstOrDefault(c => c.Id == item.ListID && c.SourceID != "mac-reminders")?.Title ?? item.ListID;
    public IReadOnlyList<MacReminderGroup> MacReminderGroups => Reminders.Where(r => r.IsMacReminder && !r.IsCompleted)
        .GroupBy(ReminderListTitle, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => new MacReminderGroup(g.Key, g.OrderBy(r => r.Due is null).ThenBy(r => r.Due)
            .ThenBy(r => r.Title, StringComparer.Ordinal).ToArray())).ToArray();
    private IEnumerable<CalendarInfo> MacReminderLists => MacReminderGroups.Select(g =>
        new CalendarInfo(g.Items[0].ListID, g.Title, g.Items[0].ColorHex, "mac-reminders", "Mac reminders", false));

    public bool CanCompleteMacReminder(ReminderItem item) => !_disposed && !_demo && !_macWriting && IsPaired &&
        UseMacCalendars && MacRemindersOnline && item.IsMacReminder && !item.IsCompleted &&
        _macReminderIds.Contains(item.Id) && GetMacReminderSnapshot(item) is { Title.Length: > 0 };

    private static ReminderItem ProjectMacReminder(MacCalendarReminder raw)
    {
        if (string.IsNullOrEmpty(raw.Id)) throw new InvalidDataException("Almanac returned an invalid Mac reminder.");
        // Date-only due values are calendar dates, never UTC midnights shifted into the previous local day.
        DateTimeOffset? due = raw.Due is null ? null : raw.DueHasTime == true ? raw.DueTime :
            CalendarMath.Local(raw.DueDate!.Value.ToDateTime(TimeOnly.MinValue));
        return new ReminderItem($"mac-reminder:{raw.Id.Length}:{raw.Id}", raw.Title, due,
            due is not null && raw.DueHasTime == true, $"mac-reminder-list:{raw.List.Length}:{raw.List}",
            raw.Color ?? "", raw.Notes) { IsMacReminder = true };
    }

    // Completion is the only remote reminder mutation the gateway permits. No prewrite read, optimistic
    // local completion, Save(), id/title normalization, or automatic write retry is allowed here.
    public async Task<MacEditResult> CompleteMacReminderAsync(ReminderItem item, CancellationToken cancellationToken = default)
    {
        string blocked = "";
        MacCalendarReminder? reviewed = null;
        var setup = Dispatch(() =>
        {
            if (!CanCompleteMacReminder(item))
            {
                blocked = _macWriting ? "A Mac change is already in progress." : !IsPaired ? "Pair this device again to complete Mac reminders." :
                    MacStatus.Length > 0 ? MacStatus : "Connect to your Mac and refresh before completing this reminder.";
                return null;
            }
            reviewed = GetMacReminderSnapshot(item)!;
            var token = LoadSyncToken();
            if (string.IsNullOrEmpty(token)) { RevokeMacPairing(); blocked = "Pair this device again to complete Mac reminders."; return null; }
            _macWriting = true;
            ErrorChanged?.Invoke(this, EventArgs.Empty);
            return new MacEditSetup(_macEditEpoch, MacPairingIdentity(), ValidateServer(ServerUrl), token);
        });
        if (setup is null) return new(false, blocked);
        bool Current() => !_disposed && setup.Epoch == _macEditEpoch && IsPaired && UseMacCalendars && setup.Identity == MacPairingIdentity();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            using var http = new HttpClient(new BorrowedHttpClientHandler(_macTransport));
            var client = new MacCalendarClient(http, setup.Server, setup.Token);
            var response = await client.CompleteReminderAsync(reviewed!.Id, reviewed.Title, lifetime.Token).ConfigureAwait(false);
            if (response.Completed.Id != reviewed.Id) throw new InvalidDataException("Almanac returned an invalid reminder completion.");
            if (!Dispatch(Current)) return new(false, "The Mac source changed. Reload before trying again.");
            await RefreshMacCalendarsAsync(lifetime.Token).ConfigureAwait(false);
            return Dispatch(Current) ? new(true) : new(false, "The Mac source changed. Reload before trying again.");
        }
        catch (MacCalendarException e)
        {
            if (!Dispatch(Current)) return new(false, "The Mac source changed. Reload before trying again.");
            string message = e.Status == 409 ? MacReminderChangedMessage + "\n" + e.Message :
                e.IsUncertain ? e.Message + "\n" + MacUncertainMessage : e.Message;
            Dispatch(() =>
            {
                if (!Current()) return false;
                if (e.Status == 401) RevokeMacPairing();
                else if (e.Status == 503 || e.IsUncertain) { MacOnline = false; MacStatus = message; }
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            });
            if (e.Status == 409 || e.IsUncertain) await RefreshMacCalendarsAsync(lifetime.Token).ConfigureAwait(false);
            Dispatch(() => { if (Current() || e.Status == 401) SetError(e.Status == 401 ? message + "\nPair this device again." : message); return true; });
            return new(false, message, e.Status);
        }
        catch (Exception e)
        {
            string message = (e is OperationCanceledException ? "" : e.Message + "\n") + MacUncertainMessage;
            Dispatch(() =>
            {
                if (Current()) { MacOnline = false; MacStatus = message; SetError(message); Changed?.Invoke(this, EventArgs.Empty); }
                return true;
            });
            return new(false, message);
        }
        finally
        {
            if (!_disposed) Dispatch(() => { if (setup.Epoch == _macEditEpoch) _macWriting = false; ErrorChanged?.Invoke(this, EventArgs.Empty); return true; });
        }
    }
}
