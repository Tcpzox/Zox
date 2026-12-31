using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Zox.Core.Cheats;
using Zox.Core.Input;
using Zox.Core.Multi;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Unfair: the input switches. Snap Tap and the auto clicker both install a
/// global keyboard hook, so they live together — the page is the one place that
/// says a hook is running.
///
/// Everything saves immediately (there is no Save bar, same as Updates): these
/// are live switches, and a switch that needs a second click to take effect is
/// the bug class this repo keeps finding.
/// </summary>
public partial class UnfairPage : UserControl
{
    private bool _loading;

    // Hotkeys toggled by a key as well as by the page are kept here and copied
    // into settings on every save - reading them back from the box would turn
    // "F8" into nothing.
    private int _lagHotkey;
    private int _triggerbotHotkey;
    private int _characterDesyncHotkey;
    private int _fakeLagHotkey;

    private readonly Dictionary<string, Wpf.Ui.Controls.TextBox> _hotkeyBoxes = new(StringComparer.Ordinal);
    private readonly UnfairPresetStore _presetStore = new();
    private readonly List<UnfairPreset> _presets = [];
    private bool _remoteSyncQueued;
    private bool _eventsHooked;

    public UnfairPage()
    {
        InitializeComponent();

        // Lists come from Core, so this page cannot offer a value that
        // Normalize would reject on the next save.
        SnapTapPriorityCombo.ItemsSource = SnapTapPriorityMode.Labels.ToList();
        ModeCombo.ItemsSource = AutoClickerModes.Labels.ToList();
        MacroTargetCombo.ItemsSource = KeyMacroTargets.Labels.ToList();
        MacroModeCombo.ItemsSource = KeyMacroModes.Labels.ToList();
        FreezeModeCombo.ItemsSource = FreezeModes.Labels.ToList();
        AimbotModeCombo.ItemsSource = AimModes.Labels.ToList();
        AimbotPartCombo.ItemsSource = AimParts.Labels.ToList();
        TriggerbotModeCombo.ItemsSource = HotkeyModes.Labels.ToList();
        TriggerbotPartCombo.ItemsSource = AimParts.Labels.ToList();
        CharacterDesyncModeCombo.ItemsSource = HotkeyModes.Labels.ToList();
        FakeLagModeCombo.ItemsSource = HotkeyModes.Labels.ToList();
        EspColorRuleCombo.ItemsSource = EspColorRules.Labels.ToList();

        BuildHotkeyRows();

        _loading = true;
        LoadFrom(App.Settings);
        ApplyFeatureLayout();
        _loading = false;

        HookEvents();
        Loaded += (_, _) =>
        {
            HookEvents();
            ReloadFromSettings();
        };
        Unloaded += (_, _) => UnhookEvents();

        ReloadUnfairPresets();
        RenderClickerState();
        RenderMacroState();
        RenderItemDesyncState();
        RenderCharacterDesyncState();
        RenderFakeLagState();
        RenderTriggerbotState();
        RenderAutoAfkState();
        RenderPresetStatus();
        RenderHotkeyConflicts();
        RenderCheatState();
        RenderOffsetsBanner();
        RenderNoClipState();
        RenderFlyState();
        RenderWorldState();
        RenderInfJumpState();
        RenderFreezeState();
        RenderProxyState();
    }

