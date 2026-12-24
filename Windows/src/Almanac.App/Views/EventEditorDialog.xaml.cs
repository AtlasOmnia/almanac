using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Almanac.App.Views;

public sealed partial class EventEditorDialog : ContentDialog
{
    private readonly AttachmentEditSession? _attachmentDraft;
    private readonly AttachmentPanel? _attachmentPanel;
    private readonly LocalDataStore _store;
    private bool _saving;
    private bool _attachmentsCopied;
    private bool _eventSaved;

    internal EventEditorDialog(LocalDataStore store, CalEvent? original, DateTime date, MacCalendarScope? scope = null)
    {
        _store = store;
        ViewModel = new EventEditorViewModel(store, original, date, scope);
        if (original?.Series is not null) original = null; // The draft is a separate event until it is saved.
        InitializeComponent();
        DataContext = ViewModel;
        if (original?.IsMacEvent != true) try
        {
            _attachmentDraft = store.Attachments.BeginEdit(ViewModel.AttachmentKey);
            _attachmentPanel = new AttachmentPanel(store.Attachments, ViewModel.AttachmentKey,
                () => !ViewModel.IsMacDestination && !_eventSaved && (original is null || original.Editable && store.Events.Contains(original) &&
                    store.Calendars.Any(c => c.Id == original.CalendarID && c.Writable)) &&
                    ViewModel.Calendar is { Writable: true }, _attachmentDraft);
            AttachmentHost.Children.Add(_attachmentPanel);
            _attachmentPanel.AttachDropTarget(EditorRoot);
            _attachmentPanel.BusyChanged += (_, _) => IsPrimaryButtonEnabled = !_saving && !_attachmentPanel.Busy;
        }
        catch (Exception e) { AttachmentError.Text = "Attachments are unavailable: " + e.Message; }
        try
        {
            if (ViewModel.CopyAttachmentsFrom is { } from && store.Attachments.List(from).Count is > 0 and var count)
                AttachmentHost.Children.Add(new TextBlock { Text = $"{count} file(s) from the repeating event will be copied when you save.", TextWrapping = TextWrapping.Wrap });
        }
        catch (Exception e) { AttachmentError.Text = "Attachments are unavailable: " + e.Message; }
        void UpdateAccess()
        {
            IsPrimaryButtonEnabled = !_saving && ViewModel.CanSave && _attachmentPanel?.Busy != true;
            AttachmentHost.Visibility = ViewModel.IsMacDestination ? Visibility.Collapsed : Visibility.Visible;
        }
        ViewModel.PropertyChanged += (_, _) => UpdateAccess();
        void SourceChanged(object? sender, EventArgs args) { ViewModel.RefreshMacAccess(); UpdateAccess(); }
        store.Changed += SourceChanged;
        store.ErrorChanged += SourceChanged;
        Closing += (_, args) => { if (_saving || _attachmentPanel?.Busy == true) args.Cancel = true; };
        Closed += (_, _) =>
        {
            store.Changed -= SourceChanged;
            store.ErrorChanged -= SourceChanged;
            try { _attachmentDraft?.Dispose(); }
            catch (Exception e) { System.Diagnostics.Debug.WriteLine("Could not clean up attachment draft: " + e.Message); }
        };
        ThemeRendering.Watch(this, () => ThemeRendering.ApplyPopup(this));
        ThemeRendering.ApplyPopup(this);
    }

    public EventEditorViewModel ViewModel { get; }
    public CalEvent? SavedEvent => ViewModel.SavedEvent;
    public event EventHandler? Changed;
    internal Task InitializeAsync() => ViewModel.InitializeAsync();

    private async void SaveClicked(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_saving || !ViewModel.CanSave || _attachmentPanel?.Busy == true) return;
        var deferral = args.GetDeferral();
        _saving = true;
        IsPrimaryButtonEnabled = false;
        EditorRoot.IsEnabled = false;
        AttachmentError.Text = "";
        try
        {
            if (!_eventSaved)
            {
                if (!ViewModel.IsMacDestination && _attachmentDraft is not null) await Task.Run(_attachmentDraft.Prepare);
                if (!await ViewModel.SaveAsync())
                {
                    if (_attachmentDraft is not null) await Task.Run(_attachmentDraft.RollbackPrepared);
                    return;
                }
                _eventSaved = true;
            }
            if (!_attachmentsCopied && ViewModel.CopyAttachmentsFrom is { } seriesKey)
            {
                await Task.Run(() => _store.CopyAttachments(seriesKey, ViewModel.AttachmentKey));
                _attachmentsCopied = true;
            }
            if (!ViewModel.IsMacDestination && _attachmentDraft is not null) await Task.Run(_attachmentDraft.Complete);
            args.Cancel = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception e)
        {
            var message = e.Message;
            if (!_eventSaved && _attachmentDraft is not null)
            {
                try { await Task.Run(_attachmentDraft.RollbackPrepared); }
                catch (Exception rollback) { message += " Rollback: " + rollback.Message; }
            }
            AttachmentError.Text = (_eventSaved ? "Event saved. Some attachment changes could not finish. Press Save to retry: " : "Could not save attachments: ") + message;
        }
        finally
        {
            _saving = false;
            EditorRoot.IsEnabled = !_eventSaved;
            IsPrimaryButtonEnabled = ViewModel.CanSave;
            deferral.Complete();
        }
    }
}
