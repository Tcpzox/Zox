using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// The lag switch's hotkey and its timer: one press blocks the client's
/// outbound traffic for the length chosen on the Unfair page, then puts it back
/// by itself.
///
/// WHY A TIMER, NOT A TOGGLE. A lag switch that stays on is indistinguishable
/// from "the game broke", and it survives in the firewall if anything kills the
/// press that was meant to turn it off. A burst cannot be left behind, and the
/// page counts it down so the user knows when it ends.
///
/// WHY ITS OWN THREAD. The cheat worker only runs while a memory feature is on,
/// and the lag switch is not a memory feature: it must answer a key press with
/// everything else switched off, including when Zox is minimised and Roblox has
/// the focus. 25 ms is well under a frame, and the poll is one
/// <c>GetAsyncKeyState</c> — the same call the aimbot's key already uses, so no
/// hook is installed and nothing can be killed by LowLevelHooksTimeout.
///
/// A press is a RISING EDGE. Holding the key must not restart the burst forty
/// times a second.
/// </summary>
internal static class LagSwitchHost
{
    private static Thread? _worker;
    private static volatile bool _running;
    private static bool _held;

    /// <summary>When the current burst ends; null when nothing is blocked.</summary>
    private static DateTime? _burstUntil;

    /// <summary>Raised (background thread) when the burst starts, ends, or ticks
    /// down, so the page can follow without polling.</summary>
    public static event Action? Changed;

    public static bool Armed => App.Settings.LagSwitchEnabled;

    /// <summary>True while traffic is actually blocked.</summary>
    public static bool Active
    {
        get
        {
            lock (typeof(LagSwitchHost))
                return _burstUntil is not null;
        }
    }

    public static TimeSpan Remaining
    {
        get
        {
            lock (typeof(LagSwitchHost))
            {
                if (_burstUntil is not DateTime end)
                    return TimeSpan.Zero;

                TimeSpan left = end - DateTime.UtcNow;
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }
    }

    /// <summary>The caption the page shows. One place decides the wording, so the
    /// page, the log and the actual state cannot disagree.</summary>
    public static string Describe()
    {
        if (Active)
            return $"On — {Remaining.TotalSeconds:0.0}s left, then the client's traffic comes back.";

        int hotkey = App.Settings.LagSwitchHotkey;
        int seconds = App.Settings.LagSwitchSeconds;

        if (!Armed)
            return "Off — switch it on above to use the hotkey.";

        return hotkey <= 0
            ? "Off — no hotkey bound, so nothing can trigger it."
            : $"Off — press {AutoClickerKeyName(hotkey)} for a {seconds} second burst.";
    }

    public static void Start()
    {
        if (_running)
            return;

        _running = true;

        // One line, so the log proves the hotkey is armed rather than leaving
        // "I pressed F8 and nothing happened" with no evidence either way.
        int hotkey = App.Settings.LagSwitchHotkey;
        App.Log.Info(hotkey <= 0
            ? "lagswitch: no hotkey bound"
            : $"lagswitch: hotkey {AutoClickerKeyName(hotkey)} armed for " +
              $"{App.Settings.LagSwitchSeconds}s bursts (switch {(Armed ? "on" : "off")})");

        _worker = new Thread(Loop)
        {
            IsBackground = true,
            Name = "Zox.LagSwitch",
            Priority = ThreadPriority.BelowNormal,
        };
        _worker.Start();
    }

    public static void Stop()
    {
        _running = false;
        _worker = null;
        Cancel();
    }

    /// <summary>End the burst now, if one is running. Used by the page's off
    /// switch, a client that exited, and shutdown.</summary>
    public static void Cancel()
    {
        bool wasActive;
        lock (typeof(LagSwitchHost))
        {
            wasActive = _burstUntil is not null;
            _burstUntil = null;
        }

        LagSwitch.Remove();

        if (wasActive)
        {
            App.Log.Info("lagswitch: burst ended");
            Changed?.Invoke();
        }
    }

    private static void Loop()
    {
        DateTime nextCountdown = DateTime.MinValue;

        while (_running)
        {
            try
            {
                int hotkey = App.Settings.LagSwitchHotkey;
                bool down = hotkey > 0 && RobloxWindow.IsKeyDown(hotkey);
                var now = DateTime.UtcNow;

                if (down && !_held)
                {
                    if (Active)
                        Cancel();          // pressing again ends it early
                    else if (Armed)
                        Begin(hotkey);
                    else
                        App.Log.Info($"lagswitch: {AutoClickerKeyName(hotkey)} pressed but " +
                                     "the switch is off on the Unfair page");
                }

                _held = down;

                // Expiry and the countdown. The countdown is only pushed while a
                // burst is running, so an idle Zox raises no events at all.
                if (Active)
                {
                    if (now >= _burstUntil)
                    {
                        Cancel();
                        nextCountdown = DateTime.MinValue;
                    }
                    else if (now >= nextCountdown)
                    {
                        nextCountdown = now.AddMilliseconds(250);
                        Changed?.Invoke();
                    }
                }
            }
            catch (Exception ex)
            {
                // A dead netsh is a status, not a reason to end the thread.
                App.Log.Warn($"lagswitch: hotkey poll failed — {ex.Message}");
            }

            // Fast polling only matters while a burst is running (the countdown
            // is pushed every 250 ms). While idle it parks at 300 ms if the
            // switch is off (nothing to trigger) and 100 ms when armed.
            int hotkeyNow = App.Settings.LagSwitchHotkey;
            Thread.Sleep(Active ? 25 : hotkeyNow > 0 && Armed ? 100 : 300);
        }
    }

    private static void Begin(int hotkey)
    {
        var settings = App.Settings;
        int seconds = settings.LagSwitchSeconds;
        string message = LagSwitch.Apply(true);

        bool blocked = LagSwitch.IsOn;
        lock (typeof(LagSwitchHost))
            _burstUntil = blocked ? DateTime.UtcNow.AddSeconds(seconds) : null;

        App.Log.Info(blocked
            ? $"lagswitch: {AutoClickerKeyName(hotkey)} -> blocking for {seconds}s"
            : $"lagswitch: {AutoClickerKeyName(hotkey)} -> not blocking: {message}");

        Changed?.Invoke();
    }

    private static string AutoClickerKeyName(int virtualKey) =>
        Zox.Core.Input.AutoClicker.KeyName(virtualKey);
}