    private void LoadFrom(ZoxSettings s)
    {
        SnapTapToggle.IsChecked = s.SnapTapEnabled;
        SnapTapPriorityCombo.SelectedItem = s.SnapTapPriority;
        SnapTapGroupsBox.Text = s.SnapTapKeyGroups;

        ClickerToggle.IsChecked = s.AutoClickerEnabled;
        ModeCombo.SelectedItem = s.AutoClickerMode;
        CpsBox.Value = s.AutoClickerCps;
        HotkeyBox.Text = AutoClicker.KeyName(s.AutoClickerHotkey);

        KeyMacroToggle.IsChecked = s.KeyMacroEnabled;
        MacroHotkeyBox.Text = AutoClicker.KeyName(s.KeyMacroHotkey);
        MacroKeyBox.Text = AutoClicker.KeyName(s.KeyMacroVirtualKey);
        MacroTargetCombo.SelectedItem = s.KeyMacroTarget;
        MacroModeCombo.SelectedItem = s.KeyMacroMode;
        MacroHoldBox.Value = s.KeyMacroHoldMs;
        MacroIntervalBox.Value = s.KeyMacroIntervalMs;

        ItemDesyncToggle.IsChecked = s.ItemDesyncEnabled;
        ItemDesyncHotkeyBox.Text = AutoClicker.KeyName(s.ItemDesyncHotkey);
        ItemDesyncSlotBox.Value = s.ItemDesyncSlot;
        ItemDesyncStatusText.Text = ItemDesyncService.Describe();

        AimbotToggle.IsChecked = s.AimbotEnabled;
        AimbotHotkeyBox.Text = AutoClicker.KeyName(s.AimbotHotkey);
        AimbotModeCombo.SelectedItem = s.AimbotMode;
        AimbotPartCombo.SelectedItem = s.AimbotTargetPart;
        AimbotFovBox.Value = s.AimbotFov;
        UseFovToggle.IsChecked = s.AimbotUseFov;
        SmoothingBox.Value = s.AimbotSmoothing;
        PredictionToggle.IsChecked = s.AimbotPrediction;
        PredictionFactorBox.Value = s.AimbotPredictionFactor;
        HardLockToggle.IsChecked = s.AimbotHardLock;
        AutoSwitchToggle.IsChecked = s.AimbotAutoSwitch;
        TargetIgnoreBox.Text = s.TargetIgnoreNames;
        TargetMaxDistanceBox.Value = s.TargetMaxDistance;

        _triggerbotHotkey = s.TriggerbotHotkey;
        TriggerbotToggle.IsChecked = s.TriggerbotEnabled;
        TriggerbotHotkeyBox.Text = AutoClicker.KeyName(s.TriggerbotHotkey);
        TriggerbotModeCombo.SelectedItem = s.TriggerbotMode;
        TriggerbotPartCombo.SelectedItem = s.TriggerbotPart;
        TriggerbotRadiusBox.Value = s.TriggerbotRadius;
        TriggerbotCooldownBox.Value = s.TriggerbotCooldownMs;
        TriggerbotStatusText.Text = TriggerbotStatus(s);

        EspToggle.IsChecked = s.EspEnabled;
        EspBoxToggle.IsChecked = s.EspBox;
        EspNameToggle.IsChecked = s.EspName;
        EspHealthToggle.IsChecked = s.EspHealth;
        EspDistanceToggle.IsChecked = s.EspDistance;
        EspSkeletonToggle.IsChecked = s.EspSkeleton;
        EspTracersToggle.IsChecked = s.EspTracers;
        EspChamsToggle.IsChecked = s.EspChams;
        EspDistanceBox.Value = s.EspMaxDistance;
        EspFpsBox.Value = s.EspFps;
        EspTracersFromCenterToggle.IsChecked = s.EspTracersFromCenter;
        EspRadarToggle.IsChecked = s.EspRadar;
        EspRadarRangeBox.Value = s.EspRadarRange;
        EspColorRuleCombo.SelectedItem = s.EspColorRule;
        EspObjectsToggle.IsChecked = s.EspObjects;
        EspObjectFilterBox.Text = s.EspObjectFilter;
        EspObjectMaxDistanceBox.Value = s.EspObjectMaxDistance;
        EspPlayerListToggle.IsChecked = s.EspPlayerList;

        FovToggle.IsChecked = s.FovEnabled;
        FovDegreesBox.Value = s.FovDegrees;

        FlyToggle.IsChecked = s.FlyEnabled;
        FlySpeedBox.Value = s.FlySpeed;
        WalkSpeedToggle.IsChecked = s.WalkSpeedEnabled;
        WalkSpeedBox.Value = s.WalkSpeedValue;
        JumpPowerToggle.IsChecked = s.JumpPowerEnabled;
        JumpPowerBox.Value = s.JumpPowerValue;
        NoclipToggle.IsChecked = s.NoclipEnabled;
        FullbrightToggle.IsChecked = s.FullbrightEnabled;
        HitboxToggle.IsChecked = s.HitboxExpanderEnabled;
        HitboxScaleBox.Value = s.HitboxScale;
        InfJumpToggle.IsChecked = s.InfiniteJumpEnabled;
        FreezeModeCombo.SelectedItem = s.FreezeMode;

        FreezeToggle.IsChecked = s.FreezeEnabled;
        FreezeHotkeyBox.Text = AutoClicker.KeyName(s.FreezeHotkey);
        FreezeSecondsBox.Value = s.FreezeAutoUnfreezeSeconds;

        _lagHotkey = s.LagSwitchHotkey;
        LagSwitchToggle.IsChecked = s.LagSwitchEnabled;
        LagHotkeyBox.Text = AutoClicker.KeyName(s.LagSwitchHotkey);
        LagSecondsBox.Value = s.LagSwitchSeconds;
        LagSwitchText.Text = LagSwitchHost.Describe();

        ProxyToggle.IsChecked = s.FlagProxyEnabled;
        _characterDesyncHotkey = s.CharacterDesyncHotkey;
        CharacterDesyncToggle.IsChecked = s.CharacterDesyncEnabled;
        CharacterDesyncHotkeyBox.Text = AutoClicker.KeyName(s.CharacterDesyncHotkey);
        CharacterDesyncModeCombo.SelectedItem = s.CharacterDesyncMode;
        CharacterDesyncStatusText.Text = CharacterDesyncHost.Describe();
        _fakeLagHotkey = s.FakeLagHotkey;
        FakeLagToggle.IsChecked = s.FakeLagEnabled;
        FakeLagHotkeyBox.Text = AutoClicker.KeyName(s.FakeLagHotkey);
        FakeLagModeCombo.SelectedItem = s.FakeLagMode;
        FakeLagDelayMsBox.Value = s.FakeLagDelayMs;
        FakeLagStatusText.Text = CharacterDesyncHost.DescribeFakeLag();

        AutoAfkToggle.IsChecked = s.AutoAfkEnabled;
        AutoAfkIntervalBox.Value = s.AutoAfkIntervalSeconds;
        AutoAfkStatusText.Text = AutoAfkService.Describe();

        UnfairPresetAutoToggle.IsChecked = s.UnfairPresetAutoApply;

        RefreshHotkeyBoxes();
    }

    /// <summary>
    /// A feature that is off shows only its switch row; its settings appear
    /// the moment the switch is on. Keeps the page short and puts the next
    /// control exactly where it is needed instead of behind a wall of fields.
    /// </summary>
    private void ApplyFeatureLayout()
    {
        SnapTapOptions.Visibility = SnapTapToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        ClickerOptions.Visibility = ClickerToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        MacroOptions.Visibility = KeyMacroToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        ItemDesyncOptions.Visibility = ItemDesyncToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        FreezeOptions.Visibility = FreezeToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        AimbotOptions.Visibility = AimbotToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        TriggerbotOptions.Visibility = TriggerbotToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        EspOptions.Visibility = EspToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        FovOptions.Visibility = FovToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        HitboxOptions.Visibility = HitboxToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        FlyOptions.Visibility = FlyToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        WalkSpeedOptions.Visibility = WalkSpeedToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        JumpPowerOptions.Visibility = JumpPowerToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        LagSwitchOptions.Visibility = LagSwitchToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        CharacterDesyncOptions.Visibility = CharacterDesyncToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        FakeLagOptions.Visibility = FakeLagToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        AutoAfkOptions.Visibility = AutoAfkToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------- snap tap

    private void OnSnapTapChanged(object sender, RoutedEventArgs e) => Commit();

    private void OnSnapTapPriorityChanged(object sender, SelectionChangedEventArgs e) => Commit();

    /// <summary>
    /// Store the parsed-and-reformatted key groups rather than what was typed,
    /// so an unusable group is visibly dropped now instead of sitting in
    /// settings.json looking like it works.
    /// </summary>
    private void OnSnapTapGroupsChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        string typed = SnapTapGroupsBox.Text?.Trim() ?? "";
        var groups = SnapTapGroups.Parse(typed);
        string cleaned = SnapTapGroups.Format(groups);

        if (!string.Equals(cleaned, typed, StringComparison.Ordinal))
        {
            SnapTapGroupsBox.Text = cleaned;

            if (groups.Count == 0 && typed.Length > 0)
                SaveStatusText.Text = "No usable key groups there — each group needs at least two keys.";
        }

        Commit();
    }

    // ------------------------------------------------------------- clicker

    private void OnClickerChanged(object sender, RoutedEventArgs e) => Commit();

    /// <summary>Every toggle / number / text control in the new sections.</summary>
    private void OnTraitChanged(object sender, RoutedEventArgs e) => Commit();

