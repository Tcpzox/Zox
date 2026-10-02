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
    private volatile bool _stop;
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
        if (_thread is not null)
            return;
        _stop = false;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Zox.Watcher" };
        _thread.Start();
    }

    public void Dispose()
    {
        _stop = true;
        _thread = null;
    }

    private void Loop()
    {
        while (!_stop)
        {
            Poll();
            Thread.Sleep(Math.Max(200, IntervalMs));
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
        bool started = running && _lastPid == 0;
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