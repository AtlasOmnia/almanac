using Almanac.App;
using Almanac.App.ViewModels;
using Almanac.Core;
using Almanac.Core.Tests;

namespace Almanac.App.Tests;

public sealed class AttachmentStoreIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "almanac-attachment-integration-tests", Guid.NewGuid().ToString("N"));
    private readonly StoreTestDispatcher _dispatcher = new();
    private readonly HttpClient _http = new(new LocalDataStoreTests.Handler((_, _) => throw new InvalidOperationException("No network in attachment tests.")));
    private LocalDataStore Create(bool demo = false) => _dispatcher.Invoke(() => new LocalDataStore(demo, _root, _http, _dispatcher,
        new LocalDataStoreTests.FakeProtector(), startScheduler: false));
    public void Dispose()
    {
        _dispatcher.Dispose(); _http.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void CustomStoreRootOwnsAttachmentsAndIndexNeverEntersSyncPayload()
    {
        using var store = Create();
        using var input = new MemoryStream([1, 2, 3]);
        var row = store.Attachments.Add("attachment-key", "private-local-file.txt", input);
        Assert.Same(store.Attachments, store.Attachments);
        Assert.StartsWith(Path.GetFullPath(Path.Combine(_root, "Attachments")), store.Attachments.GetFilePath("attachment-key", row.Id));
        store.Save();
        Assert.Null(store.LastError);
        var persisted = File.ReadAllText(Path.Combine(_root, "store.json"));
        Assert.DoesNotContain("private-local-file", persisted);
        Assert.DoesNotContain("attachment-key", persisted);
        Assert.DoesNotContain(row.Id, persisted);
        using var restarted = Create();
        Assert.Equal(row, Assert.Single(restarted.Attachments.List("attachment-key")));
    }

    [Fact]
    public void NewEditorAttachmentKeyIsStableAcrossValidationAndMatchesSavedEvent()
    {
        using var store = Create();
        var editor = new EventEditorViewModel(store, null, new DateTime(2026, 10, 29, 10, 0, 0));
        var key = editor.AttachmentKey;
        Assert.False(editor.TrySave());
        Assert.Equal(key, editor.AttachmentKey);
        editor.Title = "Attachment draft";
        Assert.True(editor.TrySave(), editor.Error);
        Assert.Equal(key, editor.SavedEvent!.SyncKey);
    }

    [Fact]
    public void ExistingEditorUsesTheSeriesSyncKeyNotOccurrenceId()
    {
        using var store = Create();
        var item = new CalEvent
        {
            ExternalID = "series-uid", ItemID = "occurrence-provider-id", Title = "Recurring",
            Start = new DateTimeOffset(2026, 10, 29, 10, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 10, 29, 11, 0, 0, TimeSpan.Zero), CalendarID = "personal"
        };
        store.Events.Add(item);
        var editor = new EventEditorViewModel(store, item, item.Start.Date);
        Assert.Equal("series-uid", editor.AttachmentKey);
    }

    [Fact]
    public void DemoCopiesAreIsolatedInTemporaryStorageAndWipedOnExitCleanup()
    {
        using var demo = Create(demo: true);
        using var input = new MemoryStream([4, 5, 6]);
        var row = demo.Attachments.Add("demo-key", "demo.txt", input);
        var path = demo.Attachments.GetFilePath("demo-key", row.Id);
        Assert.StartsWith(Path.Combine(Path.GetFullPath(Path.GetTempPath()), "Almanac", "demo") + Path.DirectorySeparatorChar, path);
        Assert.False(File.Exists(Path.Combine(_root, "Attachments", "index.json")));
        DemoAttachmentStorage.Cleanup();
        Assert.False(File.Exists(path));
    }
}
