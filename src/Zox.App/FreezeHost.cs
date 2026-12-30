using System.Diagnostics;
using System.Runtime.InteropServices;
using Zox.Core.Launch;

namespace Zox.App;

/// <summary>
/// Freeze Roblox: one hotkey suspends the client, the next press resumes it,
/// and an optional deadline resumes it by itself.
///
/// Polls its own hotkey on its OWN thread, like the lag switch, because the
/// feature has to work with every memory feature off. The settings are read
/// live, so the page's switch arms the hotkey without a restart.
///
/// A FROZEN CLIENT IS AN EMERGENCY WAITING TO HAPPEN: it cannot time out,
/// cannot save and looks exactly like a crashed game. So every exit path
/// resumes — the hotkey again, the deadline, the switch going off, Roblox
/// exiting, and app exit. <see cref="Stop"/> is the one that app exit uses.
/// </summary>
public static class FreezeHost
{
    private const int PollMs = 40;
    private const int IdlePollMs = 300;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    private static Thread? _thread;
    private static volatile bool _stop;

    /// <summary>Raised when the frozen state or the caption changes.</summary>
    public static event Action? Changed;

    /// <summary>True while the client this host suspended is still suspended.</summary>
    public static bool Frozen { get; private set; }

    /// <summary>When the current freeze ends by itself; MinValue for never.</summary>
    private static DateTime _deadline = DateTime.MinValue;

    /// <summary>The caption the Unfair page shows. The ONE source of its wording.</summary>
    public static string Describe()
    {
        var settings = App.Settings;

        if (!settings.FreezeEnabled)
            return "Off.";

        string key = Core.Input.AutoClicker.KeyName(settings.FreezeHotkey);
        bool hold = Core.Input.FreezeModes.IsHold(settings.FreezeMode);

        if (!Frozen)
        {
            if (hold)
                return $"Armed — hold {key} to freeze, release to resume.";

            return settings.FreezeAutoUnfreezeSeconds > 0
                ? $"Armed — press {key} to freeze for up to {settings.FreezeAutoUnfreezeSeconds} s."
                : $"Armed — press {key} to freeze. Auto-unfreeze is off.";
        }

        if (hold)
            return $"Roblox is frozen — release {key} to resume.";

        if (_deadline == DateTime.MinValue)
            return $"Roblox is frozen — press {key} to resume.";

        double left = Math.Max(0, (_deadline - DateTime.UtcNow).TotalSeconds);
        return $"Roblox is frozen — resumes by itself in {left:0.0} s.";
    }

    /// <summary>Start the poll thread. Safe to call twice.</summary>
    public static void Start()
    {
        if (_thread is not null)
            return;

        _stop = false;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "Zox.Freeze",
        };
        _thread.Start();
        App.Log.Info("freeze: hotkey poller started");
    }

    /// <summary>Resume the client if it is frozen, then stop polling.</summary>
    public static void Stop()
    {
        _stop = true;

        if (Frozen)
            Unfreeze();

        var thread = _thread;
        _thread = null;
        thread?.Join(500);
    }

    /// <summary>Resume the client now, whatever the settings say.</summary>
    public static void Unfreeze()
    {
        if (!Frozen)
            return;

        uint pid = ProcessFreezer.NewestClientPid();
        bool ok = false;
        string message = "Roblox is not running.";

        if (pid != 0)
            ok = ProcessFreezer.TrySetFrozen(pid, false, out message);

        if (!ok)
            App.Log.Warn($"freeze: {message}");

        Frozen = false;
        _deadline = DateTime.MinValue;
        App.Log.Info(ok ? "freeze: resumed" : "freeze: client is gone, nothing to resume");
        Changed?.Invoke();
    }

    private static void Loop()
    {
        bool wasDown = false;
        DateTime nextCaption = DateTime.UtcNow;

        while (!_stop)
        {
            try
            {
                var settings = App.Settings;
                int key = settings.FreezeHotkey;

                bool armed = settings.FreezeEnabled && key is >= 1 and <= 0xFF;
                bool down = armed && (GetAsyncKeyState(key) & 0x8000) != 0;
                bool hold = Core.Input.FreezeModes.IsHold(settings.FreezeMode);

                if (hold)
                {
                    // HOLD: the freeze lasts exactly as long as the key does.
                    // No deadline, no second press to forget.
                    if (down && !Frozen)
                        Freeze(settings);
                    else if (!down && Frozen)
                        Unfreeze();
                }
                else if (down && !wasDown)
                {
                    Toggle(settings);
                }

                wasDown = down;

                // The deadline is the anti-internet-kick rule: a client left
                // suspended must come back on its own. Hold mode has no
                // deadline: letting go is the resume.
                if (Frozen && !hold && _deadline != DateTime.MinValue && DateTime.UtcNow >= _deadline)
                {
                    App.Log.Info("freeze: auto-unfreeze");
                    Unfreeze();
                }

                // The caption counts down, so it has to be refreshed.
                if (Frozen && DateTime.UtcNow >= nextCaption)
                {
                    nextCaption = DateTime.UtcNow.AddMilliseconds(500);
                    Changed?.Invoke();
                }

                // Switching the page toggle off has to end a freeze right now.
                if (!settings.FreezeEnabled && Frozen)
                    Unfreeze();

                // When the switch is off there is no hotkey to catch, so wake
                // four times less often; turning the switch on is picked up in
                // 300 ms and the armed poll stays at 40 ms for hold-to-freeze.
                Thread.Sleep(armed || Frozen ? PollMs : IdlePollMs);
            }
            catch (Exception ex)
            {
                App.Log.Error($"freeze: poll failed — {ex.Message}");
                Thread.Sleep(500);
            }
        }
    }

    private static void Toggle(Core.Storage.ZoxSettings settings)
    {
        if (Frozen)
        {
            Unfreeze();
            return;
        }

        Freeze(settings);
    }

    private static void Freeze(Core.Storage.ZoxSettings settings)
    {
        uint pid = ProcessFreezer.NewestClientPid();
        if (pid == 0)
        {
            App.Log.Warn("freeze: Roblox is not running");
            return;
        }

        if (!ProcessFreezer.TrySetFrozen(pid, true, out string message))
        {
            App.Log.Warn($"freeze: {message}");
            return;
        }

        Frozen = true;
        _deadline = Core.Input.FreezeModes.IsHold(settings.FreezeMode)
            ? DateTime.MinValue
            : settings.FreezeAutoUnfreezeSeconds > 0
            ? DateTime.UtcNow.AddSeconds(settings.FreezeAutoUnfreezeSeconds)
            : DateTime.MinValue;

        App.Log.Ok($"freeze: client {pid} suspended"
                   + (_deadline == DateTime.MinValue
                       ? ""
                       : $" for up to {settings.FreezeAutoUnfreezeSeconds} s"));
        Changed?.Invoke();
    }
}
