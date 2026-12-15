using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Zox.App.Windows;

namespace Zox.App;

/// <summary>
/// The mini tray icon: one notification-area icon for the running process.
///
/// It exists for two reasons. It is a way back to Zox after the hub hides
/// itself (auto close after a launch), and it is the only visible surface left
/// when mini mode is closed. The menu is deliberately small: open, community,
/// mini mode, exit.
///
/// WHY NOT System.Windows.Forms.NotifyIcon. It was the obvious choice — a tray
/// icon and a context menu, already implemented — and it cost the process about
/// 80 MB the moment it loaded: measured, working set went 176 MB -> 258 MB as
/// the icon appeared. Its first use in a process also took 4.1 seconds (building
/// a ContextMenuStrip), which froze the UI thread on startup. So the notification
/// area is called directly here: Shell_NotifyIcon, a hidden message window for
/// the clicks, and a WPF ContextMenu for the menu. Same three actions, no
/// WinForms, a few hundred KB instead of 80 MB, and no startup freeze.
/// </summary>
public static class TrayIcon
{
    /// <summary>Callback message the shell sends to the message window.</summary>
    private const int WmTrayIcon = 0x8000 + 1;

    private const int WmLeftButtonUp = 0x0202;
    private const int WmRightButtonUp = 0x0205;

    private const int NimAdd = 0x0;
    private const int NimDelete = 0x2;

    private const int NifMessage = 0x1;
    private const int NifIcon = 0x2;
    private const int NifTip = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Window;
        public int Id;
        public int Flags;
        public int CallbackMessage;
        public IntPtr Icon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;

        public int State;
        public int StateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;

        public int TimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string InfoTitle;

        public int InfoFlags;
        public Guid ItemGuid;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    private static HwndSource? _source;
    private static Icon? _ownedIcon;
    private static ContextMenu? _menu;
    private static bool _added;

    /// <summary>True while the icon is in the notification area.</summary>
    public static bool IsShown => _added;

