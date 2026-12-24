using System.Globalization;
using System.Text;
using Almanac.Core;

namespace Almanac.App.ViewModels;

public sealed partial class EventEditorViewModel
{
    private MacCalendarEvent? _macReviewed;
    private bool _initialized, _macDetailLoaded, _asyncSaving;
    private string? _scopeChoice;
    public bool IsMacDestination => _original?.IsMacEvent == true || Calendar is not null && _store.IsMacCalendar(Calendar.Id);
    public bool IsEditorReadOnly => _original?.IsMacEvent == true && (!_macDetailLoaded || !_store.CanEditMac(_original));
    public bool CanEditFields => !IsEditorReadOnly;
    public bool CanEditTimedFields => CanEditFields && IsTimed;
    public bool SupportsLocalFields => !IsMacDestination && CanEditFields;
    public bool CanChangeRepeat => CanEditFields && !RepeatLocked && (!IsMacDestination || _original is null);
    public bool CanChooseScope => CanEditFields && RequiresScope;
    // Swift's prefix is at most 2000 characters; count scalars conservatively so supplementary
    // characters and combining sequences cannot turn a potentially incomplete preview editable.
    public bool MacNotesMayBeTruncated => _macReviewed?.Notes?.EnumerateRunes().Count() >= 2000;
    public bool NotesReadOnly => IsEditorReadOnly || MacNotesMayBeTruncated;
    public string NotesNotice => MacNotesMayBeTruncated
        ? "This is a potentially truncated Mac notes preview (2000 characters or more). Notes are read-only here to protect unseen content. Change the full notes in its own app."
        : "";
    public string AccessExplanation => !IsEditorReadOnly || _original is null ? "" :
        _store.MacEditBlockReason(_original) is { Length: > 0 } reason ? reason : "Mac event details could not be loaded. Reload before editing.";
    internal void RefreshMacAccess() => NotifyMacFields();
    public bool RequiresScope => _macReviewed?.Recurring == true;
    public IReadOnlyList<string> ScopeChoices { get; } = ["This event", "This and future events"];
    public string? ScopeChoice { get => _scopeChoice; set => SetProperty(ref _scopeChoice, value); }
    public string MacAttachmentText => _macReviewed is { Attachments: > 0 } raw ? $"{raw.Attachments} files on your Mac" : "";
    public bool CanSave => Calendar is not null && !_asyncSaving && (!IsMacDestination || (_original is null ?
        _store.CanCreateMac : _macDetailLoaded && _store.CanEditMac(_original)));

    // Called once BEFORE showing the editor. The fetched detail is what the visible draft reviews.
    // Neither background refresh nor Save may advance this reference/expect.
    public async Task InitializeAsync()
    {
        if (_initialized) return;
        _initialized = true;
        if (_original is null || _original.IsMacEvent)
        {
            Calendars = _store.Calendars.Where(c => _original is null ? c.Writable : c.SourceID == "mac").ToArray();
            if (_original?.IsMacEvent == true && !Calendars.Any(c => c.Id == _original.CalendarID))
                Calendars = Calendars.Append(new CalendarInfo(_original.CalendarID, _original.CalendarID, "#64748B", "mac", "Mac calendars", false)).ToArray();
            OnPropertyChanged(nameof(Calendars));
            Calendar = Calendars.FirstOrDefault(c => c.Id == (_original?.CalendarID ?? _occurrence?.CalendarID ?? _store.MacDefaultCalendarId)) ?? Calendars.FirstOrDefault();
        }
        if (_original?.IsMacEvent == true)
        {
            _macReviewed = _store.GetMacSnapshot(_original);
            if (_macReviewed is not null) ApplyMacDetail(_macReviewed);
            _macDetailLoaded = false; // A cached/range summary is not a successful rich-detail read.
            // Read-only calendars may still return rich detail. Offline editors retain their reviewed cache.
            if (_store.MacOnline) await LoadMacDetailAsync();
            if (!_store.CanEditMac(_original)) Error = _store.MacEditBlockReason(_original);
        }
        NotifyMacFields();
    }

