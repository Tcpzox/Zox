using Zox.Core.Multi;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// App-lifetime owner of the multi-instance state: holds ROBLOX_singletonMutex
/// on its own thread while the setting is on, and releases clients'
/// ROBLOX_singletonEvent handles before each multi launch.
/// </summary>
public static class MultiHost
{
    private static readonly object Gate = new();
    private static SingletonMutexHolder? _holder;
    private static bool _enabled = true;

    public static bool Enabled
    {
        get { lock (Gate) return _enabled; }
    }

    public static bool MutexHeld
    {
        get { lock (Gate) return _holder?.IsHeld == true; }
    }

    /// <summary>Apply the saved setting: hold the lock when on, release when off.</summary>
    public static void Apply(ZoxSettings settings)
    {
        lock (Gate)
        {
            _enabled = settings.MultiInstanceEnabled;
            if (!_enabled)
            {
                ReleaseLocked();
                return;
            }
            EnsureLocked();
        }
    }

    /// <summary>
    /// Re-try the lock (a client that was running at startup has since closed,
    /// or the user just switched the setting on). True when we hold it.
    /// </summary>
    public static bool EnsureHeld()
    {
        lock (Gate)
        {
            if (!_enabled)
                return false;
            return EnsureLocked();
        }
    }

    private static bool EnsureLocked()
    {
        if (_holder?.IsHeld == true)
            return true;
        _holder?.Dispose();
        _holder = new SingletonMutexHolder();
        if (_holder.TryAcquire())
        {
            App.Log.Info($"multi: holding {SingletonMutexHolder.MutexName}");
            return true;
        }
        _holder.Dispose();
        _holder = null;
        App.Log.Info($"multi: {SingletonMutexHolder.MutexName} is held by another process");
        return false;
    }

    private static void ReleaseLocked()
    {
        if (_holder is null)
            return;
        _holder.Dispose();
        _holder = null;
        App.Log.Info("multi: released ROBLOX_singletonMutex");
    }

    public static void Release()
    {
        lock (Gate) ReleaseLocked();
    }

    /// <summary>Close ROBLOX_singletonEvent handles in running Roblox clients.</summary>
    public static UnlockReport UnlockClients()
    {
        var report = SingletonEventUnlocker.CloseHandlesInRobloxClients();
        App.Log.Info(
            $"multi: singleton unlock closed {report.Closed}, unreachable {report.Unreachable}, " +
            $"event still present {report.EventStillPresent}");
        return report;
    }
}
