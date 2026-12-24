using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Almanac.App.Views;

/// <summary>
/// Scrolls the existing time renderer's day columns together while its hour gutter stays fixed.
/// Headers/all-day rows stay above the vertically scrolling timeline. The logical gutter remains
/// in the renderer's grids so its pointer coordinates and cross-day drag math are unchanged.
/// </summary>
public sealed class TimeGridScrollShell : UserControl
{
    private readonly Grid _header = new();
    private readonly Grid _allDay = new() { MinHeight = 30 };
    private readonly Grid _timeline = new();
    private readonly Grid _headerGutter = new();
    private readonly Grid _allDayGutter = new();
    private readonly Grid _timeGutter = new();
    private readonly ScrollViewer _headerHorizontal;
    private readonly ScrollViewer _allDayHorizontal;
    private readonly ScrollViewer _timeHorizontal;
    private readonly ScrollViewer _timeScroll;
    private readonly Grid _headerRow;
    private readonly Grid _allDayRow;
    private readonly Grid _timeRow;
    private readonly ScrollBar _horizontalBar;
    private readonly TimeGridRenderer _renderer;
    private bool _syncing;
    private int _count = 1;
    private double _gutter = 62;
    private DateTime? _start;

    public TimeGridScrollShell()
    {
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _headerHorizontal = HorizontalViewer(_header);
        _allDayHorizontal = HorizontalViewer(_allDay);
        _timeHorizontal = HorizontalViewer(_timeline);
        _headerRow = Row(_headerGutter, _headerHorizontal);
        _allDayRow = Row(_allDayGutter, _allDayHorizontal);
        _timeRow = Row(_timeGutter, _timeHorizontal);
        _headerRow.HorizontalAlignment = _allDayRow.HorizontalAlignment = HorizontalAlignment.Left;
        var allDayScroll = new ScrollViewer
        {
            Content = _allDayRow, MaxHeight = 145,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            ZoomMode = ZoomMode.Disabled
        };
        _timeScroll = new ScrollViewer
        {
            Content = _timeRow,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            ZoomMode = ZoomMode.Disabled
        };
        _horizontalBar = new ScrollBar
        {
            Orientation = Orientation.Horizontal,
            SmallChange = DaysRange.MinimumColumnWidth,
            Visibility = Visibility.Collapsed
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_horizontalBar, "Scroll calendar days");
        layout.Children.Add(_headerRow);
        Grid.SetRow(allDayScroll, 1); layout.Children.Add(allDayScroll);
        Grid.SetRow(_timeScroll, 2); layout.Children.Add(_timeScroll);
        Grid.SetRow(_horizontalBar, 3); layout.Children.Add(_horizontalBar);
        Content = layout;

        _renderer = new TimeGridRenderer(_header, _allDay, _timeline, _timeScroll);
        foreach (var viewer in new[] { _headerHorizontal, _allDayHorizontal, _timeHorizontal })
        {
            var source = viewer;
            source.ViewChanged += (_, _) => SyncHorizontal(source.HorizontalOffset);
        }
        _horizontalBar.ValueChanged += (_, _) => SyncHorizontal(_horizontalBar.Value);
        _timeScroll.SizeChanged += (_, _) => SizeColumns();
        _timeHorizontal.SizeChanged += (_, _) => SizeColumns();
        Loaded += (_, _) => SizeColumns();
    }

    internal void Render(MainViewModel model, DateTime[] days)
    {
        bool changedRange = _start != days[0] || _count != days.Length;
        _start = days[0];
        _count = days.Length;
        _renderer.Render(model, days);
        _gutter = _timeline.ColumnDefinitions[0].Width.Value;
        MoveGutter(_header, _headerGutter);
        MoveGutter(_allDay, _allDayGutter);
        MoveGutter(_timeline, _timeGutter);
        SizeColumns();
        if (changedRange) SyncHorizontal(0);
    }

    private static ScrollViewer HorizontalViewer(Grid content) => new()
    {
        Content = content,
        HorizontalScrollMode = ScrollMode.Enabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        ZoomMode = ZoomMode.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Left,
        VerticalContentAlignment = VerticalAlignment.Top
    };

    private static Grid Row(Grid gutter, ScrollViewer body)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(gutter);
        Grid.SetColumn(body, 1); row.Children.Add(body);
        return row;
    }

    private static void MoveGutter(Grid source, Grid target)
    {
        target.Children.Clear();
        target.Background = source.Background;
        target.Height = source.Height;
        foreach (var child in source.Children.OfType<FrameworkElement>().Where(child => Grid.GetColumn(child) == 0).ToArray())
        {
            source.Children.Remove(child);
            target.Children.Add(child);
        }
    }

    private void SizeColumns()
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            // Match the actual vertical-scroll viewport, not the outer control width: this also
            // reserves the scrollbar strip for the header and all-day band.
            double total = _timeScroll.ViewportWidth;
            if (total <= 0) total = Math.Max(0, ActualWidth - 12);
            double viewport = Math.Max(0, total - _gutter);
            double body = DaysRange.ContentWidth(viewport, _count);
            foreach (var row in new[] { _headerRow, _allDayRow, _timeRow })
                row.ColumnDefinitions[0].Width = new GridLength(_gutter);
            _headerRow.Width = _allDayRow.Width = total;
            foreach (var grid in new[] { _header, _allDay, _timeline })
            {
                grid.Width = _gutter + body;
                // Clip away the now-empty logical gutter inside each horizontal viewport.
                grid.Margin = new Thickness(-_gutter, 0, 0, 0);
                foreach (var column in grid.ColumnDefinitions.Skip(1))
                    column.MinWidth = DaysRange.MinimumColumnWidth;
            }
            _horizontalBar.Margin = new Thickness(_gutter, 0, Math.Max(0, ActualWidth - total), 0);
            _horizontalBar.ViewportSize = viewport;
            _horizontalBar.LargeChange = Math.Max(1, viewport);
            _horizontalBar.Maximum = Math.Max(0, body - viewport);
            _horizontalBar.Visibility = body > viewport + 0.5 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _syncing = false; }
        SyncHorizontal(Math.Min(_horizontalBar.Value, _horizontalBar.Maximum));
    }

    private void SyncHorizontal(double offset)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            offset = Math.Clamp(offset, 0, _horizontalBar.Maximum);
            _horizontalBar.Value = offset;
            foreach (var viewer in new[] { _headerHorizontal, _allDayHorizontal, _timeHorizontal })
                if (Math.Abs(viewer.HorizontalOffset - offset) > 0.5)
                    viewer.ChangeView(offset, null, null, disableAnimation: true);
        }
        finally { _syncing = false; }
    }
}
