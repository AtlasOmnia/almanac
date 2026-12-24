using Microsoft.UI.Dispatching;

namespace Almanac.App.Services;

/// <summary>Sync runs on a worker; all model callbacks/events execute on the captured UI queue.</summary>
internal sealed class StoreDispatcher(DispatcherQueue queue) : IStoreDispatcher
{
    public static IStoreDispatcher Capture() => new StoreDispatcher(DispatcherQueue.GetForCurrentThread()
        ?? throw new InvalidOperationException("Construct the store on the UI thread or pass an IStoreDispatcher."));

    public T Invoke<T>(Func<T> action)
    {
        if (queue.HasThreadAccess) return action();
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(() =>
        {
            try { completion.SetResult(action()); }
            catch (Exception e) { completion.SetException(e); }
        })) throw new InvalidOperationException("The UI dispatcher has shut down.");
        return completion.Task.GetAwaiter().GetResult();
    }
}
