using System.ComponentModel;
using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Almanac.App.Views;

/// <summary>Appearance is live; General and Travel remain explicit Save preferences drafts.</summary>
public sealed partial class SettingsPage : UserControl
{
    private readonly Dictionary<string, ToggleButton> _themeButtons = [];
    private readonly Dictionary<string, ToggleButton> _accentButtons = [];
    private ToggleButton _defaultAccentButton = null!;
    private bool _refreshingAppearance = true;


    internal SettingsPage(LocalDataStore store)
    {
        ViewModel = new SettingsViewModel(store);
        InitializeComponent();
        DataContext = ViewModel;
        TemplatesHost.Content = new TemplateSettingsView(store);
        ViewModel.SetSystemAppearance(ThemeService.Current.SystemIsDark);
        CreateAppearanceControls();
        _refreshingAppearance = false;
        ViewModel.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged += ViewModelPropertyChanged;
            ViewModel.ObserveStore();
        };
        Unloaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= ViewModelPropertyChanged;
            ViewModel.StopObservingStore();
        };
        ThemeRendering.Watch(this, () =>
        {
            ThemeRendering.ApplyPopup(this);
            ViewModel.SetSystemAppearance(ThemeService.Current.SystemIsDark);
            RenderAppearance();
        });
    }

    public SettingsViewModel ViewModel { get; }
    public event EventHandler? Changed;

    private void CreateAppearanceControls()
    {
        var index = 0;
        foreach (var theme in ViewModel.Themes)
        {
            var button = new ToggleButton
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6), BorderThickness = new Thickness(2)
            };
            AutomationProperties.SetName(button, theme.Name);
            ToolTipService.SetToolTip(button, $"{theme.Name}: {theme.Style.EventStyle} events");
            button.Click += (_, _) => { ViewModel.SelectTheme(theme.Id); RenderAppearance(); };
            Grid.SetRow(button, index / 3);
            Grid.SetColumn(button, index % 3);
            ThemeSwatches.Children.Add(button);
            _themeButtons.Add(theme.Id, button);
            index++;
        }
        _defaultAccentButton = new ToggleButton { Content = "Theme default", HorizontalAlignment = HorizontalAlignment.Left };
        _defaultAccentButton.Click += (_, _) => { ViewModel.SetAccent(null); RenderAppearance(); };
        AccentSwatches.Children.Add(_defaultAccentButton);
        var colors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        AccentSwatches.Children.Add(colors);
        foreach (var color in ViewModel.QuickAccentColors)
        {
            var button = new ToggleButton
            {
                Width = 44, Height = 38, Padding = new Thickness(6),
                Content = new Ellipse { Width = 22, Height = 22, Fill = Brush(color), Stroke = Brush("#808080"), StrokeThickness = 1 }
            };
            AutomationProperties.SetName(button, $"Accent {color}");
            ToolTipService.SetToolTip(button, color);
            button.Click += (_, _) => { ViewModel.SetAccent(color); RenderAppearance(); };
            colors.Children.Add(button);
            _accentButtons.Add(color, button);
        }
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.ThemeSelection)) RenderAppearance();
    }

    private void RenderAppearance()
    {
        if (_themeButtons.Count == 0) return;
        _refreshingAppearance = true;
        try
        {
            var systemIsDark = ThemeService.Current.SystemIsDark;
            foreach (var theme in ViewModel.Themes)
            {
                var resolved = ThemeResolver.Resolve(ViewModel.ThemeSelection with { ThemeId = theme.Id }, systemIsDark);
                var selected = ViewModel.SelectedThemeId == theme.Id;
                var button = _themeButtons[theme.Id];
                button.IsChecked = selected;
                button.BorderBrush = Brush(selected ? resolved.Accent : resolved.Palette.GridLine);
                var label = new Grid { Margin = new Thickness(2, 6, 2, 0) };
                label.Children.Add(new TextBlock { Text = theme.Name, FontSize = 13 });
                label.Children.Add(new TextBlock { Text = selected ? "\u2713" : "", FontSize = 15, HorizontalAlignment = HorizontalAlignment.Right });
                var content = new StackPanel();
                content.Children.Add(Preview(resolved));
                content.Children.Add(label);
                button.Content = content;
                AutomationProperties.SetHelpText(button, selected ? "Selected theme" : "Select theme");
            }
            _defaultAccentButton.IsChecked = ViewModel.IsThemeDefaultAccent;
            foreach (var (color, button) in _accentButtons) button.IsChecked = color == ViewModel.AccentOverride;
        }
        finally { _refreshingAppearance = false; }
    }

    // Use the production pure mapper, not a generic accent-colored event for every theme.
    private static Grid Preview(ResolvedTheme theme)
    {
        const string calendarColor = "#5E5CE6";
        var style = EventStyleMapper.Map(theme, calendarColor);
        var preview = new Grid { Height = 82, Background = Brush(theme.Palette.Background) };
        preview.Children.Add(new Border { Width = 24, HorizontalAlignment = HorizontalAlignment.Left, Background = Brush(theme.Palette.Surface) });
        preview.Children.Add(new Border
        {
            Height = 1, Margin = new Thickness(24, 24, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            Background = Brush(theme.Palette.GridLine)
        });
        preview.Children.Add(new Ellipse
        {
            Width = 10, Height = 10, Margin = new Thickness(0, 7, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Fill = Brush(theme.Accent)
        });
        var face = new Grid();
        if (style.LeadingBarWidth > 0)
            face.Children.Add(new Border
            {
                Width = style.LeadingBarWidth, HorizontalAlignment = HorizontalAlignment.Left, Background = Brush(style.Border),
                CornerRadius = new CornerRadius(style.CornerRadius, 0, 0, style.CornerRadius)
            });
        if (style.ShowDot)
            face.Children.Add(new Ellipse
            {
                Width = 5, Height = 5, Margin = new Thickness(6, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left, Fill = Brush(style.Border)
            });
        face.Children.Add(new TextBlock
        {
            Text = "Meeting", FontSize = style.TitleSize, Foreground = Brush(style.Text),
            FontFamily = new FontFamily(theme.Style.FontDesign == "serif" ? "Georgia" : "Segoe UI Variable"),
            FontWeight = style.TitleWeight switch
            {
                "semibold" => Microsoft.UI.Text.FontWeights.SemiBold,
                "medium" => Microsoft.UI.Text.FontWeights.Medium,
                _ => Microsoft.UI.Text.FontWeights.Normal
            },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(style.ShowDot ? 16 : Math.Max(5, style.LeadingBarWidth + 4), 0, 3, 0)
        });
        preview.Children.Add(new Border
        {
            Height = 32, Margin = new Thickness(33, 32, 8, 0), VerticalAlignment = VerticalAlignment.Top,
            Background = Brush(style.Fill), BorderBrush = Brush(style.Border), BorderThickness = new Thickness(style.BorderWidth),
            CornerRadius = new CornerRadius(style.CornerRadius), Child = face
        });
        AutomationProperties.SetName(preview, $"{theme.Definition.Name} background, surface and accent; {theme.Style.EventStyle} event preview");
        return preview;
    }

    private static SolidColorBrush Brush(string hex)
    {
        var color = ThemeColor.Parse(hex);
        return new(Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B));
    }

    private void CustomAccentFlyoutOpened(object? sender, object e)
    {
        _refreshingAppearance = true;
        try
        {
            var theme = ThemeResolver.Resolve(ViewModel.ThemeSelection, ThemeService.Current.SystemIsDark);
            var color = ThemeColor.Parse(theme.Accent);
            CustomAccentPicker.Color = Windows.UI.Color.FromArgb(255, color.R, color.G, color.B);
        }
        finally { _refreshingAppearance = false; }
    }

    private void CustomAccentColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (!_refreshingAppearance)
            ViewModel.TrySetCustomAccent($"#{args.NewColor.R:X2}{args.NewColor.G:X2}{args.NewColor.B:X2}");
    }


    private void CustomAccentLostFocus(object sender, RoutedEventArgs e)
    {
        ViewModel.CommitCustomAccentDraft();
    }
    private void CustomAccentKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        ViewModel.CommitCustomAccentDraft();
        e.Handled = true;
    }
}
