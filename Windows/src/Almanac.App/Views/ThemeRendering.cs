using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Almanac.App.Views;

/// <summary>Shared theme painter; no cached colors survive a theme-change redraw.</summary>
internal static class ThemeRendering
{
    internal static SolidColorBrush Token(string name) => ThemeService.Current.Brush(name);
    internal static ResolvedTheme Theme => ThemeService.Current.Resolved;
    internal static double RowSpacing => Theme.Density.RowSpacing;
    internal static TextBlock? EventText(Button button) =>
        (button.Content as Grid)?.Children.OfType<TextBlock>().FirstOrDefault();

    // One painter for timed cards, all-day rows, month chips, and travel previews.
    internal static Grid EventFace(MainViewModel model, CalEvent item, string title, bool compact, bool travel = false)
    {
        string color = model.Store.EventColor(item);
        if (!ThemeColor.TryParse(color, out _)) color = "#64748B";
        var style = EventStyleMapper.Map(Theme, color, travel);
        var face = new Grid { MinWidth = 0 };
        face.Children.Add(new Rectangle
        {
            Fill = CalendarElements.Brush(style.Fill),
            // A calendar-colored dash disappears against an opaque filled block.
            Stroke = CalendarElements.Brush(travel && Theme.Style.EventStyle == "filled" ? style.Text : style.Border),
            StrokeThickness = travel ? Math.Max(1, style.BorderWidth) : style.BorderWidth,
            StrokeDashArray = style.Dashed ? new DoubleCollection { 3, 3 } : new DoubleCollection(),
            RadiusX = style.CornerRadius,
            RadiusY = style.CornerRadius,
            IsHitTestVisible = false
        });
        if (style.LeadingBarWidth > 0)
            face.Children.Add(new Border { Width = style.LeadingBarWidth, Background = CalendarElements.Brush(color), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(style.CornerRadius, 0, 0, style.CornerRadius), IsHitTestVisible = false });
        if (style.ShowDot)
            face.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = CalendarElements.Brush(color), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, compact ? 8 : 9, 0, 0), IsHitTestVisible = false });
        face.Children.Add(new TextBlock
        {
            Text = title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap,
            FontSize = style.TitleSize,
            FontWeight = style.TitleWeight switch
            {
                "semibold" => Microsoft.UI.Text.FontWeights.SemiBold,
                "medium" => Microsoft.UI.Text.FontWeights.Medium,
                _ => Microsoft.UI.Text.FontWeights.Normal
            },
            FontStyle = item.IsFree ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
            FontFamily = ThemeService.Current.CalendarFont,
            Foreground = CalendarElements.Brush(style.Text),
            Margin = new Thickness(style.ShowDot ? 16 : Math.Max(5, style.LeadingBarWidth + 4), 2, 4, 2),
            IsHitTestVisible = false
        });
        face.SizeChanged += (_, _) => face.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, Math.Max(0, face.ActualWidth), Math.Max(0, face.ActualHeight))
        };
        return face;
    }

    internal static Grid DayBackground(DateTime date)
    {
        var layers = new Grid { Background = Token("background"), IsHitTestVisible = false };
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            layers.Children.Add(new Border { Background = Token("weekendShade") });
        if (date == DateTime.Today)
            layers.Children.Add(new Border { Background = Token("todayHighlight") });
        return layers;
    }

    internal static void Watch(FrameworkElement root, Action redraw)
    {
        bool listening = false;
        void Changed(object? sender, EventArgs args)
        {
            if (!listening) return;
            if (root.DispatcherQueue.HasThreadAccess) redraw();
            else root.DispatcherQueue.TryEnqueue(() => { if (listening) redraw(); });
        }
        root.Loaded += (_, _) =>
        {
            if (!listening) { ThemeService.Current.Changed += Changed; listening = true; }
            redraw();
        };
        root.Unloaded += (_, _) =>
        {
            ThemeService.Current.Changed -= Changed;
            listening = false;
        };
    }

    internal static Style FlyoutStyle()
    {
        var style = new Style { TargetType = typeof(FlyoutPresenter) };
        style.Setters.Add(new Setter(Control.BackgroundProperty, Token("surface")));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Token("textPrimary")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Token("gridLine")));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, Theme.Mode == "dark" ? ElementTheme.Dark : ElementTheme.Light));
        return style;
    }

    internal static void PaintPopupLabels(DependencyObject root)
    {
        if (root is HyperlinkButton link)
        {
            link.Foreground = Token("accent");
            return;
        }
        if (root is TextBlock text)
        {
            text.Foreground = Token(text.Tag as string == "secondary" ? "textSecondary" : "textPrimary");
            if (text.Tag as string == "secondary") text.Opacity = 1;
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            PaintPopupLabels(VisualTreeHelper.GetChild(root, i));
    }

    // Set inherited colors and the native control resources on popup roots as well:
    // flyouts and dialogs have their own visual roots and do not inherit the window.
    internal static void ApplyPopup(FrameworkElement root)
    {
        ThemeService.Current.Apply(root);
        if (root is Control control)
        {
            control.Background = Token("surface");
            control.Foreground = Token("textPrimary");
        }
        if (root is Panel panel) panel.Background = Token("surface");
    }
}
