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
    private Uri _pendingPage = PageUri("HomePage");

    /// <summary>True while the outgoing page is blurring away.</summary>
    private bool _transitioning;

    /// <summary>The open manager window, if any. The launcher hub calls
    /// <see cref="ShowPage"/> on this instead of constructing a new window per
    /// card click, which used to leave a stack of identical windows behind.</summary>
    public static MainWindow? Instance { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        // 0.45 keeps the artwork far enough back that the flag table and row
        // text stay readable; the hub shows the same image at full strength.
        Skin.Bind(SkinImage, scale: 0.45);
        Instance = this;

        // Fires on the watcher's thread — hop to the UI thread before touching
        // any element, or this is a cross-thread InvalidOperationException.
        InjectionHost.RobloxStatusChanged += (_, _) => Dispatcher.Invoke(UpdateStatusChip);

        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            if (ReferenceEquals(Instance, this))
                Instance = null;
        };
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
        // Round all four window corners — the hub does the same. The system
        // only rounds the top pair of a chromeless window; without this the
        // shell sits on two square feet next to a seamless content panel.
        DwmCorner.SetRound(new WindowInteropHelper(this).Handle);

        // Every sidebar entry drives navigation itself — see the class remarks
        // for why SelectionChanged is unusable here.
        foreach (var entry in Nav.MenuItems)
        {
            if (entry is not NavigationViewItem item)
                continue;                       // NavigationViewItemHeader

            string tag = item.TargetPageTag ?? "Home";
            item.Click += (_, _) => GoToPage(tag);
        }

        RoundNavItemFills();

        // the whole shell resolves from blurred to sharp
        Motion.Enter(Nav, delayMs: 0, blurRadius: 10, rise: 0);

        // land on Home — unless the hub already asked for a specific page
        // before we finished loading.
        if (_currentTag.Length == 0
            && Nav.MenuItems.Count > 0 && Nav.MenuItems[0] is NavigationViewItem first)
        {
            first.IsActive = true;
            Navigate("Home");
        }
        UpdateStatusChip();
        App.Log.Info($"main: shell opened (v{AppVersion})");
    }

    // ------------------------------------------------------------ navigation

    /// <summary>Activate a sidebar entry and show its page.</summary>
    private void GoToPage(string tag)
    {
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

    /// <summary>Go to a page by tag; used by Home's quick actions.</summary>
    private void SelectByTag(string tag)
    {
        bool known = false;
        foreach (var entry in Nav.MenuItems)
        {
            if (entry is NavigationViewItem item && item.TargetPageTag == tag)
            {
                known = true;
                break;
            }
        }

        // A quick action is allowed to name a page that has no sidebar entry
        // yet — fall back to plain frame navigation rather than silently doing
        // nothing, which is exactly how this bug stayed invisible for so long.
        if (known)
            GoToPage(tag);
        else
        {
            Navigate(tag);
            App.Log.Info($"main: nav -> {tag} (no sidebar entry)");
        }
    }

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
            "Home" => PageUri("HomePage"),
            "FastFlags" => PageUri("FastFlagsPage"),
            "Settings" => PageUri("SettingsPage"),
            "About" => PageUri("AboutPage"),
            "Presets" => PageUri("PresetsPage"),
            "FlagEditor" => PageUri("FlagEditorPage"),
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

        // every page resolves from blurred to sharp as it arrives
        if (e.Content is FrameworkElement arriving)
            Motion.Enter(arriving, delayMs: 0, blurRadius: 8, rise: 10);

        switch (e.Content)
        {
            case PlaceholderPage placeholder:
                placeholder.Configure(_currentTag);
                break;
            case HomePage home:
                // Frame caches pages, so re-navigating to Home hands back the
                // same instance. Unsubscribe first or every visit stacks
                // another handler and a quick action fires N times.
                home.NavigateRequested -= SelectByTag;
                home.NavigateRequested += SelectByTag;
                break;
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
            return;
        }

        StatusChip.Text = message;
        UpdateStatusChip();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        StatusChip.Text = SaveEverything()
            ? "Saved."
            : "Could not write settings.json or flags.json — check permissions on the Zox data folder.";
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
            var store = new FlagStore();
            store.Load();              // pick up edits made on the page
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
            border.CornerRadius = new CornerRadius(7);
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