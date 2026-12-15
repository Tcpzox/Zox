using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Navigation;
using Wpf.Ui.Controls;
using Zox.App.Pages;
using Zox.Core.Flags;
using Zox.Core.Launch;
using Zox.Core.Memory;
using Zox.Core.Storage;

namespace Zox.App.Windows;

/// <summary>
/// Main shell (Phase 6): NavigationView sidebar + titlebar + bottom action
/// bar, hosting pages in a Frame.
///
/// Navigation is driven from code-behind rather than NavigationView's
/// TargetPageType, because four of the five pages are placeholders that all
/// resolve to <see cref="PlaceholderPage"/> — the tag decides what the
/// placeholder calls itself.
///
/// That decision dictates the wiring. WPF-UI 3.0.5's
/// <c>NavigationViewItem.OnClick</c> bails out before doing anything unless
/// <c>TargetPageType</c> is set:
///
/// <code>
/// protected override void OnClick()
/// {
///     if (TargetPageType is not null)
///         navigationView.OnNavigationViewItemClick(this);
///     base.OnClick();
/// }
/// </code>
///
/// So tag-only items swallow every click — they never activate and never
/// navigate. Worse, <c>SelectionChanged</c> is raised from exactly one place,
/// inside WPF-UI's own <c>NavigateInternal</c>, so with tag-only items that
/// event can never fire either. Each item therefore gets its own
/// <see cref="ButtonBase.Click"/> handler and <see cref="Navigate"/> is called
/// directly.
/// </summary>
public partial class MainWindow : FluentWindow
{
    /// <summary>Tag of the page currently shown; NavigationEventArgs carries no
    /// parameter, so the Frame's navigation parameter can't be read back here.</summary>
    private string _currentTag = "";

    /// <summary>
    /// Where the next <see cref="NavigateNow"/> should land.
    ///
    /// Held separately from the navigate call so that clicking three pages in
    /// a row during a transition cannot queue three swaps: the running exit
    /// animation finishes once and reads whatever is current at that moment.
    /// </summary>
    private Uri _pendingPage = PageUri("OverviewPage");

    /// <summary>True while the outgoing page is blurring away.</summary>
    private bool _transitioning;

    /// <summary>The open manager window, if any. The launcher hub calls
    /// <see cref="ShowPage"/> on this instead of constructing a new window per
    /// card click, which used to leave a stack of identical windows behind.</summary>
    public static MainWindow? Instance { get; private set; }

