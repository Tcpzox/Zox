using System.Runtime.InteropServices;
using Zox.Core.Input;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// Snap Tap: holding two opposite movement keys does something useful instead
/// of cancelling out.
///
/// WHAT IT DOES — the behaviour of cafali/SnapKey, which is the tool the owner
/// actually uses:
///
///   hold A, press D   ->  A is released for you, so the game turns on a dime
///   release D         ->  A is pressed again, because you are still holding it
///
/// The rule itself lives in <see cref="SnapTapPolicy"/> in Zox.Core, where it
/// is unit-tested. This type is only the Win32 around it: a low-level keyboard
/// hook to watch real presses, and SendInput to tell the game about the key it
/// cannot see change.
///
/// WHY THE OLD ONE DID NOTHING. Three separate reasons, all of them real:
///
///  1. It called its own rule with <c>alreadyHeld: false</c> on every event,
///     so the branch that suppresses a key was unreachable — the answer was
///     always "pass it through".
///  2. It never handled WM_KEYUP, so the held-key set it filled could only
///     grow, and it was never consulted anyway.
///  3. It never SENT anything. Cancelling a held key needs a synthetic key-up;
///     filtering events alone cannot undo a key the game already has.
///
/// WHY A DEDICATED THREAD. SetWindowsHookEx(WH_KEYBOARD_LL) installs the hook
/// on the CALLING thread and delivers events through its message queue. A
/// thread that does not pump messages never sees a key, and the queue it is
/// stalling belongs to the system — Windows silently drops the hook after
/// LowLevelHooksTimeout. Installing from the UI thread happened to work; it
/// also meant the hook died with whichever window installed it. A thread whose
/// only job is to pump cannot have that problem.
/// </summary>
public sealed class SnapTapService
{
    private delegate nint HookProc(int code, nint wParam, nint lParam);

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint WM_QUIT = 0x0012;

    /// <summary>Set on synthetic events — the ones this hook generates.</summary>
    private const uint LLKHF_INJECTED = 0x10;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MAPVK_VK_TO_VSC = 0;

