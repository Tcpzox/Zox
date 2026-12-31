namespace Zox.App;

/// <summary>
/// Auto-AFK: a two-pixel mouse jiggle every N seconds while Roblox is the
/// foreground window, so idle kickers do not drop the session. Pure input -
/// no memory access, no clicks. Own thread, parked at 500 ms while off; with
/// the feature armed it wakes twice a second to compare the clock and only
/// sends input when the interval has actually elapsed.
/// </summary>
public static class AutoAfkService
{
    private const int TickMs = 500;

    private static Thread? _thread;
    private static volatile bool _running;
    private static DateTime _lastNudgeUtc = DateTime.MinValue;
    private static bool _wasEnabled;

    /// <summary>Raised when a nudge is sent or the armed state changes.</summary>
    public static event Action? Changed;

    public static DateTime LastNudgeUtc
    {
        get { lock (typeof(AutoAfkService)) return _lastNudgeUtc; }
    }

    public static string Describe()
    {
        var settings = App.Settings;
        if (!settings.AutoAfkEnabled)
            return "Off.";

        int seconds = Math.Clamp(settings.AutoAfkIntervalSeconds, 30, 3600);
        string every = seconds >= 60
            ? $"{seconds / 60} min{(seconds % 60 > 0 ? $" {seconds % 60} s" : "")}"
            : $"{seconds} s";

        DateTime last = LastNudgeUtc;
        if (last == DateTime.MinValue)
            return $"Armed - nudges the mouse every {every} while Roblox is focused. No nudge yet.";

        return $"Armed - nudges the mouse every {every} while Roblox is focused. Last nudge at {last.ToLocalTime():HH:mm:ss}.";
    }

    public static void Start()
    {
        if (_thread is not null)
            return;

        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "Zox.AutoAfk",
            Priority = ThreadPriority.BelowNormal,
        };
        _thread.Start();
    }

    public static void Stop()
    {
        _running = false;
        _thread = null;
        _wasEnabled = false;
        lock (typeof(AutoAfkService))
            _lastNudgeUtc = DateTime.MinValue;
    }

    private static void Loop()
    {
        while (_running)
        {
            try
            {
                var settings = App.Settings;
                if (!settings.AutoAfkEnabled)
                {
                    if (_wasEnabled)
                    {
                        _wasEnabled = false;
                        lock (typeof(AutoAfkService))
                            _lastNudgeUtc = DateTime.MinValue;
                        Changed?.Invoke();
                    }
                    Thread.Sleep(TickMs);
                    continue;
                }

                int seconds = Math.Clamp(settings.AutoAfkIntervalSeconds, 30, 3600);
                DateTime now = DateTime.UtcNow;

                if (!_wasEnabled)
                {
                    _wasEnabled = true;
                    lock (typeof(AutoAfkService))
                        _lastNudgeUtc = now;
                    Changed?.Invoke();
                    Thread.Sleep(TickMs);
                    continue;
                }

                DateTime last;
                lock (typeof(AutoAfkService))
                    last = _lastNudgeUtc;

                if (now - last >= TimeSpan.FromSeconds(seconds))
                {
                    if (RobloxWindow.IsForeground)
                    {
                        // Two-pixel round trip: the view twitches and returns,
                        // no click is sent and the cursor ends up where it was.
                        MouseInput.MoveRelative(2, 0);
                        Thread.Sleep(30);
                        MouseInput.MoveRelative(-2, 0);
                        lock (typeof(AutoAfkService))
                            _lastNudgeUtc = now;
                        Changed?.Invoke();
                    }
                    // Not focused: do not send input into another window and
                    // do not advance the clock, so the first focused tick after
                    // the interval sends the nudge.
                }

                Thread.Sleep(TickMs);
            }
            catch (Exception ex)
            {
                App.Log.Warn($"autoafk: poll failed - {ex.Message}");
                Thread.Sleep(1000);
            }
        }
    }
}
