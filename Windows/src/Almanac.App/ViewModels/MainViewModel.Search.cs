using Almanac.Core;

namespace Almanac.App.ViewModels;

internal sealed partial class MainViewModel
{
    private CancellationTokenSource? _searchRequest;
    private long _searchGeneration;
    private long _searchEpoch;
    private IReadOnlyList<CalEvent> _remoteSearch = [];
    private string _searchStatus = "";
    public Task SearchTask { get; private set; } = Task.CompletedTask;
    public string SearchStatus => string.IsNullOrWhiteSpace(SearchText) ? "" : _searchEpoch != Store.MacSourceEpoch
        ? "Mac source changed. Change the query to search again; local results are shown."
        : Store.NeedsMacAvailability && !Store.MacOnline
            ? (_searchStatus.StartsWith("Mac search unavailable:", StringComparison.Ordinal) ? _searchStatus : "Mac search unavailable. " + Store.MacStatus)
            : _searchStatus;
    // Explicit mutation completion, not Changed/render: edits must also reload detached search hits.
    private void MacEventMutationReloaded(object? sender, EventArgs args) { if (!new SearchQuery(SearchText).IsEmpty) { StartSearch(); Refresh(); } }

    public SearchResults SearchResults
    {
        get
        {
            var now = DateTimeOffset.Now;
            var local = SearchWindow.Find(SearchText, VisibleEvents, Store.Reminders,
                Store.Calendars.Concat(Store.ReminderLists).DistinctBy(c => c.Id), now);
            if (_searchEpoch != Store.MacSourceEpoch) return local;
            var range = SearchWindow.Range(now);
            // Remote summaries omit searchable detail fields. Do not re-match them locally and lose valid hits.
            // Prefer the remote review over a visible-range duplicate, never collapse local/provider identity.
            var merged = _remoteSearch.Where(e => Store.MacOnline && Store.GetMacSnapshot(e) is not null && Store.IsCalendarVisible(e) && e.Overlaps(range.Start, range.End))
                .Concat(local.Upcoming).Concat(local.Past).DistinctBy(e => (e.IsMacEvent, e.ItemID, e.Start));
            var ordered = SearchWindow.Order(merged, now);
            return new(ordered.Where(e => e.End > now).Take(300).ToArray(),
                ordered.Where(e => e.End <= now).Take(300).ToArray(), local.Reminders);
        }
    }
    private void CancelSearch()
    {
        ++_searchGeneration;
        _searchRequest?.Cancel();
        _searchRequest = null;
    }
    private void StartSearch()
    {
        CancelSearch();
        _remoteSearch = [];
        _searchEpoch = Store.MacSourceEpoch;
        _searchStatus = "";
        if (new SearchQuery(SearchText).IsEmpty) { SearchTask = Task.CompletedTask; return; }
        var request = new CancellationTokenSource();
        _searchRequest = request;
        _searchStatus = Store.NeedsMacAvailability ? "Searching Mac calendars… Local results are shown meanwhile." : "";
        SearchTask = RunSearchAsync(SearchText, _searchGeneration, request);
    }
    private async Task RunSearchAsync(string query, long generation, CancellationTokenSource request)
    {
        using (request)
        {
            try
            {
                // Debounce user input, not rendering/Changed. Store also rejects in-flight unpair results.
                await Task.Delay(180, request.Token);
                var result = await Store.SearchMacAsync(query, request.Token);
                if (request.IsCancellationRequested || generation != _searchGeneration || _searchEpoch != Store.MacSourceEpoch) return;
                _remoteSearch = result.Events;
                _searchStatus = result.Message;
                OnPropertyChanged(nameof(SearchResults)); OnPropertyChanged(nameof(SearchStatus)); Refresh();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally { if (generation == _searchGeneration) _searchRequest = null; }
        }
    }
}
