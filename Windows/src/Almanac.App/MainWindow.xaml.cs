using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.App.Views;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Almanac.App;

/// <summary>Window orchestration; state and rendering live in the view model and views.</summary>
public sealed partial class MainWindow : Window
{
    private readonly LocalDataStore _store;
    private readonly MainViewModel _model;
    private readonly AgendaView _agenda = new();
    private readonly SearchResultsView _search = new();
    private readonly DayView _day = new();
    private readonly WeekView _week = new();
    private readonly MonthView _month = new();
    private readonly YearView _year = new();
    private bool _rendering;
    private bool _dialogOpen;
    private bool _initialized;
    private readonly DispatcherTimer _widgetTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _monthClock = new() { Interval = TimeSpan.FromSeconds(30) };

    public MainWindow(bool demo)
    {
        InitializeComponent();
        // UI-thread construction captures the correct StoreDispatcher.
        _store = new LocalDataStore(demo, AppPaths.Root);
        ThemeService.Current.Attach(_store, Root);
        _store.Changed += ScheduleWidgetSnapshot;
        _store.Changed += AlertsChanged;
        _widgetTimer.Tick += WriteWidgetSnapshot;
        ScheduleWidgetSnapshot(this, EventArgs.Empty);
        _model = new MainViewModel(_store, new DevicePreferencesStore(
            AppPaths.Root, demo: _store.IsDemo));
        Root.DataContext = _model;
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(CalendarKeyDown), true);
        Title = demo ? "Almanac — Demo" : "Almanac";
        DemoBanner.Visibility = demo ? Visibility.Visible : Visibility.Collapsed;
        SidebarView.Initialize(_model);
        QuickAddView.Initialize(_model);
        RemindersView.Initialize(_model);
        // Loaded/Unloaded scope prevents retaining the window after it closes.
        ThemeRendering.Watch(Root, Render);
        _model.Refreshed += RefreshViews;
        _model.DetailsRequested += ShowDetails;
        _model.EditorRequested += OpenEditor;
        _model.MacScopeRequested = PromptMacScopeAsync;
        Root.Loaded += Loaded;
        Closed += WindowClosed;
        AppWindow.Changed += MacWindowChanged;
        _monthClock.Tick += (_, _) =>
        {
            ScheduleWidgetSnapshot(this, EventArgs.Empty);
            if (_model.Mode == "Month" && !_dialogOpen) _model.Refresh();
        };
        _monthClock.Start();
        Render();
    }

    private void ScheduleWidgetSnapshot(object? sender, EventArgs args)
    {
        if(_store.IsDemo)return;_widgetTimer.Stop();_widgetTimer.Start();
    }
    private void WriteWidgetSnapshot(object? sender, object args)
    {
        _widgetTimer.Stop();if(_store.IsDemo)return;
        SyncAlerts();
        try
        {
            var snapshot=WidgetSnapshot.Make(_store.EventsBetween(DateTimeOffset.Now.AddDays(-1),DateTimeOffset.Now.AddDays(3)).Where(e => !_store.IsMacEvent(e)).Where(_store.IsCalendarVisible),_store.Reminders.Where(r => !r.IsMacReminder),_store.Calendars.Where(c => c.SourceID != "mac"),DateTimeOffset.Now);
            snapshot.Write(Path.Combine(AppPaths.Root,"Widget","snapshot.json"));
        }
        catch(Exception error){_model.ReportError("Widget snapshot: "+error.Message);}
    }
    private DateTimeOffset _alertsSynced = DateTimeOffset.MinValue;
    private bool _alertsDirty = true, _alertsWarned;
    private void AlertsChanged(object? sender, EventArgs args) => _alertsDirty = true;
    private void SyncAlerts()
    {
        // Hourly without changes, so the schedule keeps rolling forward while the window stays open.
        if (_store.IsDemo || !_alertsDirty && DateTimeOffset.Now - _alertsSynced < TimeSpan.FromHours(1)) return;
        try
        {
            var blocked = AlertScheduler.Sync(AlertPlan.Make(_store.Events, _store.Reminders, DateTimeOffset.Now));
            _alertsDirty = false;
            _alertsSynced = DateTimeOffset.Now;
            if (blocked is null) _alertsWarned = false;
            else if (!_alertsWarned) { _alertsWarned = true; _model.ReportError(blocked); }
        }
        catch (Exception error) { App.Log("Alerts", error); _model.ReportError("Alerts could not be scheduled: " + error.Message); }
    }
    private async void Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;
        UpdateMacWindowVisibility();
        await _model.InitializeAsync();
    }
    private void MacWindowChanged(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowChangedEventArgs args) => UpdateMacWindowVisibility();
    private void UpdateMacWindowVisibility() => _store.SetMacWindowVisible(AppWindow.IsVisible &&
        (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter || presenter.State != Microsoft.UI.Windowing.OverlappedPresenterState.Minimized));
    private void RefreshViews(object? sender, EventArgs e) => Render();
    private void Render()
    {
        if (_rendering) return;
        _rendering = true;
        try
        {
            Root.Background = ThemeRendering.Token("background");
            CalendarHost.Background = ThemeRendering.Token("background");
            Toolbar.Background = ThemeRendering.Token("surfaceAlt");
            TodayButton.Foreground = ThemeRendering.Token("accent");
            PeriodHeading.Foreground = ThemeRendering.Token("textPrimary");
            PeriodHeading.FontFamily = ThemeService.Current.CalendarFont;
            QuickAddView.Foreground = ThemeRendering.Token("textPrimary");
            ModePicker.SelectedItem = _model.Mode;
            DaysCountPicker.Visibility = _model.Mode == "Days" ? Visibility.Visible : Visibility.Collapsed;
            DaysCountPicker.Value = _model.DaysCount;
            RemindersToggle.IsChecked = _model.ShowReminders;
            RemindersColumn.Width = new GridLength(_model.ShowReminders ? 275 : 0);
            RemindersView.Visibility = _model.ShowReminders ? Visibility.Visible : Visibility.Collapsed;
            SidebarView.Render();
            RemindersView.Render();
            if (_model.SearchText.Length > 0) { CalendarHost.Content = _search; _search.Render(_model); return; }
            switch (_model.Mode)
            {
                case "List": CalendarHost.Content = _agenda; _agenda.Render(_model); break;
                case "Day": CalendarHost.Content = _day; _day.Render(_model); break;
                case "Month": CalendarHost.Content = _month; _month.Render(_model); break;
                case "Year": CalendarHost.Content = _year; _year.Render(_model); break;
                case "Days": CalendarHost.Content = _week; _week.Render(_model); break;
                default: CalendarHost.Content = _week; _week.Render(_model); break;
            }
        }
        finally { _rendering = false; }
    }
    private void PrintAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {if(_dialogOpen)return;PrintCurrent();args.Handled=true;}
    private void PrintClicked(object sender,RoutedEventArgs args)=>PrintCurrent();
    private void PrintCurrent()
    {
        if(_dialogOpen)return;
        try
        {
            var plan=PrintPlan.Make(_model.Mode,_model.SelectedDate,_model.Days,_model.ListSpan);
            var html=PrintHtml.Render(plan,_model.VisibleEvents,_model.ShowCalendarReminders?_store.Reminders:[],_store.Calendars,_model.FirstDayOfWeek);
            var directory=Path.Combine(AppPaths.Root,"Print");
            Directory.CreateDirectory(directory);var path=Path.Combine(directory,"Almanac-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".html");
            File.WriteAllText(path,html,new System.Text.UTF8Encoding(false));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path){UseShellExecute=true});
        }
        catch(Exception error){_model.ReportError("Print: "+error.Message);}
    }
    private void ListAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { if (_dialogOpen) return; _model.Mode = "List"; args.Handled = true; }
    private void SearchKeyDown(object sender, KeyRoutedEventArgs args)
    {if(args.Key==VirtualKey.Escape){_model.SearchText="";args.Handled=true;}}
    private void SearchAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { if (_dialogOpen) return; SearchBox.Focus(FocusState.Programmatic); SearchBox.SelectAll(); args.Handled = true; }
    private void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_rendering && _model is not null && ModePicker.SelectedItem is string mode) _model.Mode = mode;
    }
    private void DaysCountChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_rendering && _model is not null && double.IsFinite(args.NewValue))
        {
            _model.DaysCount = (int)Math.Clamp(Math.Round(args.NewValue), 1, 14);
            // A typed fractional value may normalize to the existing count, without a VM refresh.
            if (sender.Value != _model.DaysCount) sender.Value = _model.DaysCount;
        }
    }
    private void DaysAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_dialogOpen) return;
        _model.Mode = "Days";
        args.Handled = true;
    }
    private void CalendarKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (_dialogOpen || _model.Mode != "Days") return;
        // Never change the count while typing (including the count picker's own text field).
        for (var element = args.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is TextBox or RichEditBox or PasswordBox or NumberBox or ComboBox) return;
        static bool Down(VirtualKey key) =>
            (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        if (Down(VirtualKey.Control) || Down(VirtualKey.Menu) || Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) return;
        int delta = args.Key == VirtualKey.Add || (int)args.Key == 187 ? 1
            : args.Key == VirtualKey.Subtract || (int)args.Key == 189 ? -1 : 0;
        if (delta == 0) return;
        _model.DaysCount += delta;
        args.Handled = true;
    }
    private void TemplateMenuOpening(object sender, object args)
    {
        TemplateMenu.Items.Clear();
        if(_store.Templates.Count==0) TemplateMenu.Items.Add(new MenuFlyoutItem {Text="No templates — add in Settings",IsEnabled=false});
        foreach(var template in _store.Templates)
        {
            var entry=new MenuFlyoutItem {Text=template.Name};
            entry.Click+=(_,_)=>OpenTemplate(template);TemplateMenu.Items.Add(entry);
        }
    }
    private async void OpenTemplate(EventTemplate template)
    {
        if(_dialogOpen)return;_dialogOpen=true;
        try
        {
            var draft=template.Draft(CalendarMath.Local(_model.SelectedDate),false,DateTimeOffset.Now,_store.Calendars);
            var dialog=new EventEditorDialog(_store,null,_model.SelectedDate) {XamlRoot=Root.XamlRoot};
            await dialog.InitializeAsync();dialog.ViewModel.ApplyTemplate(draft);await dialog.ShowAsync();_model.Refresh();
        }
        catch(Exception error) {_model.ReportError("Template: "+error.Message);}
        finally {_dialogOpen=false;}
    }
    private void NewEventClicked(object sender, RoutedEventArgs e) => OpenEditor(null,
        _model.SelectedDate.AddHours(Math.Min(23, DateTime.Now.Hour + 1)));
    private async void ShowDetails(CalEvent item, object anchor)
    {
        try
        {
            var reviewed = await _model.LoadDetailsAsync(item);
            var flyout = new EventDetailFlyout(_store, reviewed);
            flyout.EditRequested += (_, original) => OpenEditor(original, original.Start.LocalDateTime);
            flyout.DeleteRequested += async (_, original) => await DeleteAsync(original);
            flyout.ShowAt((FrameworkElement)anchor);
        }
        catch (Exception error) { _model.ReportError("Details: " + error.Message); }
    }
    private async void OpenEditor(CalEvent? item, DateTime date)
    {
        if (_dialogOpen) return;
        if (item is not null && !item.IsMacEvent && !_model.CanEdit(item)) { _model.ReportError("This calendar is read-only."); return; }
        _dialogOpen = true;
        try
        {
            MacCalendarScope? scope = null;
            if (item?.Series is not null && (scope = await ShowMacScopeDialogAsync(item, "Edit repeating event")) is null) return;
            var dialog = new EventEditorDialog(_store, item, date, scope) { XamlRoot = Root.XamlRoot };
            await dialog.InitializeAsync();
            await dialog.ShowAsync(); // Valid primary Save alone commits in the editor.
            _model.Refresh();
        }
        catch (Exception e) { _model.ReportError("Editor: " + e.Message); }
        finally { _dialogOpen = false; }
    }
    private async Task DeleteAsync(CalEvent item)
    {
        if (_dialogOpen || !_model.CanEdit(item)) return;
        _dialogOpen = true;
        try
        {
            if (item.IsMacEvent)
            {
                MacCalendarScope? scope = null;
                if (_store.GetMacSnapshot(item)?.Recurring == true)
                {
                    scope = await ShowMacScopeDialogAsync(item, "Delete repeating event");
                    if (scope is null) return;
                }
                var confirm = new ContentDialog { Title = "Delete event?", Content = $"Delete “{item.Title}” from your Mac?",
                    PrimaryButtonText = "Delete", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close, XamlRoot = Root.XamlRoot };
                ThemeRendering.ApplyPopup(confirm);
                if (await confirm.ShowAsync() == ContentDialogResult.Primary) await _model.DeleteMacAsync(item, scope);
                return;
            }
            if (item.Series is not null)
            {
                if (await ShowMacScopeDialogAsync(item, "Delete repeating event") is { } dates) _model.DeleteOccurrence(item, dates);
                return;
            }
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock
            {
                Text = $"Delete “{item.Title}” from Almanac?", TextWrapping = TextWrapping.Wrap
            });
            Almanac.Core.AttachmentStore? attachments = null;
            var deleteCopies = new CheckBox
            {
                Content = "Also delete this series' local attachments from this device",
                IsChecked = false
            };
            try
            {
                attachments = _store.Attachments;
                var count = attachments.List(item.SyncKey).Count;
                if (count > 0)
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = $"{count} local attachment(s), shared by the whole series. Leave unchecked to keep them. Attachments are not synced.",
                        TextWrapping = TextWrapping.Wrap
                    });
                    content.Children.Add(deleteCopies);
                }
            }
            catch (Exception e)
            {
                content.Children.Add(new TextBlock { Text = "Local attachments will be kept (index unavailable): " + e.Message, TextWrapping = TextWrapping.Wrap });
            }
            var dialog = new ContentDialog
            {
                Title = "Delete event?",
                Content = content,
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = Root.XamlRoot
            };
            ThemeRendering.Watch(dialog, () => ThemeRendering.ApplyPopup(dialog));
            ThemeRendering.ApplyPopup(dialog);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                var confirmed = deleteCopies.IsChecked == true;
                _model.Delete(item);
                // Failed persistence restores the event; never delete files in that case.
                if (!_store.Events.Contains(item) && attachments is not null)
                    await Task.Run(() => attachments.DeleteEvent(item.SyncKey, confirmed));
            }
        }
        catch (Exception e) { _model.ReportError("Delete: " + e.Message); }
        finally { _dialogOpen = false; }
    }
    private async Task<MacCalendarScope?> PromptMacScopeAsync(CalEvent item)
    {
        if (_dialogOpen) return null;
        _dialogOpen = true;
        try { return await ShowMacScopeDialogAsync(item, "Change repeating event"); }
        finally { _dialogOpen = false; }
    }
    private async Task<MacCalendarScope?> ShowMacScopeDialogAsync(CalEvent item, string title)
    {
        var dialog = new ContentDialog
        {
            Title = title, Content = item.Title, PrimaryButtonText = "This event",
            SecondaryButtonText = "This and future events", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close, XamlRoot = Root.XamlRoot
        };
        ThemeRendering.ApplyPopup(dialog);
        return (await dialog.ShowAsync()) switch
        {
            ContentDialogResult.Primary => MacCalendarScope.Occurrence,
            ContentDialogResult.Secondary => MacCalendarScope.Future,
            _ => null
        };
    }
    private async void FindTimeClicked(object sender, RoutedEventArgs e)
    {
        if(_dialogOpen)return;_dialogOpen=true;
        try {var dialog=new FindTimeDialog(_store,_model.SelectedDate){XamlRoot=Root.XamlRoot};await dialog.ShowAsync();_model.Refresh();}
        catch(Exception error){_model.ReportError("Find a time: "+error.Message);}
        finally{_dialogOpen=false;}
    }
    private async void SettingsClicked(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            var settings = new SettingsPage(_store);
            var dialog = new ContentDialog
            {
                Title = "Settings",
                Content = settings,
                CloseButtonText = "Done",
                XamlRoot = Root.XamlRoot
            };
            ThemeRendering.Watch(dialog, () => ThemeRendering.ApplyPopup(dialog));
            ThemeRendering.ApplyPopup(dialog);
            dialog.Resources["ContentDialogMaxWidth"] = 760d;
            await dialog.ShowAsync();
            _model.Refresh();
        }
        catch (Exception error) { _model.ReportError("Settings: " + error.Message); }
        finally { _dialogOpen = false; }
    }
    private void WindowClosed(object sender, WindowEventArgs e)
    {
        AppWindow.Changed -= MacWindowChanged;
        _store.SetMacWindowVisible(false);
        _monthClock.Stop();
        _widgetTimer.Stop();
        _widgetTimer.Tick -= WriteWidgetSnapshot;
        _store.Changed -= ScheduleWidgetSnapshot;
        _store.Changed -= AlertsChanged;
        SyncAlerts(); // A change made just before closing must still be scheduled.
        _model.Refreshed -= RefreshViews;
        _model.DetailsRequested -= ShowDetails;
        _model.EditorRequested -= OpenEditor;
        _model.Dispose();
        ThemeService.Current.Dispose();
        _store.Dispose();
        if (_store.IsDemo) DemoAttachmentStorage.Cleanup();
    }
}
