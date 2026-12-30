using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Controls;
using Zox.Core.Flags;
using Zox.Core.Launch;
using Zox.Core.Storage;

namespace Zox.App.Windows;

/// <summary>
/// The launcher hub: a fixed 640x400 window
/// holding the ZOX wordmark over a metal gradient, the version line with the
/// accent rule under it, the About/Donate links in the top strip, the single
/// primary pill with its two quiet links, and the source footer with its status line.
///
/// Everything here is code-behind rather than bindings — the hub has no view
/// model and the layout is a tuned, fixed composition, not a data projection.
///
/// The window assembles itself on open (see <see cref="Motion"/>): each block
/// rises out of a blur in the order DESIGN.md's animation table specifies, and
/// the accent rule draws itself outward as the lock-up settles.
///
/// The accent appears in three places and nowhere else (ZoxHubAccent and its two
/// edge alphas, in the XAML): the primary pill's edge, the rule, and the
/// status dot. NavProbe measures that budget, because an accent that spreads is
/// an accent that stops meaning anything.
/// </summary>
public partial class LauncherWindow : FluentWindow
{
    /// <summary>
    /// Where the Donate link points for now: the same "Support with ad" link
    /// as About, sharing the once-per-24-hours timer.
    /// </summary>
    private const string DonateUrl = SupportAd.Url;

    private readonly SettingsStore _settingsStore = new();
    private readonly BootstrapperScanner _scanner = new();
    private bool _suppressSelectionEvent;

