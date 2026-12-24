using Almanac.App.Services;
using Almanac.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Almanac.App.Views;

public sealed partial class YearView : UserControl
{
    private MainViewModel? _model;
    private int _columns;
    public YearView()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            int columns = Math.Clamp((int)(ActualWidth / 225), 1, 4);
            if (_model is not null && columns != _columns) Render(_model);
        };
    }
    internal void Render(MainViewModel model)
    {
        Background = ThemeRendering.Token("background");
        Foreground = ThemeRendering.Token("textPrimary");
        YearSummary.Foreground = ThemeRendering.Token("textSecondary");
        YearSummary.FontFamily = ThemeService.Current.CalendarFont;
        Months.RowSpacing = 12 + ThemeRendering.RowSpacing;
        _model = model;
        _columns = Math.Clamp((int)(ActualWidth / 225), 1, 4);
        Months.Children.Clear(); Months.RowDefinitions.Clear(); Months.ColumnDefinitions.Clear();
        for (int column = 0; column < _columns; column++) Months.ColumnDefinitions.Add(new ColumnDefinition());
        for (int row = 0; row < (12 + _columns - 1) / _columns; row++) Months.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        YearSummary.Text = $"{model.SelectedDate.Year} · dots mark busy days · select a day to open it";
        for (int month = 1; month <= 12; month++)
        {
            var date = new DateTime(model.SelectedDate.Year, month, 1);
            var panel = new StackPanel { Spacing = ThemeRendering.RowSpacing };
            var heading = CalendarElements.Button(date.ToString("MMMM"), () => model.SelectDate(date, "Month"));
            heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            if (date.Year == DateTime.Today.Year && date.Month == DateTime.Today.Month) heading.Foreground = ThemeRendering.Token("accent");
            panel.Children.Add(heading);
            panel.Children.Add(CalendarElements.MiniMonth(model, date, selected => model.SelectDate(selected, "Day"), true));
            Grid.SetColumn(panel, (month - 1) % _columns); Grid.SetRow(panel, (month - 1) / _columns); Months.Children.Add(panel);
        }
    }
}
