using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Zox.Core.Launch;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Settings (Phase 8). Binds directly to the single <see cref="ZoxSettings"/>
/// instance the app runs on — the same one the injection engine reads — rather
/// than keeping a private copy that would drift.
///
/// The controls are populated on load, and changes are written back on their
/// own a moment after you make them rather than only when you find a Save
/// button. That is not a nicety: this app has three controls all labelled
/// "Save" — this page's header, the shell's bottom bar, and Presets — so a
/// setting that persists only on the right one is a setting that silently
/// does not. Flipping a toggle, pressing the wrong Save and closing the app
/// used to throw the change away, which is exactly what "settings aren't
/// saving" means to the person hitting it.
///
/// The debounce is what makes write-through safe. The engine reads
/// <see cref="App.Settings"/> live, so committing on every keystroke would feed
/// it half-typed numbers ("5" on the way to "500"). Half a second of quiet
/// commits the finished value; leaving the page commits whatever is on screen;
/// the Save button commits immediately.
/// </summary>
public partial class SettingsPage : UserControl
{
    private readonly SettingsStore _store = new();
    private readonly BootstrapperScanner _scanner = new();
    private readonly DispatcherTimer _commitTimer;

    private bool _loading = true;
    private bool _suppressSourceEvent;
    private bool _dirty;

    /// <summary>Combo entry: an install plus a label showing its version.</summary>
    private sealed record SourceItem(RobloxInstall Install, string Label)
    {
        public override string ToString() => Label;
    }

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
            Commit(announce: false);
        };

        // Every toggle, wired once. Checked/Unchecked are routed events, so one
        // handler serves both directions and the state is read back off the
        // controls at commit time rather than captured here.
        foreach (var toggle in new[]
                 {
                     VerifyWritesToggle, VpexToggle, FuzzyToggle, AutoInjectToggle,
                     ReassertToggle, ReassertForeverToggle, AnimationsToggle,
                 })
        {
            toggle.Checked += OnToggleChanged;
            toggle.Unchecked += OnToggleChanged;
        }

        // Number boxes commit on focus loss, not on ValueChanged: losing focus
        // is the built-in "you have finished typing here" signal, and it fires
        // when you click Save or a sidebar entry anyway.
        foreach (var box in new[]
                 {
                     ProxyDelayBox, WriteDelayBox, BatchSizeBox,
                     ReassertIntervalBox, AnimationDurationBox,
                 })
        {
            box.LostFocus += (_, _) => MarkDirty();
            box.LostMouseCapture += (_, _) => MarkDirty();
        }

        Loaded += OnLoaded;
        Unloaded += (_, _) => Flush();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LoadFrom(App.Settings);
        RescanInstalls();
        _loading = false;
    }

    // ------------------------------------------------------------- load / save

    private void LoadFrom(ZoxSettings s)
    {
        _loading = true;

        VerifyWritesToggle.IsChecked = s.VerifyWrites;
        VpexToggle.IsChecked = s.VpexBypass;
        FuzzyToggle.IsChecked = s.FuzzyOffsets;
        AutoInjectToggle.IsChecked = s.AutoInject;
        ReassertToggle.IsChecked = s.ReassertEnabled;
        ReassertForeverToggle.IsChecked = s.ReassertForever;
        AnimationsToggle.IsChecked = s.AnimationsEnabled;

        BoolSizeCombo.SelectedIndex = s.BoolSize == 4 ? 1 : 0;
        ProxyDelayBox.Value = s.ProxyDelayMs;
        WriteDelayBox.Value = s.WriteDelayMs;
        BatchSizeBox.Value = s.BatchSize;
        ReassertIntervalBox.Value = s.ReassertIntervalMs;
        AnimationDurationBox.Value = s.AnimationDurationMs;

        BackgroundStrengthBox.Value = (int)Math.Round(
            BackgroundResolver.ResolveOpacity(s) * 100);

        UpdateBackgroundDetail();

        _loading = false;
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e) => MarkDirty();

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
            Commit(announce: false);
    }

    private void OnSave(object sender, RoutedEventArgs e) => Commit(announce: true);

    /// <summary>
    /// Copy every control into <see cref="App.Settings"/> and write it to disk.
    /// </summary>
    /// <param name="announce">Say something on screen. Only for an explicit
    /// Save: announcing every auto-commit would talk over the status line the
    /// user is actually reading.</param>
    private void Commit(bool announce)
    {
        _commitTimer.Stop();
        _dirty = false;

        var s = App.Settings;

        s.VerifyWrites = VerifyWritesToggle.IsChecked == true;
        s.VpexBypass = VpexToggle.IsChecked == true;
        s.FuzzyOffsets = FuzzyToggle.IsChecked == true;
        s.AutoInject = AutoInjectToggle.IsChecked == true;
        s.ReassertEnabled = ReassertToggle.IsChecked == true;
        s.ReassertForever = ReassertForeverToggle.IsChecked == true;
        s.AnimationsEnabled = AnimationsToggle.IsChecked == true;

        s.BoolSize = (BoolSizeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "4" ? 4 : 1;

        s.ProxyDelayMs = (int)(ProxyDelayBox.Value ?? 3);
        s.WriteDelayMs = (int)(WriteDelayBox.Value ?? 20);
        s.BatchSize = (int)(BatchSizeBox.Value ?? 50);
        s.ReassertIntervalMs = (int)(ReassertIntervalBox.Value ?? 1200);
        s.AnimationDurationMs = (int)(AnimationDurationBox.Value ?? 560);

        // Normalize() is the single place clamps live; SettingsStore.Save runs
        // it, so out-of-range numbers typed here come back in range. Re-reading
        // afterwards is what makes that visible instead of mysterious.
        s.Normalize();
        LoadFrom(s);

        bool ok = _store.Save(s);

        App.Log.Info(ok ? "settings: saved" : "settings: SAVE FAILED");

        // Whatever the engine and the watcher need to hear about — delay,
        // verify, auto-inject — hears it now rather than at next launch.
        if (ok)
            App.RaiseSettingsChanged(s);

        if (announce)
        {
            StatusText.Text = ok
                ? "Saved. Re-open Roblox for engine changes to take effect."
                : "Could not write settings.json — check permissions on the Zox data folder.";
        }
        else if (!ok)
        {
            // Never swallow a failed write: a setting that looks applied and
            // is not is the very bug this page was rewritten to kill.
            StatusText.Text =
                "Could not write settings.json — check permissions on the Zox data folder.";
        }
    }

    private void OnBoolSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        // Worth saying out loud: this one silently corrupts memory if wrong.
        StatusText.Text =
            "Bool size changed. Getting this wrong writes past the end of the flag.";

        MarkDirty();
    }

    // ------------------------------------------------------------- installs

    private void OnRescan(object sender, RoutedEventArgs e) => RescanInstalls();

    private void RescanInstalls()
    {
        var all = _scanner.Scan();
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
                "No installation found under %LOCALAPPDATA%. Roblox, Voidstrap, Bloxstrap " +
                "and Frostap are scanned — use Browse... to point at a RobloxPlayerBeta.exe.";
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
        RescanInstalls();
        StatusText.Text = "Using a custom Roblox.";
        MarkDirty();
    }

    // ------------------------------------------------------------- appearance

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
        Skin.SetCustom(copied);

        UpdateBackgroundDetail();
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

    private void UpdateBackgroundDetail()
    {
        string? user = BackgroundResolver.ResolveUserImage(App.Settings);
        BackgroundDetail.Text = user is null
            ? "Using the artwork bundled with Zox."
            : user;
    }
}