namespace Almanac.Core;

/// <summary>Persist this state alongside application preferences. Contains no bearer token.</summary>
public sealed class SyncState
{
    public long Cursor { get; set; }
    public Dictionary<string, SyncRecord> Synced { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Protocol v1 push/pull cycle. Application callbacks decode remote values and re-encode them
/// through their own model serializer, implementing the canonical-copy rule. Unknown types
/// are retained in the ledger but never applied or inferred to have been deleted.
/// Tokens belong in DPAPI, not in this state. Caller must serialize concurrent local edits.
/// </summary>
public sealed class SyncSession(SyncClient client, SyncState state)
{
    public static readonly IReadOnlySet<string> KnownTypes = new HashSet<string>(["prefs", "hiddenCalendars", "calendarSet", "travel", "theme", "template"], StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1,1);
    public SyncState State => state;

    public async Task SynchronizeAsync(Func<IReadOnlyDictionary<string,LocalItem>> snapshot,
        Action<SyncRecord> apply, Func<SyncRecord,string> encodeApplied,
        Action<SyncState> persist, DateTimeOffset? now=null, CancellationToken cancellationToken=default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var device=client.DeviceId ?? throw new InvalidOperationException("Pair before synchronizing.");
            var knownSynced=state.Synced.Where(k=>KnownTypes.Contains(k.Value.Type)).ToDictionary(k=>k.Key,k=>k.Value,StringComparer.Ordinal);
            var knownCurrent=snapshot().Where(k=>KnownTypes.Contains(k.Value.Type)).ToDictionary(k=>k.Key,k=>k.Value,StringComparer.Ordinal);
            var outgoing=SyncDiff.Outgoing(knownCurrent,knownSynced,device,SyncRecord.NowMillis(now));
            foreach(var batch in outgoing.Chunk(SyncProtocol.MaxBatch))
            {
                var response=await client.PushAsync(batch,cancellationToken);
                foreach(var accepted in response.Accepted)state.Synced[accepted.Id]=SyncDiff.CanonicalCopy(accepted);
                foreach(var conflict in response.Conflicts)ApplyRemote(conflict,apply,encodeApplied);
                persist(state);
            }
            // Commit cursor only once ALL pages have been fetched and applied. A failed pull
            // can safely be retried from the old cursor; already-applied revisions are idempotent.
            long nextCursor=state.Cursor;
            var pulled=await client.PullAsync(state.Cursor,c=>nextCursor=c,cancellationToken);
            foreach(var record in pulled)
            {
                if(record.DeviceId==device)continue;
                if(!state.Synced.TryGetValue(record.Id,out var previous)||record.Wins(previous))
                    ApplyRemote(record,apply,encodeApplied);
            }
            state.Cursor=nextCursor;
            persist(state);
        }
        finally{_gate.Release();}
    }

    private void ApplyRemote(SyncRecord record,Action<SyncRecord> apply,Func<SyncRecord,string> encodeApplied)
    {
        if(!KnownTypes.Contains(record.Type)) { state.Synced[record.Id]=record;return; }
        apply(record);
        // Important: serialize AFTER applying through app models, not merely sort the remote
        // JSON keys. Model defaults/omitted optional fields can change the canonical encoding.
        state.Synced[record.Id]=record with{Payload=record.Deleted?"":SyncDiff.CanonicalJson(encodeApplied(record))};
    }
}