    private async Task LoadMacDetailAsync()
    {
        if (_original is null) return;
        var loaded = await _store.GetMacDetailAsync(_original);
        if (!loaded.Success || loaded.Event is null) { _macDetailLoaded = false; Error = loaded.Message; return; }
        var previous = _macReviewed;
        ApplyMacDetail(loaded.Event);
        if (previous is not null && (previous.ToExpect() != loaded.Event.ToExpect() || previous.ToReference() != loaded.Event.ToReference()))
            Error = LocalDataStore.MacChangedMessage;
    }

    private void ApplyMacDetail(MacCalendarEvent raw)
    {
        // After a 409 the occurrence may have moved. Adopt only a projection whose raw identity
        // matches the detail now visibly reviewed, never one selected by title or display time.
        _original = _original is null ? null : _store.ReviewMacDetail(_original, raw) ?? _original;
        _macReviewed = raw;
        _macDetailLoaded = true;
        Title = raw.Title; Location = raw.Location ?? ""; Notes = raw.Notes ?? ""; Url = raw.Url ?? "";
        Calendar = Calendars.FirstOrDefault(c => c.Id == raw.CalendarId);
        ZoneChoices = EventTimeZone.Choices(raw.TimeZone, raw.Start); OnPropertyChanged(nameof(ZoneChoices));
        TimeZoneID = raw.TimeZone;
        IsAllDay = raw.AllDay;
        StartDate = CalendarMath.Local(raw.AllDay ? raw.Start.Date : CalendarMath.Wall(raw.Start, EditingZone).Date);
        EndDate = CalendarMath.Local(raw.AllDay ? raw.End.Date : CalendarMath.Wall(raw.End, EditingZone).Date);
        StartTime = CalendarMath.Wall(raw.Start, EditingZone).TimeOfDay; EndTime = CalendarMath.Wall(raw.End, EditingZone).TimeOfDay;
        Alerts = string.Join(", ", raw.AlertMinutes ?? []); Attendees = string.Join(Environment.NewLine, raw.Attendees ?? []);
        Repeat = Enum.TryParse<Recurrence>(raw.Recurrence, true, out var repeat) ? repeat : Recurrence.None;
        ScopeChoice = null;
        NotifyMacFields();
    }

