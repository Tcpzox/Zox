using System.Runtime.InteropServices;
using Zox.Core.Input;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// A tiny key macro: one hotkey turns it on and off, and a worker thread holds
/// (or spams) one key, or the left/right mouse button, on a fixed cycle.
///
/// WHY A HOOK. RegisterHotKey only reports presses and steals the combination
/// from every other app; a low-level keyboard hook sees press and release,
/// passes the key through, and is the same mechanism the auto clicker and Snap
/// Tap already use.
///
/// WHY ITS OWN PUMP THREAD. An LL hook is delivered through the installing
/// thread's message queue. A thread that does not pump never receives a key,
/// and Windows then kills the hook after LowLevelHooksTimeout. The send loop is
/// a second thread, so a long hold can never delay the key that stops it.
/// </summary>
public sealed class KeyMacroService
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

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;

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
    private struct KEYBDINPUT
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse;
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public INPUTUNION Union;
    }

    // ------------------------------------------------------------- state

    // The hook procedure's address is handed to Win32; a collected delegate
    // would mean Windows jumping into freed memory. Static, cleared last.
    private static HookProc? _hookProc;
    private static KeyMacroService? _active;
    private static Thread? _pump;
    private static uint _pumpThreadId;

    /// <summary>Raised when the macro starts or stops. Fires on either thread.</summary>
    public static event Action? Changed;

    private nint _hook;
    private readonly ClickerState _state = new(holdMode: false);
    private readonly int _hotkey;
    private readonly int _virtualKey;
    private readonly int _sendKey;
    private readonly string _target;
    private readonly bool _spam;
    private readonly bool _walkhop;
    private readonly int _downMs;
    private readonly int _upMs;

    private CancellationTokenSource? _run;
    private Thread? _worker;

    private KeyMacroService(int hotkey, int virtualKey, string target, string mode,
        bool spam, int holdMs, int intervalMs)
    {
        _hotkey = hotkey;
        _virtualKey = virtualKey;
        _target = target;
        _spam = spam;
        _walkhop = KeyMacroModes.IsWalkhop(mode);
        (_downMs, _upMs) = KeyMacro.Phases(spam, holdMs, intervalMs);

        // Walkhop always taps Space; the bound macro key is not used.
        _sendKey = _walkhop ? KeyMacroModes.JumpKey : virtualKey;
    }

    /// <summary>True while a hotkey hook is installed.</summary>
    public static bool IsRunning => _active is not null;

    /// <summary>True between the hotkey turning the macro on and off.</summary>
    public static bool IsActive => _active?._state.IsActive == true;

    /// <summary>The hotkey's name, or "None" when nothing is bound.</summary>
    public static string HotkeyName(int virtualKey) => AutoClicker.KeyName(virtualKey);

    /// <summary>Install the hook when the macro is on, remove it when it is not.</summary>
    public static void Apply(ZoxSettings settings)
    {
        if (settings.KeyMacroEnabled && settings.KeyMacroHotkey > 0)
        {
            Start(settings.KeyMacroHotkey, settings.KeyMacroVirtualKey,
                settings.KeyMacroTarget, settings.KeyMacroMode,
                settings.KeyMacroHoldMs, settings.KeyMacroIntervalMs);
        }
        else
        {
            Stop();
        }
    }

    /// <summary>Install a new hook, replacing any existing one.</summary>
    public static void Start(int hotkey, int virtualKey, string target, string mode,
        int holdMs, int intervalMs)
    {
        Stop();

        if (hotkey is < 1 or > 0xFF || virtualKey is < 1 or > 0xFF)
        {
            App.Log.Warn("macro: the hotkey or the macro key is not a real key — not started");
            return;
        }

        var service = new KeyMacroService(hotkey, virtualKey, target, mode,
            KeyMacroModes.IsSpam(mode), holdMs, intervalMs);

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
                App.Log.Error($"macro: the keyboard hook could not be installed — {ex.Message}");
            }

            ready.Set();

            if (service._hook == nint.Zero)
                return;

            while (GetMessage(out MSG message, nint.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        })
        {
            IsBackground = true,
            Name = "Zox.MacroHook",
        };

        thread.SetApartmentState(ApartmentState.STA);
        _pump = thread;
        thread.Start();

        ready.Wait(3000);
        if (service._hook == nint.Zero)
        {
            App.Log.Warn("macro: Windows refused the keyboard hook — the macro is not active");
            _hookProc = null;
            _pump = null;
            return;
        }

        _active = service;
        App.Log.Info(
            $"macro: on · {AutoClicker.KeyName(hotkey)} · {Describe(target, virtualKey)} · "
            + (service._walkhop ? "walkhop"
                : service._spam ? "spam" : $"hold {service._downMs} ms")
            + $" every {service._downMs + service._upMs} ms");
    }

    /// <summary>Remove the hook and stop any pressing. Safe when idle.</summary>
    public static void Stop()
    {
        var service = _active;
        _active = null;

        if (service is not null)
        {
            service.ReleaseKey();
            service.StopWorker();

            if (service._hook != nint.Zero)
            {
                UnhookWindowsHookEx(service._hook);
                service._hook = nint.Zero;
                App.Log.Info("macro: off");
            }

            Changed?.Invoke();
        }

        var thread = _pump;
        _pump = null;

        if (thread is null)
        {
            _hookProc = null;
            return;
        }

        for (int attempt = 0; attempt < 40 && !thread.Join(25); attempt++)
        {
            if (_pumpThreadId != 0 && _pumpThreadId != GetCurrentThreadId())
                PostThreadMessage(_pumpThreadId, WM_QUIT, 0, 0);
        }

        _pumpThreadId = 0;
        _hookProc = null;
    }

    private static string Describe(string target, int virtualKey) =>
        KeyMacroTargets.IsMouse(target) ? target : AutoClicker.KeyName(virtualKey);

    // ------------------------------------------------------------- hook

    private nint OnKey(int code, nint wParam, nint lParam)
    {
        try
        {
            if (code >= 0)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

                if ((info.Flags & LLKHF_INJECTED) == 0
                    && (int)info.VirtualKey == _hotkey)
                {
                    bool down = wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN;
                    bool up = wParam == WM_KEYUP || wParam == WM_SYSKEYUP;

                    if (down || up)
                    {
                        bool was = _state.IsActive;
                        bool now = down ? _state.OnKeyDown() : _state.OnKeyUp();

                        if (now != was)
                        {
                            if (now)
                                StartWorker();
                            else
                                StopWorker();

                            App.Log.Info(now ? "macro: running" : "macro: idle");
                            Changed?.Invoke();
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            App.Log.Debug($"macro: {ex.Message}");
        }

        return CallNextHookEx(nint.Zero, code, wParam, lParam);
    }

    // ------------------------------------------------------------- worker

    private void StartWorker()
    {
        if (_run is not null)
            return;

        var run = new CancellationTokenSource();
        _run = run;
        var token = run.Token;
        int down = _downMs;
        int up = _upMs;

        bool walkhop = _walkhop;
        int walk = KeyMacroModes.WalkKey;

        _worker = new Thread(() =>
        {
            try
            {
                // Walkhop holds W for the whole run and taps Space on the cycle.
                if (walkhop)
                    PressKey(walk, true);

                while (!token.IsCancellationRequested)
                {
                    Press(true);

                    if (token.WaitHandle.WaitOne(down))
                        break;

                    Press(false);

                    if (token.WaitHandle.WaitOne(up))
                        break;
                }
            }
            catch (Exception ex)
            {
                App.Log.Error($"macro: the send loop stopped — {ex.Message}");
            }
            finally
            {
                // Never leave a key down after the loop ends.
                ReleaseKey();

                if (walkhop)
                    PressKey(walk, false);
            }
        })
        {
            IsBackground = true,
            Name = "Zox.Macro",
        };

        _worker.Start();
    }

    private void StopWorker()
    {
        var run = _run;
        _run = null;
        run?.Cancel();

        var thread = _worker;
        _worker = null;

        if (thread is not null && thread != Thread.CurrentThread)
            thread.Join(500);

        run?.Dispose();

        // The loop's finally does this too; an early return before the thread
        // started still has to guarantee the key is not left down.
        ReleaseKey();
    }

    private void ReleaseKey() => Press(false);

    /// <summary>Down or up for the configured key or mouse button.</summary>
    private void Press(bool down)
    {
        var inputs = new INPUT[1];

        if (KeyMacroTargets.IsMouse(_target))
        {
            inputs[0].Type = INPUT_MOUSE;
            inputs[0].Union.Mouse = new MOUSEINPUT
            {
                Flags = KeyMacroTargets.IsRightMouse(_target)
                    ? (down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP)
                    : (down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP),
            };
        }
        else
        {
            inputs[0].Type = INPUT_KEYBOARD;
            inputs[0].Union.Keyboard = new KEYBDINPUT
            {
                VirtualKey = (ushort)_sendKey,
                Flags = down ? 0u : KEYEVENTF_KEYUP,
            };
        }

        uint sent = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
        if (sent != 1)
            App.Log.Debug("macro: SendInput sent 0 of 1 events");
    }

    /// <summary>Down or up for one keyboard key, used by the walkhop's W.</summary>
    private static void PressKey(int virtualKey, bool down)
    {
        var inputs = new INPUT[1];
        inputs[0].Type = INPUT_KEYBOARD;
        inputs[0].Union.Keyboard = new KEYBDINPUT
        {
            VirtualKey = (ushort)virtualKey,
            Flags = down ? 0u : KEYEVENTF_KEYUP,
        };

        SendInput(1, inputs, Marshal.SizeOf<INPUT>());
    }
}