    /// <summary>Combo boxes have their own event args, so their own handler.</summary>
    private void OnComboChanged(object sender, SelectionChangedEventArgs e) => Commit();

    private void OnModeChanged(object sender, SelectionChangedEventArgs e) => Commit();

    private void OnCpsChanged(object sender, RoutedEventArgs e) => Commit();

    /// <summary>
    /// Bind the key that was pressed. The box is read-only and never inserts
    /// text: it is a key catcher, and letting a letter in would show "A6" for
    /// what is really the F6 key.
    /// </summary>
    private void OnHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        // Esc is the way out of a capture you did not mean to start.
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HotkeyBox.Text = AutoClicker.KeyName(App.Settings.AutoClickerHotkey);
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);

        if (virtualKey <= 0)
            return;

        e.Handled = true;
        App.Settings.AutoClickerHotkey = virtualKey;
        HotkeyBox.Text = AutoClicker.KeyName(virtualKey);
        Commit();
    }

    private void OnClickerStateChanged() => Dispatcher.BeginInvoke(RenderClickerState);

    // ------------------------------------------------------------- key macro

    private void OnKeyMacroChanged(object sender, RoutedEventArgs e) => Commit();

    private void OnMacroComboChanged(object sender, SelectionChangedEventArgs e) => Commit();

    private void OnMacroNumberChanged(object sender, RoutedEventArgs e) => Commit();

    private void OnMacroStateChanged() => Dispatcher.BeginInvoke(RenderMacroState);

    /// <summary>Bind the macro's on/off hotkey.</summary>
    private void OnMacroHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            MacroHotkeyBox.Text = AutoClicker.KeyName(App.Settings.KeyMacroHotkey);
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);
        if (virtualKey <= 0)
            return;

        e.Handled = true;
        App.Settings.KeyMacroHotkey = virtualKey;
        MacroHotkeyBox.Text = AutoClicker.KeyName(virtualKey);
        Commit();
    }

    /// <summary>Bind the key the macro presses.</summary>
    private void OnMacroKeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            MacroKeyBox.Text = AutoClicker.KeyName(App.Settings.KeyMacroVirtualKey);
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);
        if (virtualKey <= 0)
            return;

        e.Handled = true;
        App.Settings.KeyMacroVirtualKey = virtualKey;
        MacroKeyBox.Text = AutoClicker.KeyName(virtualKey);
        Commit();
    }

    private void RenderMacroState()
    {
        var s = App.Settings;

        if (!s.KeyMacroEnabled)
        {
            MacroStatusText.Text = "Off.";
            return;
        }

        if (!KeyMacroService.IsRunning)
        {
            MacroStatusText.Text =
                "Ready, but Windows refused the keyboard hook — the hotkey will not work. "
                + "Try running Zox as administrator, or pick another key.";
            return;
        }

        string key = AutoClicker.KeyName(s.KeyMacroHotkey);
        string what = KeyMacroTargets.IsMouse(s.KeyMacroTarget)
            ? s.KeyMacroTarget.ToLowerInvariant()
            : AutoClicker.KeyName(s.KeyMacroVirtualKey);
        string rate = $"every {s.KeyMacroIntervalMs} ms";

        if (KeyMacroModes.IsWalkhop(s.KeyMacroMode))
        {
            MacroStatusText.Text = KeyMacroService.IsActive
                ? $"Walking forward and jumping {rate} — press {key} again to stop."
                : $"Idle — press {key} to walk and hop. Holds W the whole time.";
            return;
        }

        MacroStatusText.Text = KeyMacroService.IsActive
            ? (KeyMacroModes.IsSpam(s.KeyMacroMode)
                ? $"Spamming {what} {rate} — press {key} again to stop."
                : $"Holding {what} for {s.KeyMacroHoldMs} ms {rate} — press {key} again to stop.")
            : $"Idle — press {key} to start.";
    }

    // ------------------------------------------------------------- item desync

    private void OnItemDesyncChanged() => Dispatcher.BeginInvoke(RenderItemDesyncState);

    private void RenderItemDesyncState()
    {
        ItemDesyncStatusText.Text = ItemDesyncService.Describe();
    }

    private void OnItemDesyncHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ItemDesyncHotkeyBox.Text = AutoClicker.KeyName(App.Settings.ItemDesyncHotkey);
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);
        if (virtualKey <= 0)
            return;

        e.Handled = true;
        App.Settings.ItemDesyncHotkey = virtualKey;
        ItemDesyncHotkeyBox.Text = AutoClicker.KeyName(virtualKey);
        Commit();
    }

    // ------------------------------------------------------------- character desync

    private void OnCharacterDesyncChanged() => Dispatcher.BeginInvoke(() =>
    {
        RenderCharacterDesyncState();
        RenderFakeLagState();
    });

    private void RenderCharacterDesyncState()
    {
        CharacterDesyncStatusText.Text = CharacterDesyncHost.Describe();
    }

    private void RenderFakeLagState()
    {
        FakeLagStatusText.Text = CharacterDesyncHost.DescribeFakeLag();
    }

    private void OnCharacterDesyncHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CharacterDesyncHotkeyBox.Text = AutoClicker.KeyName(_characterDesyncHotkey);
            return;
        }

        if (e.Key == Key.Back)
        {
            e.Handled = true;
            _characterDesyncHotkey = 0;
            CharacterDesyncHotkeyBox.Text = AutoClicker.KeyName(0);
            Commit();
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);
        if (virtualKey <= 0)
            return;

        e.Handled = true;
        _characterDesyncHotkey = virtualKey;
        CharacterDesyncHotkeyBox.Text = AutoClicker.KeyName(virtualKey);
        Commit();
    }

    private void OnFakeLagHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FakeLagHotkeyBox.Text = AutoClicker.KeyName(_fakeLagHotkey);
            return;
        }

        if (e.Key == Key.Back)
        {
            e.Handled = true;
            _fakeLagHotkey = 0;
            FakeLagHotkeyBox.Text = AutoClicker.KeyName(0);
            Commit();
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);
        if (virtualKey <= 0)
            return;

        e.Handled = true;
        _fakeLagHotkey = virtualKey;
        FakeLagHotkeyBox.Text = AutoClicker.KeyName(virtualKey);
        Commit();
    }

    // ------------------------------------------------------------- triggerbot

    private void OnTriggerbotHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            TriggerbotHotkeyBox.Text = AutoClicker.KeyName(_triggerbotHotkey);
            return;
        }

        if (e.Key == Key.Back)
        {
            e.Handled = true;
            _triggerbotHotkey = 0;
            TriggerbotHotkeyBox.Text = AutoClicker.KeyName(0);
            Commit();
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);
        if (virtualKey <= 0)
            return;

        e.Handled = true;
        _triggerbotHotkey = virtualKey;
        TriggerbotHotkeyBox.Text = AutoClicker.KeyName(virtualKey);
        Commit();
    }

    private void RenderTriggerbotState()
    {
        TriggerbotStatusText.Text = TriggerbotStatus(App.Settings);
    }

    private static string TriggerbotStatus(ZoxSettings s)
    {
        if (!s.TriggerbotEnabled)
            return "Off.";

        if (s.TriggerbotHotkey is < 1 or > 0xFF)
            return "Armed, but no hotkey is bound - nothing will fire.";

        string key = AutoClicker.KeyName(s.TriggerbotHotkey);
        string how = HotkeyModes.IsHold(s.TriggerbotMode)
            ? $"hold {key} while Roblox is focused"
            : $"press {key} while Roblox is focused to toggle";
        return $"Armed - {how}. Clicks on a player within " +
               $"{Triggerbot.ClampRadius(s.TriggerbotRadius):0} px of the cursor, " +
               $"at most once every {Triggerbot.ClampCooldownMs(s.TriggerbotCooldownMs)} ms.";
    }

    // ------------------------------------------------------------- auto-afk

    private void OnAutoAfkChanged() => Dispatcher.BeginInvoke(RenderAutoAfkState);

    private void RenderAutoAfkState()
    {
        AutoAfkStatusText.Text = AutoAfkService.Describe();
    }

    // ------------------------------------------------------------- presets

    private void OnSessionChanged() => Dispatcher.BeginInvoke(RenderPresetStatus);

    private void RenderPresetStatus()
    {
        UnfairPresetAutoStatusText.Text = LaunchSessionHost.PresetStatus;
    }

    // WPF Frame keeps page instances in its journal and raises Unloaded when
    // navigating away, so static-service events are hooked on Loaded and
    // released on Unloaded instead of only in the constructor.
    private void HookEvents()
    {
        if (_eventsHooked)
            return;
        _eventsHooked = true;
        AutoClickerService.Changed += OnClickerStateChanged;
        KeyMacroService.Changed += OnMacroStateChanged;
        CheatHost.Changed += OnCheatStateChanged;
        FlagProxyHost.Changed += OnProxyStateChanged;
        LagSwitchHost.Changed += OnLagSwitchChanged;
        FreezeHost.Changed += OnFreezeStateChanged;
        ItemDesyncService.Changed += OnItemDesyncChanged;
        CharacterDesyncHost.Changed += OnCharacterDesyncChanged;
        AutoAfkService.Changed += OnAutoAfkChanged;
        LaunchSessionHost.Changed += OnSessionChanged;
        App.SettingsChanged += OnSettingsChanged;
    }

    private void UnhookEvents()
    {
        if (!_eventsHooked)
            return;
        _eventsHooked = false;
        AutoClickerService.Changed -= OnClickerStateChanged;
        KeyMacroService.Changed -= OnMacroStateChanged;
        CheatHost.Changed -= OnCheatStateChanged;
        FlagProxyHost.Changed -= OnProxyStateChanged;
        LagSwitchHost.Changed -= OnLagSwitchChanged;
        FreezeHost.Changed -= OnFreezeStateChanged;
        ItemDesyncService.Changed -= OnItemDesyncChanged;
        CharacterDesyncHost.Changed -= OnCharacterDesyncChanged;
        AutoAfkService.Changed -= OnAutoAfkChanged;
        LaunchSessionHost.Changed -= OnSessionChanged;
        App.SettingsChanged -= OnSettingsChanged;
    }

    private void ReloadUnfairPresets()
    {
        _presets.Clear();
        _presets.AddRange(_presetStore.Load());
        RenderUnfairPresets();
    }

    private void RenderUnfairPresets()
    {
        UnfairPresetListPanel.Children.Clear();
        bool any = _presets.Count > 0;
        UnfairPresetEmptyText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        foreach (var preset in _presets)
            UnfairPresetListPanel.Children.Add(BuildPresetRow(preset));
    }

    private Border BuildPresetRow(UnfairPreset preset)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = preset.Name,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = $"{preset.Count} settings - {preset.DescribePlace()}",
            FontSize = 11.5,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = (Brush)FindResource("TextTertiary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(text, 0);
        grid.Children.Add(text);

        var load = new Wpf.Ui.Controls.Button
        {
            Content = "Load",
            Style = (Style)FindResource("ZoxButtonSecondary"),
            Height = 32,
            MinWidth = 72,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Tag = preset,
        };
        load.Click += OnLoadUnfairPreset;
        Grid.SetColumn(load, 1);
        grid.Children.Add(load);

        var bind = new Wpf.Ui.Controls.Button
        {
            Content = "Bind current",
            Style = (Style)FindResource("ZoxButtonGhost"),
            Height = 32,
            MinWidth = 96,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Tag = preset,
            ToolTip = "Bind this preset to the place the current Roblox session is in",
        };
        bind.Click += OnBindUnfairPresetToCurrent;
        Grid.SetColumn(bind, 2);
        grid.Children.Add(bind);

        var delete = new Wpf.Ui.Controls.Button
        {
            Content = "Delete",
            Style = (Style)FindResource("ZoxButtonGhost"),
            Height = 32,
            MinWidth = 72,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Tag = preset,
        };
        delete.Click += OnDeleteUnfairPreset;
        Grid.SetColumn(delete, 3);
        grid.Children.Add(delete);

        return new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            Child = grid,
            SnapsToDevicePixels = true,
        };
    }

    private void OnSaveUnfairPreset(object sender, RoutedEventArgs e)
    {
        string name = (UnfairPresetNameBox.Text ?? "").Trim();
        if (name.Length == 0)
        {
            UnfairPresetStatusText.Text = "Enter a preset name first.";
            return;
        }
        if (name.Length > 60)
            name = name[..60].Trim();

        long? placeId = null;
        string placeText = (UnfairPresetPlaceBox.Text ?? "").Trim();
        if (placeText.Length > 0)
        {
            if (!LaunchLink.TryParseTarget(placeText, out JoinTarget target, out string parseError))
            {
                UnfairPresetStatusText.Text = parseError;
                return;
            }
            placeId = target.PlaceId;
        }

        var preset = new UnfairPreset
        {
            Name = name,
            PlaceId = placeId,
            Values = UnfairSettingsScope.Capture(App.Settings),
        };

        int existing = _presets.FindIndex(p =>
            string.Equals(p.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
            _presets[existing] = preset;
        else
            _presets.Insert(0, preset);

        if (!_presetStore.Save(_presets))
        {
            UnfairPresetStatusText.Text =
                "Could not write unfair-presets.json - check permissions on the Zox data folder.";
            ReloadUnfairPresets();
            return;
        }

        UnfairPresetNameBox.Text = "";
        UnfairPresetPlaceBox.Text = "";
        UnfairPresetStatusText.Text = $"Saved '{preset.Name}' ({preset.Count} settings).";
        RenderUnfairPresets();
    }

    private void OnLoadUnfairPreset(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not UnfairPreset preset)
            return;

        int applied = UnfairSettingsScope.Apply(App.Settings, preset);
        bool saved = SaveSettingsQuiet();
        ApplyLiveServices(App.Settings);
        App.RaiseSettingsChanged(App.Settings);
        ReloadFromSettings();
        UnfairPresetStatusText.Text = saved
            ? $"Loaded '{preset.Name}' ({applied} settings)."
            : $"Loaded '{preset.Name}', but settings.json could not be written.";
    }

    private void OnDeleteUnfairPreset(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not UnfairPreset preset)
            return;

        _presets.Remove(preset);
        bool saved = _presetStore.Save(_presets);
        UnfairPresetStatusText.Text = saved
            ? $"Removed '{preset.Name}'."
            : "Removed here, but unfair-presets.json could not be written.";
        RenderUnfairPresets();
    }

    private void OnBindUnfairPresetToCurrent(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not UnfairPreset preset)
            return;

        long place = LaunchSessionHost.CurrentPlaceId;
        if (place <= 0)
        {
            UnfairPresetStatusText.Text = "No Roblox session seen yet - join a game first, or type a place above and save.";
            return;
        }

        preset.PlaceId = place;
        bool saved = _presetStore.Save(_presets);
        UnfairPresetStatusText.Text = saved
            ? $"Bound '{preset.Name}' to place {place}."
            : "Bound here, but unfair-presets.json could not be written.";
        RenderUnfairPresets();
    }

    // ------------------------------------------------------------- hotkeys

    private void BuildHotkeyRows()
    {
        HotkeyRowsPanel.Children.Clear();
        _hotkeyBoxes.Clear();

        string lastGroup = "";
        foreach (var entry in HotkeyCatalog.Switches)
        {
            if (!string.Equals(entry.Group, lastGroup, StringComparison.Ordinal))
            {
                lastGroup = entry.Group;
                HotkeyRowsPanel.Children.Add(new TextBlock
                {
                    Text = entry.Group.ToUpperInvariant(),
                    Style = (Style)FindResource("ZoxSectionLabel"),
                    Margin = new Thickness(12, 10, 12, 2),
                });
            }

            var grid = new Grid { Margin = new Thickness(12, 4, 12, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
            text.Children.Add(new TextBlock
            {
                Text = entry.Label,
                Style = (Style)FindResource("ZoxRowTitle"),
            });
            text.Children.Add(new TextBlock
            {
                Text = entry.Kind + ".",
                Style = (Style)FindResource("ZoxRowDescription"),
            });
            Grid.SetColumn(text, 0);
            grid.Children.Add(text);

            var box = new Wpf.Ui.Controls.TextBox
            {
                Width = 170,
                VerticalAlignment = VerticalAlignment.Center,
                IsReadOnly = true,
                Style = (Style)FindResource("ZoxTextBox"),
                Tag = entry.Id,
                ToolTip = "Focus this box and press a key to bind it; Backspace clears",
            };
            box.PreviewKeyDown += OnFeatureHotkeyKeyDown;
            Grid.SetColumn(box, 1);
            grid.Children.Add(box);

            _hotkeyBoxes[entry.Id] = box;
            HotkeyRowsPanel.Children.Add(grid);
        }
    }

    private void RefreshHotkeyBoxes()
    {
        foreach (var (id, box) in _hotkeyBoxes)
        {
            var entry = HotkeyCatalog.Find(id);
            if (entry is not null)
                box.Text = AutoClicker.KeyName(entry.Get(App.Settings));
        }
    }

    private void OnFeatureHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;
        if (sender is not Wpf.Ui.Controls.TextBox { Tag: string id } box)
            return;

        var entry = HotkeyCatalog.Find(id);
        if (entry is null)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            box.Text = AutoClicker.KeyName(entry.Get(App.Settings));
            return;
        }

        int virtualKey;
        if (e.Key == Key.Back)
        {
            e.Handled = true;
            virtualKey = 0;
        }
        else
        {
            virtualKey = KeyInterop.VirtualKeyFromKey(
                e.Key == Key.System ? e.SystemKey : e.Key);
            if (virtualKey <= 0)
                return;
            e.Handled = true;
        }

        entry.Set(App.Settings, virtualKey);
        App.Settings.Normalize();
        bool saved = SaveSettingsQuiet();

        RefreshHotkeyBoxes();
        RenderHotkeyConflicts();
        SaveStatusText.Text = saved
            ? ""
            : "Could not write settings.json - check permissions on the Zox data folder.";
        App.RaiseSettingsChanged(App.Settings);
    }

    private void RenderHotkeyConflicts()
    {
        var conflicts = HotkeyCatalog.FindConflicts(App.Settings);
        var gameKeys = HotkeyCatalog.FindGameKeyWarnings(App.Settings);

        if (conflicts.Count == 0 && gameKeys.Count == 0)
        {
            HotkeyConflictText.Text = "No conflicts. Every bound key is used once.";
            return;
        }

        var lines = new List<string>();
        foreach (var conflict in conflicts)
        {
            lines.Add($"Conflict - {conflict.KeyName}: " +
                      $"{string.Join(", ", conflict.Labels)} share this key; one press fires both.");
        }
        foreach (var warning in gameKeys)
        {
            lines.Add($"Game key - {warning.KeyName}: " +
                      $"{string.Join(", ", warning.Labels)} " +
                      $"{(warning.Labels.Count == 1 ? "uses" : "use")} a key Roblox games commonly bind.");
        }
        HotkeyConflictText.Text = string.Join(Environment.NewLine, lines);
    }

    // ------------------------------------------------------------- remote sync

    private void OnSettingsChanged(ZoxSettings _)
    {
        if (_remoteSyncQueued)
            return;
        _remoteSyncQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _remoteSyncQueued = false;
            ReloadFromSettings();
        });
    }

    private void ReloadFromSettings()
    {
        _loading = true;
        try
        {
            LoadFrom(App.Settings);
            ApplyFeatureLayout();
        }
        finally
        {
            _loading = false;
        }

        RenderClickerState();
        RenderMacroState();
        RenderItemDesyncState();
        RenderCharacterDesyncState();
        RenderFakeLagState();
        RenderTriggerbotState();
        RenderAutoAfkState();
        RenderPresetStatus();
        RenderHotkeyConflicts();
        RenderCheatState();
        RenderOffsetsBanner();
        RenderNoClipState();
        RenderFlyState();
        RenderWorldState();
        RenderInfJumpState();
        RenderFreezeState();
        RenderProxyState();
    }

    private static bool SaveSettingsQuiet()
    {
        try
        {
            return new SettingsStore().Save(App.Settings);
        }
        catch (Exception ex)
        {
            App.Log.Error($"unfair: could not save settings: {ex.Message}");
            return false;
        }
    }

    private static void ApplyLiveServices(ZoxSettings s)
    {
        SnapTapService.Apply(s);
        AutoClickerService.Apply(s);
        KeyMacroService.Apply(s);
        if (!s.CharacterDesyncEnabled || !s.FakeLagEnabled)
            CharacterDesyncHost.Release();
    }

    // ------------------------------------------------------------- freeze

    private void OnFreezeChanged(object sender, RoutedEventArgs e) => Commit();

    private void OnFreezeStateChanged() => Dispatcher.BeginInvoke(RenderFreezeState);

    private void OnFreezeHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FreezeHotkeyBox.Text = AutoClicker.KeyName(App.Settings.FreezeHotkey);
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);
        if (virtualKey <= 0)
            return;

        e.Handled = true;
        App.Settings.FreezeHotkey = virtualKey;
        FreezeHotkeyBox.Text = AutoClicker.KeyName(virtualKey);
        Commit();
    }

    private void RenderFreezeState()
    {
        FreezeStatusText.Text = FreezeHost.Describe();
    }

    private void RenderNoClipState()
    {
        if (!App.Settings.NoclipEnabled)
        {
            NoclipStatusText.Text = "Off.";
            return;
        }

        NoclipStatusText.Text = CheatHost.NoClipStatus;
    }

    private void RenderFlyState()
    {
        FlyStatusText.Text = CheatHost.FlyStatus;
    }

    private void RenderWorldState()
    {
        FullbrightStatusText.Text = CheatHost.FullbrightStatus;
        HitboxStatusText.Text = CheatHost.HitboxStatus;
    }

    private void RenderInfJumpState()
    {
        InfJumpStatusText.Text = CheatHost.InfiniteJumpStatus;
    }

    private void OnCheatStateChanged() => Dispatcher.BeginInvoke(() =>
    {
        RenderCheatState();
        RenderOffsetsBanner();
        RenderNoClipState();
        RenderFlyState();
        RenderWorldState();
        RenderInfJumpState();
    });

    private void OnProxyStateChanged() => Dispatcher.BeginInvoke(RenderProxyState);

    /// <summary>
    /// Show the freshness banner while the active struct table does not match
    /// the installed client build. It says the build and offers the same local
    /// dump the Offsets page runs; the dump is a no-op while the client is not
    /// in a game, and the result message explains what to do.
    /// </summary>
    private void RenderOffsetsBanner()
    {
        string note = CheatHost.OffsetsFreshnessNote;
        if (note.Length == 0)
        {
            OffsetsBanner.Visibility = Visibility.Collapsed;
            return;
        }

        OffsetsBanner.Visibility = Visibility.Visible;
        OffsetsBannerText.Text = note +
            " Start Roblox and join a simple game, then Dump locally — Zox also tries this automatically.";
    }

    private async void OnBannerDumpLocally(object sender, RoutedEventArgs e)
    {
        OffsetsBannerDumpButton.IsEnabled = false;
        OffsetsBannerText.Text = "Scanning the running Roblox client…";
        try
        {
            var (ok, message, values) = await CheatHost.DumpLocallyAsync();
            ToastHost.Show(message, ok ? ToastKind.Ok : ToastKind.Warn);
            App.Log.Info($"unfair: banner dump — {message}");

            if (ok && values is { Count: > 0 })
            {
                // Share the verified keys so other Zox users on this build get
                // them automatically, same as the Offsets page does.
                _ = CommunityOffsets.UploadAsync(InjectionHost.ClientVersion, values);
            }
        }
        finally
        {
            OffsetsBannerDumpButton.IsEnabled = true;
            RenderOffsetsBanner();
        }
    }

    /// <summary>
    /// The one line that says whether the features are actually working. A
    /// switch that is on while nothing is attached is the exact "saved and did
    /// nothing" bug this repo keeps finding, so it is said out loud.
    /// </summary>
    private void RenderCheatState()
    {
        var s = App.Settings;

        if (!s.AimbotEnabled && !s.TriggerbotEnabled && !s.EspEnabled && !s.FovEnabled &&
            !s.WalkSpeedEnabled && !s.JumpPowerEnabled && !s.NoclipEnabled &&
            !s.FlyEnabled && !s.FullbrightEnabled && !s.HitboxExpanderEnabled &&
            !s.InfiniteJumpEnabled)
        {
            CheatStatusText.Text = "Aimbot, Triggerbot, ESP, FOV and movement are off.";
            return;
        }

        string offsets = CheatHost.HasOffsets
            ? $"{CheatHost.OffsetCount} struct offsets"
            : "the shipped struct offsets";

        string status = $"{CheatHost.Status} · {offsets}";
        if (CheatHost.OffsetVersion.Length > 0)
            status += $" for {CheatHost.OffsetVersion}";

        if (s.AimbotEnabled)
        {
            string key = AutoClicker.KeyName(s.AimbotHotkey);
            status += AimModes.IsToggle(s.AimbotMode)
                ? $" · press {key} to aim"
                : $" · hold {key} to aim";
        }

        CheatStatusText.Text = status;
    }

    private void OnLagSwitchChanged() => Dispatcher.BeginInvoke(SyncLagSwitchState);

    /// <summary>
    /// Follow a hotkey toggle. The page's own switches were the only thing that
    /// could change this before, so without this the caption kept saying "Off"
    /// while the client was firewalled.
    /// </summary>
    private void SyncLagSwitchState()
    {
        _loading = true;
        try
        {
            LagSwitchToggle.IsChecked = App.Settings.LagSwitchEnabled;
        }
        finally
        {
            _loading = false;
        }

        LagSwitchText.Text = LagSwitchHost.Describe();
        ApplyFeatureLayout();
    }

    private void RenderProxyState()
    {
        ProxyStatusText.Text = App.Settings.FlagProxyEnabled
            ? FlagProxyHost.Status
            : "Off.";
    }

    /// <summary>Bind the aimbot key; same key-catcher rules as the clicker's.</summary>
    /// <summary>Bind the lag switch key; same key-catcher rules as the aimbot's.</summary>
    private void OnLagHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            LagHotkeyBox.Text = AutoClicker.KeyName(App.Settings.LagSwitchHotkey);
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);

        if (virtualKey <= 0)
            return;

        e.Handled = true;
        _lagHotkey = virtualKey;
        LagHotkeyBox.Text = AutoClicker.KeyName(virtualKey);
        Commit();
    }

    private void OnAimbotHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_loading)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            AimbotHotkeyBox.Text = AutoClicker.KeyName(App.Settings.AimbotHotkey);
            return;
        }

        int virtualKey = KeyInterop.VirtualKeyFromKey(
            e.Key == Key.System ? e.SystemKey : e.Key);

        if (virtualKey <= 0)
            return;

        e.Handled = true;
        App.Settings.AimbotHotkey = virtualKey;
        AimbotHotkeyBox.Text = AutoClicker.KeyName(virtualKey);
        Commit();
    }

    private void RenderClickerState()
    {
        var s = App.Settings;

        if (!s.AutoClickerEnabled)
        {
            ClickerStatusText.Text = "Off.";
            return;
        }

        string key = AutoClicker.KeyName(s.AutoClickerHotkey);
        string rate = $"{AutoClicker.ClampCps(s.AutoClickerCps)} clicks per second";

        if (!AutoClickerService.IsRunning)
        {
            ClickerStatusText.Text =
                $"Ready, but Windows refused the keyboard hook — the hotkey will not work. "
                + "Try running Zox as administrator, or pick another key.";
            return;
        }

        if (AutoClickerService.IsClicking)
        {
            ClickerStatusText.Text = AutoClickerModes.IsHold(s.AutoClickerMode)
                ? $"Clicking at {rate} while {key} is held."
                : $"Clicking at {rate} — press {key} again to stop.";
            return;
        }

        ClickerStatusText.Text = AutoClickerModes.IsHold(s.AutoClickerMode)
            ? $"Idle — hold {key} to click."
            : $"Idle — press {key} to start.";
    }

    // ------------------------------------------------------------- saving

    /// <summary>
    /// Copy the controls into settings, write them, and let both services react.
    /// A failed write speaks up: a switch that looks on and is not is exactly
    /// what this page must never do.
    /// </summary>
    private void Commit()
    {
        if (_loading)
            return;

        var s = App.Settings;

        s.SnapTapEnabled = SnapTapToggle.IsChecked == true;
        s.SnapTapPriority = SnapTapPriorityCombo.SelectedItem as string
                            ?? SnapTapPriorityMode.DefaultLabel;
        s.SnapTapKeyGroups = SnapTapGroupsBox.Text ?? "";

        s.AutoClickerEnabled = ClickerToggle.IsChecked == true;
        s.AutoClickerMode = ModeCombo.SelectedItem as string ?? AutoClickerModes.Toggle;
        s.AutoClickerCps = (int)(CpsBox.Value ?? AutoClicker.DefaultCps);

        s.KeyMacroEnabled = KeyMacroToggle.IsChecked == true;
        s.KeyMacroTarget = MacroTargetCombo.SelectedItem as string
                           ?? KeyMacroTargets.DefaultLabel;
        s.KeyMacroMode = MacroModeCombo.SelectedItem as string
                         ?? KeyMacroModes.DefaultLabel;
        s.KeyMacroHoldMs = (int)(MacroHoldBox.Value ?? KeyMacro.DefaultHoldMs);
        s.KeyMacroIntervalMs = (int)(MacroIntervalBox.Value ?? KeyMacro.DefaultIntervalMs);

        s.ItemDesyncEnabled = ItemDesyncToggle.IsChecked == true;
        s.ItemDesyncSlot = (int)(ItemDesyncSlotBox.Value ?? ItemDesync.DefaultSlot);

        s.AimbotEnabled = AimbotToggle.IsChecked == true;
        s.AimbotMode = AimbotModeCombo.SelectedItem as string ?? AimModes.Hold;
        s.AimbotTargetPart = AimbotPartCombo.SelectedItem as string ?? AimParts.Head;
        s.AimbotFov = (float)(AimbotFovBox.Value ?? 150);
        s.AimbotUseFov = UseFovToggle.IsChecked == true;
        s.AimbotSmoothing = (float)(SmoothingBox.Value ?? 1);
        s.AimbotPrediction = PredictionToggle.IsChecked == true;
        s.AimbotPredictionFactor = (float)(PredictionFactorBox.Value ?? 1);
        s.AimbotHardLock = HardLockToggle.IsChecked == true;
        s.AimbotAutoSwitch = AutoSwitchToggle.IsChecked == true;
        s.TargetIgnoreNames = TargetIgnoreBox.Text ?? "";
        s.TargetMaxDistance = (int)(TargetMaxDistanceBox.Value ?? 0);

        s.TriggerbotEnabled = TriggerbotToggle.IsChecked == true;
        s.TriggerbotHotkey = _triggerbotHotkey;
        s.TriggerbotMode = TriggerbotModeCombo.SelectedItem as string ?? HotkeyModes.DefaultLabel;
        s.TriggerbotPart = TriggerbotPartCombo.SelectedItem as string ?? AimParts.DefaultLabel;
        s.TriggerbotRadius = (float)(TriggerbotRadiusBox.Value ?? Triggerbot.DefaultRadius);
        s.TriggerbotCooldownMs = (int)(TriggerbotCooldownBox.Value ?? Triggerbot.DefaultCooldownMs);

        s.EspEnabled = EspToggle.IsChecked == true;
        s.EspBox = EspBoxToggle.IsChecked == true;
        s.EspName = EspNameToggle.IsChecked == true;
        s.EspHealth = EspHealthToggle.IsChecked == true;
        s.EspDistance = EspDistanceToggle.IsChecked == true;
        s.EspSkeleton = EspSkeletonToggle.IsChecked == true;
        s.EspTracers = EspTracersToggle.IsChecked == true;
        s.EspChams = EspChamsToggle.IsChecked == true;
        s.EspMaxDistance = (int)(EspDistanceBox.Value ?? 2000);
        s.EspFps = (int)(EspFpsBox.Value ?? 60);
        s.EspTracersFromCenter = EspTracersFromCenterToggle.IsChecked == true;
        s.EspRadar = EspRadarToggle.IsChecked == true;
        s.EspRadarRange = (int)(EspRadarRangeBox.Value ?? EspRadar.DefaultRange);
        s.EspColorRule = EspColorRuleCombo.SelectedItem as string ?? EspColorRules.DefaultLabel;
        s.EspObjects = EspObjectsToggle.IsChecked == true;
        s.EspObjectFilter = EspObjectFilterBox.Text ?? "";
        s.EspObjectMaxDistance = (int)(EspObjectMaxDistanceBox.Value ?? 500);
        s.EspPlayerList = EspPlayerListToggle.IsChecked == true;

        s.FovEnabled = FovToggle.IsChecked == true;
        s.FovDegrees = (float)(FovDegreesBox.Value ?? 90);

        s.FlyEnabled = FlyToggle.IsChecked == true;
        s.FlySpeed = (float)(FlySpeedBox.Value ?? 50);
        s.WalkSpeedEnabled = WalkSpeedToggle.IsChecked == true;
        s.WalkSpeedValue = (float)(WalkSpeedBox.Value ?? 24);
        s.JumpPowerEnabled = JumpPowerToggle.IsChecked == true;
        s.JumpPowerValue = (float)(JumpPowerBox.Value ?? 65);
        s.NoclipEnabled = NoclipToggle.IsChecked == true;
        s.FullbrightEnabled = FullbrightToggle.IsChecked == true;
        s.HitboxExpanderEnabled = HitboxToggle.IsChecked == true;
        s.HitboxScale = (float)(HitboxScaleBox.Value ?? 4);
        s.InfiniteJumpEnabled = InfJumpToggle.IsChecked == true;

        s.FreezeEnabled = FreezeToggle.IsChecked == true;
        s.FreezeMode = FreezeModeCombo.SelectedItem as string ?? FreezeModes.DefaultLabel;
        s.FreezeAutoUnfreezeSeconds = (int)(FreezeSecondsBox.Value ?? 9);

        s.LagSwitchEnabled = LagSwitchToggle.IsChecked == true;
        s.LagSwitchHotkey = _lagHotkey;
        s.LagSwitchSeconds = (int)(LagSecondsBox.Value ?? 3);

        s.CharacterDesyncEnabled = CharacterDesyncToggle.IsChecked == true;
        s.CharacterDesyncHotkey = _characterDesyncHotkey;
        s.CharacterDesyncMode = CharacterDesyncModeCombo.SelectedItem as string ?? HotkeyModes.DefaultLabel;

        s.FakeLagEnabled = FakeLagToggle.IsChecked == true;
        s.FakeLagHotkey = _fakeLagHotkey;
        s.FakeLagMode = FakeLagModeCombo.SelectedItem as string ?? HotkeyModes.DefaultLabel;
        s.FakeLagDelayMs = (int)(FakeLagDelayMsBox.Value ?? Zox.Core.Network.FakeLag.DefaultDelayMs);

        s.AutoAfkEnabled = AutoAfkToggle.IsChecked == true;
        s.AutoAfkIntervalSeconds = (int)(AutoAfkIntervalBox.Value ?? 300);
        s.UnfairPresetAutoApply = UnfairPresetAutoToggle.IsChecked == true;

        s.FlagProxyEnabled = ProxyToggle.IsChecked == true;

        // Normalize is where the clamps live; re-reading afterwards makes a
        // clamped number visible instead of mysterious.
        s.Normalize();
        CpsBox.Value = s.AutoClickerCps;
        HotkeyBox.Text = AutoClicker.KeyName(s.AutoClickerHotkey);
        MacroHoldBox.Value = s.KeyMacroHoldMs;
        MacroIntervalBox.Value = s.KeyMacroIntervalMs;
        MacroHotkeyBox.Text = AutoClicker.KeyName(s.KeyMacroHotkey);
        MacroKeyBox.Text = AutoClicker.KeyName(s.KeyMacroVirtualKey);
        ItemDesyncSlotBox.Value = s.ItemDesyncSlot;
        TargetIgnoreBox.Text = s.TargetIgnoreNames;
        TargetMaxDistanceBox.Value = s.TargetMaxDistance;
        TriggerbotRadiusBox.Value = s.TriggerbotRadius;
        TriggerbotCooldownBox.Value = s.TriggerbotCooldownMs;
        EspRadarRangeBox.Value = s.EspRadarRange;
        EspObjectMaxDistanceBox.Value = s.EspObjectMaxDistance;
        FakeLagDelayMsBox.Value = s.FakeLagDelayMs;
        AutoAfkIntervalBox.Value = s.AutoAfkIntervalSeconds;

        bool ok;
        try
        {
            ok = new SettingsStore().Save(s);
        }
        catch (Exception ex)
        {
            App.Log.Error($"unfair: could not save settings: {ex.Message}");
            ok = false;
        }

        // Both hooks follow the values just stored: on, off, or rebound.
        SnapTapService.Apply(s);
        AutoClickerService.Apply(s);
        KeyMacroService.Apply(s);

        // The proxy and the injection host listen for this; the cheat worker
        // reads App.Settings itself on every tick.
        App.RaiseSettingsChanged(s);

        SaveStatusText.Text = ok
            ? ""
            : "Could not write settings.json — check permissions on the Zox data folder.";

        // Arming blocks nothing by itself — the hotkey starts a burst. Turning
        // it off has to end a burst that is running, right now.
        if (!s.LagSwitchEnabled && LagSwitchHost.Active)
        {
            LagSwitchHost.Cancel();
            LagSwitchText.Text = LagSwitchHost.Describe();
        }

        // Same rule for the WinDivert features: turning either off releases
        // the filter now; the host re-arms the other one on its next 20 ms pass
        // if it was still active.
        if (!s.CharacterDesyncEnabled || !s.FakeLagEnabled)
            CharacterDesyncHost.Release();

        ApplyFeatureLayout();

        RenderClickerState();
        RenderMacroState();
        RenderItemDesyncState();
        RenderCharacterDesyncState();
        RenderFakeLagState();
        RenderTriggerbotState();
        RenderAutoAfkState();
        RenderPresetStatus();
        RenderHotkeyConflicts();
        RenderCheatState();
        RenderOffsetsBanner();
        RenderNoClipState();
        RenderFlyState();
        RenderWorldState();
        RenderInfJumpState();
        RenderFreezeState();
        RenderProxyState();
    }
}
