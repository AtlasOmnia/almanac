using System.Globalization;
using Almanac.Core;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Almanac.App.ViewModels;

/// <summary>A detached draft. Only TrySave is permitted to modify the store.</summary>
public sealed partial class EventEditorViewModel : ObservableObject
{
    private readonly LocalDataStore _store;
    private CalEvent? _original;
    private readonly string _draftItemId = Guid.NewGuid().ToString();
    // Set when editing one date, or one date onward, of a repeating event.
    private readonly CalEvent? _occurrence;
    private readonly MacCalendarScope _occurrenceScope;
    public bool RepeatLocked => _occurrence is not null && _occurrenceScope == MacCalendarScope.Occurrence;
    /// <summary>Attachments to copy after saving an event split from its series.</summary>
    public string? CopyAttachmentsFrom => _occurrence is not null && _occurrence.SyncKey != AttachmentKey ? _occurrence.SyncKey : null;
    public string AttachmentKey => _original?.SyncKey ?? _draftItemId;
    private readonly CalEvent? _originalSnapshot;
    private readonly TravelSetting _originalTravel;
    private readonly bool _hadOriginalTravel;
    private string _title, _location, _notes, _url, _attendees, _emails, _alerts;
    private DateTimeOffset _startDate, _endDate;
    private TimeSpan _startTime, _endTime;
    private bool _allDay, _free, _leaveAlert, _blockTravel;
    private CalendarInfo? _calendar;
    private Recurrence _repeat;
    private TravelMode _travelMode;
    private Transport _transport;
    private double _fixedMinutes;
    private string _error = "";
    private ZoneChoice? _zone;
    public IReadOnlyList<ZoneChoice> ZoneChoices { get; private set; } = [];
    public ZoneChoice? Zone { get=>_zone; set { if(SetProperty(ref _zone,value)) { NotifyZonePreview(); OnPropertyChanged(nameof(CanEditTimedFields)); } } }
    public string? TimeZoneID { get=>Zone?.Id; set=>Zone=ZoneChoices.FirstOrDefault(z=>z.Id==value); }
    private TimeZoneInfo EditingZone => EventTimeZone.Resolve(TimeZoneID) ?? TimeZoneInfo.Local;
    public string YourTime
    {
        get
        {
            if(IsAllDay) return "";
            var start=EventTimeZone.FromWall(StartDate.Date.Add(StartTime),EditingZone);
            var end=EventTimeZone.FromWall(EndDate.Date.Add(EndTime),EditingZone);
            return EventTimeZone.NeedsLabel(TimeZoneID,TimeZoneInfo.Local,start)?"Your time: "+Fmt.Range(start,end,false):"";
        }
    }
    private void NotifyZonePreview() => OnPropertyChanged(nameof(YourTime));

    internal EventEditorViewModel(LocalDataStore store, CalEvent? original, DateTime date, MacCalendarScope? scope = null)
    {
        _store = store;
        if (original?.Series is not null)
        {
            _occurrence = original;
            _occurrenceScope = scope ?? throw new ArgumentException("Choose which dates of the repeating event to edit.", nameof(scope));
            if (LocalDataStore.IsWholeSeries(original, _occurrenceScope)) _draftItemId = original.ItemID;
            original = null;
        }
        _original = original;
        _originalSnapshot = original is null ? null : original with
        {
            Attendees = [.. original.Attendees],
            AttendeeEmails = [.. original.AttendeeEmails],
            AlarmMinutes = [.. original.AlarmMinutes]
        };
        var item = original ?? _occurrence ?? new CalEvent
        {
            TimeZoneID = EventTimeZone.LocalId,
            Title = "",
            Start = CalendarMath.Local(date),
            End = CalendarMath.Local(date.AddHours(1))
        };
        Calendars = store.Calendars.Where(c => c.Writable && !store.IsMacCalendar(c.Id)).ToArray();
        _calendar = Calendars.FirstOrDefault(c => c.Id == item.CalendarID) ?? Calendars.FirstOrDefault();
        _title = item.Title;
        _location = item.Location ?? "";
        _notes = item.Notes ?? "";
        _url = item.Url?.OriginalString ?? "";
        _attendees = string.Join(Environment.NewLine, item.Attendees);
        _emails = string.Join(Environment.NewLine, item.AttendeeEmails);
        _alerts = string.Join(", ", item.AlarmMinutes);
        ZoneChoices = EventTimeZone.Choices(item.TimeZoneID, item.Start);
        _zone = ZoneChoices.First(z=>z.Id==item.TimeZoneID);
        _startDate = CalendarMath.Local(CalendarMath.Wall(item.Start,EditingZone).Date);
        _endDate = CalendarMath.Local(item.IsAllDay ? EndDisplayDate(item) : CalendarMath.Wall(item.End,EditingZone).Date);
        _startTime = CalendarMath.Wall(item.Start,EditingZone).TimeOfDay;
        _endTime = CalendarMath.Wall(item.End,EditingZone).TimeOfDay;
        _allDay = item.IsAllDay;
        _free = item.IsFree;
        _repeat = RepeatLocked ? Recurrence.None : item.Recurrence ?? Recurrence.None;
        _hadOriginalTravel = store.Travel.TryGetValue(item.SyncKey, out var travel);
        _originalTravel = _hadOriginalTravel ? travel! with { } : new TravelSetting
        {
            Mode = original is null && _occurrence is null && store.AutomaticTravel ? TravelMode.Automatic : TravelMode.None,
            Transport = Enum.TryParse<Transport>(store.DefaultTransport, true, out var defaultTransport) ? defaultTransport : Transport.Driving
        };
        _travelMode = _originalTravel.Mode;
        _fixedMinutes = _originalTravel.FixedMinutes;
        _transport = _originalTravel.Transport;
        _leaveAlert = _originalTravel.LeaveAlert;
        _blockTravel = _originalTravel.BlockInCalendar;
    }

