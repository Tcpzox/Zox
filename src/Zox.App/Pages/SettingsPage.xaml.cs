using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Zox.App.Windows;
using System.Net.Http;
using Zox.Core.Deployment;
using Zox.Core.Input;
using Zox.Core.Launch;
using Zox.Core.Memory;
using Zox.Core.Nvidia;
using Zox.Core.Offsets;
using Zox.Core.Presence;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Settings (Phase 8). Binds directly to the single <see cref="ZoxSettings"/>
/// instance the app runs on — the same one the injection engine reads — rather
/// than keeping a private copy that would drift.
///
/// THERE IS NO SAVE BUTTON ON THIS PAGE. There used to be one, in this page's
/// header, and the shell already has a Save in its bottom bar. Two buttons with
/// the same label and different jobs is exactly how "my setting did not save"
/// happens, so the header button is gone and the bottom-bar Save now covers
/// everything — it already wrote both settings.json and flags.json.
///
/// The controls write through on their own anyway, half a second after you
/// change them, so the Save button is a convenience rather than a
/// requirement. That is not a nicety: flipping a toggle, pressing the wrong
/// Save and closing the app used to throw the change away, which is precisely
/// what "settings aren't saving" means to the person hitting it.
///
/// The debounce is what makes write-through safe. The engine reads
/// <see cref="App.Settings"/> live, so committing on every keystroke would feed
/// it half-typed numbers ("5" on the way to "500"). Half a second of quiet
/// commits the finished value; leaving the page commits whatever is on screen.
/// </summary>
public partial class SettingsPage : UserControl
{
    private readonly SettingsStore _store = new();
    private readonly BootstrapperScanner _scanner = new();
    private static readonly HttpClient Http = new();
    private readonly CacheCleaner _cleaner = new();
    private readonly DispatcherTimer _commitTimer;

    private bool _loading = true;
    private bool _suppressSourceEvent;
    private bool _dirty;

    /// <summary>True while the slider is being positioned from the driver, so
    /// the ValueChanged handler does not treat it as a user move.</summary>
    private bool _loadingTextureDetail;

