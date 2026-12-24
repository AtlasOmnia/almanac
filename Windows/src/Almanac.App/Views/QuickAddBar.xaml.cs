using Almanac.App.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Almanac.App.Views;

public sealed partial class QuickAddBar : UserControl
{
    private MainViewModel? _model;
    public QuickAddBar() => InitializeComponent();
    internal void Initialize(MainViewModel model) { _model = model; DataContext = model; }
    private void QuickKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { e.Handled = true; if (_model?.AddQuickCommand.CanExecute(null) == true) _model.AddQuickCommand.Execute(null); }
        else if (e.Key == VirtualKey.Escape && _model is not null) { e.Handled = true; _model.QuickText = ""; }
    }
}
