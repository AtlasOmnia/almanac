using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Almanac.Core;

public sealed record EventAttachment(
    [property: JsonRequired] string Id,
    [property: JsonRequired] string FileName,
    [property: JsonRequired] string StoredName,
    [property: JsonRequired] long ByteCount,
    [property: JsonRequired] string ContentType,
    [property: JsonRequired] DateTimeOffset AddedAt);

/// <summary>A per-device index, deliberately independent of sync records and provider metadata.</summary>
public sealed class AttachmentStore
{
    public const long MaximumBytes = 25L * 1024 * 1024;
    public const int MaximumNameLength = 120;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };
    private readonly string _root;
    private readonly object _gate;
    public AttachmentStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _gate = Gates.GetOrAdd(_root, _ => new());
        // Fail closed: never silently replace an unreadable or malicious index.
        lock (_gate) { CheckPath(_root); ReadIndex(); }
    }

    public static string EventKey(CalEvent item) => item.SyncKey;
    public static string FolderName(string eventKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventKey);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(eventKey))).ToLowerInvariant();
    }

    public static string SanitizeFileName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        const string invalid = "<>:\"/\\|?*";
        var clean = new string(name.Normalize(NormalizationForm.FormC)
            .Select(c => char.IsControl(c) || invalid.Contains(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? '_' : c).ToArray());
        clean = clean.Trim().TrimStart('.', ' ').TrimEnd('.', ' ');
        if (clean.Length == 0) clean = "attachment";
        var stem = clean.Split('.')[0].TrimEnd(' ');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
                (stem[3] is >= '1' and <= '9' or '¹' or '²' or '³')))
            clean = "_" + clean;
        return FitName(clean, "");
    }

    private static string FitName(string name, string suffix)
    {
        var extension = Path.GetExtension(name);
        // Keep a useful extension without allowing an oversized extension to consume the entire filename.
        if (extension.Length > 20) extension = "";
        var stem = extension.Length == 0 ? name : name[..^extension.Length];
        var length = Math.Min(stem.Length, MaximumNameLength - suffix.Length - extension.Length);
        if (length > 0 && char.IsHighSurrogate(stem[length - 1])) length--;
        return stem[..length].TrimEnd('.', ' ') + suffix + extension;
    }

    public AttachmentEditSession BeginEdit(string eventKey)
    {
        FolderName(eventKey);
        return new(this, eventKey, Path.Combine(_root, ".drafts", Guid.NewGuid().ToString("N")));
    }

    public IReadOnlyList<EventAttachment> List(string eventKey)
    {
        FolderName(eventKey);
        lock (_gate) return ReadIndex().TryGetValue(eventKey, out var rows) ? rows.ToArray() : [];
    }

    public EventAttachment AddFile(string eventKey, string sourcePath, string? contentType = null)
    {
        CheckPath(Path.GetFullPath(sourcePath));
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Add(eventKey, Path.GetFileName(sourcePath), input, contentType);
    }

    /// <summary>Copies the actual stream, counting bytes even for streams with a missing or dishonest Length.</summary>
    public EventAttachment Add(string eventKey, string fileName, Stream input, string? contentType = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var folder = Path.Combine(_root, FolderName(eventKey));
        lock (_gate)
        {
            var index = ReadIndex();
            var rows = index.TryGetValue(eventKey, out var existing) ? existing : [];
            CheckPath(folder);
            Directory.CreateDirectory(folder);
            CheckPath(folder);
            var name = SanitizeFileName(fileName);
            var stored = name;
            for (var n = 2; rows.Any(r => r.StoredName.Equals(stored, StringComparison.OrdinalIgnoreCase)) ||
                Directory.EnumerateFileSystemEntries(folder).Any(p => Path.GetFileName(p).Equals(stored, StringComparison.OrdinalIgnoreCase)); n++)
                stored = FitName(name, $" ({n})");
            var target = Path.Combine(folder, stored);
            var temporary = Path.Combine(folder, ".copy-" + Guid.NewGuid().ToString("N"));
            long count = 0;
            var moved = false;
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        count += read;
                        if (count > MaximumBytes) throw new InvalidDataException("Each attachment must be 25 MB or smaller.");
                        output.Write(buffer, 0, read);
                    }
                    output.Flush(true);
                }
                CheckPath(folder);
                File.Move(temporary, target, false);
                moved = true;
                var attachment = new EventAttachment(Guid.NewGuid().ToString("N"), stored, stored, count,
                    NormalizeContentType(contentType, stored), DateTimeOffset.UtcNow);
                index[eventKey] = [.. rows, attachment];
                WriteIndex(index);
                return attachment;
            }
            catch
            {
                if (moved) File.Delete(target);
                throw;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    public string GetFilePath(string eventKey, string attachmentId)
    {
        lock (_gate)
        {
            var row = Find(ReadIndex(), eventKey, attachmentId);
            var path = Path.Combine(_root, FolderName(eventKey), row.StoredName);
            CheckPath(path);
            if (!File.Exists(path)) throw new FileNotFoundException("The local attachment is missing.", row.FileName);
            return path;
        }
    }

    public void Remove(string eventKey, string attachmentId)
    {
        lock (_gate)
        {
            var index = ReadIndex();
            var row = Find(index, eventKey, attachmentId);
            var folder = Path.Combine(_root, FolderName(eventKey));
            var path = Path.Combine(folder, row.StoredName);
            CheckPath(path);
            // Rename first so a locked file cannot make an indexed attachment disappear from the index.
            var tombstone = Path.Combine(folder, ".removed-" + Guid.NewGuid().ToString("N"));
            var exists = File.Exists(path);
            if (exists) File.Move(path, tombstone);
            index[eventKey].Remove(row);
            if (index[eventKey].Count == 0) index.Remove(eventKey);
            try { WriteIndex(index); }
            catch { if (exists) File.Move(tombstone, path); throw; }
            if (exists) File.Delete(tombstone);
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
    }

    /// <summary>Event deletion never removes local copies unless the user explicitly opts in.</summary>
    public void DeleteEvent(string eventKey, bool deleteLocalAttachments)
    {
        if (!deleteLocalAttachments) return;
        lock (_gate) foreach (var row in List(eventKey)) Remove(eventKey, row.Id);
    }

    private static EventAttachment Find(Dictionary<string, List<EventAttachment>> index, string key, string id) =>
        index.TryGetValue(key, out var rows) && rows.FirstOrDefault(r => r.Id == id) is { } row ? row :
            throw new KeyNotFoundException("The attachment no longer exists in the local index.");

    private Dictionary<string, List<EventAttachment>> ReadIndex()
    {
        var path = Path.Combine(_root, "index.json");
        CheckPath(path);
        if (!File.Exists(path)) return new(StringComparer.Ordinal);
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Attachment index is too large.");
        Dictionary<string, List<EventAttachment>> index;
        try
        {
            // JsonSerializer otherwise accepts duplicate object keys with last-value-wins semantics.
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid attachment index.");
            ValidateJsonProperties(document.RootElement);
            index = document.Deserialize<Dictionary<string, List<EventAttachment>>>(Json) ?? throw new InvalidDataException("Invalid attachment index.");
        }
        catch (JsonException e) { throw new InvalidDataException("The attachment index is unreadable; it was left unchanged.", e); }
        foreach (var (key, rows) in index)
        {
            FolderName(key);
            if (rows is null) throw new InvalidDataException("Invalid attachment list.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
                if (row is null || !Guid.TryParseExact(row.Id, "N", out _) || !ids.Add(row.Id) ||
                    string.IsNullOrWhiteSpace(row.FileName) || row.FileName != SanitizeFileName(row.FileName) ||
                    string.IsNullOrWhiteSpace(row.StoredName) || row.StoredName != SanitizeFileName(row.StoredName) || !names.Add(row.StoredName) ||
                    row.ByteCount < 0 || row.ByteCount > MaximumBytes || string.IsNullOrWhiteSpace(row.ContentType) ||
                    row.ContentType.Length > 200 || row.ContentType.Any(char.IsControl) || row.AddedAt == default)
                    throw new InvalidDataException("Unsafe or invalid attachment metadata; index was left unchanged.");
        }
        return index;
    }

    private static void ValidateJsonProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate attachment index property.");
                ValidateJsonProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) ValidateJsonProperties(child);
    }

    private void WriteIndex(Dictionary<string, List<EventAttachment>> index)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(index, Json);
        if (bytes.Length > 16 * 1024 * 1024) throw new InvalidDataException("Attachment index is too large.");
        CheckPath(_root);
        Directory.CreateDirectory(_root);
        var target = Path.Combine(_root, "index.json");
        CheckPath(target);
        var temp = Path.Combine(_root, ".index-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            File.Move(temp, target, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // Neither a tampered index nor a directory junction may redirect file actions outside owned storage.
    private static void CheckPath(string path)
    {
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Attachment paths may not use symbolic links or directory junctions.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    public static string NormalizeContentType(string? contentType, string fileName)
    {
        if (!string.IsNullOrWhiteSpace(contentType) && contentType.Length <= 200 && !contentType.Any(char.IsControl)) return contentType;
        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif", ".txt" or ".md" => "text/plain", ".csv" => "text/csv",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".zip" => "application/zip", _ => "application/octet-stream"
        };
    }
}
