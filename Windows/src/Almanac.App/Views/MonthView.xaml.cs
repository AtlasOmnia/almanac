using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Almanac.App.Views;

public sealed partial class MonthView : UserControl
{
    public MonthView() => InitializeComponent();
    internal void Render(MainViewModel model)
    {
        Background = ThemeRendering.Token("background");
        Foreground = ThemeRendering.Token("textPrimary");
        Weekdays.Background = ThemeRendering.Token("surfaceAlt");
        MonthGrid.Children.Clear(); MonthGrid.RowDefinitions.Clear(); MonthGrid.ColumnDefinitions.Clear();
        Weekdays.Children.Clear(); Weekdays.ColumnDefinitions.Clear();
        string[] names = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
        for (int column = 0; column < 7; column++)
        {
            MonthGrid.ColumnDefinitions.Add(new ColumnDefinition());
            Weekdays.ColumnDefinitions.Add(new ColumnDefinition());
            var title = new TextBlock { Text = names[column], FontSize = 12, Foreground = ThemeRendering.Token("textSecondary"), FontFamily = ThemeService.Current.CalendarFont, TextAlignment = TextAlignment.Center, Margin = new Thickness(4, 6, 4, 6) };
            Grid.SetColumn(title, column); Weekdays.Children.Add(title);
        }
        for (int row = 0; row < 6; row++) MonthGrid.RowDefinitions.Add(new RowDefinition());
        var dates = CalendarMath.MonthGrid(CalendarMath.Local(model.SelectedDate));
        for (int index = 0; index < dates.Length; index++)
        {
            var date = dates[index].LocalDateTime.Date;
            var events = model.EventsOn(date);
            var reminders = model.CalendarRemindersOn(date);
            var cell = new Grid
            {
                BorderBrush = ThemeRendering.Token(date == model.SelectedDate.Date ? "accent" : "gridLine"),
                BorderThickness = new Thickness(date == model.SelectedDate.Date ? 1 : .5),
                Background = ThemeRendering.Token("background"),
                Padding = new Thickness(3),
                AllowDrop = true
            };
            cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cell.RowDefinitions.Add(new RowDefinition());
            var layers = ThemeRendering.DayBackground(date);
            Grid.SetRowSpan(layers, 2);
            cell.Children.Add(layers);
            var dayButton = CalendarElements.Button(date.Day.ToString(), () => model.SelectDate(date, "Day"));
            dayButton.Padding = new Thickness(4, 0, 4, 0); dayButton.MinHeight = 24;
            dayButton.Opacity = date.Month == model.SelectedDate.Month ? 1 : .4;
            if (date == DateTime.Today) dayButton.Foreground = ThemeRendering.Token("accent");
            ToolTipService.SetToolTip(dayButton, date.ToString("D") + " · open Day view");
            cell.Children.Add(dayButton);
            var stack = new StackPanel { Spacing = ThemeRendering.RowSpacing };
            double chipHeight = Math.Max(22, ThemeRendering.Theme.Density.EventTitleSize + 8);
            Grid.SetRow(stack, 1); cell.Children.Add(stack);
            int previousLimit = -1;
            void Fill()
            {
                int limit = Math.Max(1, (int)((Math.Max(94, cell.ActualHeight) - 32) / (chipHeight + stack.Spacing)));
                if (previousLimit == limit) return;
                previousLimit = limit;
                stack.Children.Clear();
                var counts = ReminderPlacement.MonthCounts(events.Count, reminders.Count, limit);
                foreach (var item in events.Take(counts.EventsShown))
                {
                    var card = CalendarElements.EventButton(model, item, true);
                    card.Height = chipHeight;
                    if (item.IsAllDay && ThemeRendering.EventText(card) is { } label)
                        label.Text = (item.Start < CalendarMath.Local(date) ? "‹ " : "") + item.Title
                            + (item.End > CalendarMath.Local(date.AddDays(1)) ? " ›" : "");
                    if (model.CanEdit(item))
                    {
                        card.CanDrag = true;
                        card.DragStarting += (_, args) => { args.Data.SetText(item.Id); args.Data.RequestedOperation = DataPackageOperation.Move; };
                    }
                    stack.Children.Add(card);
                }
                foreach (var reminder in reminders.Take(counts.RemindersShown))
                {
                    var chip = CalendarElements.ReminderChip(model, reminder);
                    chip.Height = chipHeight;
                    stack.Children.Add(chip);
                }
                if (counts.HiddenCount > 0)
                {
                    var more = new Button { Content = $"+{counts.HiddenCount} more", Padding = new Thickness(4, 0, 4, 0), MinHeight = 22, FontSize = 11,
                        Foreground = ThemeRendering.Token("textPrimary") };
                    ToolTipService.SetToolTip(more, $"Show all {events.Count + reminders.Count} events and reminders on {date:D}");
                    more.Click += (_, _) => ShowAll(model, date, more);
                    stack.Children.Add(more);
                }
            }
            cell.SizeChanged += (_, _) => Fill();
            Fill();
            cell.DragOver += (_, args) =>
            {
                if (!args.DataView.Contains(StandardDataFormats.Text)) return;
                args.AcceptedOperation = DataPackageOperation.Move;
                args.DragUIOverride.Caption = "Move event to " + date.ToString("MMM d");
                args.Handled = true;
            };
            cell.Drop += async (_, args) =>
            {
                if (!args.DataView.Contains(StandardDataFormats.Text)) return;
                var deferral = args.GetDeferral();
                try
                {
                    var id = await args.DataView.GetTextAsync();
                    var item = model.VisibleEvents.FirstOrDefault(e => e.Id == id);
                    if (item is not null && model.CanEdit(item))
                        await model.MoveOrResizeAsync(item, 0, (date - item.Start.LocalDateTime.Date).Days, false);
                }
                catch (Exception error) { model.ReportError("Move event: " + error.Message); }
                finally { deferral.Complete(); }
            };
            Grid.SetColumn(cell, index % 7); Grid.SetRow(cell, index / 7); MonthGrid.Children.Add(cell);
        }
    }
    private static void ShowAll(MainViewModel model, DateTime date, FrameworkElement anchor)
    {
        var panel = new StackPanel { MinWidth = 260, MaxWidth = 440 };
        var scroll = new ScrollViewer { Content = panel, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var flyout = new Flyout { Content = scroll };
        void Redraw()
        {
            flyout.FlyoutPresenterStyle = ThemeRendering.FlyoutStyle();
            ThemeRendering.ApplyPopup(scroll);
            panel.Spacing = ThemeRendering.RowSpacing;
            panel.Children.Clear();
            var events = model.EventsOn(date);
            var reminders = model.CalendarRemindersOn(date);
            panel.Children.Add(new TextBlock { Text = $"{date:D} · {events.Count} events · {reminders.Count} reminders", Foreground = ThemeRendering.Token("textPrimary"), FontFamily = ThemeService.Current.CalendarFont, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            // All events first, then every reminder, including rows hidden by the month cell.
            foreach (var item in events) panel.Children.Add(CalendarElements.EventButton(model, item));
            foreach (var reminder in reminders) panel.Children.Add(CalendarElements.ReminderChip(model, reminder, false));
        }
        void Refreshed(object? sender, EventArgs args) => Redraw();
        flyout.Opened += (_, _) => model.Refreshed += Refreshed;
        flyout.Closed += (_, _) => model.Refreshed -= Refreshed;
        ThemeRendering.Watch(scroll, Redraw);
        Redraw();
        flyout.ShowAt(anchor);
    }
}
