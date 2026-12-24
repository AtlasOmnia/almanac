using System.Text;
using Almanac.Core;

namespace Almanac.App;

internal sealed partial class LocalDataStore
{
    public List<CalendarSubscription> Subscriptions { get; private set; } = [];
    private DateTimeOffset _subscriptionFrom;
    private DateTimeOffset _subscriptionTo;

    private void LoadCachedSubscriptions()
    {
        var now = _clock.GetUtcNow();
        _subscriptionFrom = now.AddYears(-1);
        _subscriptionTo = now.AddYears(2);
        foreach (var subscription in Subscriptions)
        {
            try { ApplySubscriptionEvents(subscription); }
            catch (Exception e) { SetError("Cached subscription could not be loaded: " + e.Message); }
        }
    }

    public async Task AddSubscriptionAsync(string title, string url, CancellationToken cancellationToken = default)
    {
        if (_demo) return;
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            var uri = SubscriptionUri(url);
            var text = await DownloadSubscriptionAsync(uri, cancellationToken).ConfigureAwait(false);
            Dispatch(() =>
            {
                if (Subscriptions.Any(s => SubscriptionUri(s.Url) == uri)) throw new ArgumentException("This subscription is already added.");
                var subscription = new CalendarSubscription
                { Title = string.IsNullOrWhiteSpace(title) ? uri.Host : title.Trim(), Url = uri.AbsoluteUri, IcsText = text, LastRefresh = _clock.GetUtcNow() };
                // Parse completely before modifying state or writing a cache.
                var events = SubscriptionProvider(subscription).GetEvents(_subscriptionFrom, _subscriptionTo);
                Subscriptions.Add(subscription);
                Events.AddRange(events);
                PersistLocal();
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            });
        }
        catch (Exception e)
        {
            Dispatch(() => { SetError("Subscription could not be added: " + e.Message); return true; });
            throw;
        }
    }

    public async Task RefreshSubscriptionsAsync(CancellationToken cancellationToken = default)
    {
        if (_demo) return;
        ObjectDisposedException.ThrowIf(_disposed, this);
        var subscriptions = Dispatch(() => Subscriptions.Select(s => (s.Id, s.Url)).ToArray());
        foreach (var (id, url) in subscriptions)
        {
            try
            {
                var text = await DownloadSubscriptionAsync(SubscriptionUri(url), cancellationToken).ConfigureAwait(false);
                Dispatch(() =>
                {
                    var existing = Subscriptions.FirstOrDefault(s => s.Id == id);
                    if (existing is null) return false; // Removed while request was pending.
                    var updated = new CalendarSubscription
                    {
                        Id = id,
                        Url = url,
                        Title = existing.Title,
                        IcsText = text,
                        LastRefresh = _clock.GetUtcNow()
                    };
                    var events = SubscriptionProvider(updated).GetEvents(_subscriptionFrom, _subscriptionTo);
                    Subscriptions[Subscriptions.IndexOf(existing)] = updated;
                    Events.RemoveAll(e => e.CalendarID == id);
                    Events.AddRange(events);
                    PersistLocal();
                    Changed?.Invoke(this, EventArgs.Empty);
                    return true;
                });
            }
            catch (Exception e)
            {
                Dispatch(() => { SetError("Subscription refresh failed; cached events retained: " + e.Message); return true; });
                throw;
            }
        }
    }

    public void RemoveSubscription(string id)
    {
        if (_demo) return;
        Subscriptions.RemoveAll(s => s.Id == id);
        Events.RemoveAll(e => e.CalendarID == id);
        Save();
    }

    /// <summary>Re-expand cached ICS when browsing outside the initial -1/+2-year window. No HTTP.</summary>
    public void SetSubscriptionRange(DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from) throw new ArgumentException("Subscription range must have a positive duration.");
        _subscriptionFrom = from;
        _subscriptionTo = to;
        foreach (var subscription in Subscriptions) ApplySubscriptionEvents(subscription);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ApplySubscriptionEvents(CalendarSubscription subscription)
    {
        var events = SubscriptionProvider(subscription).GetEvents(_subscriptionFrom, _subscriptionTo);
        Events.RemoveAll(e => e.CalendarID == subscription.Id);
        Events.AddRange(events);
    }
    private static IcsSubscriptionProvider SubscriptionProvider(CalendarSubscription subscription) =>
        new(subscription.Id, subscription.Title, "subscriptions", "Subscribed", subscription.IcsText, TimeZoneInfo.Local);

    private static Uri SubscriptionUri(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "webcal") || !string.IsNullOrEmpty(uri.UserInfo))
            throw new ArgumentException("Subscriptions require an HTTPS or webcal URL without embedded credentials.");
        return uri.Scheme == "webcal" ? new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri : uri;
    }

    private async Task<string> DownloadSubscriptionAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        const int maxBytes = 5 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > maxBytes) throw new InvalidDataException("Subscription exceeds 5 MiB.");
        await using var input = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await input.ReadAsync(buffer, linked.Token).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > maxBytes) throw new InvalidDataException("Subscription exceeds 5 MiB.");
            output.Write(buffer, 0, count);
        }
        var text = Encoding.UTF8.GetString(output.ToArray()).TrimStart('\uFEFF');
        if (!text.Contains("BEGIN:VCALENDAR", StringComparison.Ordinal)) throw new InvalidDataException("The URL did not return an iCalendar document.");
        return text;
    }
}
