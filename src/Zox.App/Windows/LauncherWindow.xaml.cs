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
using Zox.Core.Launch;
using Zox.Core.Storage;

namespace Zox.App.Windows;

/// <summary>
/// The launcher hub (reference/DESIGN.md "Window Z"): a fixed 640x400 window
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
    /// Where the Donate link points. Left empty on purpose until there is a real
    /// link — the handler says so on screen rather than opening an empty URL,
    /// because a button that silently does nothing is worse than one that
    /// admits it.
    /// </summary>
    private const string DonateUrl = "";

    private readonly SettingsStore _settingsStore = new();
    private readonly BootstrapperScanner _scanner = new();
    private bool _suppressSelectionEvent;

    /// <summary>
    /// How much of the user's configured skin strength this screen shows, as a
    /// multiplier on <see cref="ZoxSettings.BackgroundOpacity"/>.
    ///
    /// The hub is artwork-forward: the violet skin is the visual event, not a
    /// haze sitting behind dark cards, so it runs the skin well past the 1.0 the
    /// setting literally names (the default 0.35 comes out at 0.84). It still
    /// multiplies by whatever the user chose — a setting of 0 still means no
    /// picture — and the clamp inside <see cref="Skin.Bind"/> keeps it at 1.0 if
    /// they turn the setting up themselves.
    ///
    /// The manager shell deliberately stays at 0.45x: it is dense with small
    /// text and must not shout. The two screens are not meant to match.
    /// </summary>
    private const double SkinStrength = 2.4;

    public LauncherWindow()
    {
        InitializeComponent();
        Icon = CreateAppIcon();
        Skin.Bind(SkinImage, scale: SkinStrength);
    }

    /// <summary>Combo entry: the install plus a label that shows its version.</summary>
    private sealed record SourceItem(RobloxInstall Install, string Label)
    {
        public override string ToString() => Label;
    }

    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    // ------------------------------------------------------------- scanning

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Round all four window corners so the mica-filled window is
        // seamless instead of showing square bottom corners.
        DwmCorner.SetRound(new WindowInteropHelper(this).Handle);

        VersionText.Text = $"Version {AppVersion}";

        Rescan();

        // Absolute BeginTime offsets (inside Motion.Enter), not chained
        // storyboards: one animation going wrong cannot stall the rest.
        Motion.Enter(WordMarkPath, delayMs: 0, blurRadius: 12, rise: 14);
        Motion.Enter(HeroGlow, delayMs: 40, blurRadius: 0, rise: 0);
        Motion.Enter(VersionText, delayMs: 60, blurRadius: 10, rise: 12);
        Motion.Enter(TopLinks, delayMs: 110, blurRadius: 12, rise: 14);
        // The accent rule draws itself outward as the lock-up settles: the one
        // piece of pure brand motion on the hub.
        Motion.RevealAcross(HeroRule, delayMs: 130);
        Motion.EnterStaggered(
            new FrameworkElement[] { CardLaunch, CardFlags, CardSettings },
            firstDelayMs: 165, stepMs: 45, blurRadius: 12, rise: 14);
        Motion.Enter(SourceRow, delayMs: 320, blurRadius: 12, rise: 14);
        Motion.Enter(StatusRow, delayMs: 365, blurRadius: 10, rise: 10);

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
        // to be. On a machine with only Voidstrap, the default "roblox" names an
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
        }

        UpdateSourceRow();
    }

    /// <summary>
    /// A picker entry. The label is the install's display name and nothing else.
    ///
    /// It used to carry the version GUID as well ("Voidstrap  ·  version-02c37bc5…"),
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
    /// picker's own label ("Voidstrap  ·  version-02c37bc5..."), which made the
    /// first control anyone reads look like a debug field. The detail still has
    /// to be reachable — it is the first thing you are asked for in a support
    /// message — so it lives here instead, in the quiet ink.
    /// </summary>
    private void UpdateSourceRow()
    {
        var item = Selected;
        if (item is null)
        {
            StatusText.Text = "No install found";
            DetailText.Text = "·  Roblox, Voidstrap, Bloxstrap and Frostap are scanned under %LOCALAPPDATA%";
            return;
        }

        StatusText.Text = item.Install.IsRunning ? "Roblox is already running" : "Ready";
        DetailText.Text = item.Install.VersionGuid is { Length: > 0 } version
            ? $"·  {version}"
            : string.Empty;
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

    private void OnOpenFlags(object sender, RoutedEventArgs e) => OpenManager("FastFlags");
    private void OnOpenSettings(object sender, RoutedEventArgs e) => OpenManager("Settings");
    private void OnAbout(object sender, RoutedEventArgs e) => OpenManager("About");

    /// <summary>
    /// Bring the single manager window forward on a page. Reuses
    /// <see cref="MainWindow.Instance"/> rather than constructing a new window
    /// per click, which used to leave a stack of identical windows behind.
    /// </summary>
    private void OpenManager(string tag)
    {
        App.Log.Info($"launcher: opening manager -> {tag}");
        MainWindow manager = MainWindow.Instance ?? new MainWindow();
        manager.ShowPage(tag);
    }

    private void OnDonate(object sender, RoutedEventArgs e)
    {
        if (DonateUrl.Length == 0)
        {
            StatusText.Text = "No donation link is configured yet.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(DonateUrl) { UseShellExecute = true });
            StatusText.Text = "Opened the donation page in your browser.";
        }
        catch (Exception ex)
        {
            App.Log.Error($"launcher: could not open {DonateUrl} — {ex.Message}");
            StatusText.Text = $"Could not open the link: {ex.Message}";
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