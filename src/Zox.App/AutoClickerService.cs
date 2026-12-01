using System.Runtime.InteropServices;
using Zox.Core.Input;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// The auto clicker: a global hotkey turns left clicks on, and a worker thread
/// sends them at a fixed rate until it is turned off again.
///
/// TWO MODES, ONE HOTKEY (see <see cref="ClickerState"/>):
///
///   press to start and stop — one press clicks forever, the next press stops
///   click while held        — clicks only between press and release
///
/// WHY A HOOK AND NOT RegisterHotKey. RegisterHotKey only reports presses, so
/// it cannot implement "while held", and it also STEALS the combination from
/// every other app while Zox runs. A low-level keyboard hook sees press and
/// release, passes the key through untouched, and is the same mechanism Snap Tap
/// already uses — one class of failure instead of two.
///
/// WHY ITS OWN PUMP THREAD. An LL hook is delivered through the installing
/// thread's message queue; a thread that does not pump never receives a key and
/// gets the hook killed by Windows after LowLevelHooksTimeout. The click loop is
/// a separate thread again, so clicking can never stall the input thread that
/// has to notice the key that turns it off.
/// </summary>
public sealed class AutoClickerService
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
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;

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

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint Message;
        public ushort ParamLow;
        public ushort ParamHigh;
    }

    // The union must be as large as its largest member or the array stride is
    // wrong and SendInput reads the event as the wrong shape.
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

    // The hook procedure's address is handed to Win32; a collected delegate
    // would mean Windows jumping into freed memory. Static, cleared last.
    private static HookProc? _hookProc;
    private static AutoClickerService? _active;
    private static Thread? _pump;
    private static uint _pumpThreadId;

    /// <summary>Raised when clicking starts or stops, so an open page can
    /// follow the state the hotkey set. Fires on either thread.</summary>
    public static event Action? Changed;

    private nint _hook;
    private readonly ClickerState _state;
    private readonly int _hotkey;
    private readonly int _intervalMs;
    private readonly int _cps;

    private CancellationTokenSource? _clicks;
    private Thread? _clickThread;

    private AutoClickerService(int hotkey, bool holdMode, int cps)
    {
        _hotkey = hotkey;
        _state = new ClickerState(holdMode);
        _cps = AutoClicker.ClampCps(cps);
        _intervalMs = AutoClicker.IntervalMs(_cps);
    }

    /// <summary>True while a hook is installed.</summary>
    public static bool IsRunning => _active is not null;

    /// <summary>True between the hotkey turning the clicker on and off.</summary>
    public static bool IsClicking => _active?._state.IsActive == true;

    /// <summary>The hotkey's name, or "None" when nothing is bound.</summary>
    public static string HotkeyName(int virtualKey) => AutoClicker.KeyName(virtualKey);

    /// <summary>
    /// Install the hook when the clicker is on, remove it when it is not. Safe
    /// to call on every save and at every start-up — start-up matters, because
    /// a hook does not outlive the process that installed it.
    /// </summary>
    public static void Apply(ZoxSettings settings)
    {
        if (settings.AutoClickerEnabled && settings.AutoClickerHotkey > 0)
        {
            Start(settings.AutoClickerHotkey,
                AutoClickerModes.IsHold(settings.AutoClickerMode),
                settings.AutoClickerCps);
        }
        else
        {
            Stop();
        }
    }

    /// <summary>Install a new hook, replacing any existing one.</summary>
    public static void Start(int hotkey, bool holdMode, int cps)
    {
        Stop();

        var service = new AutoClickerService(hotkey, holdMode, cps);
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
                App.Log.Error($"clicker: the keyboard hook could not be installed — {ex.Message}");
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
            Name = "Zox.ClickerHook",
        };

        thread.SetApartmentState(ApartmentState.STA);
        _pump = thread;
        thread.Start();

        ready.Wait(3000);
        if (service._hook == nint.Zero)
        {
            App.Log.Warn("clicker: Windows refused the keyboard hook — the auto clicker is not active");
            _hookProc = null;
            _pump = null;
            return;
        }

        _active = service;
        App.Log.Info(
            $"clicker: on · {AutoClicker.KeyName(hotkey)} · {service._cps} cps · "
            + (holdMode ? "while held" : "press to start and stop"));
    }

    /// <summary>Remove the hook and stop any clicking. Safe when idle.</summary>
    public static void Stop()
    {
        var service = _active;
        _active = null;

        if (service is not null)
        {
            // Clicks must stop even if the hook was already gone.
            service.StopClicking();

            if (service._hook != nint.Zero)
            {
                UnhookWindowsHookEx(service._hook);
                service._hook = nint.Zero;
                App.Log.Info("clicker: off");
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

        // Ask the pump to end. PostThreadMessage cannot report whether the
        // queue exists yet, so poll rather than guess.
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

                // Our own SendInput events come back through this hook. Only
                // real key presses may flip the clicker, or any synthetic key
                // would drive it too.
                if ((info.Flags & LLKHF_INJECTED) == 0
                    && (int)info.VirtualKey == _hotkey)
                {
                    bool down = wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN;
                    bool up = wParam == WM_KEYUP || wParam == WM_SYSKEYUP;

                    if (down || up)
                    {
                        bool was = _state.IsActive;
                        bool now = down ? _state.OnKeyDown() : _state.OnKeyUp();

                        // Only act on a real change: auto-repeat while the key
                        // is held arrives as a stream of presses.
                        if (now != was)
                        {
                            if (now)
                                StartClicking();
                            else
                                StopClicking();

                            App.Log.Info(now
                                ? $"clicker: clicking · {_cps} cps"
                                : "clicker: idle");
                            Changed?.Invoke();
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // A hook that throws takes the input thread with it.
            App.Log.Debug($"clicker: {ex.Message}");
        }

        // Never swallow the hotkey: it is the user's key, and other apps may
        // have their own meaning for it.
        return CallNextHookEx(nint.Zero, code, wParam, lParam);
    }

    // ------------------------------------------------------------- clicking

    private void StartClicking()
    {
        if (_clicks is not null)
            return;

        var clicks = new CancellationTokenSource();
        _clicks = clicks;
        var token = clicks.Token;
        int interval = _intervalMs;

        _clickThread = new Thread(() =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    Click();

                    // WaitOne, not Thread.Sleep: stopping must not wait out a
                    // full interval, and 20 cps means an interval of 50 ms.
                    if (token.WaitHandle.WaitOne(interval))
                        return;
                }
            }
            catch (Exception ex)
            {
                App.Log.Error($"clicker: the click loop stopped — {ex.Message}");
            }
        })
        {
            IsBackground = true,
            Name = "Zox.Clicker",
        };

        _clickThread.Start();
    }

    private void StopClicking()
    {
        var clicks = _clicks;
        _clicks = null;

        clicks?.Cancel();

        var thread = _clickThread;
        _clickThread = null;

        if (thread is not null && thread != Thread.CurrentThread)
            thread.Join(500);

        clicks?.Dispose();
    }

    /// <summary>
    /// One left click at the cursor. SendInput, not mouse_event: it is the
    /// supported call, and the events are tagged so this hook can tell them
    /// apart from real input.
    /// </summary>
    private static void Click()
    {
        var inputs = new INPUT[2];

        inputs[0].Type = INPUT_MOUSE;
        inputs[0].Union.Mouse = new MOUSEINPUT { Flags = MOUSEEVENTF_LEFTDOWN };

        inputs[1].Type = INPUT_MOUSE;
        inputs[1].Union.Mouse = new MOUSEINPUT { Flags = MOUSEEVENTF_LEFTUP };

        uint sent = SendInput(2, inputs, Marshal.SizeOf<INPUT>());
        if (sent != 2)
            App.Log.Debug($"clicker: SendInput sent {sent} of 2 mouse events");
    }
}
