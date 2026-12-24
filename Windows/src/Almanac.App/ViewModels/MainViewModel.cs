using Almanac.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Almanac.App.ViewModels;

internal sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private DateTime _selectedDate = DateTime.Today;
    private string _mode = "Week";
    private int _daysCount = DaysRange.DefaultCount;
    private bool _showCalendarReminders = true;
    private readonly DevicePreferencesStore _devicePreferences;
    private bool _showReminders;
    private string _searchText = "";
    public string SearchText { get => _searchText; set { if (SetProperty(ref _searchText, value)) { StartSearch(); Refresh(); } } }
    private string _quickText = "";
    private long _quickRevision;
    private bool _quickSubmitting;
    private string _message = "";
    private string? _uiError;
    private readonly NaturalLanguageParser _parser = new();
    public IReadOnlyList<ZoneChoice> QuickZoneChoices { get; } = EventTimeZone.Choices(EventTimeZone.LocalId,DateTimeOffset.Now);
    private ZoneChoice? _quickZone;
    public ZoneChoice? QuickZone { get=>_quickZone; set { if(SetProperty(ref _quickZone,value)) { ++_quickRevision; OnPropertyChanged(nameof(Preview)); } } }
    private ParsedItem ParseQuick(string text)
    {
        var parsed=new NaturalLanguageParser().Parse(text);
        return parsed.Kind==ItemKind.Event ? new NaturalLanguageParser(timeZone:EventTimeZone.Resolve(QuickZone?.Id)).Parse(text) : parsed;
    }

    internal MainViewModel(LocalDataStore store, DevicePreferencesStore? devicePreferences = null)
    {
        Store = store;
        _quickZone = QuickZoneChoices.First(z=>z.Id==EventTimeZone.LocalId);
        // The window supplies the real device root. Standalone/test VMs default to no disk I/O.
        _devicePreferences = store.IsDemo ? new DevicePreferencesStore() : devicePreferences ?? new DevicePreferencesStore();
        _mode = _devicePreferences.Current.LastViewMode;
        _daysCount = _devicePreferences.Current.DaysCount;
        _showCalendarReminders = _devicePreferences.Current.ShowCalendarReminders;
        _uiError = _devicePreferences.LastError;
        Store.Changed += StoreChanged;
        Store.ErrorChanged += ErrorChanged;
        Store.MacEventMutationReloaded += MacEventMutationReloaded;
        PreviousCommand = new RelayCommand(() => Step(-1));
        NextCommand = new RelayCommand(() => Step(1));
        TodayCommand = new RelayCommand(() => SelectDate(DateTime.Today));
        ToggleRemindersCommand = new RelayCommand(() => ShowReminders = !ShowReminders);
        AddQuickCommand = new AsyncRelayCommand(AddQuickAsync);
        RefreshCommand = new AsyncRelayCommand(() => RefreshMacRangeAsync(force: true));
        ClearErrorCommand = new RelayCommand(() => { _uiError = null; Store.ClearError(); NotifyError(); });
    }

    internal LocalDataStore Store { get; }
    public RelayCommand PreviousCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand TodayCommand { get; }
    public RelayCommand ToggleRemindersCommand { get; }
    public AsyncRelayCommand AddQuickCommand { get; }
    public Func<CalEvent, Task<MacCalendarScope?>>? MacScopeRequested { get; set; }
    public RelayCommand ClearErrorCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public Task MacRefreshTask { get; private set; } = Task.CompletedTask;
    public event EventHandler? Refreshed;
    internal event Action<CalEvent, object>? DetailsRequested;
    internal event Action<CalEvent?, DateTime>? EditorRequested;
    public DateTime SelectedDate => _selectedDate;
    public int ListSpan { get; private set; } = Agenda.DefaultSpan;
    public void ExtendList() { ListSpan = Math.Min(Agenda.MaxSpan, ListSpan + 30); Refresh(); StartMacRangeRefresh(); }
    public IReadOnlyList<AgendaDay> AgendaDays => Agenda.Days(VisibleEvents,
        ShowCalendarReminders ? Store.Reminders : [], SelectedDate, ListSpan);
    public string Mode
    {
        get => _mode;
        set
        {
            if (!SetProperty(ref _mode, DevicePreferences.NormalizeMode(value))) return;
            SaveDevicePreferences();
            Refresh();
            StartMacRangeRefresh();
        }
    }
    public int DaysCount
    {
        get => _daysCount;
        set
        {
            if (!SetProperty(ref _daysCount, DaysRange.ClampCount(value))) return;
            SaveDevicePreferences();
            Refresh();
            StartMacRangeRefresh();
        }
    }
    public bool ShowCalendarReminders
    {
        get => _showCalendarReminders;
        set
        {
            if (!SetProperty(ref _showCalendarReminders, value)) return;
            SaveDevicePreferences();
            Refresh();
        }
    }
    public DayOfWeek FirstDayOfWeek => System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
    public bool ShowReminders
    {
        get => _showReminders;
        set { if (SetProperty(ref _showReminders, value)) Refresh(); }
    }
    public string Heading => Mode switch
    {
        "Day" => SelectedDate.ToString("dddd, MMMM d, yyyy"),
        "Year" => SelectedDate.ToString("yyyy"),
        "List" => $"{SelectedDate:MMM d} – {SelectedDate.AddDays(ListSpan-1):MMM d, yyyy}",
        "Week" => $"{Days[0]:MMM d} – {Days[^1]:MMM d, yyyy}",
        "Days" => DaysCount == 1 ? SelectedDate.ToString("dddd, MMMM d, yyyy") : $"{Days[0]:MMM d} – {Days[^1]:MMM d, yyyy}",
        _ => SelectedDate.ToString("MMMM yyyy")
    };
    public DateTime[] Days => Mode switch
    {
        "Day" => [SelectedDate.Date],
        "List" => Enumerable.Range(0, ListSpan).Select(i => SelectedDate.AddDays(i)).ToArray(),
        "Days" => DaysRange.StartingAt(SelectedDate, DaysCount),
        _ => DaysRange.Week(SelectedDate, FirstDayOfWeek)
    };
    public string QuickText
    {
        get => _quickText;
        set { if (SetProperty(ref _quickText, value)) { ++_quickRevision; OnPropertyChanged(nameof(Preview)); OnPropertyChanged(nameof(Message)); } }
    }
    public string Message { get => _message; private set => SetProperty(ref _message, value); }
    public string Preview
    {
        get
        {
            if (string.IsNullOrWhiteSpace(QuickText)) return "";
            try
            {
                var p = ParseQuick(QuickText);
                var parts = new List<string> { $"{p.Kind}: {p.Title}" };
                if (p.Start is { } start)
                    parts.Add(p.Kind == ItemKind.Event && p.End is { } end
                        ? Fmt.Range(start, end, p.IsAllDay, EventTimeZone.Resolve(QuickZone?.Id))
                        : p.HasTime ? $"{Fmt.Day(start)} {Fmt.Time(start)}" : Fmt.Day(start));
                if(p.Kind==ItemKind.Event&&!p.IsAllDay) parts.Add(QuickZone?.Label??"Floating");
                if (!string.IsNullOrWhiteSpace(p.Location)) parts.Add(p.Location);
                if (p.Attendees.Count > 0) parts.Add(string.Join(", ", p.Attendees));
                if (p.Recurrence != Recurrence.None) parts.Add($"Repeats {p.Recurrence}");
                if (p.AlertMinutes is { } alarm) parts.Add($"Alert {alarm} min before");
                parts.Add(ResolveCalendar(p.CalendarHint)?.Title ?? "No writable calendar");
                return string.Join("  ·  ", parts);
            }
            catch (Exception e) { return "Preview: " + e.Message; }
        }
    }
    public string ErrorMessage => Store.LastError ?? _uiError ?? "";
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public string SyncStatus => Store.SyncStatus;
    public string MacStatus => Store.MacStatus;
    public string MacOfflineBanner => Store.MacOfflineBanner;
    public bool HasMacOfflineBanner => MacOfflineBanner.Length > 0;
    // Wide enough for search (a year back, two ahead) and any view of the selected date.
    public IEnumerable<CalEvent> VisibleEvents
    {
        get
        {
            var today = DateTime.Today;
            var from = (SelectedDate < today ? SelectedDate : today).AddDays(-400);
            var to = (SelectedDate > today ? SelectedDate : today).AddDays(800);
            return Store.EventsBetween(CalendarMath.Local(from), CalendarMath.Local(to)).Where(Store.IsCalendarVisible);
        }
    }
    public IReadOnlyList<CalEvent> EventsOn(DateTime date) => Store.EventsBetween(CalendarMath.Local(date.Date), CalendarMath.Local(date.Date.AddDays(1)))
        .Where(Store.IsCalendarVisible)
        .Where(e => CalendarViewLayout.OnDay(e, date)).OrderByDescending(e => e.IsAllDay).ThenBy(e => e.Start).ToArray();

    public IReadOnlyList<CalendarReminder> CalendarRemindersOn(DateTime date, DateTimeOffset? now = null,
        TimeZoneInfo? zone = null) => ReminderPlacement.OnDay(Store.Reminders, date,
            now ?? DateTimeOffset.Now, ShowCalendarReminders, zone);

    // Store construction captures the UI dispatcher. It loads local data and owns its scheduler;
    // this awaited launch hook performs initial paired sync without blocking the UI thread.
    public async Task InitializeAsync()
    {
        Refresh();
        if (Store.IsPaired)
        {
            try { await Store.SyncNowAsync(); }
            catch (Exception e) { ReportError("Launch sync: " + e.Message); }
        }
        await (MacRefreshTask = RefreshMacRangeAsync());
    }

    public (DateTimeOffset Start, DateTimeOffset End) MacVisibleRange
    {
        get
        {
            DateTime start, end;
            if (Mode == "Year") { start = new(SelectedDate.Year, 1, 1); end = start.AddYears(1); }
            else if (Mode == "Month")
            {
                var grid = CalendarMath.MonthGrid(CalendarMath.Local(SelectedDate));
                start = grid[0].LocalDateTime.Date;
                end = grid[^1].LocalDateTime.Date.AddDays(1);
            }
            else { start = Days[0].Date; end = Days[^1].Date.AddDays(1); }
            return (CalendarMath.Local(start), CalendarMath.Local(end));
        }
    }
    private void StartMacRangeRefresh() => MacRefreshTask = RefreshMacRangeAsync();
    private async Task RefreshMacRangeAsync(bool force = false)
    {
        try
        {
            var range = MacVisibleRange;
            await Store.SetMacVisibleRangeAsync(range.Start, range.End, force);
        }
        catch (Exception e) { ReportError("Mac calendar refresh: " + e.Message); }
    }

    public void SelectDate(DateTime date, string? mode = null)
    {
        ListSpan = Agenda.DefaultSpan;
        _selectedDate = date.Date;
        OnPropertyChanged(nameof(SelectedDate));
        if (mode is not null)
        {
            _mode = DevicePreferences.NormalizeMode(mode);
            SaveDevicePreferences();
        }
        OnPropertyChanged(nameof(Mode));
        Refresh();
        StartMacRangeRefresh();
    }
    private void Step(int direction) => SelectDate(Mode switch
    {
        "List" => SelectedDate.AddDays(direction * 30),
        "Day" => SelectedDate.AddDays(direction),
        "Days" => DaysRange.Move(SelectedDate, DaysCount, direction),
        "Month" => SelectedDate.AddMonths(direction),
        "Year" => SelectedDate.AddYears(direction),
        _ => SelectedDate.AddDays(direction * 7)
    });
    private void SaveDevicePreferences()
    {
        if (!_devicePreferences.Save(new DevicePreferences
        {
            LastViewMode = Mode,
            DaysCount = DaysCount,
            ShowCalendarReminders = ShowCalendarReminders
        })) ReportError(_devicePreferences.LastError ?? "Device preferences could not be saved.");
    }
    public void ShowDetails(CalEvent item, object anchor) => DetailsRequested?.Invoke(item, anchor);
    public async Task<CalEvent> LoadDetailsAsync(CalEvent item)
    {
        if (!item.IsMacEvent) return item;
        var result = await Store.GetMacDetailAsync(item);
        if (!result.Success || result.Event is null) { ReportError(result.Message); return item; }
        return Store.ReviewMacDetail(item, result.Event) ?? item;
    }
    public void Edit(CalEvent? item, DateTime date) => EditorRequested?.Invoke(item, date);
    public void ReportError(string message) { _uiError = message; NotifyError(); }
    private void NotifyError() { OnPropertyChanged(nameof(ErrorMessage)); OnPropertyChanged(nameof(HasError)); OnPropertyChanged(nameof(SyncStatus)); OnPropertyChanged(nameof(MacStatus)); OnPropertyChanged(nameof(MacOfflineBanner)); OnPropertyChanged(nameof(HasMacOfflineBanner)); }
    public void Refresh() { OnPropertyChanged(nameof(Heading)); OnPropertyChanged(nameof(Days)); NotifyError(); Refreshed?.Invoke(this, EventArgs.Empty); }
    private void StoreChanged(object? sender, EventArgs e) => Refresh();
    private void ErrorChanged(object? sender, EventArgs e) => NotifyError();

    private CalendarInfo? ResolveCalendar(string? hint) => Store.Calendars.Where(c => c.Writable)
        .OrderByDescending(c => hint is not null && (c.Title.Contains(hint, StringComparison.OrdinalIgnoreCase) || c.Id.Contains(hint, StringComparison.OrdinalIgnoreCase)))
        .ThenByDescending(c => c.Id == Store.MacDefaultCalendarId)
        .FirstOrDefault();

    public bool AddReminder(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            var p = _parser.Parse(text, ItemKind.Reminder);
            var item = new ReminderItem(Guid.NewGuid().ToString(), p.Title, p.Start, p.HasTime, "personal", "#26A269");
            Store.Reminders.Add(item);
            return Persist(() => Store.Reminders.Remove(item));
        }
        catch (Exception e) { ReportError(e.Message); return false; }
    }
    public async Task AddQuickAsync()
    {
        if (_quickSubmitting || string.IsNullOrWhiteSpace(QuickText)) return;
        _quickSubmitting = true;
        var revision = _quickRevision;
        var submittedText = QuickText;
        try
        {
            var p = ParseQuick(submittedText.Trim());
            if (p.Kind == ItemKind.Reminder)
            {
                if (!AddReminder(submittedText)) return;
            }
            else
            {
                var calendar = ResolveCalendar(p.CalendarHint) ?? throw new InvalidOperationException("No writable calendar is available.");
                var start = p.Start ?? CalendarMath.Local(SelectedDate.AddHours(Math.Min(23, DateTime.Now.Hour + 1)));
                var item = new CalEvent
                {
                    TimeZoneID = p.IsAllDay ? null : QuickZone?.Id,
                    FloatingStart = !p.IsAllDay && QuickZone?.Id is null ? start.LocalDateTime : null,
                    FloatingEnd = !p.IsAllDay && QuickZone?.Id is null ? (p.End ?? start.AddHours(1)).LocalDateTime : null,
                    Title = p.Title,
                    Start = start,
                    End = p.End ?? (p.IsAllDay ? start.AddDays(1) : start.AddHours(1)),
                    IsAllDay = p.IsAllDay,
                    Location = p.Location,
                    CalendarID = calendar.Id,
                    Attendees = p.Attendees.ToList(),
                    Url = p.Url,
                    Recurrence = p.Recurrence == Recurrence.None ? null : p.Recurrence,
                    IsRecurring = p.Recurrence != Recurrence.None,
                    AlarmMinutes = p.AlertMinutes is { } a ? [a] : []
                };
                if (Store.IsMacCalendar(calendar.Id))
                {
                    var result = await Store.CreateMacEventAsync(new()
                    {
                        Title = item.Title, Calendar = calendar.Id, AllDay = item.IsAllDay,
                        Start = item.IsAllDay ? item.Start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : item.Start.ToString("O"),
                        End = item.IsAllDay ? item.End.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : item.End.ToString("O"),
                        TimeZone = item.TimeZoneID, Location = item.Location, Url = item.Url?.OriginalString,
                        AlertMinutes = p.AlertMinutes, Recurrence = item.Recurrence?.ToString().ToLowerInvariant()
                    });
                    if (!result.Success) { ReportError(result.Message); return; }
                }
                else
                {
                    Store.Events.Add(item);
                    if (!Persist(() => Store.Events.Remove(item))) return;
                }
                SelectDate(start.LocalDateTime);
            }
            if (_quickRevision == revision) QuickText = "";
            Message = $"Added “{p.Title}”.";
        }
        catch (Exception e) { ReportError("Could not add: " + e.Message); }
        finally { _quickSubmitting = false; }
    }
    /// <summary>Replace by stable ID, not record equality: a popup may hold a pre-edit snapshot.</summary>
    public bool UpdateReminder(ReminderItem edited)
    {
        if (edited.IsMacReminder) return false;
        int index = Store.Reminders.FindIndex(r => !r.IsMacReminder && r.Id == edited.Id);
        if (index < 0) return false;
        if (string.IsNullOrWhiteSpace(edited.Title) || string.IsNullOrWhiteSpace(edited.ListID))
        {
            ReportError("Reminder title and list are required.");
            return false;
        }
        if (!ThemeColor.TryParse(edited.ColorHex, out _))
        {
            ReportError("The reminder list color is invalid.");
            return false;
        }
        var previous = Store.Reminders[index];
        Store.Reminders[index] = edited with { Title = edited.Title.Trim(), ListID = edited.ListID.Trim(),
            DueHasTime = edited.Due is not null && edited.DueHasTime };
        return Persist(() => Store.Reminders[index] = previous);
    }
    public bool CanCompleteReminder(ReminderItem item) => !item.IsMacReminder || Store.CanCompleteMacReminder(item);
    public async Task<bool> CompleteReminderAsync(ReminderItem item)
    {
        if (!item.IsMacReminder) return CompleteReminder(item);
        var result = await Store.CompleteMacReminderAsync(item);
        if (!result.Success) ReportError(result.Message);
        return result.Success;
    }
    // Local-only compatibility API. Both UI entry points use the async router above.
    public bool CompleteReminder(ReminderItem item)
    {
        if (item.IsMacReminder) return false;
        var current = Store.Reminders.FirstOrDefault(r => !r.IsMacReminder && r.Id == item.Id);
        return current is not null && (current.IsCompleted || UpdateReminder(current with { IsCompleted = true }));
    }
    public bool DeleteReminder(ReminderItem item)
    {
        if (item.IsMacReminder) return false;
        int index = Store.Reminders.FindIndex(r => !r.IsMacReminder && r.Id == item.Id);
        if (index < 0) return false;
        var previous = Store.Reminders[index];
        Store.Reminders.RemoveAt(index);
        return Persist(() => Store.Reminders.Insert(index, previous));
    }
    public void Delete(CalEvent item)
    {
        if (Store.IsMacEvent(item)) return; // async confirmation path only
        if (!CanEdit(item)) return;
        int index = Store.Events.IndexOf(item);
        if (index < 0) return;
        var key = item.SyncKey;
        Store.Travel.TryGetValue(key, out var travel);
        Store.Events.RemoveAt(index);
        bool removeTravel = !Store.Events.Any(e => e.SyncKey == key);
        if (removeTravel) Store.Travel.Remove(key);
        Persist(() => { Store.Events.Insert(index, item); if (removeTravel && travel is not null) Store.Travel[key] = travel; });
    }
    public bool DeleteOccurrence(CalEvent item, MacCalendarScope scope)
    {
        if (!CanEdit(item) || item.Series is null) return false;
        Store.ClearError();
        return Store.DeleteOccurrence(item, scope);
    }
    private async Task<bool> MoveOrResizeOccurrenceAsync(CalEvent item, int minutes, int days, bool resize)
    {
        if (!CanEdit(item) || !Store.IsStored(item)) { Refresh(); return false; }
        var (start, end) = resize ? (item.Start, DragMath.Resized(item.Start, item.End, minutes)) : DragMath.Moved(item.Start, item.End, minutes, days);
        if (start == item.Start && end == item.End) return true;
        var scope = MacScopeRequested is null ? null : await MacScopeRequested(item);
        if (scope is null) { Refresh(); return false; }
        Store.ClearError();
        var saved = Store.ReplaceOccurrence(item, scope.Value, item with { Start = start, End = end });
        if (saved is not null)
            try { await Task.Run(() => Store.CopyAttachments(item.SyncKey, saved.SyncKey)); }
            catch (Exception e) { ReportError("The event moved, but its attachments could not be copied: " + e.Message); }
        Refresh();
        return saved is not null;
    }
    public bool CanEdit(CalEvent item) => Store.IsMacEvent(item) ? Store.CanEditMac(item) : item.Editable && Store.Calendars.Any(c => c.Id == item.CalendarID && c.Writable);
    public void MoveOrResize(CalEvent item, int minutes, int days, bool resize)
    {
        if (Store.IsMacEvent(item)) return; // never let a provider projection reach synchronous Save
        if (!CanEdit(item) || !Store.Events.Contains(item)) return;
        var oldStart = item.Start;
        var oldEnd = item.End;
        if (resize) item.End = DragMath.Resized(item.Start, item.End, minutes);
        else (item.Start, item.End) = DragMath.Moved(item.Start, item.End, minutes, days);
        Persist(() => { item.Start = oldStart; item.End = oldEnd; });
    }
    public async Task<bool> DeleteMacAsync(CalEvent item, MacCalendarScope? scope)
    {
        var reviewed = Store.GetMacSnapshot(item);
        if (reviewed is null) return false;
        var result = await Store.DeleteMacEventAsync(item, reviewed, scope);
        if (!result.Success) ReportError(result.Message);
        return result.Success;
    }
    public async Task<bool> MoveOrResizeAsync(CalEvent item, int minutes, int days, bool resize)
    {
        if (item.Series is not null) return await MoveOrResizeOccurrenceAsync(item, minutes, days, resize);
        if (!Store.IsMacEvent(item)) { MoveOrResize(item, minutes, days, resize); return true; }
        // Capture before prompting: a refresh while the prompt is open cannot advance expect.
        var reviewed = Store.GetMacSnapshot(item);
        if (reviewed is null || !Store.CanEditMac(item)) { ReportError(Store.MacEditBlockReason(item)); Refresh(); return false; }
        if (!resize && days == 0 && (reviewed.AllDay || minutes == 0)) return true;
        MacCalendarScope? scope = null;
        if (reviewed.Recurring)
        {
            scope = MacScopeRequested is null ? null : await MacScopeRequested(item);
            if (scope is null) { Refresh(); return false; }
        }
        var times = reviewed.AllDay
            ? (Start: CalendarMath.Local(reviewed.Start.Date.AddDays(days)), End: CalendarMath.Local(reviewed.End.Date.AddDays(days)))
            : resize ? (Start: item.Start, End: DragMath.Resized(item.Start, item.End, minutes))
            : DragMath.Moved(item.Start, item.End, minutes, days);
        // The renderer restores its preview BEFORE calling us, including absolute rounded resize ends.
        // Do not optimistically mutate the projection; failure/cancel therefore always snaps back.
        var result = await Store.UpdateMacEventAsync(item, reviewed, new()
        {
            // All-day Month moves shift calendar dates and the exclusive end, never elapsed DST duration.
            Start = reviewed.AllDay ? times.Start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : times.Start.ToString("O"),
            End = reviewed.AllDay ? times.End.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : times.End.ToString("O")
        }, scope);
        if (!result.Success) ReportError(result.Message);
        Refresh();
        return result.Success;
    }
    private bool Persist(Action rollback)
    {
        // Save reports errors instead of throwing. Retain an existing banner while
        // clearing the store's status to distinguish failure from a successful retry.
        _uiError ??= Store.LastError;
        Store.ClearError();
        Store.Save();
        if (Store.LastError is null) return true;
        rollback();
        Refresh();
        return false;
    }
    public int TravelMinutes(CalEvent item)
    {
        if (!Store.Travel.TryGetValue(item.SyncKey, out var setting)) return 0;
        // No route estimates are fabricated. Automatic mode requires a future route provider.
        return setting.Mode == TravelMode.Fixed ? Math.Max(0, setting.FixedMinutes) : 0;
    }
    public void Dispose() { CancelSearch(); Store.Changed -= StoreChanged; Store.ErrorChanged -= ErrorChanged; Store.MacEventMutationReloaded -= MacEventMutationReloaded; }
}