    /// <summary>Combo entry for the channel picker: the install plus a label
    /// that shows its version. The label is what the combo displays.</summary>
    private sealed record ChannelItem(RobloxInstall Install, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>Backs the channel picker. One entry per install found on the
    /// machine, exactly like the hub's source picker.</summary>
    private readonly BootstrapperScanner _scanner = new();

    /// <summary>True while <see cref="LoadChannels"/> pushes items into the
    /// combo, so the population itself does not re-save the settings.</summary>
    private bool _suppressChannelEvents;

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;

        // The manager shows the image at the user's chosen strength; a scrim in
        // the XAML keeps cards and text readable over it. Pure mode collapses
        // the image and decodes nothing.
        // Mini mode calls Skin.Release() to drop the decoded artwork from the
        // process, and nothing re-decodes it — so a manager reopened after the
        // handoff used to come back with the image collapsed and STAY that way
        // for the rest of the session (Bind only points at whatever is cached).
        // Release()'s own comment promises "opening the manager again calls
        // Load()"; this is the line that makes that true.
        if (Skin.Background is null
            && BackgroundResolver.ResolveMode(App.Settings)
                == ZoxSettings.AppearanceModes.Image)
            Skin.Load(App.Settings);

        Skin.Bind(SkinImage);

        // The page surface follows the appearance: pure black by default, a
        // near-black scrim over the artwork in image mode. It cannot just stay
        // transparent - WPF-UI's NavigationView paints #4C3A3A3A behind the
        // content, which is the grey film every page was sitting on.
        Skin.Changed += UpdateContentFill;
        UpdateContentFill();

        // WPF-UI's TitleBar closes the window IT captured when its own Loaded
        // ran — in Zox that is the launcher hub, already gone by the time the
        // manager is up, so the caption button would close a dead window and
        // nothing would happen. Handle the click here instead. The compact
        // window does the same at the end of the handoff chain.
        ShellTitleBar.CloseClicked += (_, _) => Close();

        // Fires on the watcher's thread — hop to the UI thread before touching
        // any element, or this is a cross-thread InvalidOperationException.
        InjectionHost.RobloxStatusChanged += (_, _) => Dispatcher.Invoke(UpdateStatusChip);

        // Minimized is background use: give the working set back the same way
        // mini mode and hide-to-tray do. It costs nothing while the window is
        // small, and it is the difference between ~300 MB and ~30 MB sitting in
        // the tray with the manager still open.
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                // Enter trims as it goes in; the trim used to be a separate
                // idle pass on top of it, which collected twice for one event.
                BackgroundMode.Enter("manager minimized");
            }
            else
            {
                BackgroundMode.Leave();
            }
        };

        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            Skin.Changed -= UpdateContentFill;

            if (ReferenceEquals(Instance, this))
                Instance = null;
        };
    }

    /// <summary>
    /// The content panel's fill: opaque pure black in the default appearance,
    /// CLEAR in image mode so the artwork is actually visible.
    ///
    /// This used to be #E6 black "so the artwork still reads faintly", stacked on
    /// top of the 40% image scrim. The two dimmers multiplied: a 100% image
    /// setting rendered at ~6% and the user read the mode as broken. One scrim
    /// (ZoxImageScrim) is the only dimmer now, which is also what the hub does,
    /// so both windows show the same picture at the same strength.
    /// </summary>
    private void UpdateContentFill()
    {
        Brush? fill = Skin.Enabled ? null : (Brush)FindResource("SurfaceBase");

        ContentPanel.Background = fill;
        // One fill for the rail and the page in every mode. A clear plate let the
        // raw artwork sit beside the page's scrim, which read as a border; the
        // plate sits above the artwork, so the same brush composites the same
        // way on both sides of the pane edge.
        RailSurface.Background = fill;
        // Same fill behind the WHOLE navigation area. The pane itself is
        // transparent (verified in the visual tree), but the template leaves an
        // 8px gutter inside its content presenter; without this the gutter fell
        // through to the window's own black while the page sat on the scrim,
        // which is the vertical band the user read as a stray border after the
        // sidebar.
        Nav.Background = fill;
    }

    /// <summary>Bring the manager forward on a given page. Called by the hub.</summary>
    public void ShowPage(string tag)
    {
        if (!IsVisible)
            Show();
        Activate();
        GoToPage(tag);
    }

    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // The manager is a foreground window: undo mini mode's process-wide
        // Idle priority / Efficiency mode even if the compact window is still
        // open behind it (the tray's "Open Zox" path used to leave it on, and
        // then every click was scheduled last).
        BackgroundMode.Leave();

        // Round all four window corners — the hub does the same. The system
        // only rounds the top pair of a chromeless window; without this the
        // shell sits on two square feet next to a seamless content panel.
        DwmCorner.SetRound(new WindowInteropHelper(this).Handle);

        // Every sidebar entry drives navigation itself — see the class remarks
        // for why SelectionChanged is unusable here. Items without a tag are
        // not destinations and get no handler.
        foreach (var entry in Nav.MenuItems)
        {
            if (entry is not NavigationViewItem item)
                continue;                       // NavigationViewItemHeader

            if (item.TargetPageTag is not { } tag)
                continue;

            item.Click += (_, _) => GoToPage(tag);
        }

        RoundNavItemFills();

        // The rail builds itself item by item. Animating the whole Nav instead
        // read as one slow fade; a 22ms cascade on the rows makes the sidebar
        // feel assembled rather than switched on, and leaves the page's own
        // entrance as the only large fade on screen.
        var navRows = Nav.MenuItems
            .OfType<NavigationViewItem>()
            .Cast<FrameworkElement?>()
            .ToList();
        Motion.EnterStaggered(navRows, firstDelayMs: 40, stepMs: 22, rise: 6);

        // Land on the first page (Overview) — unless the hub already asked for
        // a specific page before we finished loading.
        var first = Nav.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(i => i.TargetPageTag is not null);

        if (_currentTag.Length == 0 && first?.TargetPageTag is { } landing)
        {
            first.IsActive = true;
            Navigate(landing);
        }
        // The channel picker is the real installs on this machine, not a
        // hardcoded "Roblox" — same pattern as the hub's source picker.
        LoadChannels();

        UpdateStatusChip();
        App.Log.Info($"main: shell opened (v{AppVersion})");
    }

    // ------------------------------------------------------------ navigation

    /// <summary>Activate a sidebar entry and show its page.</summary>
    private void GoToPage(string tag)
    {
        // Timed from the click to the page being on screen. "main: frame ->" is
        // only the moment the page OBJECT exists; the delay a person feels ends
        // when the new page has been painted.
        _navWatch.Restart();

        // Exactly one entry wears the active highlight. WPF-UI normally does
        // this inside NavigateInternal, which tag-only items never reach.
        foreach (var entry in Nav.MenuItems)
        {
            if (entry is NavigationViewItem item)
                item.IsActive = item.TargetPageTag == tag;
        }

        Navigate(tag);
        App.Log.Info($"main: nav -> {tag}");
    }

    /// <summary>Click-to-paint stopwatch for the page swap.</summary>
    private readonly Stopwatch _navWatch = new();

    private void Navigate(string tag)
    {
        // "Already showing this page" check. It has to be done against
        // _currentTag, NOT against Frame.CurrentSource: for pack URIs WPF
        // reports CurrentSource as a RELATIVE Uri, and touching its AbsoluteUri
        // throws InvalidOperationException("This operation is not supported for
        // a relative URI") — on the SECOND click of an already-open page, which
        // is exactly what made Settings look broken.
        if (_currentTag == tag && ContentFrame.Content is not null)
            return;

        _currentTag = tag;

        _pendingPage = tag switch
        {
            "Overview" => PageUri("OverviewPage"),
            "FastFlags" => PageUri("FastFlagsPage"),
            "Blacklist" => PageUri("BlacklistPage"),
            "Updates" => PageUri("UpdatePage"),
            "Settings" => PageUri("SettingsPage"),
            "About" => PageUri("AboutPage"),
            "Presets" => PageUri("PresetsPage"),
            "Community" => PageUri("CommunityPage"),
            "ListFix" => PageUri("ListFixPage"),
            "FlagEditor" => PageUri("FlagEditorPage"),
            "Logs" => PageUri("LogsPage"),
            "Device" => PageUri("DevicePage"),
            "Unfair" => PageUri("UnfairPage"),
            "Tweaks" => PageUri("TweaksPage"),
            _ => PageUri("PlaceholderPage"),
        };

        // Blur the outgoing page away first, so the change reads as one
        // gesture: the old content loses focus and the new content resolves
        // back out of it. Motion.Exit calls back synchronously when
        // animations are off (and when the window is laid out off-screen, as
        // NavProbe does), so this stays a plain instant swap in both cases.
        //
        // Clicking a third page mid-transition falls through to the `_pendingPage`
        // update above; the swap lands on the newest one, once.
        if (!_transitioning && ContentFrame.Content is FrameworkElement outgoing)
        {
            _transitioning = true;
            Motion.Exit(outgoing, () =>
            {
                _transitioning = false;
                NavigateNow();
            });
            return;
        }

        NavigateNow();
    }

    /// <summary>
    /// Perform the swap that <see cref="Navigate"/> has decided on.
    /// </summary>
    private void NavigateNow()
    {
        Uri page = _pendingPage;

        try
        {
            if (!ContentFrame.Navigate(page))
                App.Log.Error($"main: Frame.Navigate refused {page.AbsoluteUri}");
        }
        catch (Exception ex)
        {
            // A page that throws in InitializeComponent (e.g. a StaticResource
            // that does not exist) lands here. Log it — a silent return is
            // indistinguishable from "the click did nothing".
            App.Log.Error($"main: nav to {_currentTag} failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Pack URI for a page, qualified by the ACTUAL assembly name.
    ///
    /// The assembly is called <c>Zox</c>, not <c>Zox.App</c> — the csproj sets
    /// <c>AssemblyName</c> to Zox. Hardcoding the wrong one throws
    /// <c>FileNotFoundException: Could not load file or assembly 'Zox.App'</c>
    /// from deep inside WPF's navigation stack, which kills the process with
    /// no stack trace in our own log. Reading the name off the loaded assembly
    /// means renaming the project can never reintroduce it.
    /// </summary>
    private static readonly string AssemblyName =
        typeof(MainWindow).Assembly.GetName().Name ?? "Zox";

    private static Uri PageUri(string pageName) =>
        new($"pack://application:,,,/{AssemblyName};component/Pages/{pageName}.xaml",
            UriKind.Absolute);

    private void OnFrameNavigated(object sender, NavigationEventArgs e)
    {
        App.Log.Info($"main: frame -> {e.Content?.GetType().Name ?? "(null)"}");

        // every page fades and rises into place as it arrives
        if (e.Content is FrameworkElement arriving)
            Motion.Enter(arriving, delayMs: 0, rise: 12);

        // A Frame keeps a journal of the pages it has shown — up to ten of them,
        // fully realised, DataGrids and handlers and all. Measured: the manager
        // grew to ~300 MB after one tour of the sidebar, and every page object
        // stayed reachable through that journal. Zox has no back button, so the
        // journal is dropped as each page arrives: the page you left can be
        // collected.
        try
        {
            while (ContentFrame.CanGoBack)
                ContentFrame.RemoveBackEntry();
        }
        catch (Exception ex)
        {
            App.Log.Debug($"main: could not clear the page journal — {ex.Message}");
        }

        // ContextIdle runs after rendering and animation, so this line is the
        // page on screen, not merely constructed. Two numbers: the page object
        // was ready at N, the click felt done at M — and what the process is
        // holding at that moment, because memory is a reported problem and a
        // number in the log beats a guess.
        if (e.Content is not null)
        {
            long ready = _navWatch.ElapsedMilliseconds;
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ContextIdle,
                () =>
                {
                    App.Log.Info(
                        $"main: {_currentTag} ready {ready} ms, shown {_navWatch.ElapsedMilliseconds} ms,"
                        + $" ws {WorkingSet.CurrentMb()} MB");

                    // The page is on screen, so its layout and its first frame
                    // are done: everything this navigation touched that the
                    // page does not keep is spare now. Pages are cheap to
                    // rebuild (13-60 ms measured), which makes the pages this
                    // pass frees worth more than the refault they cost.
                    WorkingSet.TrimFast();
                });
        }

        switch (e.Content)
        {
            case PlaceholderPage placeholder:
                placeholder.Configure(_currentTag);
                break;
        }
        UpdateStatusChip();
    }

    // ------------------------------------------------------------ channel

    /// <summary>
    /// Fill the channel picker with the installs found on this machine and
    /// restore the saved choice. The hub runs the same pattern for its source
    /// picker; the label carries the version so two installs of the same
    /// channel stay told apart.
    /// </summary>
    private async void LoadChannels()
    {
        IReadOnlyList<RobloxInstall> all;
        try
        {
            // Off the UI thread: this walks the disk, and it ran between the
            // shell's first paint and its entrance — the stutter on opening the
            // manager from the hub.
            all = await Task.Run(_scanner.Scan);
        }
        catch (Exception ex)
        {
            App.Log.Warn($"main: channel scan failed — {ex.Message}");
            return;
        }

        if (!IsLoaded)
            return;         // window closed while the scan ran

        var items = new List<ChannelItem>();
        foreach (var install in all)
            items.Add(new ChannelItem(install, install.DisplayName));

        _suppressChannelEvents = true;
        try
        {
            ChannelCombo.ItemsSource = items;

            int index = 0;
            int found = items.FindIndex(i =>
                string.Equals(i.Install.Id, App.Settings.LaunchSource, StringComparison.OrdinalIgnoreCase));
            if (found >= 0)
                index = found;

            ChannelCombo.SelectedIndex = items.Count > 0 ? index : -1;
        }
        finally
        {
            _suppressChannelEvents = false;
        }
    }

    /// <summary>
    /// The channel is which install LaunchConfiguredRoblox starts. Saved the
    /// moment it changes so the next launch — and the hub, which reads the same
    /// setting — already agree; the offsets cache is dropped because a different
    /// client build means different offsets.
    /// </summary>
    private void OnChannelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressChannelEvents)
            return;

        if (ChannelCombo.SelectedItem is ChannelItem item
            && !string.Equals(App.Settings.LaunchSource, item.Install.Id, StringComparison.OrdinalIgnoreCase))
        {
            App.Settings.LaunchSource = item.Install.Id;
            new SettingsStore().Save(App.Settings);
            App.Log.Info($"main: channel -> {item.Install.Id}");

            InjectionHost.InvalidateClientVersion();
        }

        UpdateStatusChip();
    }

    // ------------------------------------------------------------ status

    /// <summary>
    /// The chip used to ask the OS once, at navigation time, and then never
    /// again — so it went stale the moment Roblox started or closed. It is
    /// now driven by the watcher, which is already polling.
    /// </summary>
    private void UpdateStatusChip()
    {
        bool running = InjectionHost.IsRunning;
        StatusChip.Text = running
            ? "●  Roblox running"
            : "○  Roblox not running";
        StatusChip.Foreground = running
            ? (System.Windows.Media.Brush)FindResource("ZoxAccentLightBrush")
            : (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush");
    }

    // ------------------------------------------------------------ actions

    /// <summary>
    /// Save the flag list, then start Roblox.
    ///
    /// These two buttons were stubs for several phases — they said "arrives
    /// with the FastFlags page" long after that page existed. They now do the
    /// only honest version of what the label promises: persist what you have
    /// edited, then launch the install you picked in Settings. Injection stays
    /// on the FastFlags page, where the per-flag results are visible — this
    /// bar is about applying and starting, not about reporting.
    /// </summary>
    private void OnSaveAndLaunch(object sender, RoutedEventArgs e)
    {
        if (!SaveEverything())
            return;

        if (!LaunchConfiguredRoblox(out string message))
        {
            StatusChip.Text = message;
            ToastHost.Show(message, ToastKind.Error);
            return;
        }

        StatusChip.Text = message;
        UpdateStatusChip();

        // On-launch inject: apply the saved flags to the client we just
        // started, even when *Inject automatically* is off. Fire-and-forget;
        // failures land in the log, never on this click.
        _ = FirePostLaunchInjectAsync();

        // Save and Launch is a launch from the manager: the same auto mini /
        // auto close rule the hub follows applies here.
        WindowFlow.AfterLaunch();
    }

    /// <summary>
    /// What "Save and Launch" does after the client is on its way: wait for
    /// Roblox to appear, then push every pending flag through the shared gate.
    ///
    /// The gate is what makes this safe — it serialises this run against the
    /// watcher's auto-inject and any manual Inject click, so the same flag
    /// list can never be written twice at once. A second run that arrives
    /// after the first finds every flag already Ok and writes nothing.
    /// </summary>
    private static async Task FirePostLaunchInjectAsync()
    {
        try
        {
            // Give the client a moment to become visible to the process table.
            for (int i = 0; i < 25 && !InjectionHost.IsRunning; i++)
                await Task.Delay(200);

            var store = new FlagStore();
            store.Load();
            if (store.Flags.Count == 0)
            {
                App.Log.Info("launch: flag list is empty, nothing to inject");
                return;
            }

            var result = await InjectionHost.InjectAsync(store.Flags);
            App.Log.Ok($"launch: injected {result.Completed}/{store.Flags.Count} flag(s)");
        }
        catch (Exception ex)
        {
            App.Log.Error($"launch: post-launch inject failed — {ex.Message}");
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        bool saved = SaveEverything();

        StatusChip.Text = saved
            ? "Saved."
            : "Could not write settings.json or flags.json — check permissions on the Zox data folder.";

        ToastHost.Show(StatusChip.Text, saved ? ToastKind.Ok : ToastKind.Error);
    }

    /// <summary>
    /// Persist everything a Save button is ever expected to persist.
    ///
    /// Both halves, on purpose. There are three buttons in this app whose
    /// label is "Save" — this bar, the Settings page header, and Presets —
    /// and a user who has just flipped a toggle has no way to know which one
    /// owns it. So every one of them writes both files. That is cheap (two
    /// small atomic writes) and it makes "did I press the right Save?" a
    /// question that cannot have a wrong answer.
    /// </summary>
    private bool SaveEverything()
    {
        bool settingsOk = SaveSettings();
        bool flagsOk = SaveFlags();
        return settingsOk && flagsOk;
    }

    /// <summary>Persist settings.json. False (and a reason on screen) on failure.</summary>
    private bool SaveSettings()
    {
        try
        {
            // A control edited less than half a second ago has not reached
            // App.Settings yet (the page debounces). Clicking Save is still a
            // "save what I see" promise, so flush the page first.
            if (ContentFrame.Content is SettingsPage settingsPage)
                settingsPage.CommitNow();

            bool ok = new SettingsStore().Save(App.Settings);
            App.Log.Info(ok ? "main: saved settings" : "main: settings SAVE FAILED");

            if (!ok)
                StatusChip.Text = "Could not write settings.json.";

            return ok;
        }
        catch (Exception ex)
        {
            App.Log.Error($"main: settings save threw — {ex.Message}");
            StatusChip.Text = $"Could not save settings: {ex.Message}";
            return false;
        }
    }

    /// <summary>Persist flags.json. False (and a reason on screen) on failure.</summary>
    private bool SaveFlags()
    {
        try
        {
            // The shared store is the list the pages edit. Re-reading the file
            // here used to replace it with the last saved copy, throwing away
            // a value typed on the Flag Manager but not yet written.
            var store = FlagStore.Shared;
            bool ok = store.Save();
            App.Log.Info(ok
                ? $"main: saved {store.Flags.Count} flag(s)"
                : "main: flags SAVE FAILED");

            if (!ok)
                StatusChip.Text = "Could not write flags.json.";

            return ok;
        }
        catch (Exception ex)
        {
            App.Log.Error($"main: save threw — {ex.Message}");
            StatusChip.Text = $"Could not save flags: {ex.Message}";
            return false;
        }
    }

    /// <summary>Start the install named by the saved LaunchSource setting.</summary>
    private bool LaunchConfiguredRoblox(out string message)
    {
        var scanner = new BootstrapperScanner();

        var install = App.Settings.LaunchSource == "custom"
            && !string.IsNullOrWhiteSpace(App.Settings.CustomRobloxPath)
                ? scanner.Resolve("custom", App.Settings.CustomRobloxPath)
                : null;

        install ??= scanner.Scan().FirstOrDefault(i =>
            string.Equals(i.Id, App.Settings.LaunchSource, StringComparison.OrdinalIgnoreCase));

        install ??= scanner.Scan().FirstOrDefault();

        if (install is null)
        {
            message = "No Roblox installation found — pick one in Settings.";
            App.Log.Warn("main: Save and Launch — no install found");
            return false;
        }

        // Launch-time flags, written BEFORE the process starts: the client
        // reads ClientAppSettings.json during startup, so a write afterwards
        // is a file edit the running game never looks at. A failure here does
        // not block the launch — the game still starts, just without these.
        if (App.Settings.LaunchFlagsEnabled)
        {
            var store = new FlagStore();
            store.Load();
            if (ClientAppSettings.Write(install, store.Flags, out string flagsMessage))
                App.Log.Ok($"main: {flagsMessage}");
            else
                App.Log.Warn($"main: {flagsMessage}");
        }

        try
        {
            Process.Start(new ProcessStartInfo(install.ExecutablePath, "--app")
            {
                UseShellExecute = false,
            });

            message = $"Launched {install.DisplayName}";
            App.Log.Info($"main: launched {install.ExecutablePath} --app");
            return true;
        }
        catch (Exception ex)
        {
            message = $"Could not launch: {ex.Message}";
            App.Log.Error($"main: launch failed — {ex.Message}");
            return false;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        // Navigating away mid-transition would leave _transitioning latched
        // forever if the outgoing page were still animating.
        _transitioning = false;
        Close();
    }

    // ------------------------------------------------------------ mini mode

    /// <summary>The bottom bar's Mini mode button: hand the screen to the
    /// light background window from anywhere, not just after a launch.</summary>
    private void OnMiniMode(object sender, RoutedEventArgs e) => HandOffToMini();

    /// <summary>
    /// Show the compact window and close this shell.
    ///
    /// The management itself never lived in a window, so nothing moves except
    /// what is drawn. The skin is a static decoded bitmap held process-wide;
    /// the compact window draws none, so release it on the way out — reopening
    /// the manager loads it again. CompactWindow shows itself BEFORE this
    /// returns, so the swap cannot leave the process window-less.
    /// </summary>
    private void HandOffToMini()
    {
        App.Log.Info("main: handing off to mini mode");

        Skin.Release();

        var compact = new CompactWindow();
        compact.Show();
        Close();
    }

    // --------------------------------------------------------- sidebar fill

    /// <summary>
    /// Round the hover and selection fills in the rail.
    ///
    /// WPF-UI 3.0.5 draws both with a Border named "MainBorder" inside
    /// NavigationViewItem's template, with a square CornerRadius taken from a
    /// StaticResource. StaticResource resolves inside the template's OWN
    /// dictionary before anything this window declares, so overriding
    /// ControlCornerRadius app-wide changes nothing — measured: the band stayed
    /// exactly 12..207 on every row. The only handle that works is the border
    /// itself, addressed by the name its template gives it rather than by
    /// guessing at shapes.
    ///
    /// A local value outranks a template trigger, so this survives an item
    /// going active, inactive and hovered afterwards.
    /// </summary>
    private void RoundNavItemFills()
    {
        foreach (var entry in Nav.MenuItems)
        {
            if (entry is not NavigationViewItem item)
                continue;

            // Hooked, not just applied once: an entry realized later (pane
            // rebuild, theme reload) gets the same treatment.
            item.Loaded += (_, _) => RoundItemFill(item);
            RoundItemFill(item);
        }
    }

    private static void RoundItemFill(NavigationViewItem item)
    {
        if (FindByName(item, "MainBorder") is Border border)
            border.CornerRadius = new CornerRadius(6);
    }

    /// <summary>Depth-first search for a named element in the visual tree.</summary>
    private static DependencyObject? FindByName(DependencyObject root, string name)
    {
        if (root is FrameworkElement { Name: var n } fe && n == name)
            return fe;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindByName(VisualTreeHelper.GetChild(root, i), name) is { } hit)
                return hit;
        }

        return null;
    }

    // ------------------------------------------------------------ chrome

    /// <summary>
    /// Skip link: jump past the rail straight to the page. It is the first
    /// focusable element in the window, so keyboard users do not have to tab
    /// through the whole sidebar to reach the content.
    /// </summary>
    private void OnSkipToContent(object sender, RoutedEventArgs e)
    {
        try
        {
            ContentFrame.Focus();
        }
        catch (InvalidOperationException)
        {
            // Frame not laid out yet — best effort, same as the hub's link.
        }
    }

    /// <summary>
    /// Keep the page content inside the content panel's rounded corners.
    ///
    /// WPF clips to rectangles: <c>Border.ClipToBounds</c> has no idea the
    /// panel has 18px radii, so a page's scrollbar or a row-hover fill reaching
    /// the bottom-right corner would paint straight past the curve. The clip
    /// tracks the panel's real size (which changes on resize and on pane
    /// collapse) and insets 1px for the hairline border.
    /// </summary>
    private void OnContentPanelSizeChanged(object sender, SizeChangedEventArgs e)
    {
        const double border = 1;   // ContentPanel.BorderThickness
        double w = ContentPanel.ActualWidth - border * 2;
        double h = ContentPanel.ActualHeight - border * 2;

        if (w <= 0 || h <= 0)
        {
            ContentFrame.Clip = null;
            return;
        }

        double radius = ContentPanel.CornerRadius.TopLeft - border;
        ContentFrame.Clip = new RectangleGeometry(
            new Rect(border, border, w, h), radius, radius);
    }

    /// <summary>
    /// Drag the window by its titlebar.
    ///
    /// WPF-UI's TitleBar has its own drag handling, but this window spent
    /// several phases with a titlebar that was never rendered at all, and the
    /// symptom — a window nobody can move — is easy to mistake for a
    /// rendering glitch rather than a missing feature. So the drag is wired
    /// explicitly here and does not depend on the library's internals.
    ///
    /// Any left press that did not land on something interactive moves the
    /// window; the caption buttons keep their own behaviour.
    /// </summary>
    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (FindInteractiveAncestor(e.OriginalSource as DependencyObject) is not null)
            return;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // Button already released before DragMove ran - nothing to move.
        }
    }

    /// <summary>
    /// Walk up from the pressed element looking for anything that wants the
    /// click for itself. A drag that starts on the close button would close
    /// the window and try to move it at the same time.
    /// </summary>
    private static DependencyObject? FindInteractiveAncestor(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ButtonBase or ToggleButton or TextBoxBase or ScrollBar
                or ComboBox or Slider)
            {
                return node;
            }

            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return null;
    }
}