using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using System.Runtime.InteropServices;
using Windows.UI;

namespace Almanac.App.Views;

internal static class CalendarElements
{
    internal static SolidColorBrush Brush(string hex, byte? alpha = null)
    {
        try
        {
            // Fixture hex is RGBA (alpha last), not XAML ARGB.
            var color = ThemeColor.Parse(hex);
            return new(Color.FromArgb(alpha ?? color.A, color.R, color.G, color.B));
        }
        catch (FormatException) { return new(Colors.SlateGray); }
        catch (ArgumentException) { return new(Colors.SlateGray); }
    }
    internal static SolidColorBrush ColorFor(MainViewModel model, CalEvent item, byte alpha = 255) =>
        Brush(model.Store.EventColor(item), alpha);
    internal static Button Button(string text, Action action)
    {
        var result = new Button { Content = text, Padding = new Thickness(8, 4, 8, 4), Foreground = ThemeRendering.Token("textPrimary"), FontFamily = ThemeService.Current.CalendarFont };
        result.Click += (_, _) => action();
        return result;
    }
    internal static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 11,
        Foreground = ThemeRendering.Token("textSecondary"),
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Margin = new Thickness(0, 10, 0, 4)
    };
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    private static void Activate(Button button, Action singleClick, Action? doubleClick = null)
    {
        if(doubleClick is null) {button.Click+=(_,_)=>singleClick();return;}
        var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(GetDoubleClickTime()+25)};
        timer.Tick+=(_,_)=>{timer.Stop();if(button.IsLoaded)singleClick();};
        button.Click+=(_,_)=>{timer.Stop();timer.Start();};
        button.AddHandler(UIElement.DoubleTappedEvent,new DoubleTappedEventHandler((_,args)=>{timer.Stop();doubleClick();args.Handled=true;}),true);
        button.Unloaded+=(_,_)=>timer.Stop();
    }
    internal static Button EventButton(MainViewModel model, CalEvent item, bool compact = false, Func<bool>? allowDetails = null, Action? openDay = null)
    {
        bool travel = model.Store.Travel.Values.Any(t => t.BlockInCalendar && t.BlockEventItemID == item.ItemID);
        string title = compact ? (item.IsAllDay ? "" : Fmt.Time(item.Start) + "  ") + item.Title
            : item.Title + "\n" + (item.IsAllDay ? "All day" : $"{Fmt.Time(item.Start)} – {Fmt.Time(item.End)}");
        var result = new Button
        {
            Content = ThemeRendering.EventFace(model, item, title, compact, travel),
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Background = Brush("#00000000"),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(ThemeRendering.Theme.Style.EventCornerRadius),
            MinWidth = 0,
            MinHeight = 22
        };
        AutomationProperties.SetName(result, item.Title + ", " + Fmt.Range(item.Start, item.End, item.IsAllDay));
        ToolTipService.SetToolTip(result, item.Title + "\n" + Fmt.Range(item.Start, item.End, item.IsAllDay)
            + (model.CanEdit(item) ? "\nDrag to move; bottom edge to resize." : "\nRead-only calendar"));
        Activate(result, () => { if (allowDetails?.Invoke() != false) model.ShowDetails(item, result); }, openDay);
        var menu = new MenuFlyout();
        var saveTemplate = new MenuFlyoutItem { Text = "Save as template" };
        saveTemplate.Click += (_, _) => { if(!model.Store.SaveTemplate(EventTemplate.From(item,model.Store.CalendarKey(item.CalendarID)))) model.ReportError(model.Store.LastError??"Template could not be saved."); };
        menu.Items.Add(saveTemplate);
        if(!item.IsMacEvent && Proposal.IdInNotes(item.Notes) is not null && model.CanEdit(item))
        {
            var confirm=new MenuFlyoutItem {Text="Confirm this time"};
            confirm.Click+=(_,_)=>{if(!model.Store.ResolveProposal(item,true))model.ReportError(model.Store.LastError??"Could not confirm.");};
            var cancel=new MenuFlyoutItem {Text="Cancel proposal"};
            cancel.Click+=(_,_)=>{if(!model.Store.ResolveProposal(item,false))model.ReportError(model.Store.LastError??"Could not cancel.");};
            menu.Items.Add(confirm);menu.Items.Add(cancel);
        }
        result.ContextFlyout=menu;
        return result;
    }
    /// <summary>Separate checkbox/body targets, no drag handlers. Shared by Month and the time grid.</summary>
    internal static Grid ReminderChip(MainViewModel model, CalendarReminder placement, bool compact = true, Action? openDay = null)
    {
        var item = placement.Reminder;
        var root = new Grid
        {
            MinWidth = 0, MinHeight = 22,
            Background = ThemeRendering.Token("surfaceAlt"),
            CornerRadius = new CornerRadius(ThemeRendering.Theme.Style.EventCornerRadius),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        root.SizeChanged += (_, _) => root.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, Math.Max(0, root.ActualWidth), Math.Max(0, root.ActualHeight))
        };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        // Reminders keep the list-colored leading bar even for filled/outline/dot event styles.
        var bar = new Border { Width = 3, Background = Brush(item.ColorHex), HorizontalAlignment = HorizontalAlignment.Left,
            IsHitTestVisible = false };
        if (item.IsMacReminder && !ThemeColor.TryParse(item.ColorHex, out _)) bar.Visibility = Visibility.Collapsed;
        Grid.SetColumnSpan(bar, 2);
        root.Children.Add(bar);
        var circle = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 13, Height = 13, StrokeThickness = 1.5, Stroke = ThemeRendering.Token("textSecondary")
        };
        var check = new Button
        {
            Content = circle, MinWidth = 0, MinHeight = 0, Padding = new Thickness(3, 2, 3, 2),
            Margin = new Thickness(4, 0, 0, 0),
            Background = Brush("#00000000"), BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch
        };
        AutomationProperties.SetName(check, "Complete reminder: " + item.Title);
        check.IsEnabled = model.CanCompleteReminder(item);
        ToolTipService.SetToolTip(check, "Complete reminder");
        root.Children.Add(check);
        var text = new Grid { MinWidth = 0 };
        text.ColumnDefinitions.Add(new ColumnDefinition());
        text.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        text.Children.Add(new TextBlock
        {
            Text = item.Title, FontSize = ThemeRendering.Theme.Density.EventTitleSize,
            FontFamily = ThemeService.Current.CalendarFont,
            Foreground = ThemeRendering.Token(placement.IsOverdue ? "nowLine" : "textPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (placement.IsOverdue)
        {
            var overdue = new TextBlock { Text = "overdue", FontSize = 10, Foreground = ThemeRendering.Token("textSecondary"),
                Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(overdue, 1); text.Children.Add(overdue);
        }
        var body = new Button
        {
            Content = text, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0, 2, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch, Background = Brush("#00000000"), BorderThickness = new Thickness(0)
        };
        Grid.SetColumn(body, 1); root.Children.Add(body);
        string due = item.Due is { } d ? Fmt.Day(d) + (item.DueHasTime ? " · " + Fmt.Time(d) : "") : "No due date";
        string listTitle = model.Store.ReminderListTitle(item);
        AutomationProperties.SetName(body, $"{item.Title}, {due}, {listTitle}" + (placement.IsOverdue ? ", overdue" : ""));
        ToolTipService.SetToolTip(body, item.Title + "\n" + due + "\n" + listTitle + "\nOpen reminder details");
        bool completing = false;
        async Task Complete()
        {
            if (completing) return;
            completing = true;
            root.IsHitTestVisible = false;
            try
            {
                // Remote reminders never fade/disappear optimistically. Only the awaited source reload
                // removes them; a failed completion or failed reload leaves the visible reminder intact.
                if (!item.IsMacReminder) await FadeReminder(root);
                if (!await model.CompleteReminderAsync(item)) root.Opacity = 1;
            }
            catch (Exception error) { root.Opacity = 1; model.ReportError("Complete reminder: " + error.Message); }
            finally { completing = false; root.IsHitTestVisible = true; }
        }
        check.Click += async (_, _) => await Complete();
        Activate(body, () => ShowReminderDetails(model, item, body, Complete), openDay);
        return root;
    }

    private static async Task FadeReminder(FrameworkElement chip)
    {
        var done = new TaskCompletionSource<bool>();
        var fade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = chip.Opacity, To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(140)),
            FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop
        };
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fade, chip);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(fade);
        storyboard.Completed += (_, _) => { chip.Opacity = 0; done.TrySetResult(true); };
        storyboard.Begin();
        await done.Task;
    }

    internal static void ShowReminderDetails(MainViewModel model, ReminderItem snapshot, FrameworkElement anchor, Func<Task> complete)
    {
        if (snapshot.IsMacReminder) { ShowMacReminderDetails(model, snapshot, anchor, complete); return; }
        var item = model.Store.Reminders.FirstOrDefault(r => !r.IsMacReminder && r.Id == snapshot.Id);
        if (item is null || item.IsCompleted) return;
        var panel = new StackPanel { Width = 320, Spacing = 8 };
        var title = new TextBox { Header = "Title", Text = item.Title };
        var dated = new CheckBox { Content = "Due date", IsChecked = item.Due is not null };
        var date = new CalendarDatePicker { Date = item.Due?.ToLocalTime(), PlaceholderText = "Choose due date" };
        var timed = new CheckBox { Content = "Include time", IsChecked = item.DueHasTime };
        var time = new TimePicker { Time = item.Due?.LocalDateTime.TimeOfDay ?? TimeSpan.FromHours(9), MinuteIncrement = 1 };
        var list = new TextBox { Header = "List", Text = item.ListID };
        var notes = new TextBox { Header = "Notes", Text = item.Notes ?? "", AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 72, MaxHeight = 140 };
        var status = new TextBlock { Foreground = ThemeRendering.Token("nowLine"), TextWrapping = TextWrapping.Wrap };
        void EnableDue()
        {
            date.IsEnabled = dated.IsChecked == true;
            timed.IsEnabled = dated.IsChecked == true;
            time.IsEnabled = dated.IsChecked == true && timed.IsChecked == true;
        }
        dated.Checked += (_, _) => EnableDue(); dated.Unchecked += (_, _) => EnableDue();
        timed.Checked += (_, _) => EnableDue(); timed.Unchecked += (_, _) => EnableDue(); EnableDue();
        foreach (var field in new FrameworkElement[] { title, dated, date, timed, time, list, notes, status }) panel.Children.Add(field);
        var scroll = new ScrollViewer { Content = panel, MaxHeight = 600, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var flyout = new Flyout { Content = scroll, FlyoutPresenterStyle = ThemeRendering.FlyoutStyle() };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(Button("Save", () =>
        {
            if (dated.IsChecked == true && date.Date is null) { status.Text = "Choose a due date, or turn Due date off."; return; }
            var latest = model.Store.Reminders.FirstOrDefault(r => !r.IsMacReminder && r.Id == item.Id);
            if (latest is null || latest.IsCompleted) { flyout.Hide(); return; }
            bool hasTime = dated.IsChecked == true && timed.IsChecked == true;
            DateTimeOffset? dueDate = dated.IsChecked == true ? CalendarMath.Local(date.Date!.Value.Date.Add(hasTime ? time.Time : TimeSpan.Zero)) : null;
            string listId = list.Text.Trim();
            string color = model.Store.Reminders.FirstOrDefault(r => !r.IsMacReminder && r.ListID == listId)?.ColorHex ?? latest.ColorHex;
            if (model.UpdateReminder(latest with { Title = title.Text, Due = dueDate, DueHasTime = hasTime,
                ListID = listId, ColorHex = color, Notes = notes.Text })) flyout.Hide();
            else status.Text = model.ErrorMessage;
        }));
        var completeButton = Button("Complete", () => { });
        completeButton.Click += async (_, _) => { flyout.Hide(); await complete(); };
        actions.Children.Add(completeButton);
        actions.Children.Add(Button("Delete", () => { if (model.DeleteReminder(item)) flyout.Hide(); else status.Text = model.ErrorMessage; }));
        panel.Children.Add(actions);
        ThemeRendering.ApplyPopup(scroll);
        flyout.ShowAt(anchor);
    }

    private static void ShowMacReminderDetails(MainViewModel model, ReminderItem snapshot, FrameworkElement anchor, Func<Task> complete)
    {
        // Display and complete the exact same reviewed object, not whichever title a refresh now holds.
        if (model.Store.GetMacReminderSnapshot(snapshot) is null) return;
        var panel = new StackPanel { Width = 320, Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = snapshot.Title, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = model.Store.ReminderListTitle(snapshot), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = snapshot.Due is { } due ? Fmt.Day(due) + (snapshot.DueHasTime ? " · " + Fmt.Time(due) : "") : "No due date", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBox { Header = "Notes", Text = snapshot.Notes ?? "", IsReadOnly = true,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 180 });
        panel.Children.Add(new TextBlock { Text = "Mac reminder · Only completion is available here. Edit or delete it on your Mac.", TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var completeButton = Button("Complete", () => { });
        completeButton.IsEnabled = model.CanCompleteReminder(snapshot);
        actions.Children.Add(completeButton);
        actions.Children.Add(new Button { Content = "Edit", IsEnabled = false });
        actions.Children.Add(new Button { Content = "Delete", IsEnabled = false });
        panel.Children.Add(actions);
        var flyout = new Flyout { Content = panel, FlyoutPresenterStyle = ThemeRendering.FlyoutStyle() };
        void EligibilityChanged(object? sender, EventArgs args) => completeButton.IsEnabled = model.CanCompleteReminder(snapshot);
        model.Store.Changed += EligibilityChanged;
        model.Store.ErrorChanged += EligibilityChanged;
        flyout.Closed += (_, _) => { model.Store.Changed -= EligibilityChanged; model.Store.ErrorChanged -= EligibilityChanged; };
        completeButton.Click += async (_, _) => { flyout.Hide(); await complete(); };
        ThemeRendering.ApplyPopup(panel);
        flyout.ShowAt(anchor);
    }

    internal static Grid MiniMonth(MainViewModel model, DateTime month, Action<DateTime> select, bool small = false)
    {
        var grid = new Grid { RowSpacing = Math.Max(0, ThemeRendering.RowSpacing - 2) };
        for (int i = 0; i < 7; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 7; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] names = ["S", "M", "T", "W", "T", "F", "S"];
        for (int c = 0; c < 7; c++)
        {
            var title = new TextBlock { Text = names[c], FontSize = 10, Foreground = ThemeRendering.Token("textSecondary"), FontFamily = ThemeService.Current.CalendarFont, HorizontalAlignment = HorizontalAlignment.Center };
            Grid.SetColumn(title, c);
            grid.Children.Add(title);
        }
        var first = new DateTime(month.Year, month.Month, 1);
        var begin = first.AddDays(-(int)first.DayOfWeek);
        var visible = model.VisibleEvents.ToArray();
        for (int i = 0; i < 42; i++)
        {
            var date = begin.AddDays(i);
            bool busy = visible.Any(e => CalendarViewLayout.OnDay(e, date));
            var panel = new StackPanel { Spacing = 1, HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(new TextBlock
            {
                Text = date.Day.ToString(),
                FontSize = small ? 10 : 11,
                FontFamily = ThemeService.Current.CalendarFont,
                Foreground = ThemeRendering.Token(date == DateTime.Today ? "accent" : "textPrimary"),
                HorizontalAlignment = HorizontalAlignment.Center,
                FontWeight = date == DateTime.Today ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal
            });
            panel.Children.Add(new Border { Width = 3, Height = 3, CornerRadius = new CornerRadius(2), Background = ThemeRendering.Token("accent"), Opacity = busy ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Center });
            var day = new Button
            {
                Content = panel,
                Padding = new Thickness(2),
                MinWidth = 20,
                MinHeight = small ? 23 : 28,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Opacity = date.Month == month.Month ? 1 : .35,
                Background = ThemeRendering.Token(date == model.SelectedDate.Date || date == DateTime.Today ? "todayHighlight" : "background"),
                BorderBrush = ThemeRendering.Token("accent"),
                BorderThickness = new Thickness(date == model.SelectedDate.Date ? 1 : 0)
            };
            AutomationProperties.SetName(day, date.ToString("D") + (busy ? ", has events" : ""));
            day.Click += (_, _) => select(date);
            Grid.SetColumn(day, i % 7);
            Grid.SetRow(day, 1 + i / 7);
            grid.Children.Add(day);
        }
        return grid;
    }
}
