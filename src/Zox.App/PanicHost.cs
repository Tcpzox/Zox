using System.Runtime.InteropServices;
using System.Windows;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// The global panic key (F10 by default): Restore Everything.
///
/// One press:
///   * stops the re-assert sweeper and drops queued writes,
///   * restores every flag baseline captured by InjectionService,
///   * switches off every Unfair feature (aimbot, ESP, FOV, movement, noclip,
///     fly, fullbright, hitbox, infinite jump, freeze, lag switch, character
///     desync, item desync, proxy, snap tap, auto clicker, key macro),
///   * unfreezes the client, cancels any lag-switch burst and releases the
///     character-desync packet filter,
///   * hides the ESP overlay and restores walk speed / jump / FOV / noclip /
///     fullbright / hitbox / infinite jump on the live session.
///
/// Polls its own key on its own thread, exactly like FreezeHost, so it works
/// while Roblox has focus and with every memory feature switched off.
/// </summary>
public static class PanicHost
{
    private const int PollMs = 40;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    private static Thread? _thread;
    private static volatile bool _running;
    private static int _busy;

    /// <summary>Result of the most recent panic press, for status surfaces.</summary>
    public static string LastSummary { get; private set; } = "Panic key ready.";

    /// <summary>Raised after a panic press finishes (background thread).</summary>
    public static event Action? Changed;

    public static void Start()
    {
        if (_running)
            return;

        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "Zox.Panic",
            // Normal priority: a 40 ms poll is already immediate, and Highest
            // kept a running thread ahead of the game for no gain.
            Priority = ThreadPriority.Normal,
        };
        _thread.Start();

        int key = App.Settings.PanicHotkey;
        App.Log.Info(key > 0
            ? $"panic: hotkey {Core.Input.AutoClicker.KeyName(key)} armed (Restore Everything)"
            : "panic: hotkey disabled (no key bound)");
    }

    public static void Stop()
    {
        _running = false;
        _thread = null;
    }

    private static void Loop()
    {
        bool wasDown = false;
        while (_running)
        {
            try
            {
                int key = App.Settings.PanicHotkey;
                bool armed = key > 0 && key <= 0xFF;
                bool down = armed && (GetAsyncKeyState(key) & 0x8000) != 0;

                if (down && !wasDown)
                {
                    if (Volatile.Read(ref _busy) == 1)
                        App.Log.Info("panic: key pressed while a restore is already running");
                    else
                        _ = RunPanicAsync();
                }

                wasDown = down;
                // Bound hotkey: 40 ms. No key bound: nothing to watch, so idle
                // at a 500 ms poll instead of waking 25 times a second.
                Thread.Sleep(armed ? PollMs : 500);
            }
            catch (Exception ex)
            {
                App.Log.Warn($"panic: hotkey poll failed - {ex.Message}");
                Thread.Sleep(500);
            }
        }
    }

    /// <summary>Run the full restore right now (hotkey or a manual button).</summary>
    public static async Task<string> RunPanicAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0)
            return "A panic restore is already running.";

        try
        {
            App.Log.Warn("panic: R restore everything");

            var s = App.Settings;
            s.SnapTapEnabled = false;
            s.AutoClickerEnabled = false;
            s.KeyMacroEnabled = false;
            s.ItemDesyncEnabled = false;
            s.AimbotEnabled = false;
            s.TriggerbotEnabled = false;
            s.EspEnabled = false;
            s.FovEnabled = false;
            s.FlyEnabled = false;
            s.WalkSpeedEnabled = false;
            s.JumpPowerEnabled = false;
            s.NoclipEnabled = false;
            s.FullbrightEnabled = false;
            s.HitboxExpanderEnabled = false;
            s.InfiniteJumpEnabled = false;
            s.FreezeEnabled = false;
            s.LagSwitchEnabled = false;
            s.CharacterDesyncEnabled = false;
            s.FakeLagEnabled = false;
            s.AutoAfkEnabled = false;
            s.FlagProxyEnabled = false;
            s.ReassertEnabled = false;

            bool saved;
            try
            {
                saved = new SettingsStore().Save(s);
            }
            catch (Exception ex)
            {
                App.Log.Warn($"panic: could not save settings - {ex.Message}");
                saved = false;
            }

            // Stop live input/holders before the settings notification fans out.
            try
            {
                FreezeHost.Unfreeze();
                LagSwitchHost.Cancel();
                CharacterDesyncHost.Release();
                SnapTapService.Apply(s);
                AutoClickerService.Apply(s);
                KeyMacroService.Apply(s);
            }
            catch (Exception ex)
            {
                App.Log.Warn($"panic: stopping input features failed - {ex.Message}");
            }

            // Fans out to CheatHost (hides ESP, worker Teardown restores FOV,
            // walk speed, jump, noclip, fullbright, hitbox, infinite jump),
            // FlagProxyHost (writes the original ClientAppSettings back) and
            // InjectionHost (pushes the paused re-assert setting).
            App.RaiseSettingsChanged(s);

            int restored = 0;
            try
            {
                restored = await InjectionHost.RestoreEverythingAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                App.Log.Error($"panic: flag restore failed - {ex.Message}");
            }

            string summary = restored > 0
                ? $"Panic: restored {restored} flag value(s); all Unfair features off, re-assert paused."
                : "Panic: all Unfair features off, re-assert paused; no flag baselines needed restoring.";
            if (!saved)
                summary += " Settings could not be saved.";

            LastSummary = summary;
            App.Log.Ok(summary);
            Notify(summary);
            return summary;
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
            Changed?.Invoke();
        }
    }

    private static void Notify(string summary)
    {
        try
        {
            var app = Application.Current;
            if (app is null)
                return;
            app.Dispatcher.BeginInvoke(() => ToastHost.Show(summary, ToastKind.Warn));
        }
        catch
        {
            // The log already has the summary; a missing toast must not fail a panic.
        }
    }
}
