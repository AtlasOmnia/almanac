namespace Almanac.App.Services;

/// <summary>Synchronous model callback; callers must not block the UI waiting on sync tasks.</summary>
internal interface IStoreDispatcher
{
    T Invoke<T>(Func<T> action);
}
