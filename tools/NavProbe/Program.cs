using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Controls;
using GridView = System.Windows.Controls.GridView;
using GridViewColumn = System.Windows.Controls.GridViewColumn;
using GridViewColumnHeader = System.Windows.Controls.GridViewColumnHeader;
using ListView = System.Windows.Controls.ListView;
using Zox.App;
using Zox.App.Windows;

// Diagnostic harness: loads Zox's REAL MainWindow off-screen (never shown, no
// elevation, no Roblox) and reports whether its window chrome actually exists.
//
//   dotnet run --project tools/NavProbe
//
// Why this exists: the manager window shipped for several phases with no
// minimize/maximize/close buttons and could not be dragged, because
// NavigationView.TitleBar is silently ignored by WPF-UI 3.0.5. Nothing in a
// screenshot proves a fix; measuring the real control does.
//
// Not part of Zox.slnx.

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application();

        // The same dictionary stack App.xaml merges, in the same order.
        var themes = new Wpf.Ui.Markup.ThemesDictionary();
        var themeProperty = themes.GetType().GetProperty("Theme")!;
        themeProperty.SetValue(themes, Enum.Parse(themeProperty.PropertyType, "Dark"));
        app.Resources.MergedDictionaries.Add(themes);
        app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());

        foreach (var part in new[]
                 {
                     "Assets/Branding/ZoxBrand.xaml",
                     "Assets/Branding/ZoxTheme.xaml",
                 })
        {
            var uri = new Uri($"pack://application:,,,/Zox;component/{part}", UriKind.Absolute);
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = uri });
        }

        // Off-screen capture of the hub. This is the only way to SEE the launch
        // screen on this machine: the app's manifest demands administrator, so
        // the live window cannot be screenshotted (tools/capture-window.ps1
        // records the dead ends). Laying the real hub out in memory and
        // rendering its visual tree skips the whole problem, and it cannot drift
        // from what ships because it is the same class with the same XAML.
        //
        //   dotnet run --project tools/NavProbe -- --shot reference/shots/hub.png
        int shotAt = Array.IndexOf(args, "--shot");
        if (shotAt >= 0 && shotAt + 1 < args.Length)
            return CaptureHub(args[shotAt + 1]);

        // Off-screen capture of the MANAGER shell on a given page:
        //   dotnet run --project tools/NavProbe -- --manager-shot reference/shots/manager.png Home
        //   dotnet run --project tools/NavProbe -- --manager-shot reference/shots/flags.png FastFlags
        // Pass --no-art to skip the shipped artwork (A/B the skin's presence).
        int managerAt = Array.IndexOf(args, "--manager-shot");
        if (managerAt >= 0 && managerAt + 1 < args.Length)
            return CaptureManager(args[managerAt + 1],
                managerAt + 2 < args.Length ? args[managerAt + 2] : "Home",
                !args.Contains("--no-art"));

        MainWindow window;
        try
        {
            window = new MainWindow();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED to construct MainWindow: {ex}");
            return 1;
        }

        // A Window cannot be measured meaningfully without being shown, and
        // showing it needs elevation. Its Content is the whole visual tree we
        // care about, so lay that out instead.
        if (window.Content is not FrameworkElement root)
        {
            Console.WriteLine("MainWindow.Content is not a FrameworkElement.");
            return 1;
        }

        root.Measure(new Size(1180, 760));
        root.Arrange(new Rect(0, 0, 1180, 760));
        root.UpdateLayout();

        Console.WriteLine("=== MainWindow visual tree ===");
        Dump(root, 0);

        if (FindVisual<NavigationViewItem>(root) is { } navItem)
        {
            Console.WriteLine();
            Console.WriteLine("=== NavigationViewItem subtree ===");
            Dump(navItem, 0);
        }

        Console.WriteLine();
        Console.WriteLine("=== window chrome ===");
        var buttons = FindButtons(root).ToList();
        foreach (var b in buttons)
            Console.WriteLine(
                $"  {b.Name,-26} {b.ActualWidth,6}x{b.ActualHeight,-5} enabled={b.IsEnabled}");

        var captions = buttons
            .Where(b => b.Name.Contains("Minimize") || b.Name.Contains("Maximize") || b.Name.Contains("Close"))
            .ToList();

        Console.WriteLine();
        bool allPresent = new[] { "PART_MinimizeButton", "PART_MaximizeButton", "PART_CloseButton" }
            .All(n => buttons.Any(b => b.Name == n && b.ActualWidth > 0));

        Console.WriteLine(allPresent
            ? "PASS: minimize, maximize and close all present with real size."
            : "FAIL: window caption buttons are missing.");

        var titleBar = FindVisual<TitleBar>(root);
        Console.WriteLine(titleBar is { ActualWidth: > 0 }
            ? $"PASS: titlebar is {titleBar.ActualWidth}x{titleBar.ActualHeight} -> draggable region exists."
            : "FAIL: no sized titlebar -> nothing to drag.");

        var headerOk = CheckGridViewHeader();
        var keysOk = CheckResourceKeys(app);
        var hubOk = CheckLauncherHub(app);

        return allPresent && titleBar is { ActualWidth: > 0 } && headerOk && keysOk && hubOk ? 0 : 1;
    }

    /// <summary>
    /// The launcher hub, measured off-screen.
    ///
    /// This exists because of a real bug the owner found by clicking: a picker
    /// that appeared on click grew the bottom row, the centre row ran out of
    /// height, and the top of the ZOX wordmark was sheared off. Build, tests
    /// and every screenshot at rest were green throughout.
    ///
    /// The hub was later redesigned so the source picker is ALWAYS visible in
    /// the footer instead of appearing on demand, which removes the growth that
    /// caused the clipping. So the assertion is now simpler and still catches
    /// the same class of bug: measure the real hub at its fixed 640x400 size
    /// and prove the wordmark and the source row both land fully inside the
    /// window - not clipped, not squashed, not pushed off the edge.
    /// </summary>
    private static bool CheckLauncherHub(Application app)
    {
        Console.WriteLine();
        Console.WriteLine("=== launcher hub: wordmark vs. the install picker ===");

        LauncherWindow hub;
        try
        {
            hub = new LauncherWindow();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED to construct LauncherWindow: {ex}");
            return false;
        }

        // Never shown. Measure(Measure)/Arrange is enough to give the template
        // a real layout pass without a window ever hitting a screen.
        var root = (FrameworkElement)hub.Content;
        root.Measure(new Size(640, 400));
        root.Arrange(new Rect(0, 0, 640, 400));
        root.UpdateLayout();

        var wordmark = FindByName<FrameworkElement>(root, "WordMarkPath");
        var card = FindByName<FrameworkElement>(root, "CardLaunch");
        var combo = FindByName<FrameworkElement>(root, "SourceCombo");

        if (wordmark is null)
        {
            Console.WriteLine("FAIL: WordMarkPath not found - the hub markup changed shape.");
            return false;
        }

        if (combo is null)
        {
            Console.WriteLine("FAIL: SourceCombo not found - the source picker is unreachable.");
            return false;
        }

        if (card is null)
        {
            Console.WriteLine("FAIL: CardLaunch not found - the hub markup changed shape.");
            return false;
        }

        double wBefore = wordmark.ActualWidth, hBefore = wordmark.ActualHeight;
        double yBefore = wordmark.TransformToAncestor(root).Transform(new Point(0, 0)).Y;
        Console.WriteLine($"  wordmark at rest : {wBefore:F1} x {hBefore:F1} at y={yBefore:F1}");

        // A Path with a fixed Width/Height and Stretch=Uniform renders the
        // geometry letterboxed. If the geometry's own aspect is honoured the
        // rendered box equals the path's box; a clipped or squashed wordmark
        // shows up as a box far shorter than the glyph needs.
        var geom = (System.Windows.Shapes.Path)wordmark;
        var natural = geom.Data?.Bounds;
        if (natural is { } b && b.Width > 0 && b.Height > 0)
        {
            double want = hBefore * (b.Width / b.Height);
            bool ok = Math.Abs(want - wBefore) < 2.0;
            Console.WriteLine($"  geometry {b.Width:F0}x{b.Height:F0} -> rendered {wBefore:F1}x{hBefore:F1}" +
                              (ok ? "  PASS aspect honoured" : $"  FAIL uniform fit should be {want:F1} wide"));
            if (!ok) return false;
        }

        // Fully inside the fixed window - nothing sheared off the top or the
        // bottom by a row that grew.
        var comboAt = combo.TransformToAncestor(root).Transform(new Point(0, 0));
        double comboBottom = comboAt.Y + combo.ActualHeight;
        var cardAt = card.TransformToAncestor(root).Transform(new Point(0, 0));
        double cardBottom = cardAt.Y + card.ActualHeight;

        // The hub now has a taller action row and a real footer, so the BOTTOM of
        // the last row is what falls off the window when the rows stop fitting.
        // Assert the end of the panel, not only the picker in the middle of it.
        var status = FindByName<FrameworkElement>(root, "StatusRow");
        if (status is null)
        {
            Console.WriteLine("FAIL: StatusRow not found - the hub markup changed shape.");
            return false;
        }

        double statusBottom = status.TransformToAncestor(root)
                                    .Transform(new Point(0, 0)).Y + status.ActualHeight;

        bool inside = yBefore >= -0.5
                      && yBefore + hBefore <= root.ActualHeight + 0.5
                      && cardBottom <= root.ActualHeight + 0.5
                      && comboBottom <= root.ActualHeight + 0.5
                      && statusBottom <= root.ActualHeight + 0.5;

        Console.WriteLine($"  wordmark   : y {yBefore:F1} .. {yBefore + hBefore:F1}");
        Console.WriteLine($"  card row   : bottom {cardBottom:F1}");
        Console.WriteLine($"  source row : bottom {comboBottom:F1}");
        Console.WriteLine($"  status row : bottom {statusBottom:F1}   (window {root.ActualHeight:F1})");
        Console.WriteLine(inside
            ? "PASS: every hub row sits fully inside the fixed window."
            : "FAIL: a hub element is clipped or pushed off the fixed-size window.");
        if (!inside) return false;

        return CheckAccentDiscipline(root);
    }

    /// <summary>
    /// The accent budget: the hub is grey except for ONE accent family, spent in
    /// a handful of places and nowhere else.
    ///
    /// This replaces the monochrome assertion that stood here. Monochrome was
    /// enforcing the wrong thing. DESIGN.md's own lesson reads "Colour says it:
    /// violet glyph for the primary, soft near-white for the rest" - and the
    /// build that followed it shipped with no colour at all, which is why the
    /// hierarchy had to be carried by three identical empty boxes. The
    /// requirement was never "zero chroma", it was "the accent means something".
    ///
    /// So this asserts the two ways that actually breaks:
    ///   1. a tinted brush that is NOT the brand accent - the green status pill,
    ///      the stock-blue hover, the amber warning. Any one of those turns a
    ///      deliberate accent into decoration.
    ///   2. more accent sites than the budget - the accent spreading until it
    ///      stops pointing at anything.
    ///
    /// Chroma is max channel minus min channel out of 255, so pure black and
    /// pure white pass by definition. The threshold stays at 15/255 rather than 0
    /// because the reference's own greys are not neutral (its ladder runs
    /// #C8C8CE and #5A5A62, both a few points blue) and that faint tint is what
    /// keeps a grey reading as ink instead of as dead flat #808080.
    /// </summary>
    private static bool CheckAccentDiscipline(DependencyObject root)
    {
        Console.WriteLine();
        Console.WriteLine("=== the hub's accent budget ===");

        const int MaxChroma = 15;

        // Every colour allowed to carry chroma on this screen, and what each is
        // FOR. Adding a row here is a design decision; anything not listed is a
        // regression.
        (string? Role, Color Value)[] accent =
        [
            ("ZoxHubAccent         primary glyph, hero rule, status dot",
                Color.FromRgb(0x9C, 0x8C, 0xFF)),
            ("ZoxHubAccentEdge     card hairline at rest",
                Color.FromArgb(0x4A, 0x6C, 0x5C, 0xE7)),
            ("ZoxHubAccentEdgeHot  card hairline, hovered",
                Color.FromArgb(0x8C, 0x9C, 0x8C, 0xFF)),
        ];

        // What the current design spends: two link glyphs, three card hairlines,
        // the hero rule, the status dot and the primary's glyph. The budget sits
        // just above that, because the number at which this trips is the number
        // at which the accent has stopped pointing at anything.
        const int AccentBudget = 10;

        var offenders = new List<string>();   // drawn, wrong colour   -> FAIL
        var sites = new List<string>();       // drawn, brand accent   -> spend
        var dormant = new List<string>();     // tinted, not rendered  -> report only
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Inspect(DependencyObject? node, string path,
                     double inheritedOpacity, bool inheritedVisible)
        {
            if (node is null) return;

            var ui = node as UIElement;
            bool visible = inheritedVisible
                           && (ui is null || ui.Visibility == Visibility.Visible);
            double opacity = inheritedOpacity * (ui?.Opacity ?? 1.0);

            // Can anything here reach the screen in the state this screen is
            // reviewed in? Counting brushes that are never rendered is how a
            // guard ends up red over a stock-blue template part that does not
            // appear (WPF-UI's ComboBox ships an "AccentBorder" holding a
            // computed #3DABFF; measured 0 occurrences in the captured pixels).
            bool drawn = visible && opacity > 0.001;

            void Check(string what, Color c)
            {
                int max = Math.Max(c.R, Math.Max(c.G, c.B));
                int min = Math.Min(c.R, Math.Min(c.G, c.B));
                if (max - min <= MaxChroma)
                    return;                       // a grey: this is most of the screen

                var match = accent.FirstOrDefault(a =>
                    a.Value.R == c.R && a.Value.G == c.G && a.Value.B == c.B);

                if (match.Role is null)
                {
                    // The path is the whole point of reporting it: "some border is
                    // blue" is unactionable, "hub>Border.Something" is not.
                    var note = $"{path}: {what} {c}  chroma {max - min}/255  - not the brand accent";
                    if (!seen.Add(note)) return;
                    (drawn ? offenders : dormant).Add(note);
                    return;
                }

                string role = match.Role.Split(' ')[0];
                if (drawn)
                    sites.Add($"{path}  {what} {c}  -> {role}");
                else
                    dormant.Add($"{path}: {what} {c}  {role} (not drawn at rest)");
            }

            // Foreground is looked up on the TYPE rather than matched as Control.
            // WPF-UI's SymbolIcon does not derive from Control in 3.0.5, so the
            // primary action's glyph - the single most important accent site on
            // this screen - would otherwise be invisible to this scan. A guard
            // that quietly misses the thing it exists to protect is worse than
            // having none, because it reports PASS.
            var foreground = node.GetType().GetProperty("Foreground",
                System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.Instance);

            if (foreground?.GetValue(node) is SolidColorBrush fg)
                Check("foreground", fg.Color);

            switch (node)
            {
                case Panel { Background: SolidColorBrush bg }:
                    Check("background", bg.Color);
                    break;
                case System.Windows.Shapes.Shape { Fill: SolidColorBrush fill }:
                    Check("fill", fill.Color);
                    break;
                case System.Windows.Shapes.Shape { Stroke: SolidColorBrush stroke }:
                    Check("stroke", stroke.Color);
                    break;
                case Border border:
                    // BOTH of a Border's brushes, not whichever pattern matches
                    // first: a card edge carries the accent while that same
                    // Border's fill is a gradient, and checking only one of the
                    // two is exactly how an accent would slip past this.
                    if (border.Background is SolidColorBrush bb) Check("background", bb.Color);
                    if (border.BorderBrush is SolidColorBrush br) Check("border", br.Color);
                    break;
            }

            int n = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                string childPath = child is FrameworkElement { Name.Length: > 0 } named
                    ? $"{path}>{named.GetType().Name}.{named.Name}"
                    : $"{path}>{child.GetType().Name}";
                Inspect(child, childPath, opacity, visible);
            }
        }

        Inspect(root, "hub", 1.0, true);

        Console.WriteLine($"  accent sites drawn at rest: {sites.Count}, budget {AccentBudget}");
        foreach (var s in sites) Console.WriteLine($"      {s}");

        if (dormant.Count > 0)
        {
            Console.WriteLine($"  {dormant.Count} tinted brush(es) in the tree but NOT rendered " +
                              "(neither spend nor violation):");
            foreach (var d in dormant) Console.WriteLine($"      {d}");
        }

        bool ok = true;

        if (offenders.Count > 0)
        {
            ok = false;
            Console.WriteLine($"FAIL: {offenders.Count} tinted brush(es) that are not the brand accent:");
            foreach (var o in offenders) Console.WriteLine($"      {o}");
            Console.WriteLine("      The hub carries ONE accent family. A second colour - a green");
            Console.WriteLine("      success, an amber warning, the stock blue hover - is how an");
            Console.WriteLine("      accent stops meaning anything.");
        }

        if (sites.Count > AccentBudget)
        {
            ok = false;
            Console.WriteLine($"FAIL: the accent has spread to {sites.Count} sites (budget {AccentBudget}).");
            Console.WriteLine("      Spend it where it points at something: glyph, rule, dot.");
            Console.WriteLine("      If everything is accented, nothing is.");
        }

        if (ok)
            Console.WriteLine("PASS: one accent family, within budget.");

        return ok;
    }

    private static T? FindByName<T>(DependencyObject? root, string name) where T : DependencyObject
    {
        if (root is null) return null;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Name == name && fe is T typed) return typed;
            var found = FindByName<T>(child, name);
            if (found is not null) return found;
        }
        return null;
    }

    /// <summary>
    /// DynamicResource with a missing key does NOT throw - it silently renders
    /// as no brush at all, which is how this project ended up with invisible
    /// controls and "off" buttons. Assert every key the pages depend on.
    /// </summary>
    private static bool CheckResourceKeys(Application app)
    {
        Console.WriteLine();
        Console.WriteLine("=== resource keys used by the pages ===");

        string[] keys =
        {
            // Zox's own brand layer
            "ZoxAccentBrush", "ZoxAccentLightBrush", "ZoxAccentMutedBrush",
            "ZoxFaviconGeometry", "ZoxWordmarkGeometry",
            // The material layer added 2026-10-02 for the Apple-style
            // redesign. A StaticResource that does not resolve throws at LOAD
            // while the build stays green, and these are referenced from the
            // action templates the hub is built out of.
            "ZoxSurfaceFill", "ZoxSurfaceFillHover", "ZoxSurfaceFillActive",
            "ZoxSurfaceProminentFill", "ZoxSurfaceProminentFillHover",
            "ZoxSurfaceProminentFillActive",
            "ZoxSurfaceEdge", "ZoxSurfaceEdgeHover",
            "ZoxSurfaceProminentEdge", "ZoxSurfaceProminentEdgeHover",
            "ZoxSheen",
            // WPF-UI keys referenced by MainWindow / the pages
            "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush",
            "TextFillColorTertiaryBrush", "CardStrokeColorDefaultBrush",
            "CardBackgroundFillColorDefaultBrush", "ControlFillColorDefaultBrush",
            // the violet accent overrides
            "SystemAccentColorBrush", "AccentFillColorDefaultBrush",
        };

        var missing = new System.Collections.Generic.List<string>();
        foreach (var key in keys)
        {
            bool found = app.Resources.Contains(key) || FindInMerged(app.Resources, key);
            Console.WriteLine($"  {(found ? "ok  " : "MISS")}  {key}");
            if (!found)
                missing.Add(key);
        }

        Console.WriteLine(missing.Count == 0
            ? "PASS: all resource keys resolve."
            : $"FAIL: missing {string.Join(", ", missing)}");
        return missing.Count == 0;
    }

    private static bool FindInMerged(ResourceDictionary dictionary, string key)
    {
        foreach (var merged in dictionary.MergedDictionaries)
        {
            if (merged.Contains(key) || FindInMerged(merged, key))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The Flag Editor table is a ListView + GridView. WPF-UI never themes
    /// GridViewColumnHeader, so it kept the legacy light Aero header - a
    /// near-white bar under near-white text on the dark theme. Verify the
    /// implicit style in ZoxTheme.xaml actually reaches a real header.
    /// </summary>
    private static bool CheckGridViewHeader()
    {
        Console.WriteLine();
        Console.WriteLine("=== GridView column header (Flag Editor) ===");

        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Flag", Width = 200 });

        var host = new Grid();
        host.Children.Add(new ListView { View = view });
        host.Measure(new Size(600, 200));
        host.Arrange(new Rect(0, 0, 600, 200));
        host.UpdateLayout();

        var header = FindVisual<GridViewColumnHeader>(host);
        if (header is null)
        {
            Console.WriteLine("  FAIL: no GridViewColumnHeader in the tree.");
            return false;
        }

        var background = header.Background?.ToString() ?? "(null)";
        var foreground = header.Foreground is SolidColorBrush fg ? fg.Color.ToString() : header.Foreground?.ToString();

        Console.WriteLine($"  background = {background}");
        Console.WriteLine($"  foreground = {foreground}");

        bool transparent = header.Background is SolidColorBrush { Color.A: 0 };
        bool lightText = header.Foreground is SolidColorBrush text
                         && text.Color.R > 128 && text.Color.G > 128 && text.Color.B > 128;

        Console.WriteLine(transparent && lightText
            ? "PASS: header is dark with light text - legible on the dark theme."
            : "FAIL: header still renders light-on-light.");
        return transparent && lightText;
    }

    /// <summary>
    /// Hand <see cref="Skin"/> a real file for the artwork shipped in the
    /// assembly, so the capture runs Skin's own pipeline instead of skipping it.
    ///
    /// Skin resolves its default pack URI against the APPLICATION assembly, and
    /// here the application is NavProbe rather than Zox. The artwork therefore
    /// does not decode, Background stays null, and Bind collapses the image. An
    /// early version of this capture came out as a flat 54%-pure-black rectangle
    /// for exactly that reason, where the live window
    /// (reference/shots/Zox-*.png) has no pure black in it at all.
    ///
    /// Extracting it to a temp file and pointing the settings at that file keeps
    /// the real path - resolution, the missing-file fallback, and the
    /// desaturation pass that decides how much colour is left - instead of
    /// re-implementing that judgement in the probe.
    ///
    /// Returns null if the resource cannot be read, in which case the capture
    /// degrades to the flat colour rather than failing.
    /// </summary>
    private static string? ExtractShippedArtwork()
    {
        const string StoreResource = "Zox.g.resources";

        try
        {
            using var store = typeof(LauncherWindow).Assembly
                                  .GetManifestResourceStream(StoreResource);
            if (store is null)
            {
                Console.WriteLine($"  ({StoreResource} not found; capturing the flat colour)");
                return null;
            }

            using var reader = new System.Resources.ResourceReader(store);
            foreach (System.Collections.DictionaryEntry entry in reader)
            {
                var key = entry.Key as string;
                if (key is null || !key.EndsWith("default.png", StringComparison.OrdinalIgnoreCase))
                    continue;

                byte[] data = entry.Value switch
                {
                    byte[] raw => raw,
                    Stream stream => ReadAll(stream),
                    _ => Array.Empty<byte>(),
                };

                if (data.Length == 0)
                {
                    Console.WriteLine($"  (artwork '{key}' was empty; capturing the flat colour)");
                    return null;
                }

                var path = Path.Combine(Path.GetTempPath(),
                    $"zox-artwork-{Guid.NewGuid():N}.png");
                File.WriteAllBytes(path, data);
                return path;
            }

            Console.WriteLine("  (no default.png inside Zox.g.resources; capturing the flat colour)");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (artwork extract failed: {ex.Message})");
        }

        return null;
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>
    /// Render the launcher hub to a PNG without ever showing it.
    ///
    /// See the note in <see cref="Main"/> for why this exists: the hub's manifest
    /// requires administrator, so the live window is not capturable here, and
    /// every review of this screen needs pixels rather than a description.
    ///
    /// Two details make the frame representative instead of a wireframe: the skin
    /// is loaded first, so the shipped artwork sits behind the cards (which is the
    /// worst case for contrast, and the case the cards were designed against), and
    /// the Loaded handler is raised so the version, the scanned install and the
    /// status line hold real values rather than the XAML defaults.
    ///
    /// Motion is deliberately inert in a capture: every helper in Motion returns
    /// early on an element that is not visible, and an unshown window is not
    /// visible, so nothing is left faded out or half-way through a transition.
    /// </summary>
    private static int CaptureHub(string path)
    {
        LauncherWindow hub;
        try
        {
            hub = new LauncherWindow();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED to construct LauncherWindow: {ex}");
            return 1;
        }

        // The shipped artwork, loaded through Skin's own resolver rather than
        // duplicated here. See ExtractShippedArtwork for why it has to arrive as
        // a file rather than through Skin's default pack URI.
        string? artwork = ExtractShippedArtwork();
        if (artwork is not null)
            App.Settings.BackgroundImagePath = artwork;

        try
        {
            Skin.Load(App.Settings);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (skin failed to load, capturing on the flat colour: {ex.Message})");
        }
        finally
        {
            // Leave the settings object as it was: the probe must not turn into a
            // thing that silently rewrites what the app would show.
            App.Settings.BackgroundImagePath = "";

            if (artwork is not null)
            {
                try { File.Delete(artwork); } catch { /* temp file; harmless if it survives */ }
            }
        }

        var root = (FrameworkElement)hub.Content;
        root.Measure(new Size(640, 400));
        root.Arrange(new Rect(0, 0, 640, 400));
        root.UpdateLayout();

        try
        {
            hub.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            root.UpdateLayout();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (Loaded handler failed, capturing the defaults: {ex.Message})");
        }

        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var bitmap = new RenderTargetBitmap(640, 400, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using (var stream = File.Create(full))
            encoder.Save(stream);

        Console.WriteLine($"wrote {full} ({new FileInfo(full).Length / 1024} KB)");
        return 0;
    }

    /// <summary>
    /// Render the manager shell (MainWindow) to a PNG without ever showing it,
    /// on any of its pages.
    ///
    /// Same argument as <see cref="CaptureHub"/>: the shell cannot be screenshotted
    /// from a non-elevated session (the app manifest demands administrator), so the
    /// only honest look at a shell change is the real class laid out in memory and
    /// rendered. The page is requested through the real navigation path
    /// (GoToPage, by reflection because it is private) rather than by poking the
    /// Frame, so the shot exercises the same code a sidebar click runs.
    ///
    /// Frame navigation is synchronous for pack URIs, so one UpdateLayout after
    /// the call is enough for the page to be in the tree. Motion stays inert on
    /// an unshown window, so nothing renders half-faded.
    /// </summary>
    private static int CaptureManager(string path, string page, bool withArt = true)
    {
        MainWindow window;
        try
        {
            window = new MainWindow();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED to construct MainWindow: {ex}");
            return 1;
        }

        // The shipped artwork behind the shell, as in CaptureHub — the content
        // panel is drawn ON the skin, so the worst case for contrast is the real
        // one. --no-art skips it so an A/B run can prove the skin is present.
        string? artwork = withArt ? ExtractShippedArtwork() : null;
        if (artwork is not null)
            App.Settings.BackgroundImagePath = artwork;

        try
        {
            Skin.Load(App.Settings);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (skin failed to load, capturing on the flat colour: {ex.Message})");
        }
        finally
        {
            App.Settings.BackgroundImagePath = "";

            if (artwork is not null)
            {
                try { File.Delete(artwork); } catch { /* temp file; harmless if it survives */ }
            }
        }

        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(1180, 760));
        root.Arrange(new Rect(0, 0, 1180, 760));
        root.UpdateLayout();

        try
        {
            window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            root.UpdateLayout();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (Loaded handler failed, capturing the defaults: {ex.Message})");
        }

        if (page != "Home")
        {
            var goTo = typeof(MainWindow).GetMethod("GoToPage",
                BindingFlags.NonPublic | BindingFlags.Instance);
            goTo?.Invoke(window, new object[] { page });
            PumpDispatcher();
            root.UpdateLayout();
        }

        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var bitmap = new RenderTargetBitmap(1180, 760, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using (var stream = File.Create(full))
            encoder.Save(stream);

        Console.WriteLine($"wrote {full} (page: {page}) ({new FileInfo(full).Length / 1024} KB)");
        return 0;
    }

    /// <summary>
    /// Drain whatever Frame navigation queued on the dispatcher.
    ///
    /// <c>Frame.Navigate</c> with a pack URI that names an assembly other than
    /// the entry one defers the content load to a dispatcher operation — the
    /// entry assembly here is NavProbe, the pages live in Zox — so a lone
    /// <c>UpdateLayout</c> after the call captures an EMPTY frame. That is
    /// exactly why page shots used to come back blank and look like a layout
    /// bug. Pumping at idle priority lets the deferred load finish.
    ///
    /// Also what keeps the off-screen captures honest now that page changes
    /// animate: <c>Motion.Exit</c> calls back synchronously for an element that
    /// is not visible, so the navigation itself has already happened by the
    /// time this returns.
    /// </summary>
    private static void PumpDispatcher()
    {
        for (int i = 0; i < 4; i++)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.ContextIdle,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }

    private static void Dump(DependencyObject node, int depth)
    {
        if (depth > 3)
            return;

        var extra = node is FrameworkElement fe
            ? $" [{fe.ActualWidth}x{fe.ActualHeight}]"
            : string.Empty;
        var name = node is FrameworkElement { Name.Length: > 0 } n ? $" '{n.Name}'" : string.Empty;
        Console.WriteLine($"{new string(' ', depth * 2)}{node.GetType().Name}{name}{extra}");

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            Dump(VisualTreeHelper.GetChild(node, i), depth + 1);
    }

    private static IEnumerable<ButtonBase> FindButtons(DependencyObject root)
    {
        var queue = new System.Collections.Generic.Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is ButtonBase { Name.Length: > 0 } b)
                yield return b;

            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
    }

    private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        var queue = new System.Collections.Generic.Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is T hit)
                return hit;

            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }

        return null;
    }
}