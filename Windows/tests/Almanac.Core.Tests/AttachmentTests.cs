using System.Text;
using System.Text.Json;
using Almanac.Core;

namespace Almanac.Core.Tests;

public sealed class AttachmentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "almanac-attachment-tests", Guid.NewGuid().ToString("N"));
    private string StoreRoot => Path.Combine(_root, "Attachments");
    private AttachmentStore Store() => new(StoreRoot);
    private static MemoryStream Bytes(string text = "attachment content") => new(Encoding.UTF8.GetBytes(text));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public void AddListRestartOpenAndRemoveRoundTrip()
    {
        var store = Store();
        using var input = Bytes();
        var row = store.Add("ical-uid@example", "agenda.pdf", input);
        Assert.Equal("agenda.pdf", row.FileName);
        Assert.Equal("application/pdf", row.ContentType);
        Assert.Equal(input.Length, row.ByteCount);
        Assert.True(row.AddedAt > DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal("attachment content", File.ReadAllText(store.GetFilePath("ical-uid@example", row.Id)));
        var restarted = Store();
        Assert.Equal(row, Assert.Single(restarted.List("ical-uid@example")));
        var path = restarted.GetFilePath("ical-uid@example", row.Id);
        restarted.Remove("ical-uid@example", row.Id);
        Assert.False(File.Exists(path));
        Assert.Empty(Store().List("ical-uid@example"));
        Assert.Empty(store.List("unrelated"));
    }

    [Theory]
    [InlineData("../secret\\unsafe:name?.pdf", "_secret_unsafe_name_.pdf")]
    [InlineData("...hidden.txt", "hidden.txt")]
    [InlineData(" . ", "attachment")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("lpt1", "_lpt1")]
    [InlineData("COM¹.log", "_COM¹.log")]
    [InlineData("foo. ", "foo")]
    [InlineData("line\nname.txt", "line_name.txt")]
    [InlineData("photo\u202Egnp.exe", "photo_gnp.exe")]
    public void FileNamesAreSanitizedForWindows(string input, string expected) => Assert.Equal(expected, AttachmentStore.SanitizeFileName(input));

    [Fact]
    public void LongNamesAndCollisionSuffixesStayWithin120Characters()
    {
        var store = Store();
        var name = new string('a', 200) + ".pdf";
        using var one = Bytes();
        using var two = Bytes();
        var first = store.Add("key", name, one);
        var second = store.Add("key", name, two);
        Assert.Equal(120, first.FileName.Length);
        Assert.Equal(120, second.FileName.Length);
        Assert.EndsWith(" (2).pdf", second.StoredName);
        Assert.NotEqual(first.StoredName, second.StoredName);
    }

    [Fact]
    public void CaseInsensitiveCollisionsDoNotOverwriteIndexedOrUnindexedFiles()
    {
        var store = Store();
        using var one = Bytes("one");
        var a = store.Add("key", "Agenda.txt", one);
        var folder = Path.GetDirectoryName(store.GetFilePath("key", a.Id))!;
        File.WriteAllText(Path.Combine(folder, "agenda (2).txt"), "unindexed");
        Directory.CreateDirectory(Path.Combine(folder, "agenda (3).txt"));
        using var two = Bytes("two");
        var b = store.Add("key", "agenda.txt", two);
        Assert.Equal("agenda (4).txt", b.StoredName);
        Assert.Equal("one", File.ReadAllText(store.GetFilePath("key", a.Id)));
        Assert.Equal("unindexed", File.ReadAllText(Path.Combine(folder, "agenda (2).txt")));
    }

    [Fact]
    public void Exactly25MiBIsAllowedAndOneExtraByteIsRejectedWithoutPartialCopy()
    {
        var store = Store();
        using var exact = new GeneratedStream(AttachmentStore.MaximumBytes);
        var row = store.Add("key", "exact.bin", exact);
        Assert.Equal(AttachmentStore.MaximumBytes, new FileInfo(store.GetFilePath("key", row.Id)).Length);
        using var tooLarge = new GeneratedStream(AttachmentStore.MaximumBytes + 1);
        Assert.Throws<InvalidDataException>(() => store.Add("key", "oversize.bin", tooLarge));
        Assert.Single(store.List("key"));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(store.GetFilePath("key", row.Id))!));
    }

    [Fact]
    public void StreamFailureLeavesNoIndexOrPartialFile()
    {
        var store = Store();
        using var broken = new GeneratedStream(100000, fail: true);
        Assert.Throws<IOException>(() => store.Add("key", "broken.bin", broken));
        Assert.Empty(store.List("key"));
        Assert.Empty(Directory.GetFiles(StoreRoot, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void SeriesUsesSyncKeyWithoutOccurrenceDateAndFolderIsSha256Hex()
    {
        var first = new CalEvent { ItemID = "provider-item", ExternalID = "abc", Start = DateTimeOffset.UtcNow, IsRecurring = true };
        var next = first with { Start = first.Start.AddDays(7), ItemID = "another-occurrence-id" };
        Assert.NotEqual(first.Id, next.Id);
        Assert.Equal(AttachmentStore.EventKey(first), AttachmentStore.EventKey(next));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", AttachmentStore.FolderName(first.SyncKey));
        Assert.Equal("provider-item", AttachmentStore.EventKey(first with { ExternalID = null }));
        using var bytes = Bytes();
        var store = Store();
        var row = store.Add(AttachmentStore.EventKey(first), "series.txt", bytes);
        Assert.Equal(row, Assert.Single(store.List(AttachmentStore.EventKey(next))));
        // Inspect the hashed event directory, not a random parent GUID that can coincidentally contain "abc".
        Assert.Equal(AttachmentStore.FolderName(first.SyncKey), Path.GetFileName(Path.GetDirectoryName(store.GetFilePath(first.SyncKey, row.Id))!));
    }

    [Fact]
    public void DeleteEventRemovesFilesOnlyWhenExplicitlyConfirmedAndKeepsOtherEvents()
    {
        var store = Store();
        using var one = Bytes(); using var two = Bytes();
        var row = store.Add("series", "one.txt", one);
        var other = store.Add("other", "two.txt", two);
        var path = store.GetFilePath("series", row.Id);
        store.DeleteEvent("series", false);
        Assert.True(File.Exists(path));
        Assert.Single(Store().List("series"));
        store.DeleteEvent("series", true);
        Assert.False(File.Exists(path));
        Assert.Empty(Store().List("series"));
        Assert.True(File.Exists(store.GetFilePath("other", other.Id)));
    }

    [Fact]
    public void CorruptIndexIsNeverSilentlyReplaced()
    {
        Directory.CreateDirectory(StoreRoot);
        var path = Path.Combine(StoreRoot, "index.json");
        const string corrupt = "{ broken";
        File.WriteAllText(path, corrupt);
        Assert.Throws<InvalidDataException>(() => Store());
        Assert.Equal(corrupt, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("../../outside.txt")]
    [InlineData("C:\\outside.txt")]
    [InlineData(".hidden")]
    [InlineData("NUL.txt")]
    public void TamperedStoredNamesCannotEscapeOrDeleteOutsideFiles(string unsafeName)
    {
        var store = Store();
        using var input = Bytes();
        var row = store.Add("key", "safe.txt", input);
        Directory.CreateDirectory(_root);
        var outside = Path.Combine(_root, "outside.txt");
        File.WriteAllText(outside, "do not delete");
        var payload = JsonSerializer.Serialize(new Dictionary<string, EventAttachment[]> { ["key"] = [row with { StoredName = unsafeName }] }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var indexPath = Path.Combine(StoreRoot, "index.json");
        File.WriteAllText(indexPath, payload);
        Assert.Throws<InvalidDataException>(() => store.Remove("key", row.Id));
        Assert.Throws<InvalidDataException>(() => store.GetFilePath("key", row.Id));
        Assert.Throws<InvalidDataException>(() => Store());
        Assert.Equal("do not delete", File.ReadAllText(outside));
        Assert.Equal(payload, File.ReadAllText(indexPath));
    }

    [Fact]
    public void DuplicateIndexKeysAndNullMetadataAreRejected()
    {
        Directory.CreateDirectory(StoreRoot);
        var path = Path.Combine(StoreRoot, "index.json");
        File.WriteAllText(path, "{\"key\":[],\"key\":[]}");
        Assert.Throws<InvalidDataException>(() => Store());
        File.WriteAllText(path, "{\"key\":[null]}");
        Assert.Throws<InvalidDataException>(() => Store());
        File.WriteAllText(path, "{\"key\":null}");
        Assert.Throws<InvalidDataException>(() => Store());
    }

    [Fact]
    public void MissingCopyCanBeRemovedWithoutDamagingAnotherAttachment()
    {
        var store = Store();
        using var stream = Bytes();
        var row = store.Add("key", "missing.txt", stream);
        File.Delete(store.GetFilePath("key", row.Id));
        Assert.Throws<FileNotFoundException>(() => store.GetFilePath("key", row.Id));
        store.Remove("key", row.Id);
        Assert.Empty(Store().List("key"));
    }

    [Fact]
    public void ConcurrentStoreInstancesDoNotLoseRowsOrOverwriteFiles()
    {
        Parallel.For(0, 16, i =>
        {
            using var bytes = Bytes(i.ToString());
            Store().Add("key", "same.txt", bytes);
        });
        var store = Store();
        var rows = store.List("key");
        Assert.Equal(16, rows.Count);
        Assert.Equal(16, rows.Select(r => r.StoredName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(Enumerable.Range(0, 16).Select(i => i.ToString()).Order(), rows.Select(r => File.ReadAllText(store.GetFilePath("key", r.Id))).Order());
    }

    [Fact]
    public void CancelledDraftLeavesExistingAttachmentsAndDeletesNewDraftCopies()
    {
        var store = Store();
        using var input = Bytes("existing");
        var existing = store.Add("key", "existing.txt", input);
        string draftPath;
        using (var draft = store.BeginEdit("key"))
        {
            draft.Remove(existing.Id);
            using var pending = Bytes("pending");
            var row = draft.Add("new.txt", pending);
            draftPath = draft.GetFilePath(row.Id);
            Assert.Single(draft.List());
            Assert.Single(store.List("key"));
        }
        Assert.False(File.Exists(draftPath));
        Assert.Equal(existing, Assert.Single(Store().List("key")));
    }

    [Fact]
    public void FailedEventSaveRollsBackPreparedCopiesButDraftCanRetry()
    {
        var store = Store();
        using var draft = store.BeginEdit("key");
        using var input = Bytes();
        draft.Add("new.txt", input);
        draft.Prepare();
        Assert.Single(store.List("key"));
        draft.RollbackPrepared();
        Assert.Empty(store.List("key"));
        Assert.Single(draft.List());
        draft.Prepare();
        draft.Complete();
        Assert.Single(Store().List("key"));
    }

    [Fact]
    public void SuccessfulDraftAppliesRemovalsAndPreservesCommittedCopiesOnDispose()
    {
        var store = Store();
        using var original = Bytes();
        var old = store.Add("key", "old.txt", original);
        using (var draft = store.BeginEdit("key"))
        {
            draft.Remove(old.Id);
            using var input = Bytes("new");
            draft.Add("new.txt", input);
            draft.Prepare();
            draft.Complete();
        }
        var row = Assert.Single(Store().List("key"));
        Assert.Equal("new.txt", row.FileName);
        Assert.Equal("new", File.ReadAllText(store.GetFilePath("key", row.Id)));
    }

    [Fact]
    public void SymbolicLinkCopyAndFolderAreRejectedWithoutTouchingTheirTargets()
    {
        var store = Store();
        using var input = Bytes("indexed");
        var row = store.Add("key", "copy.txt", input);
        var path = store.GetFilePath("key", row.Id);
        var outside = Path.Combine(_root, "outside.txt");
        File.WriteAllText(outside, "outside");
        File.Delete(path);
        File.CreateSymbolicLink(path, outside);
        try
        {
            Assert.Throws<InvalidDataException>(() => store.GetFilePath("key", row.Id));
            Assert.Throws<InvalidDataException>(() => store.Remove("key", row.Id));
            Assert.Equal("outside", File.ReadAllText(outside));
        }
        finally { File.Delete(path); }
        var eventFolder = Path.GetDirectoryName(path)!;
        Directory.Delete(eventFolder);
        var outsideFolder = Path.Combine(_root, "outside-folder");
        Directory.CreateDirectory(outsideFolder);
        Directory.CreateSymbolicLink(eventFolder, outsideFolder);
        try
        {
            using var bytes = Bytes();
            Assert.Throws<InvalidDataException>(() => store.Add("key", "new.txt", bytes));
            Assert.Throws<InvalidDataException>(() => store.Remove("key", row.Id));
            Assert.Empty(Directory.GetFiles(outsideFolder));
        }
        finally { Directory.Delete(eventFolder); }
    }

    [Fact]
    public void LockedCopyDoesNotDisappearFromIndexWhenRemovalFails()
    {
        var store = Store();
        using var input = Bytes();
        var row = store.Add("key", "locked.txt", input);
        using (var locked = new FileStream(store.GetFilePath("key", row.Id), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(() => store.Remove("key", row.Id));
            Assert.Equal(row, Assert.Single(store.List("key")));
        }
        store.Remove("key", row.Id);
        Assert.Empty(store.List("key"));
    }

    [Fact]
    public void IndexWriteFailureRollsBackNewCopy()
    {
        var store = Store();
        Directory.CreateDirectory(Path.Combine(StoreRoot, "index.json"));
        using var input = Bytes();
        Assert.Throws<UnauthorizedAccessException>(() => store.Add("key", "copy.txt", input));
        Assert.Empty(Directory.GetFiles(StoreRoot, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void MissingRequiredFieldsAndDuplicateMetadataPropertiesAreRejected()
    {
        var store = Store();
        using var input = Bytes();
        var row = store.Add("key", "file.txt", input);
        var indexPath = Path.Combine(StoreRoot, "index.json");
        var payload = File.ReadAllText(indexPath);
        var field = $"\"byteCount\": {row.ByteCount},";
        var missing = payload.Replace(field, "");
        Assert.NotEqual(payload, missing);
        File.WriteAllText(indexPath, missing);
        Assert.Throws<InvalidDataException>(() => Store());
        File.WriteAllText(indexPath, payload.Replace(field, field + " " + field));
        Assert.Throws<InvalidDataException>(() => Store());
    }

    [Theory]
    [InlineData(". . hidden.txt")]
    [InlineData(" . . ")]
    [InlineData("... .foo")]
    public void SanitizationIsIdempotentForAlternatingDotsAndSpaces(string name)
    {
        var sanitized = AttachmentStore.SanitizeFileName(name);
        Assert.Equal(sanitized, AttachmentStore.SanitizeFileName(sanitized));
    }

    private sealed class GeneratedStream(long length, bool fail = false) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (fail && _position > 0) throw new IOException("Simulated source failure");
            var n = (int)Math.Min(count, length - _position);
            Array.Clear(buffer, offset, n);
            _position += n;
            return n;
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
