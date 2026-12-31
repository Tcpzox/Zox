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
/// Main shell: a custom grouped sidebar (radio leaves + accordion category
/// toggles), the titlebar, and the bottom command bar hosting pages in a
/// Frame. Navigation is driven from code-behind so destination tags, active
/// row state and category open state all share the same <see cref="GoToPage"/>
/// path, whether the click came from a sidebar row, feature search, or the hub.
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

    // Sidebar index, built once in the constructor from the XAML controls.
    // Leaf rows are RadioButtons keyed by destination tag; category toggles
    // and their child panels are keyed by category name. At most one category
    // is open at a time (accordion).
    private readonly Dictionary<string, RadioButton> _navItems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ToggleButton> _navCategories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StackPanel> _navCategoryPanels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _navTagCategory = new(StringComparer.Ordinal);

    // Which sidebar category is meant to be open. Kept beside the controls so
    // an animated open/close is not restarted every time a page inside the
    // same category is clicked. null means every category is closed.
    private string? _openCategory;
    private bool _navCategoryInitialised;

    /// <summary>True while <see cref="LoadChannels"/> pushes items into the
    /// combo, so the population itself does not re-save the settings.</summary>
    private bool _suppressChannelEvents;

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;
        BuildNavIndex();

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
        Skin.BindTint(SkinTint);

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
        // Every surface above the base layer is transparent. In pure mode the
        // window's own black is the lowest layer; in image mode the artwork
        // and the overlay tint are. Nothing on top fills in a dark plate, so
        // the same base shows through the rail, the page and every card.
        ContentPanel.Background = Brushes.Transparent;
        RailSurface.Background = Brushes.Transparent;
    }

    /// <summary>Bring the manager forward on a given page. Called by the hub.</summary>
    public void ShowPage(string tag)
    {
        if (!IsVisible)
            Show();
        Activate();
        GoToPage(tag);
    }

    /// <summary>
    /// Bring the manager forward on Settings -> Roblox, scrolled to the
    /// Reinstall Roblox row. Called by the hub's Install Roblox button.
    /// </summary>
    public void ShowSettingsRoblox()
    {
        if (!IsVisible)
            Show();
        Activate();

        if (_currentTag == "Settings" && ContentFrame.Content is Pages.SettingsPage current)
        {
            current.FindOption("Reinstall Roblox", robloxTab: true);
            return;
        }

        _pendingFindEntry = new SearchEntry(
            "Reinstall Roblox", "Download the latest Roblox client", "Settings",
            Find: "Reinstall Roblox", RobloxTab: true);
        GoToPage("Settings");
    }

    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    // ------------------------------------------------------- feature search

    /// <summary>One hit in the global feature/option search.</summary>
    private sealed record SearchEntry(
        string Title, string Subtitle, string Tag,
        string? Find = null, bool RobloxTab = false, string? Keywords = null);

    /// <summary>Result waiting for its page to finish navigating, then scrolled to.</summary>
    private SearchEntry? _pendingFindEntry;

    /// <summary>Curated index of pages and the options users look for by name.</summary>
    private static readonly List<SearchEntry> SearchCatalog = BuildSearchCatalog();

    private static List<SearchEntry> BuildSearchCatalog()
    {
        var list = new List<SearchEntry>
        {
            // Pages
            new("Overview", "Status, quick actions and what Zox is doing", "Overview", Keywords: "home start dashboard status"),
            new("Multi", "Multi-account launcher: save accounts and open them together", "Multi", Keywords: "accounts alts multi instance roblox cookies launch"),
            new("Quick Launch", "Pinned places, public server browser and auto-rejoin", "Launch", Keywords: "quick launch favourites favorites pins server hop rejoin join code private server deep link"),
            new("Flag Manager", "Import, edit, inject and undo your flag list", "FastFlags", Keywords: "flags inject list undo import"),
            new("Fast Flags", "Local ClientAppSettings flags without injection", "FlagEditor", Keywords: "clientappsettings launch flags"),
            new("Offsets", "Update or dump the flag and struct offset tables", "Offsets", Keywords: "dump struct table"),
            new("Blacklist", "Flags Zox must never write", "Blacklist", Keywords: "skip blocked"),
            new("Presets", "Save and load flag sets", "Presets", Keywords: "profile sets"),
            new("Community", "Shared flag lists and struct offsets", "Community", Keywords: "board posts share"),
            new("Listfix", "Clean and repair a flag list", "ListFix", Keywords: "list fix repair clean"),
            new("Tweaks", "Windows tweaks, one toggle each", "Tweaks", Keywords: "windows performance privacy"),
            new("Unfair", "Movement, aimbot, ESP, freeze, noclip and network tools", "Unfair", Keywords: "cheats aimbot esp noclip freeze snap tap desync"),
            new("Logs", "Logs, support bundle and the device report", "Logs", Keywords: "errors diagnostics device report bundle support"),
            new("Test", "Health check, live write method test and injection doctor", "Test", Keywords: "health doctor diagnostics method test working"),
            new("Updates", "Check for and install Zox updates", "Updates", Keywords: "update version github"),
            new("Settings", "Engine, offsets, launch, appearance and community options", "Settings", Keywords: "options preferences"),
            new("About", "Version, links and credits", "About", Keywords: "info donate"),

            // Settings - Zox tab
            new("Write method", "Memory write path: Auto, NtWrite, Win32, VPEX, NtProtect, direct or indirect syscall", "Settings", "Write method", Keywords: "engine injection syscall ntprotect vpex win32 indirect"),
            new("Panic key", "Global Restore Everything key (F10 by default)", "Settings", "Panic key", Keywords: "panic restore emergency hotkey undo"),
            new("Preview before inject", "Show the dry-run diff preview before every inject", "Settings", "Preview before inject", Keywords: "preview dry run diff"),
            new("Verify writes", "Re-read and repair every value after writing", "Settings", "Verify writes", Keywords: "engine retry"),
            new("VPEX bypass", "Write through protected memory when needed", "Settings", "VPEX bypass", Keywords: "engine protection"),
            new("Fuzzy offsets", "Allow partial flag-name matches", "Settings", "Fuzzy offsets", Keywords: "engine match"),
            new("Inject automatically", "Inject when Roblox starts", "Settings", "Inject automatically", Keywords: "auto inject start"),
            new("Batch size", "How many writes go out in one batch", "Settings", "Batch size", Keywords: "delay pace"),
            new("Offset source", "Where Update Offsets fetches from", "Settings", "Offset source", Keywords: "offsets table source"),
            new("Match my Roblox version", "Prefer the table for the installed build", "Settings", "Match my Roblox version", Keywords: "offsets version"),
            new("Custom table URL", "Use your own offset table address", "Settings", "Custom table URL", Keywords: "offsets url"),
            new("Current table", "Show and refresh the loaded offset table", "Settings", "Current table", Keywords: "offsets refresh"),
            new("Keep re-asserting", "Rewrite flags Roblox changed back", "Settings", "Keep re-asserting", Keywords: "reassert verify"),
            new("Re-assert forever", "Keep re-asserting until Undo", "Settings", "Re-assert forever", Keywords: "reassert"),
            new("Re-assert interval", "Time between re-assert checks", "Settings", "Re-assert interval", Keywords: "reassert ms"),
            new("FPS uncap", "Remove Roblox's 60 FPS cap", "Settings", "FPS uncap", RobloxTab: true, Keywords: "fps performance framerate"),
            new("Target FPS", "FPS value written to GlobalBasicSettings", "Settings", "Target FPS", RobloxTab: true, Keywords: "fps framerate cap"),
            new("Discord Rich Presence", "Show Zox and play time on Discord", "Settings", "Discord Rich Presence", RobloxTab: true, Keywords: "discord status"),
            new("Discord application ID", "Your own Discord app id", "Settings", "Discord application ID", RobloxTab: true, Keywords: "discord presence"),
            new("Roblox play time", "Track how long you play", "Settings", "Roblox play time", RobloxTab: true, Keywords: "playtime"),
            new("Roblox installation", "Pick the install Launch uses", "Settings", "Roblox installation", RobloxTab: true, Keywords: "launch path"),
            new("Apply flags on launch", "Write ClientAppSettings before launch", "Settings", "Apply flags on launch", RobloxTab: true, Keywords: "launch fflags"),
            new("Auto mini mode after launch", "Shrink Zox when Roblox starts", "Settings", "Auto mini mode after launch", RobloxTab: true, Keywords: "launch mini"),
            new("Auto close after launch", "Hide Zox to the tray when Roblox starts", "Settings", "Auto close after launch", RobloxTab: true, Keywords: "launch tray"),
            new("Tray icon", "Show the Zox icon in the notification area", "Settings", "Tray icon", RobloxTab: true, Keywords: "background tray"),
            new("Roblox priority", "Set the Roblox process priority", "Settings", "Roblox priority", RobloxTab: true, Keywords: "launch performance"),
            new("Roblox channel", "Roblox release channel", "Settings", "Roblox channel", RobloxTab: true, Keywords: "launch stable"),
            new("Clean Roblox cache", "Remove the Roblox cache folder", "Settings", "Clean Roblox cache", RobloxTab: true, Keywords: "cleaner cache"),
            new("Zox logs", "Log options", "Settings", "Zox logs", RobloxTab: true, Keywords: "logs cleaner"),
            new("Reinstall Roblox", "Download and install the latest production Roblox client", "Settings", "Reinstall Roblox", RobloxTab: true, Keywords: "repair fix install client store"),
            new("Install an older build", "Install a previous WindowsPlayer release (ban risk)", "Settings", "Install an older build", RobloxTab: true, Keywords: "downgrade version older"),
            new("Background", "Pure black or custom artwork", "Settings", "Background", Keywords: "appearance theme image"),
            new("Artwork", "Choose a background image", "Settings", "Artwork", Keywords: "appearance image wallpaper"),
            new("Image opacity", "How strong the artwork shows", "Settings", "Image opacity", Keywords: "appearance opacity"),
            new("Image blur", "Blur the artwork only", "Settings", "Image blur", Keywords: "appearance blur"),
            new("Overlay tint", "Colour over the artwork", "Settings", "Overlay tint", Keywords: "appearance colour color tint"),
            new("Tint strength", "How strong the overlay tint is", "Settings", "Tint strength", Keywords: "appearance tint opacity"),
            new("Reset appearance", "Put appearance controls back to defaults", "Settings", "Reset appearance", Keywords: "appearance default reset"),
            new("Log lines to show", "What the Logs page opens with", "Settings", "Log lines to show", Keywords: "logs filter"),
            new("Animations", "Page and window motion", "Settings", "Animations", Keywords: "motion"),
            new("Transition time", "How long a page takes to settle", "Settings", "Transition time", Keywords: "motion speed"),
            new("Notifications", "Small corner card after an action", "Settings", "Notifications", Keywords: "toasts"),
            new("Stream mode", "Hide paths and internal details", "Settings", "Stream mode", Keywords: "privacy stream"),
            new("Board address", "Community board URL", "Settings", "Board address", Keywords: "community board url"),
            new("Admin key", "Owner key for community tools", "Settings", "Admin key", Keywords: "community owner"),

            // Settings - Roblox tab
            new("Texture detail (NVIDIA)", "LOD bias slider and Default / Apply buttons", "Settings", "Texture detail (NVIDIA)", RobloxTab: true, Keywords: "nvidia texture blurry sharp lod"),
            new("Default texture detail", "Set NVIDIA texture detail back to default", "Settings", "Texture detail (NVIDIA)", RobloxTab: true, Keywords: "nvidia reset default"),

            // Unfair
            new("Snap Tap", "Priority key groups", "Unfair", "Snap Tap", Keywords: "movement keys"),
            new("Auto clicker", "Automatic clicking with a hotkey", "Unfair", "Auto clicker", Keywords: "clicker cps"),
            new("Key macro", "Record and replay keys", "Unfair", "Key macro", Keywords: "macro keys"),
            new("Item desync", "Hold the hotkey to swap the hotbar slot and desync the held item", "Unfair", "Item desync", Keywords: "desync item hotbar slot swap macro"),
            new("Noclip", "Walk through walls", "Unfair", "Noclip", Keywords: "cheat noclip"),
            new("Freeze Roblox", "Pause the Roblox process", "Unfair", "Freeze Roblox", Keywords: "freeze cheat"),
            new("Aimbot", "Aim assist with hotkey and smoothing", "Unfair", "Aimbot", Keywords: "cheat aim"),
            new("ESP", "Player boxes through walls", "Unfair", "ESP", Keywords: "cheat esp boxes"),
            new("Field of view", "Camera FOV", "Unfair", "Field of view", Keywords: "camera fov"),
            new("Walk speed", "Change walk speed", "Unfair", "Walk speed", Keywords: "movement speed"),
            new("Jump power", "Change jump strength", "Unfair", "Jump power", Keywords: "movement jump"),
            new("Lag switch", "Burst firewall block for Roblox", "Unfair", "Lag switch", Keywords: "network lag firewall"),
            new("Character desync", "Hold your server position while moving locally", "Unfair", "Character desync", Keywords: "desync server position hold outbound network windivert hotkey"),
            new("Fake lag", "Delay outbound packets by 50-500 ms while active", "Unfair", "Fake lag", Keywords: "fake lag ping spike delay network windivert"),
            new("Triggerbot", "Click when another player is under the crosshair", "Unfair", "Triggerbot", Keywords: "triggerbot auto fire click aim crosshair combat"),
            new("ESP extras", "Object labels, radar, player list, tracer origin and colour rule", "Unfair", "Player list overlay", Keywords: "esp objects radar player list colour color rule tracers"),
            new("Auto-AFK", "Nudge the mouse every few minutes while Roblox is focused", "Unfair", "Auto-AFK", Keywords: "afk idle kick nudge mouse"),
            new("Hotkeys", "All feature hotkeys in one list with conflict warnings", "Unfair", "Hotkeys", Keywords: "hotkey keybind conflict bind key list"),
            new("Unfair presets", "Save Unfair settings and auto-apply them per place", "Unfair", "Unfair presets", Keywords: "preset unfair per place auto apply"),
            new("Auto-rejoin", "Reopen the last place when Roblox disconnects", "Launch", "Auto-rejoin", Keywords: "rejoin disconnect auto launch"),
            new("Server browser", "Fetch public servers and join one", "Launch", "Server hop", Keywords: "server hop browser join job id ping"),
            new("Flags without memory", "Write flags via client settings instead", "Unfair", "Flags without memory", Keywords: "launch flags"),

            // Offsets page actions
            new("Update flag offsets", "Fetch the flag offset table", "Offsets", Keywords: "offsets flag update"),
            new("Update struct offsets", "Fetch the struct offset table for your build", "Offsets", Keywords: "offsets struct update"),
            new("Dump locally", "Scan the running Roblox client for struct offsets", "Offsets", Keywords: "offsets dump struct"),

            // Logs page actions
            new("Copy diagnostics", "Copy device report, versions, offset tables and last log lines", "Logs", Keywords: "logs report bug copy device support bundle"),
            new("Clear log", "Clear the in-memory and today's log file", "Logs", Keywords: "logs clear"),

            // Updates
            new("Automatic updates", "Check for and install updates on start", "Updates", "Automatic updates", Keywords: "update auto"),
        };
        return list;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            GlobalSearchBox.Focus();
            GlobalSearchBox.SelectAll();
            e.Handled = true;
        }
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        string q = GlobalSearchBox.Text.Trim();
        SearchPlaceholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (q.Length == 0)
        {
            SearchResultsPanel.Visibility = Visibility.Collapsed;
            SearchResultsList.ItemsSource = null;
            return;
        }

        string[] tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = SearchCatalog
            .Where(entry => tokens.All(t => MatchesSearch(entry, t)))
            .OrderBy(entry => entry.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0
                : entry.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .Take(12)
            .ToList();

        SearchResultsList.ItemsSource = matches;
        SearchEmpty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchResultsPanel.Visibility = Visibility.Visible;
        SearchResultsList.SelectedIndex = matches.Count > 0 ? 0 : -1;
    }

    private static bool MatchesSearch(SearchEntry entry, string token) =>
        entry.Title.Contains(token, StringComparison.OrdinalIgnoreCase)
        || entry.Subtitle.Contains(token, StringComparison.OrdinalIgnoreCase)
        || (entry.Keywords?.Contains(token, StringComparison.OrdinalIgnoreCase) ?? false);

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        int count = SearchResultsList.Items.Count;
        if (e.Key == Key.Down && count > 0)
        {
            int next = Math.Min(count - 1, SearchResultsList.SelectedIndex + 1);
            SearchResultsList.SelectedIndex = next;
            SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && count > 0)
        {
            int prev = Math.Max(0, SearchResultsList.SelectedIndex - 1);
            SearchResultsList.SelectedIndex = prev;
            SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && count > 0)
        {
            if ((SearchResultsList.SelectedItem as SearchEntry
                 ?? SearchResultsList.Items[0] as SearchEntry) is { } pick)
                OpenSearchEntry(pick);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseSearch();
            e.Handled = true;
        }
    }

    private void OnSearchResultClick(object sender, MouseButtonEventArgs e)
    {
        var container = ItemsControl.ContainerFromElement(
            SearchResultsList, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (container?.DataContext is SearchEntry entry)
        {
            OpenSearchEntry(entry);
            e.Handled = true;
        }
    }

    private void OnSearchLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Clicking a result moves focus to the list; do not close before the
        // click lands.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (!GlobalSearchBox.IsKeyboardFocusWithin
                && !SearchResultsList.IsKeyboardFocusWithin)
                CloseSearch();
        });
    }

    private void CloseSearch()
    {
        SearchResultsPanel.Visibility = Visibility.Collapsed;
        if (GlobalSearchBox.Text.Length > 0)
            GlobalSearchBox.Text = "";
        SearchPlaceholder.Visibility = Visibility.Visible;
    }

    private void OpenSearchEntry(SearchEntry entry)
    {
        CloseSearch();
        _pendingFindEntry = entry;

        if (entry.Tag == _currentTag && ContentFrame.Content is FrameworkElement current)
        {
            ApplyPendingFind(current);
            return;
        }

        GoToPage(entry.Tag);
    }

    private void ApplyPendingFind(FrameworkElement page)
    {
        SearchEntry? entry = _pendingFindEntry;
        _pendingFindEntry = null;
        if (entry is null)
            return;

        if (page is SettingsPage settings)
        {
            settings.FindOption(entry.Find ?? entry.Title, entry.RobloxTab);
            return;
        }

        if (!string.IsNullOrEmpty(entry.Find))
            ScrollToLabel(page, entry.Find);
    }

    private void ScrollToLabel(DependencyObject root, string label)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.Controls.TextBlock tb
                && tb.Text.Contains(label, StringComparison.OrdinalIgnoreCase))
            {
                tb.BringIntoView();
                return;
            }
            ScrollToLabel(child, label);
        }
    }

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

        // The rail builds itself row by row (pinned items + category headers).
        // A short cascade makes the sidebar feel assembled rather than switched
        // on and leaves the page's entrance as the only large fade on screen.
        var navRows = SidebarNav.Children
            .OfType<FrameworkElement>()
            .ToList();
        Motion.EnterStaggered(navRows, firstDelayMs: 40, stepMs: 22, rise: 6);

        // First run lands on Test so the health-check banner is the first thing
        // seen; after that the landing page is Overview. If the hub already
        // asked for a page, GoToPage has opened its category and set its row.
        string landingChoice = App.Settings.HealthCheckDone ? "Overview" : "Test";
        if (_currentTag.Length == 0 && _navItems.ContainsKey(landingChoice))
        {
            SetOpenCategory(_navTagCategory.TryGetValue(landingChoice, out string? category) ? category : null);
            SetActiveNav(landingChoice);
            Navigate(landingChoice);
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

        SetActiveNav(tag);
        if (_navTagCategory.TryGetValue(tag, out string? category))
            SetOpenCategory(category);

        Navigate(tag);
        App.Log.Info($"main: nav -> {tag}");
    }

    // ------------------------------------------------------------ sidebar

    private void BuildNavIndex()
    {
        foreach (var child in SidebarNav.Children)
        {
            if (child is RadioButton { Tag: string tag } item && tag.Length > 0)
                _navItems[tag] = item;
        }
        RegisterNavCategory("Flags", CategoryFlags, GroupFlags);
        RegisterNavCategory("Tools", CategoryTools, GroupTools);
        RegisterNavCategory("System", CategorySystem, GroupSystem);
    }

    private void RegisterNavCategory(string name, ToggleButton header, StackPanel panel)
    {
        _navCategories[name] = header;
        _navCategoryPanels[name] = panel;
        foreach (var child in panel.Children.OfType<RadioButton>())
        {
            if (child.Tag is not string tag || tag.Length == 0)
                continue;
            _navItems[tag] = child;
            _navTagCategory[tag] = name;
        }
    }

    private void OnNavItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && tag.Length > 0)
            GoToPage(tag);
    }

    /// <summary>
    /// Accordion category header: opening one category closes all the others;
    /// clicking the open category closes it too.
    /// </summary>
    private void OnNavCategoryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string name } header)
            return;
        SetOpenCategory(header.IsChecked == true ? name : null);
    }

    private void SetOpenCategory(string? openName)
    {
        // Navigating between pages in the same category must not replay the
        // open motion: the accordion only moves when the open category changes.
        if (_navCategoryInitialised &&
            string.Equals(_openCategory, openName, StringComparison.Ordinal))
            return;

        _navCategoryInitialised = true;
        _openCategory = openName;

        foreach (var (name, header) in _navCategories)
            header.IsChecked = string.Equals(name, openName, StringComparison.Ordinal);
        foreach (var (name, panel) in _navCategoryPanels)
        {
            Motion.Accordion(panel, string.Equals(name, openName, StringComparison.Ordinal));
        }
    }

    private void SetActiveNav(string tag)
    {
        foreach (var (name, item) in _navItems)
            item.IsChecked = string.Equals(name, tag, StringComparison.Ordinal);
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
            "Multi" => PageUri("MultiPage"),
            "Launch" => PageUri("QuickLaunchPage"),
            "FastFlags" => PageUri("FastFlagsPage"),
            "Blacklist" => PageUri("BlacklistPage"),
            "Updates" => PageUri("UpdatePage"),
            "Settings" => PageUri("SettingsPage"),
            "About" => PageUri("AboutPage"),
            "Presets" => PageUri("PresetsPage"),
            "Community" => PageUri("CommunityPage"),
            "ListFix" => PageUri("ListFixPage"),
            "FlagEditor" => PageUri("FlagEditorPage"),
            "Offsets" => PageUri("OffsetsPage"),
            "Logs" => PageUri("LogsPage"),
            "Test" => PageUri("TestPage"),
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
        {
            Motion.Enter(arriving, delayMs: 0, rise: 12);
            if (_pendingFindEntry is not null)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                    () => ApplyPendingFind(arriving));
        }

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
            // Listfix test mode: Save and Launch must not inject the whole list.
            if (App.Settings.ListFixTestMode)
            {
                App.Log.Info("launch: Listfix test mode is on — post-launch inject skipped");
                return;
            }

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