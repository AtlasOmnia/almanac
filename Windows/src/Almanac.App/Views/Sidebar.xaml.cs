using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Almanac.App.Views;

public sealed partial class Sidebar : UserControl
{
    private MainViewModel? _model;
    private DateTime _month = DateTime.Today;
    private DateTime _lastSelected;
    private bool _rendering;
    private bool _creatingSet;
    public Sidebar() => InitializeComponent();
    internal void Initialize(MainViewModel model) { _model = model; DataContext = model; }
    internal void Render()
    {
        if (_model is null) return;
        SidebarSurface.Background = ThemeRendering.Token("surface");
        SidebarSurface.BorderBrush = ThemeRendering.Token("gridLine");
        Foreground = ThemeRendering.Token("textPrimary");
        MonthTitle.FontFamily = ThemeService.Current.CalendarFont;
        Upcoming.Spacing = ThemeRendering.RowSpacing;
        _rendering = true;
        try
        {
            if (_lastSelected != _model.SelectedDate) { _month = _model.SelectedDate; _lastSelected = _model.SelectedDate; }
            MonthTitle.Text = _month.ToString("MMMM yyyy");
            MiniMonthHost.Content = CalendarElements.MiniMonth(_model, _month, date => _model.SelectDate(date));
            RenderUpcoming();
            SetPicker.Items.Clear();
            SetPicker.Items.Add(new ComboBoxItem { Content = "All Calendars", Tag = "" });
            foreach (var set in _model.Store.Sets) SetPicker.Items.Add(new ComboBoxItem { Content = set.Name, Tag = set.Id });
            var selected = SetPicker.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _model.Store.ActiveSet);
            SetPicker.SelectedItem = selected ?? SetPicker.Items[0];
            CalendarGroups.Children.Clear();
            if (_model.Store.IsPaired && _model.Store.UseMacCalendars)
            {
                CalendarGroups.Children.Add(new TextBlock { Text = "Mac calendars", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                CalendarGroups.Children.Add(new TextBlock { Text = _model.MacStatus, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
            }
            foreach (var group in _model.Store.Calendars.GroupBy(c => c.SourceTitle))
            {
                CalendarGroups.Children.Add(CalendarElements.Label(group.Key));
                foreach (var calendar in group)
                {
                    var check = new CheckBox
                    {
                        Content = calendar.Title + (calendar.Writable ? "" : "  🔒 (read-only)"),
                        IsChecked = !_model.Store.IsCalendarHidden(calendar.Id),
                        IsEnabled = string.IsNullOrEmpty(_model.Store.ActiveSet),
                        Foreground = CalendarElements.Brush(calendar.ColorHex),
                        MinHeight = 28
                    };
                    check.Checked += (_, _) => VisibilityChanged(calendar.Id, false);
                    check.Unchecked += (_, _) => VisibilityChanged(calendar.Id, true);
                    CalendarGroups.Children.Add(check);
                }
            }
        }
        finally { _rendering = false; }
    }
    private void RenderUpcoming()
    {
        var model = _model!;
        Upcoming.Children.Clear();
        var now = DateTimeOffset.Now;
        var events = model.VisibleEvents.Where(e => e.End > now && e.Start < now.AddDays(7)).OrderBy(e => e.Start).Take(8).ToArray();
        if (events.Length == 0) Upcoming.Children.Add(new TextBlock { Text = "Nothing in the next 7 days", FontSize = 12, Foreground = ThemeRendering.Token("textSecondary") });
        foreach (var item in events)
        {
            string text = item.Title + "\n" + (item.IsAllDay ? Fmt.Day(item.Start) + " · All day" : Fmt.Day(item.Start) + " · " + Fmt.Time(item.Start));
            int travel = model.TravelMinutes(item);
            if (travel > 0) text += $"\nLeave by {Fmt.Time(item.Start.AddMinutes(-travel - model.Store.TravelBuffer))}";
            var button = CalendarElements.Button(text, () => model.SelectDate(item.Start.LocalDateTime, "Day"));
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            bool travelBlock = model.Store.Travel.Values.Any(t => t.BlockInCalendar && t.BlockEventItemID == item.ItemID);
            button.Content = ThemeRendering.EventFace(model, item, text, false, travelBlock);
            button.Padding = new Thickness(0);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.VerticalContentAlignment = VerticalAlignment.Stretch;
            button.BorderThickness = new Thickness(0);
            button.Background = CalendarElements.Brush("#00000000");
            Upcoming.Children.Add(button);
        }
    }
    private void VisibilityChanged(string id, bool hidden)
    {
        if (_rendering || _model is null) return;
        _model.Store.SetCalendarHidden(id, hidden);
    }
    private void SetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_rendering && _model is not null && SetPicker.SelectedItem is ComboBoxItem item)
            _model.Store.ActivateSet((string)item.Tag);
    }
    private void PreviousMonth(object sender, RoutedEventArgs e) { _month = _month.AddMonths(-1); Render(); }
    private void NextMonth(object sender, RoutedEventArgs e) { _month = _month.AddMonths(1); Render(); }
    private async void CreateSetClicked(object sender, RoutedEventArgs e)
    {
        if (_model is null || _creatingSet) return;
        _creatingSet = true;
        try
        {
            var name = new TextBox { Header = "Set name", PlaceholderText = "Work or Family" };
            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(name);
            panel.Children.Add(new TextBlock { Text = "Choose calendars to include:" });
            var checks = _model.Store.Calendars.Select(c => (Calendar: c, Check: new CheckBox { Content = c.SourceTitle + " / " + c.Title })).ToArray();
            foreach (var pair in checks) panel.Children.Add(pair.Check);
            var validation = new TextBlock { TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(validation);
            var dialog = new ContentDialog
            {
                Title = "Create calendar set",
                Content = new ScrollViewer { Content = panel, MaxHeight = 500 },
                PrimaryButtonText = "Create",
                CloseButtonText = "Cancel",
                XamlRoot = XamlRoot
            };
            ThemeRendering.Watch(dialog, () => ThemeRendering.ApplyPopup(dialog));
            ThemeRendering.ApplyPopup(dialog);
            dialog.PrimaryButtonClick += (_, args) =>
            {
                if (string.IsNullOrWhiteSpace(name.Text) || !checks.Any(c => c.Check.IsChecked == true))
                { validation.Text = "Enter a name and choose at least one calendar."; args.Cancel = true; }
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var set = new CalendarSet { Name = name.Text.Trim(), Calendars = checks.Where(c => c.Check.IsChecked == true).Select(c => c.Calendar.Id).ToList() };
            _model.Store.Sets.Add(set);
            _model.Store.ActivateSet(set.Id);
        }
        catch (Exception error) { _model.ReportError("Calendar set: " + error.Message); }
        finally { _creatingSet = false; }
    }
}
