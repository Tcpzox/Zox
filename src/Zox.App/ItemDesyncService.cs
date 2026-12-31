using System.Runtime.InteropServices;
using Zox.Core.Input;

namespace Zox.App;

/// <summary>
/// Item desync: while its hotkey is held with Roblox in front, tap the chosen
/// hotbar slot key twice on every pass. The rapid equip/release makes the game
/// throttle the item state, so the client and server disagree about the held
/// item. Ported from Spencer Macro Utilities' Item Desync macro - send slot
/// key down/up twice per pass while the hotkey is held, nothing else.
///
/// WHY ITS OWN POLL THREAD. This is a pure input feature like the key macro;
/// it must work with every memory feature off, and it only sends while Roblox
/// is the foreground window so a stray F5 in a browser or another game cannot
/// press number keys there. Settings are read live, so the page switch arms it
/// without a restart and the panic key stops it on the next pass.
///
/// A tap is a batched SendInput of four keyboard events (down, up, down, up),
/// so the key cannot be left down if the loop stops between events.
/// </summary>
public static class ItemDesyncService
{
    /// <summary>
    /// Pass interval while swapping. Spencer's runtime passes every 2 ms; 5 ms
    /// is already faster than the client's input sampling while leaving the
    /// core idle between presses.
    /// </summary>
    private const int ActivePollMs = 5;
    private const int ArmedPollMs = 15;
    private const int IdlePollMs = 250;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int X;
        public int Y;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint Message;
        public ushort ParamLow;
        public ushort ParamHigh;
    }

    // The union must be as large as its largest member or the array stride is
    // wrong and SendInput reads each event as the wrong shape.
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse;
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
        [FieldOffset(0)] public HARDWAREINPUT Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public INPUTUNION Union;
    }

    private static Thread? _thread;
    private static volatile bool _stop;
    private static volatile bool _active;

    /// <summary>Raised when swapping starts or stops (background thread).</summary>
    public static event Action? Changed;

    /// <summary>True while the poll thread exists.</summary>
    public static bool IsRunning => _thread is not null;

    /// <summary>True while the hotkey is held with Roblox in front and keys are going out.</summary>
    public static bool IsActive => _active;

    /// <summary>The caption the Unfair page shows. The ONE source of its wording.</summary>
    public static string Describe()
    {
        var settings = App.Settings;

        if (!settings.ItemDesyncEnabled)
            return "Off.";

        if (settings.ItemDesyncHotkey is < 1 or > 0xFF)
            return "Armed, but no hotkey is bound - nothing will fire.";

        string key = AutoClicker.KeyName(settings.ItemDesyncHotkey);
        int slot = ItemDesync.ClampSlot(settings.ItemDesyncSlot);

        return _active
            ? $"Swapping slot {slot} - keep {key} held while Roblox is focused."
            : $"Armed - hold {key} while Roblox is focused to swap hotbar slot {slot}.";
    }

    /// <summary>Start the poll thread. Safe to call twice.</summary>
    public static void Start()
    {
        if (_thread is not null)
            return;

        _stop = false;
        _active = false;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "Zox.ItemDesync",
            Priority = ThreadPriority.BelowNormal,
        };
        _thread.Start();
        App.Log.Info("itemdesync: hotkey poller started");
    }

    /// <summary>Stop polling. Used on app exit.</summary>
    public static void Stop()
    {
        _stop = true;
        var thread = _thread;
        _thread = null;

        if (thread is not null && thread != Thread.CurrentThread)
            thread.Join(500);

        if (_active)
        {
            _active = false;
            Changed?.Invoke();
        }
    }

    private static void Loop()
    {
        bool wasActive = false;
        bool sendFailureLogged = false;

        while (!_stop)
        {
            try
            {
                var settings = App.Settings;
                int hotkey = settings.ItemDesyncHotkey;
                bool armed = settings.ItemDesyncEnabled && hotkey is >= 1 and <= 0xFF;
                bool down = armed && (GetAsyncKeyState(hotkey) & 0x8000) != 0;

                // Only act while Roblox owns the foreground: the slot taps are
                // real keyboard input and would otherwise land somewhere else.
                bool active = down && RobloxWindow.IsForeground;

                if (active)
                {
                    bool sent = SendSlotTaps(ItemDesync.SlotKey(settings.ItemDesyncSlot));
                    if (!sent && !sendFailureLogged)
                    {
                        sendFailureLogged = true;
                        App.Log.Warn("itemdesync: SendInput did not accept the slot taps");
                    }
                }
                else
                {
                    sendFailureLogged = false;
                }

                if (active != wasActive)
                {
                    wasActive = active;
                    _active = active;
                    App.Log.Info(active
                        ? $"itemdesync: swapping slot {ItemDesync.ClampSlot(settings.ItemDesyncSlot)} while {AutoClicker.KeyName(hotkey)} is held"
                        : "itemdesync: idle");
                    Changed?.Invoke();
                }

                Thread.Sleep(active ? ActivePollMs : armed ? ArmedPollMs : IdlePollMs);
            }
            catch (Exception ex)
            {
                App.Log.Warn($"itemdesync: poll failed - {ex.Message}");
                Thread.Sleep(250);
            }
        }

        if (wasActive)
        {
            _active = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Send slot down/up twice in one call. Never leaves the key held.</summary>
    private static bool SendSlotTaps(int virtualKey)
    {
        var inputs = new INPUT[4];
        for (int index = 0; index < inputs.Length; index++)
        {
            inputs[index].Type = INPUT_KEYBOARD;
            inputs[index].Union.Keyboard = new KEYBDINPUT
            {
                VirtualKey = (ushort)virtualKey,
                Flags = (index & 1) == 0 ? 0u : KEYEVENTF_KEYUP,
            };
        }

        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        return sent == inputs.Length;
    }
}
