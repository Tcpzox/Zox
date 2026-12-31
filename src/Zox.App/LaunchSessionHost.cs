using System.Diagnostics;
using Zox.Core.Memory;
using Zox.Core.Multi;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// Follows the running Roblox session from the tail of its own log (one
/// incremental small read every 1.5 s) and owns the two things that react to
/// it:
///
///   * AUTO-REJOIN - when the log reports a disconnect while the client is
///     still open and AutoRejoin is on, wait the configured delay and reopen
///     the last place + job through the roblox:// deep link. Once per
///     disconnect, never when Roblox is gone.
///   * PLACE PRESETS - when a joined place has an Unfair preset bound to it
///     and auto-apply is on, apply it to settings, save, and notify the app.
///
/// Also the source for the Quick Launch page's "current session" card.
/// </summary>
public static class LaunchSessionHost
{
    private const int PollMs = 1500;

    private static readonly object Sync = new();
    private static readonly RobloxLogFollower Follower = new();
    private static Thread? _thread;
    private static volatile bool _running;

    private static long _placeId;
    private static string _jobId = "";
    private static bool _inServer;
    private static bool _disconnected;

    private static string _rejoinStatus = "Idle.";
    private static string _presetStatus = "Idle.";
    private static long _lastRejoinDisconnectMs = -1;
    private static long _lastGoodPlace;
    private static string _lastGoodJob = "";
    private static long _pendingPlace;
    private static string _pendingJob = "";
    private static DateTime _pendingRejoinAt = DateTime.MinValue;
    private static long _lastPresetPlace = -1;

    public static event Action? Changed;

    public static long CurrentPlaceId { get { lock (Sync) return _placeId; } }
    public static string CurrentJobId { get { lock (Sync) return _jobId; } }
    public static bool IsInServer { get { lock (Sync) return _inServer; } }
    public static bool IsDisconnected { get { lock (Sync) return _disconnected; } }
    public static string RejoinStatus { get { lock (Sync) return _rejoinStatus; } }
    public static string PresetStatus { get { lock (Sync) return _presetStatus; } }

