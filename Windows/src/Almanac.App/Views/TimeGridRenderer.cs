using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;

namespace Almanac.App.Views;

/// <summary>Shared day/week surface with wall-clock slices and cancellable pointer transactions.</summary>
internal sealed class TimeGridRenderer
{
    internal static double HourHeight => ThemeRendering.Theme.Density.HourHeight;
    private readonly Grid _header;
    private readonly Grid _allDay;
    private readonly Grid _timeline;
    private readonly ScrollViewer _scroll;
    private MainViewModel? _model;
    private DateTime[] _days = [];
    private DragSession? _drag;
    private ResizeHandle? _touchSelectedHandle;
    private string? _touchSelectedItemId;
    private bool _scrolled;
    private double _gutter;
    private double _lastHourHeight;
    private string _reminderClockState = "";
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly List<Action> _updateNow = [];

    internal TimeGridRenderer(Grid header, Grid allDay, Grid timeline, ScrollViewer scroll)
    {
        _header = header; _allDay = allDay; _timeline = timeline; _scroll = scroll;
        _timeline.Unloaded += (_, _) => { CancelDrag(); _clock.Stop(); };
        _timeline.Loaded += (_, _) => _clock.Start();
        _timeline.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, args) =>
        {
            if (args.Key != VirtualKey.Escape || _drag is null) return;
            CancelDrag(); args.Handled = true;
        }), true);
        _clock.Tick += (_, _) =>
        {
            // A due time passing (or midnight) changes placement even without user input.
            // Never rebuild the surface during an active captured gesture.
            if (_model is { } model && _drag is null && ReminderClockState(model) != _reminderClockState)
            {
                model.Refresh();
                return;
            }
            foreach (var update in _updateNow) update();
        };
        _scroll.Loaded += (_, _) =>
        {
            if (_scrolled) return;
            _scrolled = true;
            _scroll.ChangeView(null, 7 * HourHeight, null, true);
        };
    }
    internal void Render(MainViewModel model, DateTime[] days)
    {
        CancelDrag();
        _touchSelectedHandle = null;
        _updateNow.Clear();
        double previousHour = _lastHourHeight;
        _lastHourHeight = HourHeight;
        double? scrollOffset = previousHour > 0 && previousHour != HourHeight
            ? _scroll.VerticalOffset / previousHour * HourHeight : null;
        _header.Background = ThemeRendering.Token("surfaceAlt");
        _allDay.Background = ThemeRendering.Token("surfaceAlt");
        _timeline.Background = ThemeRendering.Token("background");
        _model = model;
        _reminderClockState = ReminderClockState(model);
        _days = days;
        TimeZoneInfo? secondary = null;
        if (!string.IsNullOrWhiteSpace(model.Store.SecondTimeZone))
        {
            try { secondary = TimeZoneInfo.FindSystemTimeZoneById(model.Store.SecondTimeZone); }
            catch (TimeZoneNotFoundException) { model.ReportError("Second time zone was not found. Choose a valid ID in Settings."); }
            catch (InvalidTimeZoneException) { model.ReportError("The second time zone is invalid. Update it in Settings."); }
        }
        _gutter = secondary is null ? 62 : 126;
        foreach (var grid in new[] { _header, _allDay, _timeline })
        {
            grid.Children.Clear(); grid.ColumnDefinitions.Clear();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_gutter) });
            foreach (var _ in days) grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        _timeline.Height = 24 * HourHeight;
        RenderGutter(secondary);
        for (int index = 0; index < days.Length; index++)
        {
            var date = days[index];
            var title = CalendarElements.Button(date.ToString("ddd  d"), () => model.SelectDate(date, "Day"));
            title.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (date == DateTime.Today)
            {
                title.Foreground = ThemeRendering.Token("accent");
                title.Background = ThemeRendering.Token("todayHighlight");
            }
            title.BorderBrush = ThemeRendering.Token("accent");
            title.BorderThickness = new Thickness(date == model.SelectedDate.Date ? 1 : 0);
            ToolTipService.SetToolTip(title, "Open " + date.ToString("D") + " in Day view");
            Grid.SetColumn(title, index + 1); _header.Children.Add(title);
            RenderAllDay(index, date);
            RenderDay(index, date);
        }
        if (scrollOffset is { } offset)
        {
            // Use the new extent when density grows; otherwise ChangeView clamps to the old height.
            _scroll.UpdateLayout();
            _scroll.ChangeView(null, offset, null, true);
        }
    }
    private static string ReminderClockState(MainViewModel model) => DateTime.Today.Ticks + ":" +
        string.Join("|", model.Store.Reminders.Where(r => !r.IsCompleted && r.Due is not null)
            .Select(r => r.Id + ":" + CalendarViewLayout.ReminderGroup(r, DateTimeOffset.Now)));

    private void RenderGutter(TimeZoneInfo? secondary)
    {
        var zoneText = new TextBlock
        {
            Text = secondary is null ? "Local" : "Local  |  " + secondary.Id,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 10,
            Foreground = ThemeRendering.Token("textSecondary"),
            FontFamily = ThemeService.Current.CalendarFont,
            Margin = new Thickness(4),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(zoneText, secondary is null ? TimeZoneInfo.Local.DisplayName : TimeZoneInfo.Local.DisplayName + "\n" + secondary.DisplayName);
        _header.Children.Add(zoneText);
        _allDay.Children.Add(new TextBlock { Text = "all-day", FontSize = 11, Foreground = ThemeRendering.Token("textSecondary"), Margin = new Thickness(5) });
        var gutter = new Canvas { Height = 24 * HourHeight };
        _timeline.Children.Add(gutter);
        for (int hour = 0; hour < 24; hour++)
        {
            var instant = CalendarMath.Local(_days[0].AddHours(hour));
            var label = new TextBlock { Text = instant.ToLocalTime().ToString("h tt"), Width = 55, TextAlignment = TextAlignment.Right, FontSize = 10, Foreground = ThemeRendering.Token("textSecondary"), FontFamily = ThemeService.Current.CalendarFont };
            Canvas.SetTop(label, hour * HourHeight + 2); gutter.Children.Add(label);
            if (secondary is null) continue;
            var wall = CalendarMath.Wall(instant, secondary);
            var other = new TextBlock
            {
                Text = wall.ToString("h tt") + (wall.Date == _days[0] ? "" : wall.Date > _days[0] ? " +1" : " −1"),
                Width = 61,
                TextAlignment = TextAlignment.Right,
                FontSize = 10,
                Foreground = ThemeRendering.Token("textSecondary"),
                FontFamily = ThemeService.Current.CalendarFont
            };
            Canvas.SetLeft(other, 61); Canvas.SetTop(other, hour * HourHeight + 2); gutter.Children.Add(other);
        }
    }
    private void RenderAllDay(int index, DateTime date)
    {
        var stack = new StackPanel { Spacing = ThemeRendering.RowSpacing, Padding = new Thickness(2), MinHeight = 28 };
        foreach (var item in _model!.EventsOn(date).Where(e => e.IsAllDay))
        {
            var card = CalendarElements.EventButton(_model, item, true);
            var before = item.Start < CalendarMath.Local(date);
            var after = item.End > CalendarMath.Local(date.AddDays(1));
            if (ThemeRendering.EventText(card) is { } text) text.Text = (before ? "‹ " : "") + item.Title + (after ? " ›" : "");
            stack.Children.Add(card);
        }
        foreach (var reminder in _model!.CalendarRemindersOn(date).Where(r => r.IsAllDay))
            stack.Children.Add(CalendarElements.ReminderChip(_model, reminder));
        Grid.SetColumn(stack, index + 1); _allDay.Children.Add(stack);
    }
    private void RenderDay(int dayIndex, DateTime date)
    {
        var model = _model!;
        var canvas = new Canvas { Height = 24 * HourHeight, Background = ThemeRendering.Token("background") };
        Grid.SetColumn(canvas, dayIndex + 1); _timeline.Children.Add(canvas);
        var background = ThemeRendering.DayBackground(date);
        background.IsHitTestVisible = true;
        background.Height = 24 * HourHeight;
        foreach (var layer in background.Children) Grid.SetRowSpan((FrameworkElement)layer, 24);
        canvas.Children.Add(background);
        for (int hour = 0; hour < 24; hour++)
        {
            int selectedHour = hour;
            background.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HourHeight) });
            bool work = hour >= model.Store.WorkStartHour && hour < model.Store.WorkEndHour;
            var cell = new Border
            {
                BorderBrush = ThemeRendering.Token("gridLine"),
                BorderThickness = new Thickness(0, 1, 1, 0),
                Background = work ? CalendarElements.Brush("#00000000") : ThemeRendering.Token("offHoursShade")
            };
            cell.DoubleTapped += (_, args) =>
            {
                args.Handled = true;
                int minutes = Math.Clamp(DragMath.SnappedMinutes(args.GetPosition(cell).Y / HourHeight * 60), 0, 45);
                model.Edit(null, date.AddHours(selectedHour).AddMinutes(minutes));
            };
            Grid.SetRow(cell, hour); background.Children.Add(cell);
        }
        var items = model.EventsOn(date).Where(e => !e.IsAllDay).ToArray();
        var slices = items.Select(e => CalendarViewLayout.Clip(e, date)!).ToArray();
        var reminders = model.CalendarRemindersOn(date).Where(r => !r.IsAllDay).ToArray();
        var slots = ReminderPlacement.Columns(slices.Select(s => (s.StartMinute, s.EndMinute)).ToArray(), reminders);
        var cards = new List<(FrameworkElement Element, LayoutSlot Slot)>();
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i]; var slice = slices[i]; var slot = slots[i];
            bool suppressClick = false;
            var card = CalendarElements.EventButton(model, item, false, () => !suppressClick);
            card.MinHeight = 0;
            // The handle is a SIBLING of the Button, not Button content. Button class handlers
            // cannot take/release its capture or turn a resize release into a detail click.
            var surface = new Grid { Height = Math.Max(16, (slice.EndMinute - slice.StartMinute) / 60 * HourHeight - 2) };
            surface.Children.Add(card);
            var text = ThemeRendering.EventText(card);
            string originalText = (slice.ContinuesBefore ? "‹ " : "") + item.Title + (slice.ContinuesAfter ? " ›" : "")
                + "\n" + Fmt.Time(item.Start) + " – " + Fmt.Time(item.End)
                + (surface.Height > 58 && !string.IsNullOrWhiteSpace(item.Location) ? "\n" + item.Location : "");
            if (text is not null) text.Text = originalText;
            Canvas.SetTop(surface, Math.Min(slice.StartMinute / 60 * HourHeight + 1, 24 * HourHeight - surface.Height));
            ResizeHandle? handle = null;
            var liveEnd = new TextBlock
            {
                Foreground = text?.Foreground ?? ThemeRendering.Token("textPrimary"),
                FontFamily = ThemeService.Current.CalendarFont, FontSize = 11,
                IsHitTestVisible = false
            };
            var liveBadge = new Border
            {
                Child = liveEnd, Background = ThemeRendering.Token("surface"), Padding = new Thickness(4, 1, 4, 1),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 2, 12), Visibility = Visibility.Collapsed, IsHitTestVisible = false
            };
            if (EventResize.HasHandle(model.CanEdit(item), slice.ContinuesAfter, item.IsAllDay))
            {
                handle = new ResizeHandle(text?.Foreground ?? ThemeRendering.Token("textPrimary"));
                if (_touchSelectedItemId == item.Id) { handle.SetSelected(true); _touchSelectedHandle = handle; }
                void SizeHandle() => handle.Height = EventResize.HandleHeight(surface.Height);
                SizeHandle(); surface.SizeChanged += (_, _) => SizeHandle();
                surface.Children.Add(handle);
                surface.Children.Add(liveBadge);
                surface.PointerEntered += (_, args) =>
                {
                    if (args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) handle.SetHovered(true);
                };
                surface.PointerExited += (_, _) => handle.SetHovered(false);
                surface.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
                {
                    if (args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) return;
                    _touchSelectedHandle?.SetSelected(false);
                    _touchSelectedHandle = handle;
                    _touchSelectedItemId = item.Id;
                    handle.SetSelected(true);
                }), true);
            }
            if (model.CanEdit(item))
            {
                void Restore()
                {
                    if (text is not null) text.Text = originalText;
                    liveBadge.Visibility = Visibility.Collapsed;
                    handle?.SetDragging(false);
                    if (handle is not null) handle.Height = EventResize.HandleHeight(surface.Height);
                }
                void WirePointer(UIElement owner, bool resize)
                {
                    owner.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
                    {
                        if (!args.GetCurrentPoint(owner).Properties.IsLeftButtonPressed || _drag is not null) return;
                        suppressClick = resize;
                        if (resize)
                        {
                            args.Handled = true;
                            // Disable system panning on this dedicated strip; also cancel an
                            // ancestor's pending direct manipulation before taking ownership.
                            owner.CancelDirectManipulations();
                            card.Focus(FocusState.Programmatic); // Escape remains routed through the timeline.
                        }
                        if (!owner.CapturePointer(args.Pointer)) return;
                        _drag = new DragSession(item, surface, owner, args.Pointer.PointerId,
                            args.GetCurrentPoint(_timeline).Position, surface.Height, new TranslateTransform(),
                            resize ? new EventResizeSession(item.Start, item.End) : null, Restore, () => suppressClick = true);
                        surface.RenderTransform = _drag.Transform;
                        if (resize) { handle!.SetDragging(true); liveEnd.Text = Fmt.Time(item.End); liveBadge.Visibility = Visibility.Visible; }
                    }), true);
                    void Preview(PointerRoutedEventArgs args)
                    {
                        if (_drag is not { } drag || drag.Owner != owner || drag.PointerId != args.Pointer.PointerId) return;
                        var point = args.GetCurrentPoint(_timeline);
                        var dx = point.Position.X - drag.Origin.X; var dy = point.Position.Y - drag.Origin.Y;
                        if (Math.Abs(dx) < 4 && Math.Abs(dy) < 4 && !drag.Moved) return;
                        drag.Moved = suppressClick = true;
                        Canvas.SetZIndex(canvas, 10);
                        double width = Math.Max(1, (_timeline.ActualWidth - _gutter) / _days.Length);
                        if (drag.Resize is { } resizing)
                        {
                            var end = resizing.Preview(dy / HourHeight * 60, CalendarMath.Local(date.AddDays(1)));
                            drag.Minutes = resizing.CommitMinutes;
                            double endMinute = (CalendarMath.Wall(end) - date).TotalMinutes;
                            surface.Height = Math.Max(16, (endMinute - slice.StartMinute) / 60 * HourHeight - 2);
                            handle!.Height = EventResize.HandleHeight(surface.Height);
                            liveEnd.Text = "End " + Fmt.Time(end);
                            if (text is not null) text.Text = item.Title + "\n" + Fmt.Time(item.Start) + " – " + Fmt.Time(end);
                        }
                        else
                        {
                            drag.Minutes = DragMath.SnappedMinutes(dy / HourHeight * 60);
                            drag.Days = CalendarViewLayout.DragDays(dx, width, dayIndex, _days.Length);
                            drag.Transform.X = drag.Days * width; drag.Transform.Y = drag.Minutes / 60.0 * HourHeight;
                        }
                        args.Handled = true;
                    }
                    owner.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, args) =>
                    {
                        if (_drag is not { } drag || drag.Owner != owner || drag.PointerId != args.Pointer.PointerId) return;
                        if (!args.GetCurrentPoint(owner).IsInContact) { CancelDrag(); return; }
                        Preview(args);
                    }), true);
                    owner.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(async (_, args) =>
                    {
                        if (_drag is not { } drag || drag.Owner != owner || drag.PointerId != args.Pointer.PointerId) return;
                        Preview(args); // Use the release position even if no final Moved was delivered.
                        _drag = null; // Clear BEFORE releasing: capture loss must not cancel this commit.
                        drag.Resize?.Complete();
                        owner.ReleasePointerCaptures();
                        Canvas.SetZIndex(canvas, 0);
                        surface.RenderTransform = null; surface.Height = drag.OriginalHeight; Restore();
                        if (resize) args.Handled = true;
                        if (!drag.Moved) return; // A body click still opens details; an idle handle does not.
                        suppressClick = true; args.Handled = true;
                        if (drag.Minutes != 0 || drag.Days != 0 || drag.Resize?.End != item.End && resize)
                            await model.MoveOrResizeAsync(item, drag.Minutes, drag.Days, resize);
                    }), true);
                    owner.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, args) =>
                    {
                        if (_drag is { } drag && drag.Owner == owner && drag.PointerId == args.Pointer.PointerId) CancelDrag();
                    }), true);
                    owner.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, args) =>
                    {
                        if (_drag is not { } lost || lost.Owner != owner || lost.PointerId != args.Pointer.PointerId) return;
                        if (resize) { CancelDrag(); return; } // Explicit non-Button capture has no implicit-release race.
                        // Preserve existing body move/click behavior: Button can release implicit
                        // capture before the handledEventsToo Released handler runs.
                        if (!owner.DispatcherQueue.TryEnqueue(() => { if (_drag == lost) CancelDrag(); })) CancelDrag();
                    }), true);
                }
                WirePointer(card, false);
                if (handle is not null) WirePointer(handle, true);
                card.KeyDown += (_, args) =>
                {
                    if (args.Key == VirtualKey.Escape && _drag is not null) { CancelDrag(); args.Handled = true; }
                    else if (args.Key is VirtualKey.Enter or VirtualKey.Space) suppressClick = false;
                };
            }
            int travel = model.TravelMinutes(item);
            if (travel > 0 && !slice.ContinuesBefore)
            {
                // A separately materialized travel block must not be drawn a second time.
                bool materialized = model.Store.Travel.TryGetValue(item.SyncKey, out var setting)
                    && setting.BlockInCalendar && setting.BlockEventItemID is { } id
                    && model.VisibleEvents.Any(e => e.ItemID == id && !e.IsAllDay && CalendarViewLayout.OnDay(e, date));
                if (!materialized)
                {
                    var block = TravelBlock(item, travel, slice.StartMinute);
                    Canvas.SetTop(block, Math.Max(0, slice.StartMinute - travel) / 60 * HourHeight);
                    canvas.Children.Add(block); cards.Add((block, slot));
                }
            }
            canvas.Children.Add(surface); cards.Add((surface, slot));
        }
        for (int i = 0; i < reminders.Length; i++)
        {
            var reminder = reminders[i];
            var chip = CalendarElements.ReminderChip(model, reminder, false);
            chip.MinHeight = 0;
            chip.Height = ReminderPlacement.VisualMinutes / 60.0 * HourHeight;
            Canvas.SetTop(chip, reminder.StartMinute / 60.0 * HourHeight);
            canvas.Children.Add(chip);
            cards.Add((chip, slots[items.Length + i]));
        }
        var line = new Border { Height = 2, Background = ThemeRendering.Token("nowLine"), IsHitTestVisible = false };
        var dot = new Ellipse { Width = 6, Height = 6, Fill = ThemeRendering.Token("nowLine"), IsHitTestVisible = false };
        canvas.Children.Add(line); canvas.Children.Add(dot);
        void UpdateNow()
        {
            var now = DateTime.Now;
            line.Visibility = dot.Visibility = date == now.Date ? Visibility.Visible : Visibility.Collapsed;
            double top = now.TimeOfDay.TotalMinutes / 60 * HourHeight;
            Canvas.SetTop(line, top); Canvas.SetTop(dot, top - 2);
            line.Width = Math.Max(0, canvas.ActualWidth);
        }
        _updateNow.Add(UpdateNow);
        UpdateNow();
        canvas.SizeChanged += (_, _) => UpdateNow();
        void Size()
        {
            background.Width = canvas.ActualWidth;
            // Clip vertically at midnight but permit a captured drag preview across day columns.
            canvas.Clip = new RectangleGeometry
            {
                Rect = new Rect(-dayIndex * canvas.ActualWidth, 0,
                    Math.Max(0, canvas.ActualWidth * _days.Length), 24 * HourHeight)
            };
            foreach (var (element, slot) in cards)
            {
                double width = canvas.ActualWidth / slot.ColumnCount;
                element.Width = Math.Max(1, width - 5);
                Canvas.SetLeft(element, slot.Column * width + 2);
            }
        }
        canvas.SizeChanged += (_, _) => Size();
        Size();
    }
    private Grid TravelBlock(CalEvent item, int minutes, double eventMinute)
    {
        var model = _model!;
        string transport = model.Store.Travel.TryGetValue(item.SyncKey, out var setting) ? setting.Transport.ToString() : "Travel";
        var result = ThemeRendering.EventFace(model, item, $"{transport} · {minutes} min", true, travel: true);
        result.Height = Math.Max(0, Math.Min(minutes, eventMinute) / 60 * HourHeight);
        result.IsHitTestVisible = false;
        result.Clip = new RectangleGeometry { Rect = new Rect(0, 0, 10000, result.Height) };
        return result;
    }
    private void CancelDrag()
    {
        if (_drag is not { } drag) return;
        _drag = null;
        drag.CancelClick();
        drag.Resize?.Cancel();
        drag.Card.RenderTransform = null;
        drag.Card.Height = drag.OriginalHeight;
        drag.Restore();
        drag.Owner.ReleasePointerCaptures();
        foreach (var child in _timeline.Children) Canvas.SetZIndex(child, 0);
    }
    private sealed class DragSession(CalEvent item, FrameworkElement card, UIElement owner, uint pointerId,
        Point origin, double height, TranslateTransform transform, EventResizeSession? resize, Action restore, Action cancelClick)
    {
        internal CalEvent Item { get; } = item;
        internal FrameworkElement Card { get; } = card;
        internal UIElement Owner { get; } = owner;
        internal uint PointerId { get; } = pointerId;
        internal Point Origin { get; } = origin;
        internal EventResizeSession? Resize { get; } = resize;
        internal Action Restore { get; } = restore;
        internal Action CancelClick { get; } = cancelClick;
        internal double OriginalHeight { get; } = height;
        internal TranslateTransform Transform { get; } = transform;
        internal bool Moved { get; set; }
        internal int Minutes { get; set; }
        internal int Days { get; set; }
    }
}
