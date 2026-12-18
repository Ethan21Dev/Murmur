using System;
using System.Threading;

namespace Murmur.App;

/// <summary>
/// Keeps one Murmur per Windows session. A second launch signals the first
/// to open its settings window, then exits.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\Murmur.SingleInstance.6E1F3C52";
    private const string ShowEventName = @"Local\Murmur.ShowSettings.6E1F3C52";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle showEvent)
    {
        _mutex = mutex;
        _showEvent = showEvent;
    }

    /// <summary>
    /// Returns the instance guard if this is the first Murmur; otherwise asks
    /// the running one to show its settings and returns null.
    /// </summary>
    public static SingleInstance? TryClaim()
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (!createdNew)
        {
            showEvent.Set();
            showEvent.Dispose();
            mutex.Dispose();
            return null;
        }
        return new SingleInstance(mutex, showEvent);
    }

    /// <summary>Calls <paramref name="onShowRequested"/> (on a pool thread) when another launch asks.</summary>
    public void ListenForShowRequests(Action onShowRequested)
    {
        _wait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => onShowRequested(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _showEvent.Dispose();
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex.Dispose();
    }
}
