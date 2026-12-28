using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Zox.Core.Cheats;
using Zox.Core.Input;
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

    // The lag switch is toggled by a hotkey as well as by the page, so the
    // bound key is kept here and copied into settings on every save — reading it
    // back from the box would turn "F8" into nothing.
    private int _lagHotkey;

    public UnfairPage()
    {
        InitializeComponent();

        // Both lists come from Core, so this page cannot offer a value that
        // Normalize would reject on the next save.
        SnapTapPriorityCombo.ItemsSource = SnapTapPriorityMode.Labels.ToList();
        ModeCombo.ItemsSource = AutoClickerModes.Labels.ToList();
        MacroTargetCombo.ItemsSource = KeyMacroTargets.Labels.ToList();
        MacroModeCombo.ItemsSource = KeyMacroModes.Labels.ToList();
        FreezeModeCombo.ItemsSource = FreezeModes.Labels.ToList();
        AimbotModeCombo.ItemsSource = AimModes.Labels.ToList();
        AimbotPartCombo.ItemsSource = AimParts.Labels.ToList();

        _loading = true;
        LoadFrom(App.Settings);
        _loading = false;

        AutoClickerService.Changed += OnClickerStateChanged;
        KeyMacroService.Changed += OnMacroStateChanged;
        CheatHost.Changed += OnCheatStateChanged;
        FlagProxyHost.Changed += OnProxyStateChanged;
        LagSwitchHost.Changed += OnLagSwitchChanged;
        FreezeHost.Changed += OnFreezeStateChanged;
        Unloaded += (_, _) =>
        {
            AutoClickerService.Changed -= OnClickerStateChanged;
            KeyMacroService.Changed -= OnMacroStateChanged;
            CheatHost.Changed -= OnCheatStateChanged;
            FlagProxyHost.Changed -= OnProxyStateChanged;
            LagSwitchHost.Changed -= OnLagSwitchChanged;
            FreezeHost.Changed -= OnFreezeStateChanged;
        };

        RenderClickerState();
        RenderMacroState();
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

        if (!s.AimbotEnabled && !s.EspEnabled && !s.FovEnabled &&
            !s.WalkSpeedEnabled && !s.JumpPowerEnabled && !s.NoclipEnabled &&
            !s.FlyEnabled && !s.FullbrightEnabled && !s.HitboxExpanderEnabled &&
            !s.InfiniteJumpEnabled)
        {
            CheatStatusText.Text = "Aimbot, ESP, FOV and movement are off.";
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

        RenderClickerState();
        RenderMacroState();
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
