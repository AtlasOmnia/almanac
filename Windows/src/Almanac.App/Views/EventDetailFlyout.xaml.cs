using Almanac.App.Services;
using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Almanac.App.Views;

/// <summary>Call ShowAt(eventCard) to keep details anchored to the selected event.</summary>
public sealed partial class EventDetailFlyout : Flyout
{
    internal EventDetailFlyout(LocalDataStore store, CalEvent item)
    {
        ViewModel = new EventDetailViewModel(store, item);
        InitializeComponent();
        DetailsRoot.DataContext = ViewModel;
        void SourceChanged(object? sender, EventArgs args) => ViewModel.RefreshAccess();
        Opened += (_, _) => { store.Changed += SourceChanged; store.ErrorChanged += SourceChanged; ViewModel.RefreshAccess(); };
        Closed += (_, _) => { store.Changed -= SourceChanged; store.ErrorChanged -= SourceChanged; };
        if (!item.IsMacEvent) try
        {
            var panel = new AttachmentPanel(store.Attachments, AttachmentStore.EventKey(item),
                () => item.Editable && store.IsStored(item) && store.Calendars.Any(c => c.Id == item.CalendarID && c.Writable));
            AttachmentHost.Children.Add(panel);
            panel.AttachDropTarget(DetailsRoot);
            Opened += (_, _) => panel.Refresh();
        }
        catch (Exception e)
        {
            AttachmentHost.Children.Add(new TextBlock { Text = "Attachments unavailable: " + e.Message, TextWrapping = TextWrapping.Wrap });
        }
        ThemeRendering.Watch(DetailsRoot, ApplyTheme);
        Opened += (_, _) => { ApplyTheme(); DetailsRoot.DispatcherQueue.TryEnqueue(ApplyTheme); };
    }

    public EventDetailViewModel ViewModel { get; }
    public event EventHandler<CalEvent>? EditRequested;
    public event EventHandler<CalEvent>? DeleteRequested;

    private void ApplyTheme()
    {
        FlyoutPresenterStyle = ThemeRendering.FlyoutStyle();
        ThemeRendering.ApplyPopup(DetailsRoot);
        ThemeRendering.PaintPopupLabels(DetailsRoot);
        DetailTitle.FontFamily = ThemeService.Current.CalendarFont;
        DetailDivider.Background = ThemeRendering.Token("gridLine");
    }

    private void EditClicked(object sender, RoutedEventArgs args)
    {
        if (!ViewModel.CanOpenEditor) return;
        Hide();
        EditRequested?.Invoke(this, ViewModel.Item);
    }

    private void DeleteClicked(object sender, RoutedEventArgs args)
    {
        if (!ViewModel.CanEdit) return;
        Hide();
        // The window owns delete confirmation and persistence; this flyout never deletes.
        DeleteRequested?.Invoke(this, ViewModel.Item);
    }
}