    internal void ApplyTemplate(CalEvent draft)
    {
        Title=draft.Title;Location=draft.Location??"";Notes=draft.Notes??"";Url=draft.Url?.AbsoluteUri??"";
        ZoneChoices=EventTimeZone.Choices(draft.TimeZoneID,draft.Start);OnPropertyChanged(nameof(ZoneChoices));
        Zone=ZoneChoices.First(z=>z.Id==draft.TimeZoneID);
        IsAllDay=draft.IsAllDay;StartDate=CalendarMath.Local(CalendarMath.Wall(draft.Start,EditingZone).Date);
        EndDate=CalendarMath.Local(CalendarMath.Wall(draft.End,EditingZone).Date);
        StartTime=CalendarMath.Wall(draft.Start,EditingZone).TimeOfDay;EndTime=CalendarMath.Wall(draft.End,EditingZone).TimeOfDay;
        if (draft.CalendarID.Length > 0)
        {
            Calendar=Calendars.FirstOrDefault(c=>c.Id==draft.CalendarID && c.Writable);
            if (Calendar is null) Error="The template calendar is unavailable. Choose a writable calendar explicitly.";
        }
        Alerts=string.Join(",",draft.AlarmMinutes);
    }
    public string Heading => _occurrence is not null ? _occurrenceScope == MacCalendarScope.Occurrence ? "Edit this event" : "Edit this and future events"
        : _original is null ? "New event" : "Edit event";
    public IReadOnlyList<CalendarInfo> Calendars { get; private set; }
    private static readonly IReadOnlyList<Recurrence> LocalRepeatChoices = Enum.GetValues<Recurrence>();
    private static readonly IReadOnlyList<Recurrence> MacCreateRepeatChoices =
        [Recurrence.None, Recurrence.Daily, Recurrence.Weekly, Recurrence.Monthly, Recurrence.Yearly];
    public IReadOnlyList<Recurrence> RepeatChoices => _original is null && IsMacDestination ? MacCreateRepeatChoices : LocalRepeatChoices;
    public IReadOnlyList<TravelMode> TravelChoices { get; } = Enum.GetValues<TravelMode>();
    public IReadOnlyList<Transport> TransportChoices { get; } = Enum.GetValues<Transport>();
    public string Title { get => _title; set => SetProperty(ref _title, value); }
    public string Location { get => _location; set => SetProperty(ref _location, value); }
    public string Notes { get => _notes; set => SetProperty(ref _notes, value); }
    public string Url { get => _url; set => SetProperty(ref _url, value); }
    public string Attendees { get => _attendees; set => SetProperty(ref _attendees, value); }
    public string AttendeeEmails { get => _emails; set => SetProperty(ref _emails, value); }
    public string Alerts { get => _alerts; set => SetProperty(ref _alerts, value); }
    public DateTimeOffset StartDate { get => _startDate; set { if(SetProperty(ref _startDate, value)) NotifyZonePreview(); } }
    public DateTimeOffset EndDate { get => _endDate; set { if(SetProperty(ref _endDate, value)) NotifyZonePreview(); } }
    public TimeSpan StartTime { get => _startTime; set { if(SetProperty(ref _startTime, value)) NotifyZonePreview(); } }
    public TimeSpan EndTime { get => _endTime; set { if(SetProperty(ref _endTime, value)) NotifyZonePreview(); } }
    public bool IsAllDay
    {
        get => _allDay;
        set
        {
            if (!SetProperty(ref _allDay, value)) return;
            if (value && EndDate.Date <= StartDate.Date) EndDate = CalendarMath.Local(StartDate.Date.AddDays(1));
            OnPropertyChanged(nameof(IsTimed));
            NotifyMacFields();
            NotifyZonePreview();
        }
    }
    public bool IsTimed => !IsAllDay;
    public bool IsFree { get => _free; set => SetProperty(ref _free, value); }
    public CalendarInfo? Calendar { get => _calendar; set { if (SetProperty(ref _calendar, value)) NotifyMacFields(); } }
    public Recurrence Repeat { get => _repeat; set => SetProperty(ref _repeat, value); }
    public TravelMode TravelMode { get => _travelMode; set => SetProperty(ref _travelMode, value); }
    public Transport Transport { get => _transport; set => SetProperty(ref _transport, value); }
    public double FixedMinutes { get => _fixedMinutes; set => SetProperty(ref _fixedMinutes, value); }
    public bool LeaveAlert { get => _leaveAlert; set => SetProperty(ref _leaveAlert, value); }
    public bool BlockInCalendar { get => _blockTravel; set => SetProperty(ref _blockTravel, value); }
    public string Error { get => _error; private set => SetProperty(ref _error, value); }
    public CalEvent? SavedEvent { get; private set; }
    public const string RoutingNotice = "Automatic travel needs a routing provider on Windows. The preference is saved, but no route estimate, leave alarm, or travel block is generated here.";