    /// <summary>Combo entry: an install plus a label showing its version.</summary>
    private sealed record SourceItem(RobloxInstall Install, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>Combo entry for the older-build picker.</summary>
    private sealed record VersionItem(RobloxRelease Release, string Label)
    {
        public override string ToString() => Label;
    }

    private bool _versionHistoryLoading;
    private bool _versionHistoryLoaded;

    public SettingsPage()
    {
        InitializeComponent();

        // Long enough that typing a number finishes before it is committed,
        // short enough that nobody notices they waited for it.
        _commitTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        _commitTimer.Tick += (_, _) =>
        {
            _commitTimer.Stop();
            Commit();
        };

        // The three closed vocabularies are filled from Core rather than
        // hand-listed in XAML, so this page cannot offer a value that
        // ZoxSettings.Normalize would reject on the next save.
        FillPriorityCombo();
        FillCleanerAgeCombo();
        ChannelCombo.ItemsSource = DeploymentChannel.All
            .Select(DeploymentChannel.Label)
            .ToList();

        // The logs filter is a closed vocabulary from Core, same as the rest.
        LogsFilterCombo.ItemsSource = ZoxSettings.LogFilterLabels;

        // The offset source list comes from the catalog too: a source the
        // catalog stops offering must never linger as a selectable ghost.
        OffsetSourceCombo.ItemsSource = OffsetCatalog.Choices
            .Select(c => new ComboBoxItem { Content = c.Label, Tag = c.Id })
            .ToList();

        // Write paths come from Core's catalog so ids in settings.json and the
        // labels in this combo can never drift apart.
        InjectionMethodCombo.ItemsSource = InjectionMethods.Ids
            .Select((id, index) => new ComboBoxItem
            {
                Content = InjectionMethods.Labels[index],
                Tag = id,
            })
            .ToList();

        // Every toggle, wired once. Checked/Unchecked are routed events, so one
        // handler serves both directions and the state is read back off the
        // controls at commit time rather than captured here.
        foreach (var toggle in new[]
                 {
                     VerifyWritesToggle, VpexToggle, FuzzyToggle, AutoInjectToggle,
                     PreviewBeforeInjectToggle,
                     ReassertToggle, ReassertForeverToggle, AnimationsToggle,
                     DisableBackgroundWindowToggle, DisableCrashHandlerToggle,
                     LaunchFlagsToggle, AutoMiniToggle, AutoCloseToggle, TrayIconToggle,
                     CleanerCacheToggle, CleanerLogsToggle, CleanerZoxLogsToggle,
                     PreferVersionToggle, FpsUncapToggle, StreamModeToggle,
                     DiscordPresenceToggle,
                 })
        {
            toggle.Checked += OnToggleChanged;
            toggle.Unchecked += OnToggleChanged;
        }

        // Number boxes commit on focus loss, not on ValueChanged: losing focus
        // is the built-in "you have finished typing here" signal, and it fires
        // when you click Save or a sidebar entry anyway.
        // LostFocus only. LostMouseCapture fires the moment you CLICK into a
        // box, so the debounce commit ran half a second later while the user
        // was still typing and LoadFrom rewrote the box text under them (the
        // "doesn't let me enter a value" bug). Text fields follow the same
        // rule, so a half-written URL or key is never saved or applied.
        foreach (var box in new[]
                 {
                     ProxyDelayBox, WriteDelayBox, BatchSizeBox,
                     ReassertIntervalBox, AnimationDurationBox,
                     FpsUncapTargetBox,
                 })
        {
            box.LostFocus += (_, _) => MarkDirty();
        }

        foreach (var box in new[]
                 {
                     DiscordClientIdBox, CommunityUrlBox, CommunityAdminKeyBox,
                 })
        {
            box.LostFocus += (_, _) => MarkDirty();
        }

        BackgroundTintBox.LostFocus += OnBackgroundTintLostFocus;

        Loaded += OnLoaded;
        Unloaded += (_, _) => Flush();
    }

    /// <summary>
    /// Switch between the two settings tabs. The controls never move: the
    /// panels are the same sections in the same order, and the tab only decides
    /// which of them is on screen. The primary/ghost pair is the same treatment
    /// the shell uses for its one primary action, so the active tab reads as a
    /// selection rather than as a second button.
    /// </summary>
    private void OnSettingsTab(object sender, RoutedEventArgs e) =>
        ShowTab((sender as FrameworkElement)?.Tag as string == "roblox");

    private void ShowTab(bool roblox)
    {
        var visible = roblox ? Visibility.Collapsed : Visibility.Visible;
        var hidden = roblox ? Visibility.Visible : Visibility.Collapsed;

        RobloxSettingsPanel.Visibility = hidden;
        ZoxSettingsPanel.Visibility = visible;
        ZoxSettingsPanel2.Visibility = visible;
        ZoxSettingsPanel3.Visibility = visible;

        ZoxTabButton.Style = (Style)FindResource(roblox ? "ZoxButtonGhost" : "ZoxButtonPrimary");
        RobloxTabButton.Style = (Style)FindResource(roblox ? "ZoxButtonPrimary" : "ZoxButtonGhost");
    }

    /// <summary>
    /// Jump to one named option from the global search: switch the correct
    /// tab first, then scroll its label into view once layout has run.
    /// </summary>
    public void FindOption(string label, bool robloxTab)
    {
        ShowTab(robloxTab);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            DependencyObject start = robloxTab ? RobloxSettingsPanel : ZoxSettingsPanel;
            TextBlock? hit = FindTextBlock(start, label);
            if (!robloxTab)
                hit ??= FindTextBlock(SettingsScroll, label);
            hit?.BringIntoView();
        });
    }

    private static TextBlock? FindTextBlock(DependencyObject root, string label)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock tb
                && tb.Text.Contains(label, StringComparison.OrdinalIgnoreCase))
                return tb;
            TextBlock? deeper = FindTextBlock(child, label);
            if (deeper is not null)
                return deeper;
        }
        return null;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LoadFrom(App.Settings);
        RescanInstalls();
        LoadTextureDetail();
        _loading = false;
        _ = LoadVersionHistoryAsync();
    }

    // ------------------------------------------------------- NVIDIA texture detail

    /// <summary>
    /// Read the current LOD bias off the NVIDIA profile. State is read back, not
    /// remembered: someone can change it in the NVIDIA Control Panel and a
    /// slider that lied about the driver would be worse than no slider.
    /// </summary>
    private void LoadTextureDetail()
    {
        if (!NvidiaTextureDetail.IsAvailable)
        {
            TextureDetailSlider.IsEnabled = false;
            TextureDetailApplyButton.IsEnabled = false;
            TextureDetailResetButton.IsEnabled = false;
            TextureDetailDescription.Text = "Needs an NVIDIA GPU — " +
                NvidiaTextureDetail.UnavailableReason;
            TextureDetailValue.Text = "Unavailable";
            return;
        }

        int current = NvidiaTextureDetail.Read();
        _loadingTextureDetail = true;
        TextureDetailSlider.Value = current;
        _loadingTextureDetail = false;
        UpdateTextureDetailLabel(current);
    }

    private void UpdateTextureDetailLabel(int value) =>
        TextureDetailValue.Text = NvidiaTextureDetail.Describe(value);

    /// <summary>
    /// Dragging only previews the number. Writing a driver profile on every tick
    /// would hammer NVAPI and leave the profile in whichever half-slid state the
    /// mouse passed through, so the Apply button is the commit.
    /// </summary>
    private void OnTextureDetailChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingTextureDetail)
            return;
        UpdateTextureDetailLabel((int)Math.Round(e.NewValue));
    }

    private async void OnApplyTextureDetail(object sender, RoutedEventArgs e)
    {
        if (_loadingTextureDetail)
            return;
        int value = (int)Math.Round(TextureDetailSlider.Value);
        await ApplyTextureDetailAsync(value);
    }

    /// <summary>Slider and profile back to the NVIDIA driver default (0).</summary>
    private async void OnResetTextureDetail(object sender, RoutedEventArgs e)
    {
        if (_loadingTextureDetail)
            return;

        _loadingTextureDetail = true;
        TextureDetailSlider.Value = 0;
        _loadingTextureDetail = false;
        UpdateTextureDetailLabel(0);
        await ApplyTextureDetailAsync(0);
    }

    private async Task ApplyTextureDetailAsync(int value)
    {
        TextureDetailApplyButton.IsEnabled = false;
        TextureDetailResetButton.IsEnabled = false;
        StatusText.Text = "Writing the NVIDIA profile…";

        var (ok, message) = await Task.Run(() =>
        {
            bool applied = NvidiaTextureDetail.Apply(value, out string detail);
            return (applied, detail);
        });

        TextureDetailApplyButton.IsEnabled = true;
        TextureDetailResetButton.IsEnabled = true;
        StatusText.Text = message;

        if (ok)
        {
            UpdateTextureDetailLabel(value);
            App.Log.Info($"nvidia: texture detail -> {NvidiaTextureDetail.Describe(value)}");
        }
        else
        {
            App.Log.Error($"nvidia: texture detail apply failed — {message}");
        }

        ToastHost.Show(message, ok ? ToastKind.Ok : ToastKind.Warn);
    }

    /// <summary>Put every appearance option except Pure black / Image back to defaults.</summary>
    private void OnResetAppearance(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var s = App.Settings;
        s.BackgroundImagePath = "";
        s.BackgroundOpacity = BackgroundResolver.FallbackOpacity;
        s.BackgroundBlur = BackgroundResolver.FallbackBlur;
        s.BackgroundTint = BackgroundResolver.DefaultTint;
        s.BackgroundTintOpacity = BackgroundResolver.FallbackTintOpacity;

        LoadFrom(s);
        Skin.Load(s);
        MarkDirty();

        StatusText.Text = "Appearance reset to defaults.";
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
        App.Log.Info("settings: appearance reset to defaults");
    }

    // ------------------------------------------------------------- load / save

    private void LoadFrom(ZoxSettings s)
    {
        _loading = true;

        SelectByContent(InjectionMethodCombo, s.InjectionMethod);
        PanicHotkeyBox.Text = AutoClicker.KeyName(s.PanicHotkey);
        PreviewBeforeInjectToggle.IsChecked = s.PreviewBeforeInject;
        VerifyWritesToggle.IsChecked = s.VerifyWrites;
        VpexToggle.IsChecked = s.VpexBypass;
        FuzzyToggle.IsChecked = s.FuzzyOffsets;
        AutoInjectToggle.IsChecked = s.AutoInject;
        ReassertToggle.IsChecked = s.ReassertEnabled;
        ReassertForeverToggle.IsChecked = s.ReassertForever;
        AnimationsToggle.IsChecked = s.AnimationsEnabled;
        ToastsToggle.IsChecked = s.ToastsEnabled;
        DisableBackgroundWindowToggle.IsChecked = s.DisableBackgroundWindow;
        DisableCrashHandlerToggle.IsChecked = s.DisableRobloxCrashHandler;
        LaunchFlagsToggle.IsChecked = s.LaunchFlagsEnabled;
        AutoMiniToggle.IsChecked = s.AutoMiniAfterLaunch;
        AutoCloseToggle.IsChecked = s.AutoCloseAfterLaunch;
        TrayIconToggle.IsChecked = s.TrayIconEnabled;
        CleanerCacheToggle.IsChecked = s.CleanerCache;
        CleanerLogsToggle.IsChecked = s.CleanerLogs;
        CleanerZoxLogsToggle.IsChecked = s.CleanerZoxLogs;
        FpsUncapToggle.IsChecked = s.FpsUncapEnabled;
        FpsUncapTargetBox.Value = s.FpsUncapTarget;
        UpdateFpsUncapVisibility();

        StreamModeToggle.IsChecked = s.StreamMode;

        ProxyDelayBox.Value = s.ProxyDelayMs;
        WriteDelayBox.Value = s.WriteDelayMs;
        BatchSizeBox.Value = s.BatchSize;
        ReassertIntervalBox.Value = s.ReassertIntervalMs;
        AnimationDurationBox.Value = s.AnimationDurationMs;

        // Select() rather than SelectedIndex arithmetic: an unknown stored
        // value (hand-edited settings.json) lands on -1 and shows nothing,
        // which looks like the control is broken.
        SelectByContent(PriorityCombo, s.RobloxPriority);
        SelectByContent(CleanerAgeCombo, s.CleanerMaxAge);
        SelectByContent(ChannelCombo, DeploymentChannel.Label(s.RobloxChannel));

        DiscordPresenceToggle.IsChecked = s.DiscordPresenceEnabled;
        DiscordClientIdBox.Text = s.DiscordClientId;

        // Community board address and owner key. Stream mode hides the key:
        // a stream must never show it, and it cannot be edited until stream
        // mode is off.
        CommunityUrlBox.Text = s.CommunityBoardUrl;
        if (s.StreamMode)
        {
            CommunityAdminKeyBox.Text = string.IsNullOrWhiteSpace(s.CommunityAdminKey)
                ? ""
                : new string('•', 12);
            CommunityAdminKeyBox.IsReadOnly = true;
            CommunityAdminKeyBox.ToolTip = "Hidden in stream mode. Turn off Stream mode to edit the admin key.";
        }
        else
        {
            CommunityAdminKeyBox.Text = s.CommunityAdminKey;
            CommunityAdminKeyBox.IsReadOnly = false;
            CommunityAdminKeyBox.ToolTip = "Owner key for the community board. Stored on this PC only.";
        }
        UpdatePlayTimeText();

        SelectByContent(LogsFilterCombo, ZoxSettings.LogFilterLabel(s.LogsFilter));

        // Offsets section.
        SelectByContent(OffsetSourceCombo, s.OffsetSource);
        CustomOffsetUrlBox.Text = s.CustomOffsetUrl;
        PreferVersionToggle.IsChecked = s.PreferClientVersion;
        UpdateCustomUrlVisibility();
        UpdateOffsetTableDetail();

        // Appearance: pure black (default) vs image, plus the image controls.
        bool image = BackgroundResolver.ResolveMode(s)
                     == ZoxSettings.AppearanceModes.Image;
        AppearanceImageRadio.IsChecked = image;
        AppearancePureRadio.IsChecked = !image;
        BackgroundStrengthBox.Value = (int)Math.Round(
            BackgroundResolver.ResolveOpacity(s) * 100);
        BackgroundBlurBox.Value = (int)Math.Round(BackgroundResolver.ResolveBlur(s));
        BackgroundTintBox.Text = BackgroundResolver.ResolveTint(s);
        BackgroundTintStrengthBox.Value = (int)Math.Round(
            BackgroundResolver.ResolveTintOpacity(s) * 100);

        UpdateBackgroundDetail();
        UpdateAppearanceVisibility();

        _loading = false;
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e) => MarkDirty();

    // ----------------------------------------------- closed vocabularies

    /// <summary>Fill a combo from a Core list of labels. Built as
    /// ComboBoxItems rather than bound, so SelectedItem compares by content
    /// without needing a view-model per row.</summary>
    private static void FillCombo(ComboBox combo, IEnumerable<string> labels)
    {
        combo.ItemsSource = labels
            .Select(label => new ComboBoxItem { Content = label, Tag = label })
            .ToList();
    }

    private void FillPriorityCombo() =>
        FillCombo(PriorityCombo, RobloxPriorityScale.Labels);

    private void FillCleanerAgeCombo() =>
        FillCombo(CleanerAgeCombo, CleanerRetention.Labels);

    /// <summary>Select the item whose Tag matches. No match leaves the combo
    /// on its default rather than blank.</summary>
    private static void SelectByContent(ComboBox combo, string? value)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, value, StringComparison.Ordinal))
            {
                combo.SelectedItem = item;
                return;
            }
        }

        combo.SelectedIndex = 0;
    }

    private static string SelectedLabel(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag as string
        ?? (combo.SelectedIndex >= 0 ? combo.Text : "");

    private void OnPriorityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        if (SelectedLabel(PriorityCombo) == "Realtime")
        {
            StatusText.Text =
                "Realtime is deliberately not offered — it starves the compositor.";
        }

        MarkDirty();
    }

    private void OnCleanerAgeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        if (CleanerRetention.ToAge(SelectedLabel(CleanerAgeCombo)) is null)
        {
            StatusText.Text =
                "The cleaner will not delete anything while this is Never.";
        }

        MarkDirty();
    }

    private void OnLogsFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;
        MarkDirty();
    }

    private void OnInjectionMethodChanged(object sender, SelectionChangedEventArgs e) =>
        MarkDirty();

    /// <summary>Capture the global panic key (Restore Everything).</summary>
    private void OnPanicHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            PanicHotkeyBox.Text = AutoClicker.KeyName(App.Settings.PanicHotkey);
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);
        if (virtualKey <= 0)
            return;

        e.Handled = true;

        // Delete / Backspace clears the binding instead of binding that key.
        if (e.Key is Key.Delete or Key.Back)
            virtualKey = 0;

        App.Settings.PanicHotkey = virtualKey;
        PanicHotkeyBox.Text = AutoClicker.KeyName(virtualKey);
        MarkDirty();
    }

    // ---------------------------------------------------------- cleaner

    /// <summary>
    /// Wipe Roblox's cache now.
    ///
    /// Asks first, always — this is the one button on the settings page that
    /// deletes something the user did not create and cannot get back, and it
    /// ignores the "after 1 day" age setting above, because the whole point of
    /// a Clean button is to do it NOW.
    ///
    /// The cache is re-downloadable, so the cost is a slower first launch, and
    /// the status line says so rather than reporting a bare success.
    /// </summary>
    private void OnCleanCache(object sender, RoutedEventArgs e)
    {
        var install = _scanner.Resolve(App.Settings.LaunchSource,
            App.Settings.CustomRobloxPath);
        if (install is null)
        {
            StatusText.Text = "No Roblox installation found to clean.";
            return;
        }

        string? cache = CacheCleaner.FindRobloxCache(install.ExecutablePath);
        if (cache is null)
        {
            StatusText.Text =
                "No Roblox cache folder found next to that installation.";
            return;
        }

        if (!ConfirmDialog.Ask(this,
                $"Delete everything in the Roblox cache folder?\n\n{cache}\n\n" +
                "Roblox will re-download it, so the first launch will be slower.",
                "Clean Roblox cache",
                ConfirmDialog.Danger.Destructive))
        {
            return;
        }

        var report = _cleaner.CleanDirectory(cache);
        StatusText.Text = report.Summary + " Roblox re-downloads it on next launch.";
        App.Log.Info($"settings: cleaned Roblox cache — {report.Summary}");
    }

    /// <summary>Queue a commit shortly after the last change.</summary>
    private void MarkDirty()
    {
        if (_loading)
            return;

        _dirty = true;
        _commitTimer.Stop();
        _commitTimer.Start();
    }

    /// <summary>Commit anything outstanding right now — used when leaving.</summary>
    private void Flush()
    {
        _commitTimer.Stop();

        if (_dirty)
            Commit();
    }

    /// <summary>Commit everything outstanding right now. Called when leaving,
    /// and by the shell's Save so a change made in the last half second before
    /// the click is not left in a control instead of on disk.</summary>
    public void CommitNow() => Commit();

    /// <summary>
    /// Copy every control into <see cref="App.Settings"/> and write it to disk.
    ///
    /// Silent on success, and that is deliberate: this runs on every change,
    /// half a second after you make it. A status line that re-announces itself
    /// every time you flip a toggle is a status line nobody reads — and it
    /// would overwrite whatever the cleaner or the installer just told you.
    /// Failures DO speak, because a setting that looks applied and is not is
    /// the very bug this page was rewritten to kill.
    /// </summary>
    private void Commit()
    {
        _commitTimer.Stop();
        _dirty = false;

        var s = App.Settings;

        s.InjectionMethod = SelectedLabel(InjectionMethodCombo);
        s.VerifyWrites = VerifyWritesToggle.IsChecked == true;
        s.VpexBypass = VpexToggle.IsChecked == true;
        s.FuzzyOffsets = FuzzyToggle.IsChecked == true;
        s.AutoInject = AutoInjectToggle.IsChecked == true;
        s.PreviewBeforeInject = PreviewBeforeInjectToggle.IsChecked == true;
        s.ReassertEnabled = ReassertToggle.IsChecked == true;
        s.ReassertForever = ReassertForeverToggle.IsChecked == true;
        s.AnimationsEnabled = AnimationsToggle.IsChecked == true;
        s.ToastsEnabled = ToastsToggle.IsChecked == true;
        s.DisableBackgroundWindow = DisableBackgroundWindowToggle.IsChecked == true;
        s.DisableRobloxCrashHandler = DisableCrashHandlerToggle.IsChecked == true;
        s.LaunchFlagsEnabled = LaunchFlagsToggle.IsChecked == true;
        s.AutoMiniAfterLaunch = AutoMiniToggle.IsChecked == true;
        s.AutoCloseAfterLaunch = AutoCloseToggle.IsChecked == true;
        s.TrayIconEnabled = TrayIconToggle.IsChecked == true;
        s.CleanerCache = CleanerCacheToggle.IsChecked == true;
        s.CleanerLogs = CleanerLogsToggle.IsChecked == true;
        s.CleanerZoxLogs = CleanerZoxLogsToggle.IsChecked == true;
        s.FpsUncapEnabled = FpsUncapToggle.IsChecked == true;
        s.FpsUncapTarget = (int)(FpsUncapTargetBox.Value ?? 999);
        s.StreamMode = StreamModeToggle.IsChecked == true;

        s.RobloxPriority = SelectedLabel(PriorityCombo);
        s.CleanerMaxAge = SelectedLabel(CleanerAgeCombo);
        s.RobloxChannel = DeploymentChannel.IdForLabel(SelectedLabel(ChannelCombo));
        s.DiscordPresenceEnabled = DiscordPresenceToggle.IsChecked == true;
        s.DiscordClientId = DiscordClientIdBox.Text ?? "";
        s.CommunityBoardUrl = CommunityUrlBox.Text ?? "";
        // In stream mode the box holds a mask, not the key. Keep the stored key.
        if (!s.StreamMode)
            s.CommunityAdminKey = CommunityAdminKeyBox.Text ?? "";

        // Label back to id — the stored form is the id ("injection"), the
        // combo shows the label ("Flag injection").
        s.LogsFilter = ZoxSettings.LogFilterIds[
            Math.Max(0, Array.IndexOf(ZoxSettings.LogFilterLabels,
                SelectedLabel(LogsFilterCombo)))];

        s.OffsetSource = SelectedLabel(OffsetSourceCombo);
        s.CustomOffsetUrl = CustomOffsetUrlBox.Text ?? "";
        s.PreferClientVersion = PreferVersionToggle.IsChecked == true;

        s.ProxyDelayMs = (int)(ProxyDelayBox.Value ?? 3);
        s.WriteDelayMs = (int)(WriteDelayBox.Value ?? 20);
        s.BatchSize = (int)(BatchSizeBox.Value ?? 50);
        s.ReassertIntervalMs = (int)(ReassertIntervalBox.Value ?? 1200);
        s.AnimationDurationMs = (int)(AnimationDurationBox.Value ?? 560);

        // Normalize() is the single place clamps live; SettingsStore.Save runs
        // it, so out-of-range numbers typed here come back in range. Re-reading
        // afterwards is what makes that visible instead of mysterious.
        s.Normalize();
        // Never rewrite the boxes while a text field has focus: a debounced
        // commit landing mid-word would replace what the user is typing.
        if (Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            LoadFrom(s);

        bool ok = _store.Save(s);

        App.Log.Info(ok ? "settings: saved" : "settings: SAVE FAILED");

        // Whatever the engine and the watcher need to hear about — delay,
        // verify, auto-inject — hears it now rather than at next launch.
        if (ok)
        {
            App.RaiseSettingsChanged(s);

            // The tray icon can appear and disappear without a restart; only a
            // missing icon needed one, and that is a one-line fix here.
            if (s.TrayIconEnabled && !TrayIcon.IsShown)
                TrayIcon.Start();
            else if (!s.TrayIconEnabled && TrayIcon.IsShown)
                TrayIcon.Stop();
        }

        if (!ok)
        {
            // Never swallow a failed write: a setting that looks applied and
            // is not is the very bug this page was rewritten to kill.
            StatusText.Text =
                "Could not write settings.json — check permissions on the Zox data folder.";
        }
    }

    // ------------------------------------------------------ channel / presence

    private void OnChannelChanged(object sender, SelectionChangedEventArgs e) => MarkDirty();

    /// <summary>
    /// Switch the install to another deployment channel. Fetch the channel's
    /// build FIRST — an unknown channel or an unreachable CDN must change
    /// nothing — then install it into the same versions folder the launcher
    /// resolves, so the switch replaces the client instead of hiding a copy.
    /// </summary>
    private async void OnApplyChannel(object sender, RoutedEventArgs e)
    {
        string channel = DeploymentChannel.IdForLabel(SelectedLabel(ChannelCombo));
        string label = DeploymentChannel.Label(channel);

        var install = _scanner.Resolve(App.Settings.LaunchSource, App.Settings.CustomRobloxPath);
        if (install is null)
        {
            StatusText.Text = "No Roblox installation found — nothing to switch.";
            return;
        }

        if (_scanner.IsRobloxRunning())
        {
            StatusText.Text = "Close Roblox before switching channel.";
            return;
        }

        var installer = RobloxInstaller.ForExistingInstall(
            new CdnClient(Http), new VersionCheck(Http), install, App.Log);
        installer.Channel = channel;

        try
        {
            StatusText.Text = $"Checking the {label} deployment…";

            ClientVersion version;
            try
            {
                version = await installer.LatestVersionAsync();
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Could not get the {label} build — {ex.Message}";
                App.Log.Warn($"settings: channel {channel} lookup failed — {ex.Message}");
                return;
            }

            if (!ConfirmDialog.Ask(this,
                    $"Install the {label} client ({version.Version}) into\n" +
                    $"{installer.VersionsDir}?\n\n" +
                    "The other versions in that folder are deleted. This downloads a full client.",
                    "Switch Roblox channel"))
            {
                StatusText.Text = "Channel switch cancelled.";
                return;
            }

            var progress = new Progress<CdnProgress>(p =>
                StatusText.Text = $"Downloading {p.PackageName} — {p.Fraction:P0}");

            StatusText.Text = $"Installing the {label} client…";
            var result = await Task.Run(() => installer.InstallAsync(
                version.VersionGuid, progress, cleanOldVersions: true));

            App.Settings.RobloxChannel = channel;
            _store.Save(App.Settings);
            InjectionHost.InvalidateClientVersion();
            RescanInstalls();

            StatusText.Text =
                $"Installed {label} {version.Version} ({result.PackagesInstalled} package(s)).";
            App.Log.Ok($"settings: channel -> {channel} ({version.VersionGuid})");
            ToastHost.Show(StatusText.Text, ToastKind.Ok);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Channel switch failed — {ex.Message}";
            App.Log.Error($"settings: channel switch failed — {ex}");
        }
    }

    // ------------------------------------------------------- client install / repair

    /// <summary>
    /// Fill the older-build picker with the last 7 WindowsPlayer releases from
    /// DeployHistory.txt + setup-rbxcdn's GUID map. Runs once per page load in
    /// the background; a failed lookup leaves the picker empty and lets the next
    /// page open try again.
    /// </summary>
    private async Task LoadVersionHistoryAsync(bool force = false)
    {
        if (_versionHistoryLoading || (_versionHistoryLoaded && !force))
            return;
        _versionHistoryLoading = true;

        try
        {
            IReadOnlyList<RobloxRelease> releases =
                await new VersionHistory(Http).GetRecentAsync(7);
            if (releases.Count == 0)
                throw new InvalidDataException("no WindowsPlayer builds returned");

            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var existing = _scanner.Resolve(App.Settings.LaunchSource, App.Settings.CustomRobloxPath);
            if (existing is not null)
            {
                foreach (string guid in RobloxInstaller.ForExistingInstall(
                             new CdnClient(Http), new VersionCheck(Http), existing)
                             .InstalledVersions())
                {
                    installed.Add(guid);
                }
            }

            var items = new List<VersionItem>(releases.Count);
            for (int i = 0; i < releases.Count; i++)
            {
                var release = releases[i];
                string label = release.FileVersion;
                if (i == 0)
                    label += "  —  latest";
                if (installed.Contains(release.VersionGuid))
                    label += "  (installed)";
                items.Add(new VersionItem(release, label));
            }

            VersionCombo.ItemsSource = items;
            VersionCombo.SelectedIndex = items.Count > 1 ? 1 : 0;
            _versionHistoryLoaded = true;
        }
        catch (Exception ex)
        {
            App.Log.Warn("settings: version history lookup failed — " + ex.Message);
            StatusText.Text = "Could not load Roblox version history — " + ex.Message;
        }
        finally
        {
            _versionHistoryLoading = false;
        }
    }

    /// <summary>
    /// The installer engine for this machine's current install, or a fresh
    /// default one (%LOCALAPPDATA%\Roblox\Versions) when none is resolved yet.
    /// </summary>
    private RobloxInstaller ResolveInstaller()
    {
        var cdn = new CdnClient(Http);
        var versions = new VersionCheck(Http);
        var existing = _scanner.Resolve(App.Settings.LaunchSource, App.Settings.CustomRobloxPath);
        return existing is null
            ? new RobloxInstaller(cdn, versions, App.Log)
            : RobloxInstaller.ForExistingInstall(cdn, versions, existing, App.Log);
    }

    /// <summary>
    /// Download + install ONE build into the install folder, clean the other
    /// versions there, then point settings/rescan at the result.
    /// </summary>
    private async Task InstallClientBuildAsync(
        RobloxInstaller installer, string versionGuid, string fileVersion, string verb)
    {
        var progress = new Progress<CdnProgress>(p =>
            StatusText.Text = $"Downloading {p.PackageName} — {p.Fraction:P0}");

        StatusText.Text = $"Installing Roblox {fileVersion}…";
        InstallResult result = await Task.Run(() =>
            installer.InstallAsync(versionGuid, progress, cleanOldVersions: true));

        App.Settings.RobloxChannel = DeploymentChannel.Production;
        _store.Save(App.Settings);
        InjectionHost.InvalidateClientVersion();
        RescanInstalls();

        StatusText.Text =
            $"Installed Roblox {fileVersion} ({result.PackagesInstalled} package(s)).";
        App.Log.Ok($"settings: {verb} -> {versionGuid} ({fileVersion})");
        ToastHost.Show(StatusText.Text, ToastKind.Ok);

        await LoadVersionHistoryAsync(force: true);
    }

    private async void OnReinstallRoblox(object sender, RoutedEventArgs e)
    {
        if (_scanner.IsRobloxRunning())
        {
            StatusText.Text = "Close Roblox before reinstalling it.";
            return;
        }

        var installer = ResolveInstaller();
        installer.Channel = DeploymentChannel.Production;

        try
        {
            StatusText.Text = "Checking the latest Roblox build…";
            ClientVersion latest = await installer.LatestVersionAsync();

            if (!ConfirmDialog.Ask(this,
                    $"Install Roblox {latest.Version}?\n\n" +
                    $"This downloads a fresh production Roblox web client into\n{installer.VersionsDir}\n" +
                    "and deletes the other versions in that folder. It is the same client " +
                    "roblox.com installs, not the Microsoft Store app.",
                    "Reinstall Roblox"))
            {
                StatusText.Text = "Reinstall cancelled.";
                return;
            }

            await InstallClientBuildAsync(installer, latest.VersionGuid, latest.Version, "reinstall");
        }
        catch (Exception ex)
        {
            StatusText.Text = "Roblox reinstall failed — " + ex.Message;
            App.Log.Error("settings: Roblox reinstall failed — " + ex);
        }
    }

    private async void OnInstallSelectedVersion(object sender, RoutedEventArgs e)
    {
        if (VersionCombo.SelectedItem is not VersionItem item)
        {
            StatusText.Text = "No build selected — version history is still loading or unavailable.";
            return;
        }

        if (_scanner.IsRobloxRunning())
        {
            StatusText.Text = "Close Roblox before installing another build.";
            return;
        }

        RobloxRelease release = item.Release;
        var installer = ResolveInstaller();

        if (!ConfirmDialog.Ask(this,
                $"Install Roblox {release.FileVersion} ({release.VersionGuid})?\n\n" +
                "Roblox does not support older clients. Using a downgraded client can get " +
                "your Roblox account banned — continue only if you accept that risk.\n\n" +
                $"The other versions in {installer.VersionsDir} are deleted.",
                "Install an older Roblox build"))
        {
            StatusText.Text = "Older-build install cancelled.";
            return;
        }

        try
        {
            await InstallClientBuildAsync(
                installer, release.VersionGuid, release.FileVersion, "older build");
        }
        catch (Exception ex)
        {
            StatusText.Text = "Roblox build install failed — " + ex.Message;
            App.Log.Error("settings: older-build install failed — " + ex);
        }
    }

    private void OnRefreshPlayTime(object sender, RoutedEventArgs e) => UpdatePlayTimeText();

    private void UpdatePlayTimeText()
    {
        var play = PresenceHost.PlayTime;
        PlayTimeText.Text = play.Total <= TimeSpan.Zero
            ? "No sessions recorded yet. Time is counted while Zox is running."
            : $"Today {DiscordActivityBuilder.Format(play.Today)} · all time " +
              $"{DiscordActivityBuilder.Format(play.Total)}. Counted while Zox is running.";
    }

    // ------------------------------------------------------------- installs

    private void OnRescan(object sender, RoutedEventArgs e) => RescanInstalls();

    private void RescanInstalls()
    {
        var all = _scanner.Scan();
        InjectionHost.InvalidateClientVersion();
        var items = new List<SourceItem>();
        foreach (var install in all)
            items.Add(MakeItem(install));

        // The custom entry, if it still exists.
        string? custom = null;
        if (!string.IsNullOrWhiteSpace(App.Settings.CustomRobloxPath)
            && File.Exists(App.Settings.CustomRobloxPath)
            && _scanner.Resolve("custom", App.Settings.CustomRobloxPath) is { } resolved)
        {
            items.Add(MakeItem(resolved));
            custom = "custom";
        }

        _suppressSourceEvent = true;
        try
        {
            SourceCombo.ItemsSource = items;

            string wanted = custom ?? App.Settings.LaunchSource;
            int index = items.FindIndex(i =>
                string.Equals(i.Install.Id, wanted, StringComparison.OrdinalIgnoreCase));

            // 0 is a legitimate answer ("nothing found") but -1 is not.
            SourceCombo.SelectedIndex = items.Count > 0 ? Math.Max(index, 0) : -1;
        }
        finally
        {
            _suppressSourceEvent = false;
        }

        if (all.Count == 0)
        {
            InstallDetail.Text =
                "No Roblox installation found under %LOCALAPPDATA%. " +
                "Use Browse... to point at a RobloxPlayerBeta.exe.";
            return;
        }

        var selected = SourceCombo.SelectedItem as SourceItem;
        InstallDetail.Text = selected is null
            ? $"{all.Count} installation(s) found."
            : selected.Install.ExecutablePath;
    }

    private static SourceItem MakeItem(RobloxInstall install)
    {
        string version = install.VersionGuid is null ? "" : $"  ·  {install.VersionGuid}";
        string running = install.IsRunning ? "  (running)" : "";
        return new SourceItem(install,
            $"{install.DisplayName}{version}{running}");
    }

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSourceEvent || _loading)
            return;

        if (SourceCombo.SelectedItem is not SourceItem item)
            return;

        App.Settings.LaunchSource = item.Install.Id;
        InstallDetail.Text = item.Install.ExecutablePath;
        StatusText.Text = "Launch source changed.";
        MarkDirty();
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select RobloxPlayerBeta.exe",
            Filter = "RobloxPlayerBeta.exe|RobloxPlayerBeta.exe|Executables|*.exe",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true)
            return;

        App.Settings.LaunchSource = "custom";
        App.Settings.CustomRobloxPath = dialog.FileName;
        InjectionHost.InvalidateClientVersion();
        RescanInstalls();
        StatusText.Text = "Using a custom Roblox.";
        MarkDirty();
    }

    // ------------------------------------------------------------- offsets

    private void OnOffsetSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        UpdateCustomUrlVisibility();
        MarkDirty();
    }

    private void OnCustomOffsetUrlChanged(object sender, RoutedEventArgs e) =>
        MarkDirty();

    private void OnFpsUncapChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        UpdateFpsUncapVisibility();
        MarkDirty();
    }

    private void UpdateFpsUncapVisibility()
    {
        bool enabled = FpsUncapToggle.IsChecked == true;
        FpsUncapTargetGrid.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        FpsUncapTargetRow.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateCustomUrlVisibility()
    {
        bool custom = SelectedLabel(OffsetSourceCombo) == OffsetCatalog.CustomSourceId;
        CustomUrlGrid.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        CustomUrlRow.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>One line describing the table: count, when it landed, which
    /// source, and — the point of the row — whether its build matches the
    /// installed client. A stale or foreign table is exactly what used to
    /// ship wrong addresses silently.</summary>
    private void UpdateOffsetTableDetail()
    {
        try
        {
            var offsets = InjectionHost.Offsets;
            if (offsets.Count == 0)
            {
                OffsetTableDetail.Text = "Empty — Refresh now, or import a file.";
                return;
            }

            // Plain sentences, one fact per line: the old mid-dot run-on was
            // unreadable at caption size.
            string source = offsets.Metadata.Source;
            string detail = source.Length == 0
                ? $"{offsets.Count:N0} entries, updated {offsets.Metadata.UpdatedDate}."
                : $"{offsets.Count:N0} entries from {source}, updated {offsets.Metadata.UpdatedDate}.";

            string table = offsets.TableClientVersion;
            string client = InjectionHost.ClientVersion;
            detail += table.Length == 0
                ? "\nBuild unknown."
                : client.Length == 0
                    ? $"\nMade for {table}."
                    : string.Equals(table, client, StringComparison.OrdinalIgnoreCase)
                        ? "\nMatches your client."
                        : $"\nMade for {table}, but your client is {client}.";

            OffsetTableDetail.Text = detail;
        }
        catch (Exception ex)
        {
            OffsetTableDetail.Text = $"Could not read the offset table: {ex.Message}";
        }
    }

    private void OnRefreshOffsets(object sender, RoutedEventArgs e)
    {
        // One refresh at a time, and the button says so: a second click used to
        // start a second fetch that raced the first, so neither ever finished.
        RefreshOffsetsButton.IsEnabled = false;
        StatusText.Text = "Fetching offsets…";
        _ = Task.Run(async () =>
        {
            string message;
            try
            {
                var (ok, msg) = await InjectionHost.Offsets.FetchAsync(
                    force: true,
                    urls: InjectionHost.ChosenOffsetUrls,
                    clientVersion: App.Settings.PreferClientVersion
                        ? InjectionHost.ClientVersion
                        : null);
                message = ok ? msg : $"failed: {msg}";

                if (ok)
                {
                    App.Settings.OffsetTableClientVersion =
                        InjectionHost.Offsets.TableClientVersion;
                    new SettingsStore().Save(App.Settings);
                }
            }
            catch (Exception ex)
            {
                message = $"failed: {ex.Message}";
                App.Log.Error($"settings: offset refresh — {ex.Message}");
            }

            await Dispatcher.InvokeAsync(() =>
            {
                UpdateOffsetTableDetail();
                StatusText.Text = "Offsets: " + message;
                RefreshOffsetsButton.IsEnabled = true;
            });
        });
    }

    private void OnImportOffsets(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose an offset table",
            Filter = "Offset tables (*.json;*.txt;*.h;*.hpp)|*.json;*.txt;*.h;*.hpp|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true)
            return;

        if (!InjectionHost.Offsets.ImportFile(dialog.FileName, out int count))
        {
            StatusText.Text = "That file contained no usable offsets.";
            return;
        }

        App.Settings.OffsetTableClientVersion =
            InjectionHost.Offsets.TableClientVersion;
        new SettingsStore().Save(App.Settings);
        UpdateOffsetTableDetail();
        StatusText.Text = $"Imported {count:N0} entries from {Path.GetFileName(dialog.FileName)}.";
        App.Log.Info($"settings: imported {count} offsets from {dialog.FileName}");
    }

    private void OnPasteOffsets(object sender, RoutedEventArgs e)
    {
        string text = Clipboard.GetText().Trim();
        if (text.Length == 0)
        {
            StatusText.Text = "The clipboard is empty.";
            return;
        }

        if (!InjectionHost.Offsets.ImportText(text, out int count))
        {
            StatusText.Text = "That clipboard text contained no usable offsets.";
            return;
        }

        App.Settings.OffsetTableClientVersion =
            InjectionHost.Offsets.TableClientVersion;
        new SettingsStore().Save(App.Settings);
        UpdateOffsetTableDetail();
        StatusText.Text = $"Imported {count:N0} entries from the clipboard.";
        App.Log.Info($"settings: imported {count} offsets from the clipboard");
    }

    // ------------------------------------------------------------- appearance

    /// <summary>Switch between the pure black canvas and image mode.</summary>
    private void OnAppearanceModeChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        App.Settings.AppearanceMode = AppearanceImageRadio.IsChecked == true
            ? ZoxSettings.AppearanceModes.Image
            : ZoxSettings.AppearanceModes.Pure;

        UpdateAppearanceVisibility();
        Skin.Load(App.Settings);
        MarkDirty();
        StatusText.Text = App.Settings.AppearanceMode == ZoxSettings.AppearanceModes.Image
            ? "Image background on."
            : "Pure black background on.";
    }

    /// <summary>Hide the image-only controls when the pure canvas is selected.</summary>
    private void UpdateAppearanceVisibility()
    {
        ImageControlsPanel.Visibility = AppearanceImageRadio.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnPickBackground(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a background image",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All files|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true)
            return;

        // Copy into the data folder rather than referencing the original, so the
        // skin still works if the user later moves or deletes that file.
        string copied = CopyIntoDataFolder(dialog.FileName);

        // Picking artwork implies you want to see it; staying in pure mode
        // would make the choice look broken.
        App.Settings.AppearanceMode = ZoxSettings.AppearanceModes.Image;
        AppearanceImageRadio.IsChecked = true;
        Skin.SetCustom(copied);

        UpdateBackgroundDetail();
        UpdateAppearanceVisibility();
        StatusText.Text = "Background applied.";
    }

    private string CopyIntoDataFolder(string source)
    {
        try
        {
            string skinsDir = Path.Combine(AppPaths.Instance.Root, "skins");
            Directory.CreateDirectory(skinsDir);

            string ext = Path.GetExtension(source);
            if (string.IsNullOrWhiteSpace(ext))
                ext = ".png";

            string destination = Path.Combine(skinsDir, $"background{ext}");
            File.Copy(source, destination, overwrite: true);
            return destination;
        }
        catch (Exception ex)
        {
            App.Log.Warn($"settings: could not copy the background into the data folder ({ex.Message}); using it in place");
            return source;
        }
    }

    private void OnClearBackground(object sender, RoutedEventArgs e)
    {
        Skin.SetCustom(null);
        UpdateBackgroundDetail();
        StatusText.Text = "Back to the bundled background.";
    }

    /// <summary>Live blur preview; the value is persisted by the commit timer.</summary>
    private void OnBackgroundBlurChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || BackgroundBlurBox.Value is not { } radius)
            return;

        App.Settings.BackgroundBlur = radius;
        Skin.Load(App.Settings);
        MarkDirty();
    }

    /// <summary>
