namespace Almanac.Core;

/// <summary>Detached attachment edits. Cancel disposes only drafts; existing copies remain untouched.</summary>
public sealed class AttachmentEditSession : IDisposable
{
    private readonly AttachmentStore _target;
    private readonly AttachmentStore _draft;
    private readonly string _key;
    private readonly string _draftRoot;
    private readonly HashSet<string> _removed = new(StringComparer.Ordinal);
    private readonly List<EventAttachment> _prepared = [];
    private bool _disposed;

    internal AttachmentEditSession(AttachmentStore target, string key, string draftRoot)
    {
        _target = target;
        _key = key;
        _draftRoot = draftRoot;
        _draft = new(draftRoot);
    }

    public IReadOnlyList<EventAttachment> List() =>
        _target.List(_key).Where(a => !_removed.Contains(a.Id) && !_prepared.Any(p => p.Id == a.Id)).Concat(_draft.List(_key)).ToArray();

    public EventAttachment Add(string name, Stream stream, string? contentType = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _draft.Add(_key, name, stream, contentType);
    }

    public void Remove(string id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_draft.List(_key).Any(a => a.Id == id)) _draft.Remove(_key, id);
        else if (_target.List(_key).Any(a => a.Id == id)) _removed.Add(id);
        else throw new KeyNotFoundException("Attachment no longer exists.");
    }

    public string GetFilePath(string id) => _draft.List(_key).Any(a => a.Id == id) ?
        _draft.GetFilePath(_key, id) : _target.GetFilePath(_key, id);

    /// <summary>Call before saving the event; on event-save failure call RollbackPrepared.</summary>
    public void Prepare()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_prepared.Count != 0) throw new InvalidOperationException("Attachment save is already prepared.");
        try
        {
            foreach (var row in _draft.List(_key))
            {
                using var source = File.OpenRead(_draft.GetFilePath(_key, row.Id));
                _prepared.Add(_target.Add(_key, row.FileName, source, row.ContentType));
            }
        }
        catch { RollbackPrepared(); throw; }
    }

    public void RollbackPrepared()
    {
        foreach (var row in _prepared.ToArray())
        {
            _target.Remove(_key, row.Id);
            _prepared.Remove(row);
        }
    }

    /// <summary>Only after the event was saved. Retry is safe if a file was temporarily locked.</summary>
    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Additions belong to the successfully saved event even if a later removal needs retrying.
        _prepared.Clear();
        foreach (var id in _removed.ToArray())
        {
            if (_target.List(_key).Any(a => a.Id == id)) _target.Remove(_key, id);
            _removed.Remove(id);
        }
        foreach (var row in _draft.List(_key)) _draft.Remove(_key, row.Id);
    }

    public void Dispose()
    {
        if (_disposed) return;
        RollbackPrepared();
        // Remove only indexed draft files; do not recursively follow unexpected entries or junctions.
        foreach (var row in _draft.List(_key)) _draft.Remove(_key, row.Id);
        if (Directory.Exists(_draftRoot))
        {
            File.Delete(Path.Combine(_draftRoot, "index.json"));
            if (!Directory.EnumerateFileSystemEntries(_draftRoot).Any()) Directory.Delete(_draftRoot);
        }
        _disposed = true;
    }
}
