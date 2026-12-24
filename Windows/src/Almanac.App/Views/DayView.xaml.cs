using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml.Controls;

namespace Almanac.App.Views;

public sealed partial class DayView : UserControl
{
    public DayView()
    {
        InitializeComponent();
    }
    internal void Render(MainViewModel model)
    {
        Background = ThemeRendering.Token("background");
        Foreground = ThemeRendering.Token("textPrimary");
        Summary.Foreground = ThemeRendering.Token("textSecondary");
        Summary.FontFamily = ThemeService.Current.CalendarFont;
        Summary.Text = model.SelectedDate.ToString("D") + " · " + model.EventsOn(model.SelectedDate).Count + " events";
        TimeGrid.Render(model, [model.SelectedDate.Date]);
    }
}