    /// <summary>Create the icon if it is not already there. Safe to call twice.</summary>
    public static void Start()
    {
        if (_source is not null)
            return;

        try
        {
            var watch = Stopwatch.StartNew();

            // A hidden window to receive the shell's callback messages. The WPF
            // dispatcher already pumps, so this needs no thread of its own.
            //
            // NOT VISIBLE and a tool window, deliberately: HwndSource's default
            // style is WS_VISIBLE, and a visible top-level window with a title
            // became this PROCESS'S "main window". Measured: Windows reported
            // MainWindowTitle 'ZoxTrayWindow' instead of 'Zox', so anything that
            // looks for the app's window (Task Manager, window automation, our
            // own memory probe) found this empty one.
            _source = new HwndSource(new HwndSourceParameters("ZoxTrayWindow")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,                                  // not visible
                ExtendedWindowStyle = 0x00000080,                  // WS_EX_TOOLWINDOW
            });
            _source.AddHook(WndProc);

            _ownedIcon = LoadIcon();

            var data = NewData();
            if (!Shell_NotifyIcon(NimAdd, ref data))
            {
                throw new InvalidOperationException(
                    $"the shell refused the icon (win32 {Marshal.GetLastWin32Error()})");
            }

            _added = true;
            App.Log.Info($"tray: icon shown ({watch.ElapsedMilliseconds} ms)");
        }
        catch (Exception ex)
        {
            // A tray icon is a convenience; it must never take startup down.
            App.Log.Warn($"tray: could not create the icon — {ex.Message}");
            Stop();
        }
    }

    /// <summary>Remove the icon. Safe to call twice.</summary>
    public static void Stop()
    {
        try
        {
            if (_added)
            {
                var data = NewData();
                Shell_NotifyIcon(NimDelete, ref data);
                _added = false;
                App.Log.Info("tray: icon removed");
            }
        }
        catch (Exception ex)
        {
            App.Log.Debug($"tray: icon removal — {ex.Message}");
        }

        _menu = null;

        try
        {
            if (_ownedIcon is not null)
            {
                IntPtr handle = _ownedIcon.Handle;
                _ownedIcon.Dispose();
                _ownedIcon = null;
                DestroyIcon(handle);
            }
        }
        catch (Exception ex)
        {
            App.Log.Debug($"tray: icon dispose — {ex.Message}");
        }

        try
        {
            if (_source is not null)
            {
                _source.RemoveHook(WndProc);
                _source.Dispose();
                _source = null;
            }
        }
        catch (Exception ex)
        {
            App.Log.Debug($"tray: window dispose — {ex.Message}");
        }
    }

    private static NotifyIconData NewData() => new()
    {
        Size = Marshal.SizeOf<NotifyIconData>(),
        Window = _source?.Handle ?? IntPtr.Zero,
        Id = 1,
        Flags = NifMessage | NifIcon | NifTip,
        CallbackMessage = WmTrayIcon,
        Icon = _ownedIcon?.Handle ?? IntPtr.Zero,
        Tip = "Zox",
        Info = "",
        InfoTitle = "",
    };

    // ------------------------------------------------------------- messages

    private static IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam,
        ref bool handled)
    {
        if (message != WmTrayIcon)
            return IntPtr.Zero;

        int mouse = (int)(lParam.ToInt64() & 0xFFFF);

        switch (mouse)
        {
            case WmLeftButtonUp:
                // Left click opens, the same gesture the old double-click used:
                // one click is what people try first on a tray icon.
                ShowMainWindow();
                handled = true;
                break;

            case WmRightButtonUp:
                ShowMenu();
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    /// <summary>Show the three-entry menu at the cursor.</summary>
    private static void ShowMenu()
    {
        try
        {
            _menu ??= BuildMenu();
            _menu.Placement = PlacementMode.MousePoint;
            _menu.IsOpen = true;
        }
        catch (Exception ex)
        {
            App.Log.Error($"tray: could not open the menu — {ex.Message}");
        }
    }

    private static ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();

        var open = new MenuItem { Header = "Open Zox" };
        open.Click += (_, _) => ShowMainWindow();
        menu.Items.Add(open);

        var community = new MenuItem { Header = "Community" };
        community.Click += (_, _) => ShowPage("Community");
        menu.Items.Add(community);

        var mini = new MenuItem { Header = "Mini mode" };
        mini.Click += (_, _) => HandOffToMini();
        menu.Items.Add(mini);

        menu.Items.Add(new Separator());

        var exit = new MenuItem { Header = "Exit Zox" };
        exit.Click += (_, _) => App.ExitApp();
        menu.Items.Add(exit);

        return menu;
    }

    /// <summary>
    /// The app's own icon, from the copy embedded in this assembly, else the
    /// .ico shipped beside the exe, else the stock application icon.
    ///
    /// It never reads the icon out of the running exe: that call on an
    /// obfuscated 8 MB binary is slow and only ever a fallback.
    /// </summary>
    private static Icon LoadIcon()
    {
        try
        {
            var stream = Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/Branding/zox.ico"));
            if (stream is not null)
            {
                using var reader = stream.Stream;
                return new Icon(reader);
            }
        }
        catch (Exception ex)
        {
            App.Log.Debug($"tray: embedded icon — {ex.Message}");
        }

        try
        {
            string beside = Path.Combine(
                AppContext.BaseDirectory, "Assets", "Branding", "zox.ico");
            if (File.Exists(beside))
                return new Icon(beside);
        }
        catch (Exception ex)
        {
            App.Log.Debug($"tray: icon file — {ex.Message}");
        }

        return SystemIcons.Application;
    }

    // ------------------------------------------------------------- actions

    /// <summary>Bring back the first real Zox window, or open the hub again.</summary>
    public static void ShowMainWindow()
    {
        try
        {
            var app = Application.Current;
            if (app is null)
                return;

            foreach (Window window in app.Windows)
            {
                if (window is EspOverlayWindow || window is CompactWindow)
                    continue;

                if (!window.IsVisible)
                    window.Show();

                window.WindowState = WindowState.Normal;
                window.Activate();

                // A visible window means foreground work: undo background
                // mode's Idle priority, or every click waits.
                BackgroundMode.Leave();
                return;
            }

            var hub = new LauncherWindow();
            hub.Show();
            hub.Activate();
            BackgroundMode.Leave();
        }
        catch (Exception ex)
        {
            App.Log.Error($"tray: could not open a window — {ex.Message}");
        }
    }

    /// <summary>
    /// Open the manager on one page from the tray. Shows the manager before it
    /// closes the hub, so the swap cannot leave the process window-less.
    /// </summary>
    public static void ShowPage(string tag)
    {
        try
        {
            var app = Application.Current;
            if (app is null)
                return;

            MainWindow manager = MainWindow.Instance ?? new MainWindow();
            manager.ShowPage(tag);

            foreach (Window window in app.Windows.Cast<Window>().ToArray())
            {
                if (window is LauncherWindow && !ReferenceEquals(window, manager))
                    window.Close();
            }

            BackgroundMode.Leave();
        }
        catch (Exception ex)
        {
            App.Log.Error($"tray: could not open the manager on {tag} — {ex.Message}");
        }
    }

    /// <summary>Hand the screen to the compact background window.</summary>
    public static void HandOffToMini()
    {
        try
        {
            var app = Application.Current;
            if (app is null)
                return;

            var compact = new CompactWindow();
            compact.Show();

            foreach (Window window in app.Windows.Cast<Window>().ToArray())
            {
                if (window is EspOverlayWindow || ReferenceEquals(window, compact))
                    continue;

                window.Close();
            }
        }
        catch (Exception ex)
        {
            App.Log.Error($"tray: mini mode failed — {ex.Message}");
        }
    }

    /// <summary>
    /// Hide every Zox window without closing one, so the process, its hooks and
    /// the auto-inject watcher keep running. Reopen from the tray icon.
    /// </summary>
    public static void HideWindows()
    {
        try
        {
            var app = Application.Current;
            if (app is null)
                return;

            bool any = false;
            foreach (Window window in app.Windows)
            {
                if (window is EspOverlayWindow)
                    continue;

                if (window.IsVisible)
                {
                    window.Hide();
                    any = true;
                }
            }

            App.Log.Info(any
                ? "tray: windows hidden — open Zox from the tray icon"
                : "tray: nothing was visible to hide");

            if (!any)
                return;

            // Hidden to the tray is background use, exactly like mini mode: the
            // same priority / EcoQoS / memory priority / trim, not just a trim.
            // This window-less state was the one that sat at 90 MB.
            //
            // The decoded artwork goes too. It is the largest single thing the
            // process holds (a 4K frame is ~33 MB) and neither the tray nor a
            // hidden window draws a pixel of it. The hub and the manager reload
            // it when they load again (Skin.Load in their own OnLoaded/ctor).
            Skin.Release();
            BackgroundMode.Enter("tray");
        }
        catch (Exception ex)
        {
            App.Log.Error($"tray: could not hide the windows — {ex.Message}");
        }
    }
}
