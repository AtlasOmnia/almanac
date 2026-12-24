using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml.Controls;

namespace Almanac.App.Views;

public sealed partial class WeekView : UserControl
{
    public WeekView()
    {
        InitializeComponent();
    }
    internal void Render(MainViewModel model)
    {
        Background = ThemeRendering.Token("background");
        Foreground = ThemeRendering.Token("textPrimary");
        Summary.Foreground = ThemeRendering.Token("textSecondary");
        Summary.FontFamily = ThemeService.Current.CalendarFont;
        Summary.Text = model.Mode == "Days"
            ? $"{model.DaysCount} consecutive days · +/− changes the count · double-click a time to create an event"
            : $"{model.Days[0]:dddd} – {model.Days[^1]:dddd} · double-click a time to create an event";
        TimeGrid.Render(model, model.Days);
    }
}