    /// <summary>Validate the complete draft before replacing an event or its travel metadata.</summary>
    public bool TrySave()
    {
        Error = "";
        if (_original?.IsMacEvent == true && !_store.CanEditMac(_original)) return Fail(_store.MacEditBlockReason(_original));
        if (_original?.IsMacEvent == true || (Calendar is not null && _store.IsMacCalendar(Calendar.Id)))
            return Fail("Mac calendar changes require the Mac editor.");
        if (_original is { Editable: false }) return Fail("This event is read-only.");
        if (_occurrence is not null && !_store.IsStored(_occurrence)) return Fail(LocalDataStore.SeriesChangedMessage);
        if (_original is not null && !_store.Calendars.Any(c => c.Id == _original.CalendarID && c.Writable))
            return Fail("The original calendar is read-only or no longer available.");
        if (string.IsNullOrWhiteSpace(Title)) return Fail("Enter an event title.");
        if (Calendar is null || !_store.Calendars.Any(c => c.Id == Calendar.Id && c.Writable))
            return Fail("Choose a writable calendar.");
        if (!Enum.IsDefined(Repeat) || !Enum.IsDefined(TravelMode) || !Enum.IsDefined(Transport))
            return Fail("Choose a valid repeat, travel mode, and transport.");
        Uri? link = null;
        if (!string.IsNullOrWhiteSpace(Url) && !Uri.TryCreate(Url.Trim(), UriKind.Absolute, out link))
            return Fail("Enter a complete, absolute URL, or leave the URL empty.");
        var alarms = new List<int>();
        foreach (var token in Alerts.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
                return Fail("Alerts must be whole minutes separated by commas (0 means at start; negative means after).");
            alarms.Add(minutes);
        }
        if (!double.IsFinite(FixedMinutes) || FixedMinutes < 1 || FixedMinutes > 10080 || FixedMinutes != Math.Truncate(FixedMinutes))
            return Fail("Travel duration must be a whole number from 1 to 10080 minutes.");
        if (StartTime < TimeSpan.Zero || StartTime >= TimeSpan.FromDays(1) || EndTime < TimeSpan.Zero || EndTime >= TimeSpan.FromDays(1))
            return Fail("Choose valid start and end times.");
        var startWall = StartDate.Date.Add(IsAllDay ? TimeSpan.Zero : StartTime);
        var endWall = EndDate.Date.Add(IsAllDay ? TimeSpan.Zero : EndTime);
        var zone = IsAllDay ? TimeZoneInfo.Local : EditingZone;
        var sameKind = _original is not null && IsAllDay == _original.IsAllDay && (IsAllDay || TimeZoneID == _original.TimeZoneID);
        var start = sameKind && StartDate.Date == CalendarMath.Wall(_original!.Start,zone).Date &&
            (IsAllDay || StartTime == CalendarMath.Wall(_original.Start,zone).TimeOfDay)
            ? _original.Start : EventTimeZone.FromWall(startWall,zone);
        var end = sameKind && EndDate.Date == (IsAllDay ? EndDisplayDate(_original!) : CalendarMath.Wall(_original!.End,zone).Date) &&
            (IsAllDay || EndTime == CalendarMath.Wall(_original!.End,zone).TimeOfDay)
            ? _original!.End : EventTimeZone.FromWall(endWall,zone);
        if (end <= start) return Fail(IsAllDay ? "The end date is exclusive and must be after the start date." : "The event must end after it starts.");
        var index = _original is null ? -1 : _store.Events.FindIndex(e => ReferenceEquals(e, _original));
        if (_original is not null)
        {
            // A second window, drag operation, or remote travel update must not be overwritten
            // by an older detached draft, even when the event's computed Id is unchanged.
            var hasTravel = _store.Travel.TryGetValue(_originalSnapshot!.SyncKey, out var currentTravel);
            if (index < 0 || !SameEvent(_original, _originalSnapshot) ||
                hasTravel != _hadOriginalTravel || (hasTravel && currentTravel != _originalTravel))
                return Fail("This event changed or was removed. Reopen it before editing.");
        }
        var item = (_original ?? new CalEvent { ItemID = _draftItemId }) with
        {
            Title = Title.Trim(),
            Location = EmptyToNull(Location),
            Notes = EmptyToNull(Notes),
            Url = link,
            CalendarID = Calendar.Id,
            Start = start,
            End = end,
            TimeZoneID = IsAllDay ? null : TimeZoneID,
            FloatingStart = !IsAllDay && TimeZoneID is null ? startWall : null,
            FloatingEnd = !IsAllDay && TimeZoneID is null ? endWall : null,
            IsAllDay = IsAllDay,
            IsFree = IsFree,
            Recurrence = Repeat == Recurrence.None ? null : Repeat,
            IsRecurring = _original is not null && Repeat == (_original.Recurrence ?? Recurrence.None)
                ? _original.IsRecurring : Repeat != Recurrence.None,
            AlarmMinutes = alarms,
            Attendees = Lines(Attendees),
            AttendeeEmails = Lines(AttendeeEmails)
        };
        // Clone, rather than reconstruct, so hidden block ids and leave-alarm metadata round-trip.
        var setting = _originalTravel with
        {
            Mode = TravelMode,
            FixedMinutes = (int)FixedMinutes,
            Transport = Transport,
            LeaveAlert = LeaveAlert,
            BlockInCalendar = BlockInCalendar
        };
        var hadTravel = _store.Travel.TryGetValue(item.SyncKey, out var previousTravel);
        var previousEvents = _occurrence is null ? null : _store.Events.ToList();
        if (_occurrence is not null)
        {
            if (_store.StageReplacement(_occurrence, _occurrenceScope, item) is not { } staged) return Fail(LocalDataStore.SeriesChangedMessage);
            item = staged;
        }
        else if (index < 0) _store.Events.Add(item); else _store.Events[index] = item;
        _store.Travel[item.SyncKey] = setting;
        try
        {
            _store.ClearError();
            _store.Save();
            if (_store.LastError is not null) throw new IOException(_store.LastError);
        }
        catch (Exception ex)
        {
            if (previousEvents is not null) _store.RestoreEvents(previousEvents);
            else if (index < 0) _store.Events.Remove(item); else _store.Events[index] = _original!;
            if (hadTravel) _store.Travel[item.SyncKey] = previousTravel!; else _store.Travel.Remove(item.SyncKey);
            return Fail("Could not save: " + ex.Message);
        }
        SavedEvent = item;
        return true;
    }

    private static bool SameEvent(CalEvent current, CalEvent snapshot) =>
        (current with
        {
            Attendees = snapshot.Attendees,
            AttendeeEmails = snapshot.AttendeeEmails,
            AlarmMinutes = snapshot.AlarmMinutes,
            SkippedDates = snapshot.SkippedDates
        }) == snapshot &&
        current.SkippedDates.SequenceEqual(snapshot.SkippedDates) &&
        current.Attendees.SequenceEqual(snapshot.Attendees) &&
        current.AttendeeEmails.SequenceEqual(snapshot.AttendeeEmails) &&
        current.AlarmMinutes.SequenceEqual(snapshot.AlarmMinutes);

    private static DateTime EndDisplayDate(CalEvent item)
    {
        var end = item.End.LocalDateTime;
        return item.IsAllDay && end.TimeOfDay != TimeSpan.Zero ? end.Date.AddDays(1) : end.Date;
    }

    private bool Fail(string message) { Error = message; return false; }
    private static string? EmptyToNull(string value) => value.Length == 0 ? null : value;
    private static List<string> Lines(string value) => value.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
}
