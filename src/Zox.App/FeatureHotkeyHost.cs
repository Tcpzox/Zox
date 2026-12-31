using System.Runtime.InteropServices;
using Zox.Core.Input;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// Optional per-feature toggle hotkeys: pressing a bound key while Roblox is
/// focused flips that feature's own switch, saves settings and fans out the
/// change so every host and page follows immediately.
///
/// Polls on its own low-priority thread because it has to work with every
/// memory feature off (turning one ON is the point). When no optional key is
/// bound the loop parks at 500 ms; with at least one bound it polls at 25 ms.
/// Hold-to-toggle is rising-edge only, so Windows key repeat cannot flip twice.
/// </summary>
public static class FeatureHotkeyHost
{
    private const int PollMs = 25;
    private const int IdlePollMs = 500;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    private static Thread? _thread;
    private static volatile bool _running;
    private static readonly Dictionary<string, bool> Held = new(StringComparer.Ordinal);

    public static void Start()
    {
        if (_thread is not null)
            return;

        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "Zox.FeatureHotkeys",
            Priority = ThreadPriority.BelowNormal,
        };
        _thread.Start();
    }

    public static void Stop()
    {
        _running = false;
        _thread = null;
        Held.Clear();
    }

    private static void Loop()
    {
        while (_running)
        {
            bool anyBound = false;
            try
            {
                bool foreground = RobloxWindow.IsForeground;
                foreach (var entry in HotkeyCatalog.Switches)
                {
                    int key = entry.Get(App.Settings);
                    bool bound = key is >= 1 and <= 0xFF;
                    if (bound)
                        anyBound = true;

                    bool down = bound && (GetAsyncKeyState(key) & 0x8000) != 0;
                    bool was = Held.TryGetValue(entry.Id, out bool previous) && previous;
                    Held[entry.Id] = down;

                    if (!down || was || !foreground)
                        continue;

                    var settings = App.Settings;
                    entry.Toggle?.Invoke(settings);
                    bool saved = new SettingsStore().Save(settings);
                    App.RaiseSettingsChanged(settings);
                    App.Log.Info($"hotkey: {AutoClicker.KeyName(key)} -> {entry.Label} toggled" +
                                 (saved ? "" : " (settings.json could not be written)"));
                }
            }
            catch (Exception ex)
            {
                App.Log.Warn($"hotkey: poll failed - {ex.Message}");
                Thread.Sleep(500);
                continue;
            }

            Thread.Sleep(anyBound ? PollMs : IdlePollMs);
        }
    }
}