    public LauncherWindow()
    {
        InitializeComponent();
        Icon = CreateAppIcon();

        // The hub shows the artwork at exactly the strength the user chose. The
        // old 2.4x hub multiplier made the control meaningless; the manager
        // applies its own lower scale because it is dense with small text.
        // The skin may have been released while this window was away (hiding
        // to the tray drops the decoded artwork, which is the largest single
        // thing the process holds). Rebind it here instead of relying on the
        // startup load that already happened.
        if (Skin.Background is null
            && BackgroundResolver.ResolveMode(App.Settings)
                == ZoxSettings.AppearanceModes.Image)
            Skin.Load(App.Settings);
        Skin.Bind(SkinImage);
        Skin.BindTint(SkinTint);

        // Minimized counts as background use: give the working set back at idle
        // (see WorkingSet.TrimLater).
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
                BackgroundMode.Enter("hub minimized");
            else
                BackgroundMode.Leave();
        };
    }

    /// <summary>Combo entry: the install plus a label that shows its version.</summary>
    private sealed record SourceItem(RobloxInstall Install, string Label)
    {
        public override string ToString() => Label;
    }

    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    // ------------------------------------------------------------- scanning

    private void OnSkipToContent(object sender, RoutedEventArgs e)
    {
        try { Focus(); }
        catch { /* best effort */ }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // A visible hub is a foreground window: leave mini mode's process-wide
        // Idle priority behind (see BackgroundMode).
        BackgroundMode.Leave();

        // Round all four window corners so the mica-filled window is
        // seamless instead of showing square bottom corners.
        DwmCorner.SetRound(new WindowInteropHelper(this).Handle);

        VersionText.Text = $"Version {AppVersion}";

        // The install scan walks the disk. Run it off the UI thread: on the UI
        // thread it landed between the window's first paint and its entrance
        // animation, which is the jitter this window had on opening. The picker
        // fills in a moment later, on the dispatcher.
        SetStatus("Looking for Roblox…");
        _ = RescanAsync();

        // Roblox can start or stop while this window is open — the watcher
        // already knows, and the hub used to ignore it. That stale state is
        // exactly what kept Force close hidden when a client came up behind
        // the hub (log: hub shown 23:16:49, Roblox detected 23:16:57, button
        // never appeared). Subscribe to the truth instead of sampling it.
        InjectionHost.RobloxStatusChanged -= OnRobloxStatusChanged;
        InjectionHost.RobloxStatusChanged += OnRobloxStatusChanged;
        Activated -= OnActivated;
        Activated += OnActivated;

        // Absolute BeginTime offsets (inside Motion.Enter), not chained
        // storyboards: one animation going wrong cannot stall the rest.
        // Fade and rise only — no blur effect (see Motion).
        Motion.Enter(WordMarkPath, delayMs: 0, rise: 16);
        // HeroGlow is gone: it was a transparent ellipse reserving 180px of
        // height, so there was nothing left to animate.
        Motion.Enter(VersionText, delayMs: 90, rise: 12);
        Motion.Enter(TopLinks, delayMs: 160, rise: 12);
        Motion.EnterStaggered(
            new FrameworkElement[] { CardLaunch, CardFlags, CardSettings, CardQuickInject },
            firstDelayMs: 230, stepMs: 50, rise: 14);
        Motion.Enter(SourceRow, delayMs: 400, rise: 14);
        Motion.Enter(StatusRow, delayMs: 460, rise: 10);

        // The hub has painted and its entrance is running: hand back the pages
        // the XAML parse, the JIT and the first frame touched. EmptyWorkingSet
        // only — no collect — so this costs a few milliseconds, and the hub is
        // the screen that was sitting at ~177 MB with nothing left to do.
        WorkingSet.TrimLater(Dispatcher);

        App.Log.Info("launcher: hub shown");
    }

    protected override void OnClosed(EventArgs e)
    {
        InjectionHost.RobloxStatusChanged -= OnRobloxStatusChanged;
        Activated -= OnActivated;
        base.OnClosed(e);
    }

    /// <summary>Fires on the watcher's thread; marshal before touching UI.</summary>
    private void OnRobloxStatusChanged(bool running, uint pid) =>
        Dispatcher.BeginInvoke(UpdateSourceRow);

    /// <summary>
    /// Coming back to the hub also re-reads the machine: a client may have
    /// started or closed while another window had focus.
    /// </summary>
    private void OnActivated(object? sender, EventArgs e) => UpdateSourceRow();

    private void OnRescan(object sender, RoutedEventArgs e)
    {
        Rescan();
        App.Log.Info("launcher: rescan requested");
    }

    /// <summary>Scan on a worker thread, then fill the picker on the UI thread.</summary>
    private async Task RescanAsync()
    {
        IReadOnlyList<RobloxInstall> all;
        try
        {
            all = await Task.Run(_scanner.Scan);
        }
        catch (Exception ex)
        {
            App.Log.Error($"launcher: scan failed — {ex.Message}");
            SetStatus("Could not look for Roblox", ex.Message);
            return;
        }

        ApplyScan(all);
    }

    private void Rescan() => ApplyScan(_scanner.Scan());

    private void ApplyScan(IReadOnlyList<RobloxInstall> all)
    {
        var items = new List<SourceItem>();
        foreach (var install in all)
            items.Add(MakeItem(install));

        // Log what the scan actually found — the first thing to check when the
        // dropdown looks empty.
        App.Log.Info(all.Count == 0
            ? "launcher: scan found no Roblox installations"
            : $"launcher: scan found {all.Count}: " +
              string.Join(", ", all.Select(i => $"{i.Id}={i.VersionGuid ?? "?"}")));

        _suppressSelectionEvent = true;
        try
        {
            SourceCombo.ItemsSource = items;

            // Honour the saved choice when it still resolves, else take the first.
            int index = 0;
            if (App.Settings.LaunchSource == "custom"
                && !string.IsNullOrWhiteSpace(App.Settings.CustomRobloxPath)
                && File.Exists(App.Settings.CustomRobloxPath))
            {
                var custom = _scanner.Resolve("custom", App.Settings.CustomRobloxPath);
                if (custom is not null)
                {
                    items.Add(MakeItem(custom));
                    // Re-assign so the ComboBox refreshes: the source is a plain
                    // List and does not raise collection-changed.
                    SourceCombo.ItemsSource = items;
                    index = items.Count - 1;
                }
            }
            else
            {
                int found = items.FindIndex(i =>
                    string.Equals(i.Install.Id, App.Settings.LaunchSource,
                                  StringComparison.OrdinalIgnoreCase));
                if (found >= 0)
                    index = found;
            }

            SourceCombo.SelectedIndex = items.Count > 0 ? index : -1;
        }
        finally
        {
            _suppressSelectionEvent = false;
        }

        // Persist what we ACTUALLY selected, not whatever the default happened
        // to be. On a machine where the client was installed by another tool, "roblox" names an
        // install that does not exist, which misleads later phases (and the
        // user) about what will be launched. Only writes when it differs, so
        // Rescan does not rewrite the file every time.
        if (Selected is { } chosen
            && !string.Equals(App.Settings.LaunchSource, chosen.Install.Id,
                              StringComparison.OrdinalIgnoreCase))
        {
            App.Settings.LaunchSource = chosen.Install.Id;
            _settingsStore.Save(App.Settings);
            App.Log.Info($"launcher: source auto-corrected to {chosen.Install.Id}");
            InjectionHost.InvalidateClientVersion();
        }

        UpdateSourceRow();
    }

    /// <summary>
    /// A picker entry. The label is the install's display name and nothing else.
    ///
    /// It used to carry the version GUID as well ("Install  ·  version-02c37bc5…"),
    /// which is a support detail rather than a label: it made the one control the
    /// user reads first look like a debug field, and it is what pushed "Browse…"
    /// into a truncation. The GUID now sits in <see cref="UpdateSourceRow"/>'s
    /// detail line, where it can be elided without hiding the name.
    /// </summary>
    private static SourceItem MakeItem(RobloxInstall install)
    {
        string running = install.IsRunning ? "  (running)" : "";
        return new SourceItem(install, $"{install.DisplayName}{running}");
    }

    private SourceItem? Selected => SourceCombo.SelectedItem as SourceItem;

    /// <summary>
    /// Report which install the Launch card will start, on the status line.
    ///
    /// Two parts, on purpose: the state in body ink, then the build detail
    /// stepped down behind it. The version GUID used to be appended to the
    /// picker's own label ("Install  ·  version-02c37bc5..."), which made the
    /// first control anyone reads look like a debug field. The detail still has
    /// to be reachable — it is the first thing you are asked for in a support
    /// message — so it lives here instead, in the quiet ink.
    /// </summary>
    private void UpdateSourceRow()
    {
        // Force close only exists while there is something to close. A client
        // left in the background is the usual reason a launch does nothing:
        // Roblox will not start a second RobloxPlayerBeta.
        bool robloxRunning = _scanner.IsRobloxRunning();
        CardCloseRoblox.Visibility = robloxRunning ? Visibility.Visible : Visibility.Collapsed;
        App.Log.Debug($"launcher: force-close {(robloxRunning ? "shown" : "hidden")}");

        var item = Selected;
        CardInstallRoblox.Visibility = item is null ? Visibility.Visible : Visibility.Collapsed;
        if (item is null)
        {
            SetStatus("No install found",
                "Roblox installs are scanned under %LOCALAPPDATA% — official or managed elsewhere");
            return;
        }

        SetStatus(item.Install.IsRunning ? "Roblox is already running" : "Ready",
            item.Install.VersionGuid is { Length: > 0 } version
                ? version.Replace("version-", "")
                : string.Empty);
    }

    /// <summary>
    /// The status line is one text run: dot, state, then the quiet build detail.
    /// Writing <c>StatusText.Text</c> would replace every inline and take the dot
    /// with it, so every message goes through here.
    /// </summary>
    private void SetStatus(string label, string detail = "")
    {
        StatusLabelRun.Text = label;
        DetailRun.Text = detail.Length == 0 ? string.Empty : $"   ·   {detail}";
    }
    // ------------------------------------------------------------- actions

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvent)
            return;

        if (Selected is { } item)
        {
            App.Settings.LaunchSource = item.Install.Id;
            _settingsStore.Save(App.Settings);
            App.Log.Info($"launcher: source -> {item.Install.Id}");
            InjectionHost.InvalidateClientVersion();
        }

        UpdateSourceRow();
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select RobloxPlayerBeta.exe",
            Filter = "RobloxPlayerBeta.exe|RobloxPlayerBeta.exe|Executables|*.exe",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) != true)
            return;

        App.Settings.LaunchSource = "custom";
        App.Settings.CustomRobloxPath = dialog.FileName;
        _settingsStore.Save(App.Settings);
        App.Log.Info($"launcher: custom source -> {dialog.FileName}");
        InjectionHost.InvalidateClientVersion();
        Rescan();
    }

    private void OnLaunch(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item)
        {
            SetStatus("Nothing to launch", "pick a source first");
            return;
        }

        string exe = item.Install.ExecutablePath;

        // Same launch-time flag write as the hub's Save and Launch: the file
        // must be on disk before the client starts, not after.
        if (App.Settings.LaunchFlagsEnabled)
        {
            var store = new FlagStore();
            store.Load();
            if (ClientAppSettings.Write(item.Install, store.Flags, out string flagsMessage))
                App.Log.Ok($"launcher: {flagsMessage}");
            else
                App.Log.Warn($"launcher: {flagsMessage}");
        }

        try
        {
            Process.Start(new ProcessStartInfo(exe, "--app") { UseShellExecute = false });
            App.Log.Info($"launcher: launched {exe} --app");

            // What happens to the windows is a setting now: mini mode (the
            // previous default), hide to the tray, or stay open. The watcher
            // and auto-inject keep running in every case — they are
            // process-wide, not window-owned.
            WindowFlow.AfterLaunch();
        }
        catch (Exception ex)
        {
            App.Log.Error($"launcher: failed to launch {exe}: {ex.Message}");
            SetStatus("Could not launch", ex.Message);
            ToastHost.Show($"Could not launch: {ex.Message}", ToastKind.Error);
        }
    }

    private bool _injecting;

    /// <summary>
    /// "Quick inject": the saved flag list, written into the client that is
    /// already running, straight from the hub. The user's ask, for players
    /// who launched Roblox before opening Zox. Runs through the shared
    /// injection gate, so it cannot race an auto-inject that fires meanwhile.
    /// On success the screen hands off to mini mode — the same gesture every
    /// path that touches the running game ends with.
    /// </summary>
    private async void OnQuickInject(object sender, RoutedEventArgs e)
    {
        if (_injecting)
            return;

        var store = new FlagStore();
        store.Load();

        if (store.Flags.Count == 0)
        {
            SetStatus("No flags saved", "open the Flag Editor first");
            return;
        }

        if (!InjectionHost.IsRunning)
        {
            SetStatus("Roblox is not running", "launch it first, then quick-inject");
            return;
        }

        _injecting = true;
        CardQuickInject.IsEnabled = false;
        SetStatus("Injecting saved flags…");

        try
        {
            var result = await InjectionHost.InjectAsync(store.Flags, null);
            App.Log.Ok($"launcher: quick-inject — {result.Completed}/{store.Flags.Count} written");
            ToastHost.Show($"Injected {result.Completed} of {store.Flags.Count} flag(s).",
                result.Completed > 0 ? ToastKind.Ok : ToastKind.Error);

            // Mini mode: managing continues process-wide; the number on the
            // task manager should show that, not this screen's grid. Listfix
            // test mode stays on the hub instead.
            if (App.Settings.ListFixTestMode)
            {
                App.Log.Info("launcher: Listfix test mode — staying open after quick-inject");
                return;
            }

            var compact = new CompactWindow();
            compact.Show();
            Close();
        }
        catch (Exception ex)
        {
            App.Log.Error($"launcher: quick-inject failed — {ex.Message}");
            SetStatus("Could not inject", ex.Message);
            ToastHost.Show($"Could not inject: {ex.Message}", ToastKind.Error);
        }
        finally
        {
            _injecting = false;
            CardQuickInject.IsEnabled = true;
        }
    }

    /// <summary>
    /// End the Roblox left in the background. Confirmed first: a kill takes the
    /// game session with it, and that is not something to do on a mis-click.
    /// After the kill the hub rescans, so the status line and the button's own
    /// visibility tell the truth about the machine.
    /// </summary>
    private void OnForceCloseRoblox(object sender, RoutedEventArgs e)
    {
        var closer = new RobloxCloser(log: App.Log);
        int running = closer.Running;

        if (running == 0)
        {
            UpdateSourceRow();
            SetStatus("Roblox is not running");
            return;
        }

        string count = running == 1 ? "Roblox" : $"{running} Roblox clients";
        if (!ConfirmDialog.Ask(this,
                $"Force close {count}?\n\nAny game session ends immediately.",
                "Force close Roblox", ConfirmDialog.Danger.Destructive))
            return;

        int closed = closer.CloseAll();
        App.Log.Ok($"launcher: force-closed {closed} of {running} Roblox client(s)");

        Rescan();

        if (closed > 0)
        {
            SetStatus("Closed Roblox",
                closed == running ? "launch again when you are ready" : $"{running - closed} still running");
            ToastHost.Show($"Closed {closed} Roblox client{(closed == 1 ? "" : "s")}.", ToastKind.Ok);
        }
        else
        {
            SetStatus("Could not close Roblox", "it may need administrator rights");
            ToastHost.Show("Could not close Roblox — try running Zox as administrator.",
                ToastKind.Error);
        }
    }

    private void OnOpenFlags(object sender, RoutedEventArgs e) => OpenManager("FastFlags");
    private void OnOpenSettings(object sender, RoutedEventArgs e) => OpenManager("Settings");
    private void OnAbout(object sender, RoutedEventArgs e) => OpenManager("About");

    private void OnInstallRoblox(object sender, RoutedEventArgs e)
    {
        App.Log.Info("launcher: opening Roblox client repair");
        MainWindow manager = MainWindow.Instance ?? new MainWindow();
        manager.ShowSettingsRoblox();
        Close();
    }

    /// <summary>
    /// Hand off to the manager and CLOSE the hub — the user asked for exactly
    /// that: clicking FastFlags or Settings is a destination, not a second
    /// window stacking on top of the launcher.
    ///
    /// Safe against app shutdown because ShowPage has already made the manager
    /// visible before this returns, and App.xaml sets no ShutdownMode, so WPF
    /// defaults to OnLastWindowClose: the app lives as long as the manager
    /// does, and closing the manager exits cleanly.
    /// </summary>
    private void OpenManager(string tag)
    {
        App.Log.Info($"launcher: opening manager -> {tag}");
        MainWindow manager = MainWindow.Instance ?? new MainWindow();
        manager.ShowPage(tag);
        Close();
    }

    private void OnDonate(object sender, RoutedEventArgs e)
    {
        if (DonateUrl.Length == 0)
        {
            SetStatus("No donation link configured");
            ToastHost.Show("No donation link configured yet.", ToastKind.Info);
            return;
        }

        var tracker = new SupportAdTracker();
        TimeSpan remaining = tracker.Remaining;
        if (remaining > TimeSpan.Zero)
        {
            string wait = SupportAdTracker.FormatCountdown(remaining);
            SetStatus($"Support link already used - next click in {wait}", "24h timer");
            ToastHost.Show($"Next support click available in {wait}.", ToastKind.Info);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(DonateUrl) { UseShellExecute = true });
            tracker.TryRecordClick(out _);
            SetStatus("Opened the support link - next click in 24 hours.", "check your browser");
            App.Log.Info("launcher: support ad link opened");
        }
        catch (Exception ex)
        {
            App.Log.Error($"launcher: could not open {DonateUrl} - {ex.Message}");
            SetStatus("Could not open the link", ex.Message);
        }
    }

    // ------------------------------------------------------------ chrome

    /// <summary>
    /// Drag the window by its titlebar strip. <c>ExtendsContentIntoTitleBar</c>
    /// alone does not give a usable caption region, so the strip is an explicit
    /// transparent hit area and the drag is wired here rather than relying on
    /// the library's internals.
    /// </summary>
    private void OnDragStripMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // Button already released before DragMove ran — nothing to move.
        }
    }

    // ------------------------------------------------------------- icon

    /// <summary>
    /// Window/taskbar icon rendered from the canonical favicon geometry
    /// (branding/favicon.svg via ZoxBrand.xaml) — accent-agnostic, no raster
    /// derivative needed. Falls back to the packaged .ico.
    /// </summary>
    private static ImageSource CreateAppIcon()
    {
        try
        {
            if (Application.Current.TryFindResource("ZoxFaviconGeometry") is StreamGeometry geo)
            {
                var drawing = new GeometryDrawing
                {
                    Geometry = geo,
                    // Neutral glyph on a transparent background: the icon is the
                    // one piece of chrome that never switches with the theme, and
                    // it was still brand-violet from the old palette — a coloured
                    // taskbar icon on a pure-black monochrome app.
                    Brush = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)),
                };
                drawing.Freeze();
                return new DrawingImage(drawing);
            }
        }
        catch
        {
            // fall through to .ico
        }

        string icoPath = Path.Combine(AppContext.BaseDirectory,
            "Assets", "Branding", "zox.ico");
        return File.Exists(icoPath)
            ? new BitmapImage(new Uri(icoPath))
            : null!;
    }
}