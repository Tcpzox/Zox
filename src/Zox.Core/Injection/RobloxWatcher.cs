using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Injection;

/// <summary>
/// Polls for RobloxPlayerBeta and raises <see cref="StatusChanged"/> on
/// transitions only, so the UI can show a live chip without a busy loop.
///
/// Auto-inject fires on the not-running -> running edge (and on PID change),
/// which is what users actually want: you start the game, flags apply.
/// It deliberately does NOT re-inject while Roblox stays up — that's the
/// re-assert sweeper's job, and doing both would fight each other.
/// </summary>
public sealed class RobloxWatcher : IDisposable
{
    private readonly EventSink? _log;
    private readonly Func<string, uint> _findPid;
    private readonly object _gate = new();

    private Thread? _thread;
    private CancellationTokenSource? _cts;
    private uint _lastPid;

    /// <summary>True when Roblox was running at the last poll.</summary>
    public bool IsRunning { get; private set; }

    public uint Pid => _lastPid;

    /// <summary>Raised on transition (or PID change), never on every tick.</summary>
    public event Action<bool, uint>? StatusChanged;

    /// <summary>Raised when Roblox appears and auto-inject is enabled.</summary>
    public event Func<Task>? RobloxAppeared;

    public int IntervalMs { get; set; } = 1000;

    /// <summary>When true, <see cref="RobloxAppeared"/> is raised on detection.</summary>
    public bool AutoInjectEnabled { get; set; }

    public RobloxWatcher(EventSink? log = null, Func<string, uint>? findPid = null)
    {
        _log = log;
        _findPid = findPid ?? ProcessLocator.FindPid;
    }

    /// <summary>Start polling. Idempotent.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_thread is { IsAlive: true })
                return;

            // A token per run, not a shared bool: Dispose followed by Start
            // used to reset the same flag and resurrect the OLD loop, leaving
            // two threads polling forever.
            var cts = new CancellationTokenSource();
            _cts = cts;
            _thread = new Thread(() => Loop(cts.Token))
            { IsBackground = true, Name = "Zox.Watcher" };
            _thread.Start();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            // Cancel without disposing: the loop may still be inside
            // ct.WaitHandle, which throws after the source is disposed.
            _cts?.Cancel();
            _cts = null;
            _thread = null;
        }
    }

    private void Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Poll();
            // The process snapshot is the app's main recurring CPU cost, so
            // when Roblox is NOT running we stretch the sleep 3x: nobody
            // starts Roblox between two ticks of a 2-3 second clock, but a
            // low-end machine feels every poll. Auto-inject still fires well
            // under 4s after the client appears.
            int interval = Math.Max(200, IntervalMs);
            if (!IsRunning)
                interval *= 3;
            if (ct.WaitHandle.WaitOne(interval))
                return;
        }
    }

    /// <summary>One poll. Exposed so tests don't need a background thread.</summary>
    public void Poll()
    {
        uint pid;
        try
        {
            pid = _findPid(ProcessLocator.RobloxProcessName);
        }
        catch (Exception ex)
        {
            _log?.Debug($"watcher: {ex.Message}");
            return;
        }

        bool running = pid != 0;
        // A PID change IS a new client (Roblox restarted), so auto-inject must
        // fire for it too — the class contract says so, but this used to test
        // only "was nothing running before", so a crash-restart was missed.
        bool started = running && pid != _lastPid;
        bool changed = running != IsRunning || pid != _lastPid;

        _lastPid = pid;
        if (!changed)
            return;

        IsRunning = running;
        _log?.Info(running
            ? $"watcher: Roblox detected (pid {pid})"
            : "watcher: Roblox exited");

        StatusChanged?.Invoke(running, pid);

        if (started && AutoInjectEnabled && RobloxAppeared is not null)
        {
            _log?.Info("watcher: auto-inject triggered");
            // fire and forget; failures land in the log
            _ = Task.Run(async () =>
            {
                try
                {
                    await RobloxAppeared();
                }
                catch (Exception ex)
                {
                    _log?.Error($"watcher: auto-inject failed: {ex.Message}");
                }
            });
        }
    }
}