using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Almanac.App.Views;

/// <summary>A non-Button sibling overlay: owns resize capture, never Button's implicit capture.</summary>
internal sealed class ResizeHandle : Grid
{
    private readonly Border _bar;
    private bool _hovered;
    private bool _selected;
    private bool _dragging;

    internal ResizeHandle(Brush textColor)
    {
        Background = CalendarElements.Brush("#00000000"); // Entire strip, not only the bar, is hittable.
        VerticalAlignment = VerticalAlignment.Bottom;
        ManipulationMode = ManipulationModes.None; // Do not hand this touch gesture to an ancestor ScrollViewer.
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
        AutomationProperties.SetName(this, "Resize event end time");
        _bar = new Border
        {
            Width = 24, Height = 3, CornerRadius = new CornerRadius(1.5),
            Background = textColor, Opacity = .5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false, Visibility = Visibility.Collapsed
        };
        Children.Add(_bar);
        ToolTipService.SetToolTip(this, "Drag to change end time · Escape cancels");
    }

    internal void SetHovered(bool value) { _hovered = value; UpdateBar(); }
    internal void SetSelected(bool value) { _selected = value; UpdateBar(); }
    internal void SetDragging(bool value) { _dragging = value; UpdateBar(); }
    private void UpdateBar() => _bar.Visibility = _hovered || _selected || _dragging
        ? Visibility.Visible : Visibility.Collapsed;
}
