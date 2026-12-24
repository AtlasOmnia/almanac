using System.Collections.ObjectModel;
using Almanac.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Almanac.App.ViewModels;

public sealed record SubscriptionRow(string Id, string Title, string Url, string Updated);

/// <summary>Editable preferences plus explicit, awaitable store operations. No HTTP lives in the view.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly LocalDataStore _store;
    private string _secondTimeZone, _homeAddress, _serverUrl, _pairingCode = "";
    private string _subscriptionTitle = "", _subscriptionUrl = "", _status = "", _error = "";
    private double _workStart, _workEnd, _travelBuffer, _minimumSlot;
    private string _defaultTransport;
    private bool _automaticTravel, _includeWeekends, _busy, _paired, _observing;
    private SubscriptionRow? _selectedSubscription;
    private ThemeSelection? _displayedThemeSelection;
    private string _customAccent = "#007AFF", _themeError = "";
    private bool _customAccentDirty, _systemIsDark;

    // Theme selection is live, unlike the drafts on the General and Travel tabs.
    // These are plain core values so the settings VM remains headless-testable.
    public IReadOnlyList<ThemeDefinition> Themes => ThemeCatalog.Default.Themes;
    public IReadOnlyList<string> QuickAccentColors { get; } = Array.AsReadOnly(new[]
        { "#FF3B30", "#FF9500", "#FFCC00", "#34C759", "#00C7BE", "#007AFF", "#5E5CE6", "#FF2D55" });
    public IReadOnlyList<string> AppearanceChoices { get; } = Array.AsReadOnly(new[] { "light", "dark", "auto" });
    public ThemeSelection ThemeSelection => _store.ThemeSelection;
    public string SelectedThemeId
    {
        get => ThemeCatalog.Default.Find(ThemeSelection.ThemeId).Id;
        set => SelectTheme(value);
    }
    public string? AccentOverride => ThemeColor.IsRgbHex(ThemeSelection.AccentOverride)
        ? ThemeSelection.AccentOverride!.ToUpperInvariant() : null;
    public bool IsThemeDefaultAccent => AccentOverride is null;
    public bool CanChangeAppearance => ThemeCatalog.Default.Find(ThemeSelection.ThemeId).ForcedAppearance is null;
    public string AppearanceNote => ThemeCatalog.Default.Find(ThemeSelection.ThemeId) is { ForcedAppearance: { } mode } theme
        ? $"{theme.Name} is always {mode}" : "";
    public string SelectedAppearance
    {
        get => ThemeCatalog.Default.Find(ThemeSelection.ThemeId).ForcedAppearance
            ?? (AppearanceChoices.Contains(ThemeSelection.Appearance) ? ThemeSelection.Appearance : "auto");
        set
        {
            if (CanChangeAppearance && AppearanceChoices.Contains(value) && value != SelectedAppearance)
                ApplyThemeSelection(ThemeSelection with { Appearance = value });
        }
    }
    public string CustomAccent
    {
        get => _customAccent;
        set { if (SetProperty(ref _customAccent, value)) _customAccentDirty = true; }
    }
    public bool HasCustomAccentDraft => _customAccentDirty;
    public bool CommitCustomAccentDraft() => !_customAccentDirty || TrySetCustomAccent(CustomAccent);

    public void SetSystemAppearance(bool systemIsDark)
    {
        _systemIsDark = systemIsDark;
        if (!_customAccentDirty) UpdateCustomAccentDisplay();
    }
    private void UpdateCustomAccentDisplay()
    {
        var display = AccentOverride ?? ThemeResolver.Resolve(ThemeSelection, _systemIsDark).Accent;
        SetProperty(ref _customAccent, display, nameof(CustomAccent));
        _customAccentDirty = false;
    }
    public string ThemeError { get => _themeError; private set => SetProperty(ref _themeError, value); }

    public void SelectTheme(string id)
    {
        if (Themes.Any(theme => theme.Id == id))
            ApplyThemeSelection(ThemeSelection with { ThemeId = id });
    }

    public bool SetAccent(string? color)
    {
        if (color is not null && !ThemeColor.IsRgbHex(color))
        {
            ThemeError = "Enter a custom accent as #RRGGBB (six hexadecimal digits).";
            return false;
        }
        return ApplyThemeSelection(ThemeSelection with { AccentOverride = color?.ToUpperInvariant() });
    }

    public bool TrySetCustomAccent(string? color)
    {
        CustomAccent = color ?? "";
        if (!ThemeColor.IsRgbHex(color))
        {
            ThemeError = "Enter a custom accent as #RRGGBB (six hexadecimal digits).";
            return false;
        }
        CustomAccent = color!.ToUpperInvariant();
        return SetAccent(CustomAccent);
    }

    private bool ApplyThemeSelection(ThemeSelection selection)
    {
        ThemeError = "";
        _store.ClearError();
        // Save/Changed and the existing debounced sync scheduler are owned by the store.
        // Do not save the unrelated General/Travel drafts or manually invoke HTTP here.
        _customAccentDirty = false;
        var saved = _store.SetThemeSelection(selection);
        if (!saved) _displayedThemeSelection = null;
        RefreshAppearance();
        UpdateCustomAccentDisplay();
        if (!saved) { ThemeError = _store.LastError ?? "Could not save theme selection."; return false; }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void RefreshAppearance()
    {
        if (_displayedThemeSelection == ThemeSelection) return;
        _displayedThemeSelection = ThemeSelection;
        if (!_customAccentDirty) UpdateCustomAccentDisplay();
        OnPropertyChanged(nameof(ThemeSelection));
        OnPropertyChanged(nameof(SelectedThemeId));
        OnPropertyChanged(nameof(AccentOverride));
        OnPropertyChanged(nameof(IsThemeDefaultAccent));
        OnPropertyChanged(nameof(CanChangeAppearance));
        OnPropertyChanged(nameof(AppearanceNote));
        OnPropertyChanged(nameof(SelectedAppearance));
    }

    internal SettingsViewModel(LocalDataStore store)
    {
        _store = store;
        _secondTimeZone = store.SecondTimeZone;
        _homeAddress = store.HomeAddress;
        _serverUrl = store.ServerUrl;
        _workStart = store.WorkStartHour;
        _workEnd = store.WorkEndHour;
        _travelBuffer = store.TravelBuffer;
        _automaticTravel = store.AutomaticTravel;
        _minimumSlot = store.MinimumSlotMinutes;
        _includeWeekends = store.IncludeWeekends;
        _defaultTransport = store.DefaultTransport;
        SaveCommand = new RelayCommand(SavePreferences, () => !IsBusy);
        PairCommand = new AsyncRelayCommand(PairAsync, () => CanChangeServer);
        SyncNowCommand = new AsyncRelayCommand(SyncNowAsync, () => !IsBusy && IsPaired && !IsDemo);
        UnpairCommand = new AsyncRelayCommand(UnpairAsync, () => !IsBusy && IsPaired && !IsDemo);
        RefreshMacCalendarsCommand = new AsyncRelayCommand(() => _store.RefreshMacCalendarSettingsAsync(),
            () => !IsDemo && IsPaired && !IsBusy && !MacBusy);
        AddSubscriptionCommand = new AsyncRelayCommand(AddSubscriptionAsync, () => !IsBusy && !IsDemo);
        RefreshSubscriptionsCommand = new AsyncRelayCommand(() => RunAsync("Refreshing subscriptions…", () => _store.RefreshSubscriptionsAsync(), "Subscriptions refreshed."),
            () => !IsBusy && Subscriptions.Count > 0 && !IsDemo);
        RemoveSubscriptionCommand = new AsyncRelayCommand(RemoveSubscriptionAsync, () => !IsBusy && SelectedSubscription is not null && !IsDemo);
        RefreshStatus();
    }

    public event EventHandler? Changed;
    public ObservableCollection<SubscriptionRow> Subscriptions { get; } = [];
    public IRelayCommand SaveCommand { get; }
    public IAsyncRelayCommand PairCommand { get; }
    public IAsyncRelayCommand SyncNowCommand { get; }
    public IAsyncRelayCommand UnpairCommand { get; }
    public IAsyncRelayCommand RefreshMacCalendarsCommand { get; }
    public IAsyncRelayCommand AddSubscriptionCommand { get; }
    public IAsyncRelayCommand RefreshSubscriptionsCommand { get; }
    public IAsyncRelayCommand RemoveSubscriptionCommand { get; }
    public bool IsDemo => _store.IsDemo;
    public IReadOnlyList<string> TransportChoices { get; } = ["driving", "transit", "walking"];
    public string LastSyncText => _store.LastSync is { } last ? $"Last successful sync: {last.ToLocalTime():g}" : "No successful sync yet.";
    public string StorageNotice => IsDemo ? "Demo mode: changes stay in memory. Subscription downloads are disabled." : "Calendars and preferences are stored on this PC for this Windows user.";
    public bool UseMacCalendars
    {
        get => !IsDemo && IsPaired && _store.MacSupported == true && _store.UseMacCalendars;
        set
        {
            if (!CanUseMacCalendars) return;
            _store.UseMacCalendars = value;
            RefreshMacStatus();
        }
    }
    public bool CanUseMacCalendars => !IsDemo && IsPaired && _store.MacSupported == true && !IsBusy;
    public bool MacBusy => _store.MacBusy;
    public string MacCalendarStatus => IsDemo ? "Demo mode: Mac calendars are unavailable. No connection is made."
        : !IsPaired ? "Pair this PC with Almanac Sync on your Mac to use its calendars."
        : _store.MacStatus.Length > 0 ? _store.MacStatus
        : !_store.UseMacCalendars ? "Mac calendars are off on this PC."
        : MacBusy ? "Checking Mac calendar support…"
        : "Refresh to check whether your Mac supports calendars.";

    private void RefreshMacStatus()
    {
        OnPropertyChanged(nameof(UseMacCalendars));
        OnPropertyChanged(nameof(CanUseMacCalendars));
        OnPropertyChanged(nameof(MacBusy));
        OnPropertyChanged(nameof(MacCalendarStatus));
        RefreshMacCalendarsCommand.NotifyCanExecuteChanged();
    }
    public string SecondTimeZone { get => _secondTimeZone; set => SetProperty(ref _secondTimeZone, value); }
    public double WorkStartHour { get => _workStart; set => SetProperty(ref _workStart, value); }
    public double WorkEndHour { get => _workEnd; set => SetProperty(ref _workEnd, value); }
    public double MinimumSlotMinutes { get => _minimumSlot; set => SetProperty(ref _minimumSlot, value); }
    public bool IncludeWeekends { get => _includeWeekends; set => SetProperty(ref _includeWeekends, value); }
    public string DefaultTransport { get => _defaultTransport; set => SetProperty(ref _defaultTransport, value); }
    public string HomeAddress { get => _homeAddress; set => SetProperty(ref _homeAddress, value); }
    public bool AutomaticTravel { get => _automaticTravel; set => SetProperty(ref _automaticTravel, value); }
    public double TravelBuffer { get => _travelBuffer; set => SetProperty(ref _travelBuffer, value); }
    public string ServerUrl { get => _serverUrl; set => SetProperty(ref _serverUrl, value); }
    public string PairingCode { get => _pairingCode; set => SetProperty(ref _pairingCode, value); }
    public string SubscriptionTitle { get => _subscriptionTitle; set => SetProperty(ref _subscriptionTitle, value); }
    public string SubscriptionUrl { get => _subscriptionUrl; set => SetProperty(ref _subscriptionUrl, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string Error { get => _error; private set => SetProperty(ref _error, value); }
    public bool IsBusy
    {
        get => _busy || _store.SyncBusy;
        private set
        {
            if (!SetProperty(ref _busy, value)) return;
            OnPropertyChanged(nameof(CanEditPreferences));
            OnPropertyChanged(nameof(CanChangeServer));
            RefreshMacStatus();
            NotifyCommands();
        }
    }
    public bool IsPaired
    {
        get => _paired;
        private set
        {
            if (!SetProperty(ref _paired, value)) return;
            OnPropertyChanged(nameof(CanChangeServer));
            NotifyCommands();
        }
    }
    public bool CanEditPreferences => !IsBusy;
    public bool CanChangeServer => !IsBusy && !IsPaired && !IsDemo;
    public SubscriptionRow? SelectedSubscription
    {
        get => _selectedSubscription;
        set { if (SetProperty(ref _selectedSubscription, value)) RemoveSubscriptionCommand.NotifyCanExecuteChanged(); }
    }

    public void RefreshStatus()
    {
        RefreshAppearance();
        IsPaired = _store.IsPaired;
        Status = _store.SyncStatus;
        RefreshMacStatus();
        OnPropertyChanged(nameof(LastSyncText));
        var selected = SelectedSubscription?.Id;
        Subscriptions.Clear();
        foreach (var subscription in _store.Subscriptions)
            Subscriptions.Add(new(subscription.Id, subscription.Title, subscription.Url,
                subscription.LastRefresh is { } refreshed ? $"Updated {refreshed.ToLocalTime():g}" : "Not downloaded yet"));
        SelectedSubscription = Subscriptions.FirstOrDefault(s => s.Id == selected);
        RefreshSubscriptionsCommand.NotifyCanExecuteChanged();
    }

    private void SavePreferences()
    {
        Error = "";
        if (!Whole(WorkStartHour, 0, 23) || !Whole(WorkEndHour, 1, 24) || WorkEndHour <= WorkStartHour)
        { Error = "Working hours must be whole hours, with the end after the start."; return; }
        if (!Whole(TravelBuffer, 0, 60)) { Error = "The leave buffer must be a whole number from 0 to 60 minutes."; return; }
        if (!Whole(MinimumSlotMinutes, 15, 240)) { Error = "The minimum free slot must be a whole number from 15 to 240 minutes."; return; }
        if (!TransportChoices.Contains(DefaultTransport)) { Error = "Choose driving, transit, or walking."; return; }
        var zoneId = SecondTimeZone.Trim();
        if (zoneId.Length > 0)
        {
            try { _ = TimeZoneInfo.FindSystemTimeZoneById(zoneId); }
            catch (TimeZoneNotFoundException) { Error = "Enter a valid Windows or IANA time-zone ID, or leave it empty."; return; }
            catch (InvalidTimeZoneException) { Error = "This time zone is invalid on this device."; return; }
        }
        if (!IsPaired && !ValidServer()) return;
        var previous = (_store.SecondTimeZone, _store.WorkStartHour, _store.WorkEndHour,
            _store.HomeAddress, _store.AutomaticTravel, _store.TravelBuffer, _store.ServerUrl,
            _store.MinimumSlotMinutes, _store.IncludeWeekends, _store.DefaultTransport);
        _store.SecondTimeZone = zoneId;
        _store.WorkStartHour = (int)WorkStartHour;
        _store.WorkEndHour = (int)WorkEndHour;
        _store.HomeAddress = HomeAddress;
        _store.AutomaticTravel = AutomaticTravel;
        _store.TravelBuffer = (int)TravelBuffer;
        _store.MinimumSlotMinutes = (int)MinimumSlotMinutes;
        _store.IncludeWeekends = IncludeWeekends;
        _store.DefaultTransport = DefaultTransport;
        if (!IsPaired) _store.ServerUrl = ServerUrl.Trim();
        try
        {
            _store.ClearError();
            _store.Save();
            if (_store.LastError is not null) throw new IOException(_store.LastError);
            Status = IsDemo ? "Demo preferences updated in memory." : "Preferences saved.";
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            (_store.SecondTimeZone, _store.WorkStartHour, _store.WorkEndHour,
                _store.HomeAddress, _store.AutomaticTravel, _store.TravelBuffer, _store.ServerUrl,
                _store.MinimumSlotMinutes, _store.IncludeWeekends, _store.DefaultTransport) = previous;
            Error = "Could not save preferences: " + ex.Message;
        }
    }

    private async Task PairAsync()
    {
        Error = "";
        if (!ValidServer()) return;
        if (string.IsNullOrWhiteSpace(PairingCode)) { Error = "Enter the single-use pairing code shown by your Almanac server."; return; }
        await RunAsync("Pairing…", async () =>
        {
            await _store.PairAsync(ServerUrl.Trim(), PairingCode.Trim());
            PairingCode = "";
        });
    }

    private Task SyncNowAsync() => RunAsync("Syncing…", () => _store.SyncNowAsync());
    private Task UnpairAsync() => RunAsync("Stopping sync on this PC…", () => _store.UnpairAsync());

    private async Task AddSubscriptionAsync()
    {
        Error = "";
        if (string.IsNullOrWhiteSpace(SubscriptionTitle)) { Error = "Enter a name for the subscription."; return; }
        if (!Uri.TryCreate(SubscriptionUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "webcal") || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
        { Error = "Enter an HTTPS or webcal ICS URL without embedded credentials."; return; }
        await RunAsync("Downloading subscription…", async () =>
        {
            await _store.AddSubscriptionAsync(SubscriptionTitle.Trim(), SubscriptionUrl.Trim());
            SubscriptionTitle = "";
            SubscriptionUrl = "";
        }, "Subscription added.");
    }

    private Task RemoveSubscriptionAsync()
    {
        var selected = SelectedSubscription;
        return selected is null ? Task.CompletedTask : RunAsync("Removing subscription…", () =>
        {
            _store.RemoveSubscription(selected.Id);
            return Task.CompletedTask;
        }, "Subscription removed.");
    }

    private async Task RunAsync(string message, Func<Task> operation, string? successMessage = null)
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = "";
        Status = message;
        try
        {
            _store.ClearError();
            Status = message;
            await operation();
            RefreshStatus();
            Error = _store.LastError ?? "";
            if (Error.Length == 0 && successMessage is not null) Status = successMessage;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            RefreshStatus();
            Error = ex.Message;
        }
        finally { IsBusy = false; }
    }

    private bool ValidServer()
    {
        if (Uri.TryCreate(ServerUrl.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" &&
            !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) && uri.AbsolutePath == "/") return true;
        Error = "Enter an HTTP(S) server origin without credentials, path, query, or fragment.";
        return false;
    }

    private static bool Whole(double value, int min, int max) => double.IsFinite(value) && value >= min && value <= max && value == Math.Truncate(value);
    internal void ObserveStore()
    {
        if (_observing) return;
        _observing = true;
        _store.Changed += StoreChanged;
        _store.ErrorChanged += StoreStatusChanged;
        RefreshStatus();
        StoreStatusChanged(this, EventArgs.Empty);
        // Explicit opening lifecycle only; Changed/render paths never fetch.
        if (!IsDemo && IsPaired && _store.MacSupported is null && !MacBusy)
            _ = _store.RefreshMacCalendarSettingsAsync();
    }

    internal void StopObservingStore()
    {
        _store.Changed -= StoreChanged;
        _store.ErrorChanged -= StoreStatusChanged;
        _observing = false;
    }

    private void StoreChanged(object? sender, EventArgs args) => RefreshStatus();
    private void StoreStatusChanged(object? sender, EventArgs args)
    {
        IsPaired = _store.IsPaired;
        Status = _store.SyncStatus;
        Error = _store.LastError ?? "";
        RefreshMacStatus();
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanEditPreferences));
        OnPropertyChanged(nameof(CanChangeServer));
        OnPropertyChanged(nameof(LastSyncText));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        SaveCommand.NotifyCanExecuteChanged();
        PairCommand.NotifyCanExecuteChanged();
        SyncNowCommand.NotifyCanExecuteChanged();
        UnpairCommand.NotifyCanExecuteChanged();
        RefreshMacCalendarsCommand.NotifyCanExecuteChanged();
        AddSubscriptionCommand.NotifyCanExecuteChanged();
        RefreshSubscriptionsCommand.NotifyCanExecuteChanged();
        RemoveSubscriptionCommand.NotifyCanExecuteChanged();
    }
}
