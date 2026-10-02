using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Controls;
using Microsoft.Win32;
using Zox.Core.Launch;
using Zox.Core.Storage;

namespace Zox.App.Windows;

public partial class LauncherWindow : FluentWindow
{
    private readonly SettingsStore _settingsStore = new();
    private readonly BootstrapperScanner _scanner = new();
    private bool _suppressSelectionEvent;

    public LauncherWindow()
    {
        InitializeComponent();
        Icon = CreateAppIcon();
    }

    /// <summary>Combo entry: the install plus a label that shows its version.</summary>
    private sealed record SourceItem(RobloxInstall Install, string Label)
    {
        public override string ToString() => Label;
    }

    // ------------------------------------------------------------- scanning

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Rescan();
        App.Log.Info("launcher: hub shown");
    }

    private void OnRescan(object sender, RoutedEventArgs e)
    {
        Rescan();
        App.Log.Info("launcher: rescan requested");
    }

    private void Rescan()
    {
        var all = _scanner.Scan();
        var items = new List<SourceItem>();
        foreach (var install in all)
            items.Add(MakeItem(install));

        // log what the scan actually found — this is the first thing to check
        // when the dropdown looks empty
        App.Log.Info(all.Count == 0
            ? "launcher: scan found no Roblox installations"
            : $"launcher: scan found {all.Count}: " +
              string.Join(", ", all.Select(i => $"{i.Id}={i.VersionGuid ?? "?"}")));

        _suppressSelectionEvent = true;
        try
        {
            SourceCombo.ItemsSource = items;

            // honour the saved choice when it still resolves, else take the first
            int index = 0;
            if (App.Settings.LaunchSource == "custom"
                && !string.IsNullOrWhiteSpace(App.Settings.CustomRobloxPath)
                && File.Exists(App.Settings.CustomRobloxPath))
            {
                var custom = _scanner.Resolve("custom", App.Settings.CustomRobloxPath);
                if (custom is not null)
                {
                    items.Add(MakeItem(custom));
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
        // to be. On a machine with only Voidstrap, the default "roblox" names
        // an install that does not exist, which misleads later phases (and the
        // user) about what will be launched. Only writes when it differs, so
        // Rescan doesn't rewrite the file every time.
        if (Selected is { } chosen
            && !string.Equals(App.Settings.LaunchSource, chosen.Install.Id,
                              StringComparison.OrdinalIgnoreCase))
        {
            App.Settings.LaunchSource = chosen.Install.Id;
            _settingsStore.Save(App.Settings);
            App.Log.Info($"launcher: source auto-corrected to {chosen.Install.Id}");
        }

        UpdateCard();
    }

    private static SourceItem MakeItem(RobloxInstall install)
    {
        string version = install.VersionGuid is null
            ? string.Empty
            : $"  ·  {install.VersionGuid}";
        string running = install.IsRunning ? "  (running)" : "";
        return new SourceItem(install,
            $"{install.DisplayName}{version}{running}");
    }

    private SourceItem? Selected =>
        SourceCombo.SelectedItem as SourceItem;

    private void UpdateCard()
    {
        var item = Selected;
        if (item is null)
        {
            LaunchDetail.Text = "No installation detected. Use Browse... to point at "
                              + "a RobloxPlayerBeta.exe.";
            StatusText.Text = "Nothing found under %LOCALAPPDATA%. "
                            + "Roblox, Voidstrap, Bloxstrap and Frostap are scanned.";
            return;
        }

        LaunchDetail.Text = item.Install.ExecutablePath;
        StatusText.Text = item.Install.IsRunning
            ? "Roblox is already running."
            : "Ready.";
    }

    // ------------------------------------------------------------- actions

    private void OnSourceChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvent)
            return;

        if (Selected is { } item)
        {
            App.Settings.LaunchSource = item.Install.Id;
            _settingsStore.Save(App.Settings);
            App.Log.Info($"launcher: source -> {item.Install.Id}");
        }
        UpdateCard();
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
        Rescan();
    }

    private void OnLaunch(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item)
        {
            StatusText.Text = "Nothing to launch — pick a source first.";
            return;
        }

        string exe = item.Install.ExecutablePath;
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--app") { UseShellExecute = false });
            App.Log.Info($"launcher: launched {exe} --app");
            StatusText.Text = $"Launched {item.Install.DisplayName}.";
        }
        catch (Exception ex)
        {
            App.Log.Error($"launcher: failed to launch {exe}: {ex.Message}");
            StatusText.Text = $"Could not launch: {ex.Message}";
        }
    }

    private void OnOpenManager(object sender, RoutedEventArgs e)
    {
        App.Log.Info("launcher: opening manager");
        var manager = new MainWindow();
        manager.Show();
        // the hub stays open behind it; Phase 6 decides the real window model
    }

    // ------------------------------------------------------------- icon

    /// <summary>
    /// Window/taskbar icon rendered from the canonical favicon geometry
    /// (branding/favicon.svg via ZoxBrand.xaml) — accent-agnostic, no
    /// raster derivative needed. Falls back to the packaged .ico.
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
                    // brand-violet glyph on transparent background
                    Brush = new SolidColorBrush(Color.FromRgb(0x6C, 0x5C, 0xE7)),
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