/// Live preview — the only control that writes without Save. WPF-UI's
/// <c>ValueChanged</c> is a plain <see cref="RoutedEventHandler"/> with no
/// payload, so the new value has to be read back off the control.
/// </summary>
    private void OnBackgroundStrengthChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || BackgroundStrengthBox.Value is not { } percent)
            return;

        App.Settings.BackgroundOpacity = percent / 100.0;
        Skin.Load(App.Settings);
        MarkDirty();
    }

    /// <summary>
    /// Live tint preview, but only once six hex digits are typed. Accepting the
    /// 3-digit shorthand mid-word guessed a colour ahead of the user's text
    /// (#FFF became white before the rest of #FFFFFF was typed).
    /// </summary>
    private void OnBackgroundTintChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
            return;

        if (BackgroundResolver.NormalizeTint(BackgroundTintBox.Text, allowShorthand: false) is not { } normalized)
            return;

        App.Settings.BackgroundTint = normalized;
        Skin.Load(App.Settings);
        // Persist even if the window closes without the box losing focus.
        // Commit() keeps the box text intact while it still has focus.
        MarkDirty();
    }

    /// <summary>On leaving the box, accept shorthand or restore the last valid colour.</summary>
    private void OnBackgroundTintLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        string? normalized = BackgroundResolver.NormalizeTint(BackgroundTintBox.Text);
        string applied = normalized ?? BackgroundResolver.ResolveTint(App.Settings);
        if (!string.Equals(BackgroundTintBox.Text, applied, StringComparison.Ordinal))
            BackgroundTintBox.Text = applied;

        if (normalized is not null)
        {
            App.Settings.BackgroundTint = normalized;
            Skin.Load(App.Settings);
            MarkDirty();
        }
    }

    /// <summary>Live tint strength preview.</summary>
    private void OnBackgroundTintStrengthChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || BackgroundTintStrengthBox.Value is not { } percent)
            return;

        App.Settings.BackgroundTintOpacity = Math.Clamp(percent, 0, 100) / 100.0;
        Skin.Load(App.Settings);
        MarkDirty();
    }

    private void UpdateBackgroundDetail()
    {
        string? user = BackgroundResolver.ResolveUserImage(App.Settings);
        BackgroundDetail.Text = user is null
            ? "Using the artwork bundled with Zox."
            : user;
    }
}
