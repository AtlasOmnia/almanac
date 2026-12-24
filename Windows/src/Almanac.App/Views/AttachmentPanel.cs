using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace Almanac.App.Views;

/// <summary>Shared desktop attachment UI. The editor supplies a detached session; details mutate local copies directly.</summary>
internal sealed class AttachmentPanel : StackPanel
{
    private readonly AttachmentStore _store;
    private readonly AttachmentEditSession? _draft;
    private readonly string _key;
    private readonly Func<bool> _canWrite;
    private readonly StackPanel _rows = new() { Spacing = 10 };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _add = new() { Content = "Add File…", HorizontalAlignment = HorizontalAlignment.Left };
    public bool Busy { get; private set; }
    public event EventHandler? BusyChanged;

    internal AttachmentPanel(AttachmentStore store, string key, Func<bool> canWrite, AttachmentEditSession? draft = null)
    {
        _store = store;
        _key = key;
        _canWrite = canWrite;
        _draft = draft;
        Spacing = 8;
        Children.Add(new TextBlock { Text = "Attachments", FontSize = 18 });
        Children.Add(new TextBlock { Text = "Stored on this device only", TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        Children.Add(new TextBlock
        {
            Text = draft is null ? "Drop files here. Up to 25 MB each. Attachments are shared by the whole event series and stay on this PC." :
                "Drop files onto this editor. Up to 25 MB each. Changes apply to the whole series when you Save; Cancel discards them.",
            FontSize = 12, TextWrapping = TextWrapping.Wrap
        });
        _add.Click += async (_, _) => await RunAsync(PickAsync);
        Children.Add(_add);
        Children.Add(_rows);
        AutomationProperties.SetLiveSetting(_error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        Children.Add(_error);
        Refresh();
    }

    internal void AttachDropTarget(UIElement target)
    {
        target.AllowDrop = true;
        target.DragOver += (_, args) =>
        {
            args.AcceptedOperation = !Busy && _canWrite() && args.DataView.Contains(StandardDataFormats.StorageItems)
                ? DataPackageOperation.Copy : DataPackageOperation.None;
            args.Handled = true;
        };
        target.Drop += async (_, args) =>
        {
            args.Handled = true;
            if (Busy || !_canWrite() || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var deferral = args.GetDeferral();
            try
            {
                await RunAsync(async () =>
                {
                    var items = await args.DataView.GetStorageItemsAsync();
                    var files = items.OfType<StorageFile>().ToArray();
                    if (files.Length != items.Count) throw new InvalidDataException("Choose files, not folders.");
                    await AddFilesAsync(files);
                });
            }
            finally { deferral.Complete(); }
        };
    }

    private async Task PickAsync()
    {
        if (!_canWrite()) throw new InvalidOperationException("Attachments are unavailable for this read-only calendar.");
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var files = await picker.PickMultipleFilesAsync();
        await AddFilesAsync(files);
    }

    private async Task AddFilesAsync(IEnumerable<StorageFile> files)
    {
        var failures = new List<string>();
        foreach (var file in files)
        {
            try
            {
                if (!_canWrite()) throw new InvalidOperationException("The event is now read-only or no longer available.");
                var properties = await file.GetBasicPropertiesAsync();
                if (properties.Size > (ulong)AttachmentStore.MaximumBytes) throw new InvalidDataException("Each attachment must be 25 MB or smaller.");
                using var stream = await file.OpenStreamForReadAsync();
                await Task.Run(() =>
                {
                    if (_draft is null) _store.Add(_key, file.Name, stream, file.ContentType);
                    else _draft.Add(file.Name, stream, file.ContentType);
                });
            }
            catch (Exception e) { failures.Add(file.Name + ": " + e.Message); }
        }
        if (failures.Count != 0) throw new IOException(string.Join("\n", failures));
    }

    private string FilePath(string id) => _draft?.GetFilePath(id) ?? _store.GetFilePath(_key, id);

    private async Task OpenAsync(EventAttachment row)
    {
        var file = await StorageFile.GetFileFromPathAsync(FilePath(row.Id));
        if (!await Launcher.LaunchFileAsync(file)) throw new IOException("Windows could not open this file with a default app.");
    }

    private async Task ShowAsync(EventAttachment row)
    {
        var path = FilePath(row.Id);
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
        var options = new FolderLauncherOptions();
        options.ItemsToSelect.Add(await StorageFile.GetFileFromPathAsync(path));
        if (!await Launcher.LaunchFolderAsync(folder, options)) throw new IOException("Windows could not show the attachment folder.");
    }

    internal void Refresh()
    {
        _rows.Children.Clear();
        _add.IsEnabled = !Busy && _canWrite();
        try
        {
            var attachments = _draft?.List() ?? _store.List(_key);
            if (attachments.Count == 0) _rows.Children.Add(new TextBlock { Text = "No attachments", FontSize = 12 });
            foreach (var attachment in attachments)
            {
                var row = new StackPanel { Spacing = 4 };
                var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                heading.Children.Add(new FontIcon { Glyph = Glyph(attachment), FontSize = 20 });
                heading.Children.Add(new TextBlock
                {
                    Text = attachment.FileName, TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 285, IsTextSelectionEnabled = true
                });
                row.Children.Add(heading);
                row.Children.Add(new TextBlock { Text = Size(attachment.ByteCount), FontSize = 12 });
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                AddAction(actions, "Open", attachment.FileName, () => OpenAsync(attachment));
                AddAction(actions, "Show in folder", attachment.FileName, () => ShowAsync(attachment));
                AddAction(actions, "Remove", attachment.FileName, async () =>
                {
                    if (!_canWrite()) throw new InvalidOperationException("This calendar is read-only.");
                    await Task.Run(() => { if (_draft is null) _store.Remove(_key, attachment.Id); else _draft.Remove(attachment.Id); });
                }, _canWrite());
                row.Children.Add(actions);
                _rows.Children.Add(row);
            }
        }
        catch (Exception e) { ShowError(e.Message); _add.IsEnabled = false; }
    }

    private void AddAction(StackPanel parent, string text, string name, Func<Task> action, bool enabled = true)
    {
        var button = new Button { Content = text, IsEnabled = enabled && !Busy, Padding = new Thickness(8, 4, 8, 4) };
        AutomationProperties.SetName(button, text + " " + name);
        button.Click += async (_, _) => await RunAsync(action);
        parent.Children.Add(button);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy) return;
        Busy = true;
        Refresh();
        BusyChanged?.Invoke(this, EventArgs.Empty);
        _error.Text = "";
        try { await action(); }
        catch (Exception e) { ShowError(e.Message); }
        finally
        {
            Busy = false;
            Refresh();
            BusyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void ShowError(string message) => _error.Text = message;
    private static string Size(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / (1024d * 1024):0.##} MB ({bytes:N0} bytes)" :
        bytes >= 1024 ? $"{bytes / 1024d:0.##} KB ({bytes:N0} bytes)" : $"{bytes:N0} bytes";
    private static string Glyph(EventAttachment row) => row.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "\uE91B" :
        row.ContentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? "\uE8D6" :
        row.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? "\uE714" :
        row.ContentType == "application/pdf" ? "\uEA90" :
        row.ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ? "\uE8A5" :
        Path.GetExtension(row.FileName).Equals(".zip", StringComparison.OrdinalIgnoreCase) ? "\uF012" : "\uE8A5";
}
