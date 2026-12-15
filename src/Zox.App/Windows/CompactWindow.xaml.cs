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
        // takes over again. Hiding to the tray takes the same path.
        BackgroundMode.Enter("mini mode");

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

        // The repeating trim is BackgroundMode's timer now — one loop for mini
        // mode and the tray, instead of one per window plus a 20 s fallback.
    }

    protected override void OnClosed(EventArgs e)
    {
        InjectionHost.RobloxStatusChanged -= OnRobloxStatusChanged;
        BackgroundMode.Leave();
        base.OnClosed(e);
    }

    /// <summary>Fires on the watcher's thread; marshal before touching UI.</summary>
    private void OnRobloxStatusChanged(bool running, uint pid) => Dispatcher.Invoke(() =>
    {
        UpdateStatus();

        // A transition is the one moment this window allocates and repaints;
        // hand the pages straight back instead of waiting for the 3 s pass.
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            WorkingSet.TrimFast);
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

    private void OnOpenSettings(object sender, RoutedEventArgs e) => OpenManager("Settings");

    private void OnOpenCommunity(object sender, RoutedEventArgs e) => OpenManager("Community");

    private void OpenManager(string tag)
    {
        App.Log.Info($"compact: opening manager {tag.ToLowerInvariant()}");

        // Hand back to the manager. ShowPage makes it visible before this
        // returns, so the swap cannot leave the process window-less (WPF's
        // OnLastWindowClose would exit).
        MainWindow manager = MainWindow.Instance ?? new MainWindow();
        manager.ShowPage(tag);
        Close();
    }
}