    public static void Start()
    {
        if (_thread is not null)
            return;

        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "Zox.LaunchSession",
            Priority = ThreadPriority.BelowNormal,
        };
        _thread.Start();
    }

    public static void Stop()
    {
        _running = false;
        _thread = null;
    }

    /// <summary>Open a roblox:// deep link with the installed Roblox app.</summary>
    public static bool TryOpenDeepLink(JoinTarget target, out string message)
    {
        string url = RobloxDeepLink.Build(target);
        if (url.Length == 0)
        {
            message = "No place id to launch.";
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            message = $"Opened Roblox for place {target.PlaceId}" +
                      (target.JobId.Length > 0 ? $" (job {LaunchFavourite.ShortJob(target.JobId)})" : "") + ".";
            App.Log.Info($"launch: {url}");
            return true;
        }
        catch (Exception ex)
        {
            message = $"Could not open Roblox: {ex.Message}";
            App.Log.Warn($"launch: deep link failed - {ex.Message}");
            return false;
        }
    }

    /// <summary>Quick Launch / rejoin button: open the current place + job now.</summary>
    public static bool RejoinNow(out string message)
    {
        JoinTarget target;
        lock (Sync)
        {
            if (_placeId <= 0)
            {
                message = "No Roblox session seen yet - join a game first.";
                return false;
            }
            target = new JoinTarget { PlaceId = _placeId, JobId = IsInServer ? _jobId : "" };
        }

        return TryOpenDeepLink(target, out message);
    }

    /// <summary>Test/correction hook: forget the last applied preset place.</summary>
    public static void ResetPresetMemory()
    {
        lock (Sync)
            _lastPresetPlace = -1;
    }

    public static void ResetRejoinMemory()
    {
        lock (Sync)
        {
            _pendingRejoinAt = DateTime.MinValue;
            _lastRejoinDisconnectMs = -1;
            _lastGoodPlace = 0;
            _lastGoodJob = "";
        }
    }

    private static void Loop()
    {
        while (_running)
        {
            try
            {
                PollOnce();
            }
            catch (Exception ex)
            {
                App.Log.Warn($"session: poll failed - {ex.Message}");
            }

            Thread.Sleep(PollMs);
        }
    }

    private static void PollOnce()
    {
        RobloxLogIdentity identity = Follower.Poll();
        var settings = App.Settings;
        bool changed = false;

        long place = identity.PlaceId ?? 0;
        string job = identity.JobId ?? "";
        bool inServer = identity.IsInServer;
        bool disconnected = identity.IsDisconnected;

        lock (Sync)
        {
            if (_placeId != place) { _placeId = place; changed = true; }
            if (!string.Equals(_jobId, job, StringComparison.Ordinal)) { _jobId = job; changed = true; }
            if (_inServer != inServer) { _inServer = inServer; changed = true; }
            if (_disconnected != disconnected) { _disconnected = disconnected; changed = true; }
        }

        changed |= UpdateAutoRejoin(identity, settings);
        changed |= UpdatePreset(identity, settings);

        if (changed)
            Changed?.Invoke();
    }

    private static bool UpdateAutoRejoin(RobloxLogIdentity identity, ZoxSettings settings)
    {
        bool changed = false;
        bool armed = settings.AutoRejoinEnabled;

        if (!armed)
        {
            lock (Sync)
            {
                if (_pendingRejoinAt != DateTime.MinValue)
                {
                    _pendingRejoinAt = DateTime.MinValue;
                    changed = true;
                }
                if (!string.Equals(_rejoinStatus, "Idle.", StringComparison.Ordinal))
                {
                    _rejoinStatus = "Idle.";
                    changed = true;
                }
            }
            return changed;
        }

        if (identity.IsInServer && identity.PlaceId is long connectedPlace && connectedPlace > 0 &&
            !string.IsNullOrEmpty(identity.JobId))
        {
            lock (Sync)
            {
                _lastGoodPlace = connectedPlace;
                _lastGoodJob = identity.JobId;
            }
        }

        DateTime due = DateTime.MinValue;
        long pendingPlace = 0;
        string pendingJob = "";
        bool hasPending;
        long goodPlace;
        string goodJob;
        lock (Sync)
        {
            hasPending = _pendingRejoinAt != DateTime.MinValue;
            due = _pendingRejoinAt;
            pendingPlace = _pendingPlace;
            pendingJob = _pendingJob;
            goodPlace = _lastGoodPlace;
            goodJob = _lastGoodJob;
        }

        if (!hasPending && identity.IsDisconnected &&
            identity.LastDisconnectUnixMs is long disconnectMs &&
            disconnectMs != _lastRejoinDisconnectMs &&
            goodPlace > 0 && ProcessLocator.FindPids().Count > 0)
        {
            int delay = Math.Clamp(settings.AutoRejoinDelaySeconds, 1, 30);
            lock (Sync)
            {
                _lastRejoinDisconnectMs = disconnectMs;
                _pendingPlace = goodPlace;
                _pendingJob = goodJob;
                _pendingRejoinAt = DateTime.UtcNow.AddSeconds(delay);
                _rejoinStatus = $"Disconnected - rejoining place {goodPlace} in {delay} s.";
            }
            App.Log.Info($"rejoin: disconnect detected in place {goodPlace}, rejoining in {delay} s");
            return true;
        }

        if (!hasPending || DateTime.UtcNow < due)
            return changed;

        lock (Sync)
            _pendingRejoinAt = DateTime.MinValue;

        if (identity.IsInServer)
        {
            lock (Sync)
                _rejoinStatus = "Already back in a server - rejoin skipped.";
            return true;
        }

        var target = new JoinTarget { PlaceId = pendingPlace, JobId = pendingJob };
        bool ok = TryOpenDeepLink(target, out string message);
        lock (Sync)
            _rejoinStatus = ok
                ? $"Rejoined place {pendingPlace} ({LaunchFavourite.ShortJob(pendingJob)})."
                : $"Rejoin failed: {message}";
        App.Log.Info($"rejoin: {message}");
        return true;
    }

    private static bool UpdatePreset(RobloxLogIdentity identity, ZoxSettings settings)
    {
        if (!settings.UnfairPresetAutoApply)
        {
            lock (Sync)
            {
                bool changed = _lastPresetPlace != -1;
                _lastPresetPlace = -1;
                if (!string.Equals(_presetStatus, "Idle.", StringComparison.Ordinal))
                {
                    _presetStatus = "Idle.";
                    changed = true;
                }
                return changed;
            }
        }

        if (identity.PlaceId is not long place || place <= 0)
            return false;

        lock (Sync)
        {
            if (_lastPresetPlace == place)
                return false;
            _lastPresetPlace = place;
        }

        var store = new UnfairPresetStore();
        UnfairPreset? preset = UnfairPresetStore.FindForPlace(store.Load(), place);

        if (preset is null)
        {
            SetPresetStatus($"No Unfair preset bound to place {place}.");
            return true;
        }

        int applied = UnfairSettingsScope.Apply(settings, preset);
        bool saved = new SettingsStore().Save(settings);
        App.RaiseSettingsChanged(settings);
        SetPresetStatus(saved
            ? $"Applied Unfair preset '{preset.Name}' for place {place} ({applied} settings)."
            : $"Applied '{preset.Name}' for place {place}, but settings.json could not be written.");
        App.Log.Info($"preset: auto-applied '{preset.Name}' for place {place} ({applied} settings, saved={saved})");
        return true;
    }

    private static void SetPresetStatus(string status)
    {
        lock (Sync)
            _presetStatus = status;
    }
}
