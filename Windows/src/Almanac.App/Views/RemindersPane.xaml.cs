using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Almanac.App.Views;

public sealed partial class RemindersPane : UserControl
{
    private MainViewModel? _model;
    public RemindersPane() => InitializeComponent();
    internal void Initialize(MainViewModel model) { _model = model; DataContext = model; }
    internal void Render()
    {
        if (_model is null) return;
        RemindersSurface.Background = ThemeRendering.Token("surface");
        RemindersSurface.BorderBrush = ThemeRendering.Token("gridLine");
        Foreground = ThemeRendering.Token("textPrimary");
        ReminderGroups.Spacing = ThemeRendering.RowSpacing;
        ReminderGroups.Children.Clear();
        var now = DateTimeOffset.Now;
        string[] groups = ["Overdue", "Today", "Upcoming", "No Date"];
        foreach (var name in groups)
        {
            var reminders = _model.Store.Reminders.Where(r => !r.IsMacReminder && !r.IsCompleted && CalendarViewLayout.ReminderGroup(r, now) == name)
                .OrderBy(r => r.Due).ThenBy(r => r.Title).ToArray();
            ReminderGroups.Children.Add(CalendarElements.Label($"{name} ({reminders.Length})"));
            if (reminders.Length == 0)
                ReminderGroups.Children.Add(new TextBlock { Text = "None", FontSize = 12, Foreground = ThemeRendering.Token("textSecondary") });
            foreach (var reminder in reminders)
            {
                var content = new StackPanel { Spacing = Math.Max(2, ThemeRendering.RowSpacing / 2) };
                content.Children.Add(new TextBlock { Text = reminder.Title, TextWrapping = TextWrapping.Wrap, Foreground = ThemeRendering.Token("textPrimary"), FontFamily = ThemeService.Current.CalendarFont, FontSize = ThemeRendering.Theme.Density.EventTitleSize });
                if (reminder.Due is { } due)
                    content.Children.Add(new TextBlock { Text = reminder.DueHasTime ? $"{Fmt.Day(due)} · {Fmt.Time(due)}" : Fmt.Day(due), FontSize = 11, Foreground = ThemeRendering.Token("textSecondary") });
                content.Children.Add(new TextBlock { Text = reminder.ListID, FontSize = 10, Foreground = ThemeRendering.Token("textSecondary") });
                var check = new CheckBox { Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 2, 0, 4) };
                ToolTipService.SetToolTip(check, "Complete reminder");
                check.Checked += async (_, _) => { if (!await _model.CompleteReminderAsync(reminder)) check.IsChecked = false; };
                ReminderGroups.Children.Add(check);
            }
        }
        if (_model.Store.MacSupported == true)
        {
            ReminderGroups.Children.Add(CalendarElements.Label("Mac reminders"));
            if (_model.Store.MacReminderStatus.Length > 0)
                ReminderGroups.Children.Add(new TextBlock { Text = _model.Store.MacReminderStatus, TextWrapping = TextWrapping.Wrap, Foreground = ThemeRendering.Token("textSecondary") });
            foreach (var group in _model.Store.MacReminderGroups)
            {
                ReminderGroups.Children.Add(CalendarElements.Label($"{group.Title} ({group.Items.Count})"));
                foreach (var reminder in group.Items) AddMacReminder(reminder);
            }
        }
    }
    private void AddMacReminder(ReminderItem reminder)
    {
        if (_model is null) return;
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(new TextBlock { Text = reminder.Title, TextWrapping = TextWrapping.Wrap, Foreground = ThemeRendering.Token("textPrimary") });
        content.Children.Add(new TextBlock { Text = reminder.Due is { } due ? Fmt.Day(due) + (reminder.DueHasTime ? " · " + Fmt.Time(due) : "") : "No due date",
            Foreground = ThemeRendering.Token("textSecondary"), FontSize = 11 });
        if (!string.IsNullOrEmpty(reminder.Notes)) content.Children.Add(new TextBlock { Text = reminder.Notes, TextWrapping = TextWrapping.Wrap, Foreground = ThemeRendering.Token("textSecondary"), FontSize = 11 });
        var check = new CheckBox { Content = content, IsEnabled = _model.CanCompleteReminder(reminder), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        bool completing = false;
        async Task Complete()
        {
            if (completing) return;
            completing = true;
            check.IsEnabled = false;
            try { if (!await _model.CompleteReminderAsync(reminder)) check.IsChecked = false; }
            finally { completing = false; check.IsEnabled = _model.CanCompleteReminder(reminder); }
        }
        check.Checked += async (_, _) => await Complete();
        ToolTipService.SetToolTip(check, "Complete reminder on your Mac");
        ReminderGroups.Children.Add(check);
        var details = CalendarElements.Button("Details", () => { });
        details.Click += (_, _) => CalendarElements.ShowReminderDetails(_model, reminder, details, Complete);
        ReminderGroups.Children.Add(details);
    }
    private void AddClicked(object sender, RoutedEventArgs e) => Add();
    private void ReminderKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        Add();
    }
    private void Add()
    {
        if (_model?.AddReminder(ReminderInput.Text) == true) ReminderInput.Text = "";
    }
}
