using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    public UnfairPage()
    {
        InitializeComponent();

        // Both lists come from Core, so this page cannot offer a value that
        // Normalize would reject on the next save.
        SnapTapPriorityCombo.ItemsSource = SnapTapPriorityMode.Labels.ToList();
        ModeCombo.ItemsSource = AutoClickerModes.Labels.ToList();

        _loading = true;
        LoadFrom(App.Settings);
        _loading = false;

        AutoClickerService.Changed += OnClickerStateChanged;
        Unloaded += (_, _) => AutoClickerService.Changed -= OnClickerStateChanged;

        RenderClickerState();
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

        // Normalize is where the clamps live; re-reading afterwards makes a
        // clamped number visible instead of mysterious.
        s.Normalize();
        CpsBox.Value = s.AutoClickerCps;
        HotkeyBox.Text = AutoClicker.KeyName(s.AutoClickerHotkey);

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

        SaveStatusText.Text = ok
            ? ""
            : "Could not write settings.json — check permissions on the Zox data folder.";

        RenderClickerState();
    }
}