    private void NotifyMacFields()
    {
        OnPropertyChanged(nameof(IsMacDestination)); OnPropertyChanged(nameof(SupportsLocalFields));
        OnPropertyChanged(nameof(CanChangeRepeat)); OnPropertyChanged(nameof(RepeatChoices)); OnPropertyChanged(nameof(RequiresScope));
        OnPropertyChanged(nameof(MacAttachmentText)); OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(IsEditorReadOnly)); OnPropertyChanged(nameof(CanEditFields)); OnPropertyChanged(nameof(CanEditTimedFields));
        OnPropertyChanged(nameof(CanChooseScope)); OnPropertyChanged(nameof(MacNotesMayBeTruncated));
        OnPropertyChanged(nameof(NotesReadOnly)); OnPropertyChanged(nameof(NotesNotice)); OnPropertyChanged(nameof(AccessExplanation));
    }

    public async Task<bool> SaveAsync()
    {
        if (!IsMacDestination) return TrySave();
        if (_asyncSaving) return false;
        Error = "";
        if (!_initialized) return Fail("Load the Mac editor before saving.");
        if (_original is not null && (!_macDetailLoaded || !_store.CanEditMac(_original)))
            return Fail(_store.MacEditBlockReason(_original));
        if (_original is null && !_store.CanCreateMac) return Fail(_store.MacStatus.Length > 0 ? _store.MacStatus : "The Mac isn't reachable.");
        if (string.IsNullOrWhiteSpace(Title)) return Fail("Enter an event title.");
        if (Calendar is null || !_store.MacCalendars.Any(c => c.Id == Calendar.Id && c.Writable)) return Fail("Choose a writable Mac calendar.");
        if (RequiresScope && ScopeChoice is null) return Fail("Choose This event or This and future events.");
        if (!string.IsNullOrWhiteSpace(Url) && !Uri.TryCreate(Url.Trim(), UriKind.Absolute, out _)) return Fail("Enter a complete, absolute URL, or leave the URL empty.");
        if (StartTime < TimeSpan.Zero || StartTime >= TimeSpan.FromDays(1) || EndTime < TimeSpan.Zero || EndTime >= TimeSpan.FromDays(1)) return Fail("Choose valid start and end times.");
        bool sameKind = _macReviewed is not null && IsAllDay == _macReviewed.AllDay && (IsAllDay || TimeZoneID == _macReviewed.TimeZone);
        bool sameStart = sameKind && StartDate.Date == (IsAllDay ? _macReviewed!.Start.Date : CalendarMath.Wall(_macReviewed!.Start, EditingZone).Date) &&
            (IsAllDay || StartTime == CalendarMath.Wall(_macReviewed!.Start, EditingZone).TimeOfDay);
        bool sameEnd = sameKind && EndDate.Date == (IsAllDay ? _macReviewed!.End.Date : CalendarMath.Wall(_macReviewed!.End, EditingZone).Date) &&
            (IsAllDay || EndTime == CalendarMath.Wall(_macReviewed!.End, EditingZone).TimeOfDay);
        // Preserve the actual repeated-hour occurrence BEFORE duration validation, not after it.
        var start = sameStart ? _macReviewed!.Start : EventTimeZone.FromWall(StartDate.Date.Add(IsAllDay ? TimeSpan.Zero : StartTime), IsAllDay ? TimeZoneInfo.Local : EditingZone);
        var end = sameEnd ? _macReviewed!.End : EventTimeZone.FromWall(EndDate.Date.Add(IsAllDay ? TimeSpan.Zero : EndTime), IsAllDay ? TimeZoneInfo.Local : EditingZone);
        if (IsAllDay ? EndDate.Date <= StartDate.Date : end <= start) return Fail("The event must end after it starts.");
        string? changedTitle = _macReviewed is not null && Title == _macReviewed.Title ? null : Title;
        if (changedTitle is not null && StringInfo.ParseCombiningCharacters(changedTitle).Length > 500)
            return Fail("Mac event titles support at most 500 characters. Shorten the title before saving.");
        int? alert = null;
        if (_macReviewed is null || Alerts != string.Join(", ", _macReviewed.AlertMinutes ?? []))
        {
            if (string.IsNullOrWhiteSpace(Alerts)) alert = -1;
            else if (int.TryParse(Alerts, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes) && minutes >= 0) alert = minutes;
            else return Fail("Mac events support one alert: enter nonnegative whole minutes, or leave empty to clear it.");
        }
        var fields = new MacCalendarFields
        {
            Title = changedTitle, Calendar = Calendar.Id, AllDay = IsAllDay,
            Start = sameStart ? _macReviewed!.RawStart : IsAllDay ? StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : start.ToString("O", CultureInfo.InvariantCulture),
            End = sameEnd ? _macReviewed!.RawEnd : IsAllDay ? EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : end.ToString("O", CultureInfo.InvariantCulture),
            TimeZone = IsAllDay ? null : TimeZoneID ?? "", Location = _macReviewed is not null && Location == (_macReviewed.Location ?? "") ? null : Location,
            // The handler deliberately truncates detail notes. Never write that preview back unchanged.
            Notes = MacNotesMayBeTruncated || _macReviewed is not null && Notes == (_macReviewed.Notes ?? "") ? null : Notes,
            Url = _macReviewed is not null && Url == (_macReviewed.Url ?? "") ? null : Url.Trim(), AlertMinutes = alert,
            Recurrence = _original is null && Repeat != Recurrence.None ? Repeat.ToString().ToLowerInvariant() : null
        };
        _asyncSaving = true; NotifyMacFields();
        try
        {
            var result = _original is null ? await _store.CreateMacEventAsync(fields) :
                await _store.UpdateMacEventAsync(_original, _macReviewed!, fields,
                    ScopeChoice == "This and future events" ? MacCalendarScope.Future : MacCalendarScope.Occurrence);
            if (!result.Success)
            {
                // Replace the visible draft with latest detail, never resubmit it. The next Save is a new human action.
                if (result.Status == 409) await LoadMacDetailAsync();
                Error = result.Message;
                return false;
            }
            SavedEvent = _store.Events.FirstOrDefault(e => e.IsMacEvent && _store.GetMacSnapshot(e)?.ToReference() == result.Event?.ToReference());
            return true;
        }
        finally { _asyncSaving = false; NotifyMacFields(); }
    }
}
