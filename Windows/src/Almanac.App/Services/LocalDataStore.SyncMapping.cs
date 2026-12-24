using Almanac.Core;

namespace Almanac.App;

internal sealed partial class LocalDataStore
{
    public string CalendarKey(string calendarIdOrKey) => IsMacCalendar(calendarIdOrKey) ? calendarIdOrKey :
        Calendars.FirstOrDefault(c => c.Id == calendarIdOrKey)?.StableKey ?? calendarIdOrKey;
    private string DeviceCalendar(string key) => Calendars.FirstOrDefault(c => c.StableKey == key)?.Id ?? key;
    public bool IsCalendarHidden(string id) => HiddenCalendars.Contains(id) || HiddenCalendars.Contains(CalendarKey(id));
    public void SetCalendarHidden(string id, bool hidden)
    {
        HiddenCalendars.Remove(id);
        HiddenCalendars.Remove(CalendarKey(id));
        if (hidden) HiddenCalendars.Add(CalendarKey(id));
        Save();
    }
    public void ActivateSet(string idOrName) { ActiveSet = idOrName; Save(); }
    public bool IsCalendarVisible(CalEvent item)
    {
        if (IsCalendarHidden(item.CalendarID)) return false;
        if (string.IsNullOrEmpty(ActiveSet)) return true;
        var set = Sets.FirstOrDefault(s => s.Id == ActiveSet || s.Name == ActiveSet);
        return set is not null && SetKeys(set).Contains(CalendarKey(item.CalendarID), StringComparer.Ordinal);
    }

    private List<string> SetKeys(CalendarSet set) => set.Calendars
        .Concat(set.CalendarKeys.Where(k => !Calendars.Any(c => c.StableKey == k)))
        .Select(CalendarKey).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();

    private void NormalizeSets()
    {
        foreach (var set in Sets)
        {
            if (!Guid.TryParseExact(set.Id, "D", out var id)) throw new InvalidDataException("Calendar-set identity must be a UUID.");
            set.Id = id.ToString("D");
            set.CalendarKeys = SetKeys(set);
        }
    }

    private AlmanacSyncData CaptureSyncData() => new()
    {
        ThemeSelection = _themeSelection,
        Templates = Templates.ToList(),
        Preferences = SharedPreferences,
        HiddenCalendarKeys = new(HiddenCalendars.Select(CalendarKey), StringComparer.Ordinal),
        CalendarSets = Sets.Select(s => new SyncedCalendarSet
        { Id = s.Id, Name = s.Name, CalendarKeys = SetKeys(s) }).ToList(),
        Travel = new(Travel, StringComparer.Ordinal)
    };

    private string LocalFingerprint() => AlmanacSyncAdapter.Encode(AlmanacSyncAdapter.Collect(CaptureSyncData()));

    private string ApplyRemoteRecord(SyncRecord record, IDictionary<string, LocalItem> baseline)
    {
        var current = AlmanacSyncAdapter.Collect(CaptureSyncData());
        baseline.TryGetValue(record.Id, out var original);
        current.TryGetValue(record.Id, out var present);
        var data = CaptureSyncData();
        var canonical = AlmanacSyncAdapter.Apply(data, record);
        if (record.Type != "theme" && original != present)
        {
            // A UI edit arrived while HTTP was in flight. Remember the remote baseline but keep
            // the newer local edit; the next diff will send it with a monotonic timestamp.
            _scheduler?.LocalChanged();
            return canonical;
        }
        switch (record.Type)
        {
            // An accepted remote theme is authoritative, including during an in-flight UI edit.
            // Do not use the local setter: it schedules a push and would cause an echo.
            case "theme": _themeSelection = data.ThemeSelection; break;
            case "template": Templates = data.Templates; break;
            case "prefs": SharedPreferences = data.Preferences; break;
            case "hiddenCalendars":
                HiddenCalendars = new(data.HiddenCalendarKeys.Select(DeviceCalendar), StringComparer.Ordinal);
                break;
            case "calendarSet":
                var removed = Sets.FirstOrDefault(s => Guid.Parse(s.Id) == Guid.Parse(record.Id[12..]));
                Sets = data.CalendarSets.Select(s => new CalendarSet
                {
                    Id = s.Id,
                    Name = s.Name,
                    CalendarKeys = s.CalendarKeys,
                    Calendars = s.CalendarKeys.Select(DeviceCalendar).ToList()
                }).ToList();
                if (removed is not null && record.Deleted && (ActiveSet == removed.Id || ActiveSet == removed.Name)) ActiveSet = "";
                break;
            case "travel": Travel = data.Travel; break;
        }
        var after = AlmanacSyncAdapter.Collect(CaptureSyncData());
        if (after.TryGetValue(record.Id, out var applied)) baseline[record.Id] = applied;
        else baseline.Remove(record.Id);
        _lastLocalFingerprint = LocalFingerprint();
        _remoteChanged = true;
        return canonical;
    }
}
