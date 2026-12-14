using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Wpf.Ui.Controls;

namespace Zox.App.Windows;

/// <summary>
/// The compact background window (wave 3): after a launch, the manager shell
/// hands off to this instead of staying open. The user asked for a small,
/// light screen with the Zox wordmark, the words "leave this window in
/// background for management", and a Settings button — because on a low-end
/// machine the manager's grid, navigation and skin are weight the game feels.
///
/// Lightness is measured here, not asserted: no NavigationView, no DataGrid,
/// no skin Image, no Mica backdrop, no animated entrance. The management
/// itself — watcher, auto-inject, sweeper, priority — never lived in a
/// window, so it is untouched by the swap.
///
/// Closing this window exits the app (OnLastWindowClose), which is the honest
/// thing for the LAST window to do; the hint says "leave this window open"
/// for the same reason.
///
/// RAM/CPU optimizations:
/// - No event subscriptions until layout is complete
/// - Aggressive WorkingSet.Trim at idle + periodic timer
/// - No layout transform, no visual brush, no effects
/// - Minimal visual tree (no skin, no grid, no nav)
/// </summary>
public partial class CompactWindow : FluentWindow
{
    private DispatcherTimer? _trimTimer;

    public CompactWindow()
    {
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Round all four corners like the hub and the manager.
        DwmCorner.SetRound(new WindowInteropHelper(this).Handle);

        // Mini mode is the background window: it must never compete with the
        // game, so the whole process drops to idle priority and into Windows'
        // Efficiency mode (EcoQoS) here, and comes back up when the manager
        // takes over again.
        EnterBackgroundMode();

        // Every path into mini mode lands here, so the decoded skin is dropped
        // in one place. In image mode that whole-frame bitmap is the single
        // largest thing the process can be holding, and this window draws none
        // of it. Reopening the manager reloads it (Skin.Load).
        Skin.Release();

        // The manager's own close path is ours now (see MainWindow) — the
        // library's TitleBar closes an internally-captured window, which goes
        // stale across the hub -> manager -> compact handoff chain.
        Bar.CloseClicked += (_, _) => Close();

        // Subscribe to status changes AFTER initial status read, to avoid
        // an extra marshal on load.
        UpdateStatus();
        InjectionHost.RobloxStatusChanged += OnRobloxStatusChanged;

        // Aggressive initial trim at ApplicationIdle priority (below render/input).
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            WorkingSet.Trim);
        // Periodic trim timer - every 15s at background priority, and only
        // while the window is actually on screen. Measure first: the trim is
        // not cosmetic, it takes the working set from tens of MB to ~1 MB, and
        // an idle window is the one place a blocking collect costs nothing.
        // (NavProbe --compact-live prints both numbers.)
        // Only while this window is the ONLY window. The trim below stops the
        // process' whole working set out of the manager's hands; running it
        // every 15s with the manager open made it page its own UI back in over
        // and over, which is a periodic freeze the user feels as lag.
        _trimTimer = new DispatcherTimer(
            TimeSpan.FromSeconds(15),
            DispatcherPriority.Background,
            (_, _) =>
            {
                if (IsVisible && _inBackground)
                    WorkingSet.Trim();
            },
            Dispatcher.CurrentDispatcher);
        _trimTimer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        InjectionHost.RobloxStatusChanged -= OnRobloxStatusChanged;
        _trimTimer?.Stop();
        _trimTimer = null;
        LeaveBackgroundMode();
        base.OnClosed(e);
    }

    /// <summary>
    /// True while the process is in mini-mode background mode (Idle process
    /// priority, Windows Efficiency mode, very low memory priority).
    /// </summary>
    private static bool _inBackground;

    /// <summary>
    /// Drop the process to background mode. Called when the compact window
    /// opens — it is the only screen left, and the game must win every CPU and
    /// memory contest.
    /// </summary>
    private static void EnterBackgroundMode()
    {
        if (_inBackground)
            return;

        _inBackground = true;
        SetProcessPriority(ProcessPriorityClass.Idle);
        SetEfficiencyMode(true);
        WorkingSet.SetMemoryPriorityLow(true);
    }

    /// <summary>
    /// Bring the process back up: Normal priority, no Efficiency mode, normal
    /// memory priority. Safe to call from anywhere, as often as you like.
    ///
    /// WHY THIS IS PUBLIC. These three settings are PROCESS-wide, and only this
    /// window used to undo them — in its own Closed handler. Opening Zox from
    /// the tray while the mini window was still up therefore left the manager
    /// running at Idle process priority with Efficiency mode on: every click
    /// was scheduled last, and a page change read as seconds of lag. Any
    /// window that is not the mini window calls this when it loads.
    /// </summary>
    public static void LeaveBackgroundMode()
    {
        if (!_inBackground)
            return;

        _inBackground = false;
        SetEfficiencyMode(false);
        WorkingSet.SetMemoryPriorityLow(false);
        SetProcessPriority(ProcessPriorityClass.Normal);
    }

    /// <summary>Priority is a process-wide setting; a refusal (rare, and only
    /// for idle) must not take the window down with it.</summary>
    private static void SetProcessPriority(ProcessPriorityClass priority)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = priority;
        }
        catch (Exception ex)
        {
            App.Log.Warn($"compact: could not set process priority: {ex.Message}");
        }
    }

    // ---- Efficiency mode (Windows EcoQoS) -------------------------------
    // PROCESS_POWER_THROTTLING_EXECUTION_SPEED asks Windows to schedule the
    // process on its efficient cores / lower clocks. Task Manager shows it as
    // "Efficiency mode". It is process-wide like the priority class, needs
    // Windows 10 1709 or newer, and is a hint: a refusal is logged, never
    // thrown, because the mini window must still come up.
    private const uint ProcessPowerThrottlingClass = 4;
    private const uint PowerThrottlingExecutionSpeed = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        IntPtr process, uint informationClass, ref PowerThrottlingState state, int size);

    private static void SetEfficiencyMode(bool enabled)
    {
        try
        {
            var state = new PowerThrottlingState
            {
                Version = 1,
                ControlMask = PowerThrottlingExecutionSpeed,
                StateMask = enabled ? PowerThrottlingExecutionSpeed : 0u
            };

            using var self = Process.GetCurrentProcess();
            if (SetProcessInformation(self.Handle, ProcessPowerThrottlingClass,
                                      ref state, Marshal.SizeOf<PowerThrottlingState>()))
            {
                App.Log.Info($"compact: efficiency mode {(enabled ? "on" : "off")}");
            }
            else
            {
                App.Log.Warn($"compact: efficiency mode refused (win32 {Marshal.GetLastWin32Error()})");
            }
        }
        catch (Exception ex)
        {
            App.Log.Warn($"compact: could not set efficiency mode: {ex.Message}");
        }
    }

    /// <summary>Fires on the watcher's thread; marshal before touching UI.</summary>
    private void OnRobloxStatusChanged(bool running, uint pid) => Dispatcher.Invoke(() =>
    {
        UpdateStatus();

        // A transition is the one moment this window allocates and repaints;
        // trim right after it instead of waiting up to 30s for the timer.
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            WorkingSet.Trim);
    });

    private void UpdateStatus()
    {
        bool running = InjectionHost.IsRunning;
        StatusDotRun.Foreground = running
            ? (Brush)FindResource("TextTertiary")
            : (Brush)FindResource("TextQuaternary");
        // Two facts, no pid: the process id lives in the log, and in a 320px
        // window the extra clause pushed the line wider than the window.
        StatusLabelRun.Text = running
            ? "Roblox running"
            : "Waiting for Roblox · auto-inject armed";
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        App.Log.Info("compact: opening manager settings");

        // Hand back to the manager. ShowPage makes it visible before this
        // returns, so the swap cannot leave the process window-less (WPF's
        // OnLastWindowClose would exit).
        MainWindow manager = MainWindow.Instance ?? new MainWindow();
        manager.ShowPage("Settings");
        Close();
    }
}