    // ------------------------------------------------------------- native

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(
        int idHook, HookProc lpfn, nint hMod, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int code, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(
        uint threadId, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessage(out MSG message, nint window, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DispatchMessage(ref MSG message);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScan(char character);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint Window;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int PointX;
        public int PointY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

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

    // SendInput reads one INPUT and indexes the union by the type tag, so the
    // union has to be as large as its largest member or the array stride is
    // wrong and the event lands in the wrong shape.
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

    // ------------------------------------------------------------- state

    // The hook procedure's address is handed to Win32, so a collected delegate
    // means Windows jumps into freed memory. Static, and only cleared after
    // the hook is off.
    private static HookProc? _hookProc;
    private static SnapTapService? _active;
    private static Thread? _pump;
    private static uint _pumpThreadId;

    private nint _hook = nint.Zero;
    private readonly SnapTapPolicy _policy;

    public SnapTapService(string groups, bool lastKeyWins)
    {
        _policy = new SnapTapPolicy(MapKeys(groups), lastKeyWins);
    }

    /// <summary>True when at least one usable group was configured. A hook
    /// with no groups would do nothing, which is not worth installing.</summary>
    public bool IsUsable => _policy.IsUsable;

    /// <summary>True while a hook is installed.</summary>
    public static bool IsRunning => _active is not null;

    /// <summary>
    /// Install the hook if Snap Tap is switched on, remove it if not. Safe to
    /// call as often as you like — the Settings toggle and start-up both do.
    /// </summary>
    public static void Apply(ZoxSettings settings)
    {
        if (settings.SnapTapEnabled)
        {
            Start(settings.SnapTapKeyGroups,
                SnapTapPriorityMode.IsLastKeyWins(settings.SnapTapPriority));
        }
        else
        {
            Stop();
        }
    }

    /// <summary>Install a new hook, replacing any existing one.</summary>
    public static void Start(string groups, bool lastKeyWins)
    {
        Stop();

        var service = new SnapTapService(groups, lastKeyWins);
        if (!service.IsUsable)
        {
            // Say it rather than installing a hook that cannot fire: an
            // unparseable key list used to look exactly like a working one.
            App.Log.Warn($"snaptap: no usable key groups in \"{groups}\" — nothing installed");
            return;
        }

        var ready = new ManualResetEventSlim(false);
        _hookProc = service.OnKey;

        var thread = new Thread(() =>
        {
            try
            {
                _pumpThreadId = GetCurrentThreadId();
                service._hook = SetWindowsHookEx(
                    WH_KEYBOARD_LL, _hookProc, GetModuleHandle(null), 0);
            }
            catch (Exception ex)
            {
                App.Log.Error($"snaptap: the keyboard hook could not be installed — {ex.Message}");
            }

            ready.Set();

            if (service._hook == nint.Zero)
                return;

            // A low-level hook is delivered through THIS thread's queue. No
            // pump, no keys.
            while (GetMessage(out MSG message, nint.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        })
        {
            IsBackground = true,
            Name = "Zox.SnapTap",
        };

        thread.SetApartmentState(ApartmentState.STA);
        _pump = thread;
        thread.Start();

        // Report only what is true. "snaptap: on" used to be logged even when
        // SetWindowsHookEx had failed.
        ready.Wait(3000);
        if (service._hook == nint.Zero)
        {
            App.Log.Warn("snaptap: Windows refused the keyboard hook — Snap Tap is not active");
            _hookProc = null;
            _pump = null;
            return;
        }

        _active = service;
        App.Log.Info(
            $"snaptap: on · {SnapTapGroups.Format(SnapTapGroups.Parse(groups))}");
    }

    /// <summary>Remove the hook. Safe when none is installed.</summary>
    public static void Stop()
    {
        var service = _active;
        _active = null;

        if (service is not null && service._hook != nint.Zero)
        {
            UnhookWindowsHookEx(service._hook);
            service._hook = nint.Zero;
            App.Log.Info("snaptap: off");
        }

        var thread = _pump;
        _pump = null;

        if (thread is null)
        {
            _hookProc = null;
            return;
        }

        // Ask the pump to end. PostThreadMessage needs the target queue to
        // exist and offers no way to ask whether it does, so poll rather than
        // guess: the first post after the queue appears is the one that lands.
        for (int attempt = 0; attempt < 40 && !thread.Join(25); attempt++)
        {
            if (_pumpThreadId != 0 && _pumpThreadId != GetCurrentThreadId())
                PostThreadMessage(_pumpThreadId, WM_QUIT, 0, 0);
        }

        _pumpThreadId = 0;
        _hookProc = null;      // only drop the delegate after unhooking
    }

    // ------------------------------------------------------------- hook

    private nint OnKey(int code, nint wParam, nint lParam)
    {
        try
        {
            if (code >= 0)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

                // Our own SendInput events come back through this hook. Acting
                // on them would fight the event just generated — the released
                // key would release itself again, forever.
                // == and not `is`: wParam is a native int, and the message
                // ids are plain ints.
                if ((info.Flags & LLKHF_INJECTED) == 0
                    && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN
                        || wParam == WM_KEYUP || wParam == WM_SYSKEYUP))
                {
                    bool down = wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN;
                    int key = (int)info.VirtualKey;

                    var actions = down ? _policy.KeyDown(key) : _policy.KeyUp(key);

                    bool swallow = false;
                    foreach (var action in actions)
                    {
                        switch (action.Kind)
                        {
                            case SnapTapActionKind.Swallow:
                                swallow = true;
                                break;
                            case SnapTapActionKind.Release:
                                SendKey(action.VirtualKey, up: true);
                                break;
                            case SnapTapActionKind.Press:
                                SendKey(action.VirtualKey, up: false);
                                break;
                        }
                    }

                    if (swallow)
                        return 1;      // non-zero swallows the key
                }
            }
        }
        catch (Exception ex)
        {
            // A hook that throws takes the whole input thread with it.
            // Swallow the error and let the key through.
            App.Log.Debug($"snaptap: {ex.Message}");
        }

        // CallNextHookEx with a null handle continues the chain.
        return CallNextHookEx(nint.Zero, code, wParam, lParam);
    }

    /// <summary>
    /// Tell Windows about a key change the user's finger did not make.
    ///
    /// SendInput, not keybd_event: it is the supported call, and the part that
    /// matters for games is that the scan code travels with it — raw-input
    /// readers look at the scan code. This is exactly how an external tool can
    /// do this at all.
    /// </summary>
    private static void SendKey(int virtualKey, bool up)
    {
        var input = new INPUT
        {
            Type = INPUT_KEYBOARD,
            Union = new INPUTUNION
            {
                Keyboard = new KEYBDINPUT
                {
                    VirtualKey = (ushort)virtualKey,
                    ScanCode = (ushort)MapVirtualKey((uint)virtualKey, MAPVK_VK_TO_VSC),
                    Flags = up ? KEYEVENTF_KEYUP : 0,
                    Time = 0,
                    ExtraInfo = 0,
                },
            },
        };

        uint sent = SendInput(1, [input], Marshal.SizeOf<INPUT>());
        if (sent != 1)
            App.Log.Debug($"snaptap: SendInput sent {sent} of 1 event for key {virtualKey}");
    }

    // ------------------------------------------------------------- mapping

    /// <summary>
    /// The settings text ("A D, W S") as virtual-key codes.
    ///
    /// Keys are written as CHARACTERS, so they are translated with the active
    /// keyboard layout instead of assuming US positions: someone on AZERTY
    /// types "Q D / Z S" and gets the keys they actually press. A character
    /// this layout cannot reach is dropped, loudly, instead of being bound to
    /// whatever ASCII happened to match.
    /// </summary>
    private static List<int[]> MapKeys(string groups)
    {
        var mapped = new List<int[]>();

        foreach (var group in SnapTapGroups.Parse(groups))
        {
            var keys = new List<int>();

            foreach (string name in group)
            {
                char character = name[0];
                short scan = VkKeyScan(character);

                if (scan == -1)
                {
                    App.Log.Warn(
                        $"snaptap: '{character}' has no key on this keyboard layout — ignored");
                    continue;
                }

                int virtualKey = scan & 0xFF;
                if (!keys.Contains(virtualKey))
                    keys.Add(virtualKey);
            }

            if (keys.Count >= 2)
                mapped.Add([.. keys]);
        }

        return mapped;
    }
}
