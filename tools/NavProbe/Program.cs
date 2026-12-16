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
using Zox.Core.Storage;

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
        // A CROP of one page, anchored to a NAMED element. The tutorial used
        // to draw a mock of the Flag Editor and then try to point at parts of
        // it, which is what produced the drifting highlight boxes and cursors.
        // A real screenshot, cropped to where the thing actually laid out,
        // has no overlay and nothing to align: the crop IS the highlight.
        //
        //   dotnet run --project tools/NavProbe -- --element-shot out.png FastFlags FlagGrid 28
        //   dotnet run --project tools/NavProbe -- --element-shot out.png FastFlags FlagGrid 28 340
        //       (pad, then how much further left to include)
        // The two capture modes documented in CODEBASE.md were never dispatched
        // here, so --shot/--manager-shot silently ran the assertions instead of
        // writing a PNG. Wire them before the element-shot branch.
        // --no-art captures the DEFAULT pure-black appearance instead of image
        // mode, so both appearances can be reviewed from the same build.
        bool withArt = Array.IndexOf(args, "--no-art") < 0;

        // Force the image appearance so the image-only settings controls lay
        // out and can be reviewed. Harmless on the assertion path: the mode is
        // part of the default settings object, not of the shipped file.
        if (Array.IndexOf(args, "--image") >= 0)
            App.Settings.AppearanceMode = ZoxSettings.AppearanceModes.Image;

        int hubShotAt = Array.IndexOf(args, "--shot");
        if (hubShotAt >= 0 && hubShotAt + 1 < args.Length)
            return CaptureHub(args[hubShotAt + 1], withArt);

        int managerShotAt = Array.IndexOf(args, "--manager-shot");
        if (managerShotAt >= 0 && managerShotAt + 1 < args.Length)
            return CaptureManager(args[managerShotAt + 1],
                managerShotAt + 2 < args.Length ? args[managerShotAt + 2] : "FastFlags",
                withArt);

        int compactShotAt = Array.IndexOf(args, "--compact-shot");
        if (compactShotAt >= 0 && compactShotAt + 1 < args.Length)
            return CaptureCompact(args[compactShotAt + 1]);

        // A hub capture with the window ACTUALLY SHOWN (off-screen). WPF-UI only
        // builds the caption buttons once the window has an HWND, so the plain
        // off-screen render cannot see them - which is how the hub shipped with
        // About/Donate sitting 8px below the minimise/close buttons.
        int liveAt = Array.IndexOf(args, "--hub-live");
        if (liveAt >= 0)
        {
            string? livePath = liveAt + 1 < args.Length && !args[liveAt + 1].StartsWith("--")
                ? args[liveAt + 1]
                : null;
            return CaptureHubLive(livePath);
        }

        int dialogAt = Array.IndexOf(args, "--dialog-live");
        if (dialogAt >= 0 && dialogAt + 1 < args.Length)
        {
            string? dialogPath = dialogAt + 2 < args.Length && !args[dialogAt + 2].StartsWith("--")
                ? args[dialogAt + 2]
                : null;
            return CaptureDialogLive(args[dialogAt + 1], dialogPath);
        }

        int managerLiveAt = Array.IndexOf(args, "--manager-live");
        if (managerLiveAt >= 0 && managerLiveAt + 1 < args.Length)
        {
            string? managerPath = managerLiveAt + 2 < args.Length && !args[managerLiveAt + 2].StartsWith("--")
                ? args[managerLiveAt + 2]
                : null;
            return CaptureManagerLive(args[managerLiveAt + 1], managerPath,
                Array.IndexOf(args, "--select-first") >= 0, withArt,
                Array.IndexOf(args, "--image") >= 0);
        }

        int toastAt = Array.IndexOf(args, "--toast-shot");
        if (toastAt >= 0 && toastAt + 1 < args.Length)
            return CaptureToast(args[toastAt + 1]);

        int compactLiveAt = Array.IndexOf(args, "--compact-live");
        if (compactLiveAt >= 0)
        {
            string? compactPath = compactLiveAt + 1 < args.Length && !args[compactLiveAt + 1].StartsWith("--")
                ? args[compactLiveAt + 1]
                : null;
            return CaptureCompactLive(compactPath);
        }

        int elAt = Array.IndexOf(args, "--element-shot");
        if (elAt >= 0 && elAt + 3 < args.Length)
            return CaptureElement(
                args[elAt + 1], args[elAt + 2], args[elAt + 3],
                Arg(args, elAt + 4, 28),    // pad
                Arg(args, elAt + 5, 0),     // grow left
                Arg(args, elAt + 6, 0),     // grow right
                Arg(args, elAt + 7, 0),     // grow top
                Arg(args, elAt + 8, 0),     // grow bottom
                Arg(args, elAt + 9, 0),     // max width (0 = as-is)
                Array.IndexOf(args, "--bring-into-view") >= 0);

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
        var fontsOk = CheckFonts(app);
        var hubOk = CheckLauncherHub(app);
        var motionOk = CheckMotion();
        var transitionOk = CheckPageTransition();

        return allPresent && titleBar is { ActualWidth: > 0 } && headerOk && keysOk
               && fontsOk && hubOk && motionOk && transitionOk
            ? 0
            : 1;
    }

    /// <summary>
    /// The motion system has to actually move something.
    ///
    /// This exists because of a silent, total failure: Motion.Enabled used to
    /// AND the app's own Animations toggle with
    /// <c>SystemParameters.ClientAreaAnimation</c>, so on any machine with
    /// Windows' "Animation effects" off (false on this one - measured) every
    /// animation in Zox was skipped while the toggle in Settings still said on.
    /// Build, tests and every screenshot agreed, because a settled frame is
    /// exactly what a skipped animation produces.
    ///
    /// So: show a throwaway window off-screen, run the real entrance, and prove
    /// the element is mid-animation (a live animation clock and an opacity
    /// below 1) instead of merely asserting that a helper was called.
    /// </summary>
    private static bool CheckMotion()
    {
        Console.WriteLine();
        Console.WriteLine("=== motion ===");

        if (!Zox.App.Motion.Enabled)
        {
            Console.WriteLine("FAIL: Motion.Enabled is false with default settings - something other " +
                              "than the app's own Animations toggle is suppressing every animation.");
            return false;
        }

        var probe = new Border { Width = 40, Height = 40, Background = Brushes.White };
        var host = new Window
        {
            Width = 200,
            Height = 200,
            Left = -20000,
            Top = -20000,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Content = probe,
        };

        try
        {
            host.Show();
            PumpDispatcher();

            if (!probe.IsVisible)
            {
                Console.WriteLine("FAIL: the motion probe never became visible, so nothing can be measured.");
                return false;
            }

            Zox.App.Motion.Enter(probe, delayMs: 0, rise: 10);
            PumpDispatcher();

            bool clock = probe.HasAnimatedProperties;
            double opacity = probe.Opacity;

            // The entrance must never install an Effect: an attached effect is a
            // software shader over the whole subtree on every frame, and it takes
            // that subtree off ClearType (soft text). Both were reported by the
            // owner as launch lag and blurry rendering.
            bool effected = probe.Effect is not null;

            Console.WriteLine($"  after Enter: opacity={opacity:F2} animated={clock} effect={effected}");

            bool animating = clock || opacity < 0.99;
            Console.WriteLine(animating
                ? "PASS: the entrance animation is running (live clock, fading in)."
                : "FAIL: Enter left the element fully resolved - animations are being skipped.");

            if (effected)
            {
                Console.WriteLine("FAIL: Enter attached an Effect - software rendering and soft text.");
                return false;
            }

            return animating;
        }
        finally
        {
            host.Close();
        }
    }

    /// <summary>
    /// Switch pages with animations ON and prove the swap actually lands.
    ///
    /// MainWindow.Navigate blurs the outgoing page away in <c>Motion.Exit</c>
    /// and only then calls Frame.Navigate from the animation's Completed
    /// callback. While the app's animations were silently disabled that
    /// callback fired synchronously, so the animated branch had never run in
    /// real use. If the clock never completes, navigation simply stops - the
    /// worst possible regression, and invisible to a build or a screenshot.
    /// </summary>
    private static bool CheckPageTransition()
    {
        Console.WriteLine();
        Console.WriteLine("=== page transition with animations on ===");

        MainWindow window;
        try
        {
            window = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            window.Show();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL: could not open the manager: {ex.Message}");
            return false;
        }

        try
        {
            PumpFor(400);

            var root = (FrameworkElement)window.Content;
            var frame = FindByName<Frame>(root, "ContentFrame");
            if (frame is null)
            {
                Console.WriteLine("FAIL: ContentFrame not found - the shell markup changed shape.");
                return false;
            }

            window.ShowPage("Overview");
            PumpFor(700);

            window.ShowPage("FastFlags");

            bool arrived = false;
            for (int i = 0; i < 60 && !arrived; i++)
            {
                PumpFor(25);
                arrived = frame.Content?.GetType().Name == "FastFlagsPage";
            }

            string shown = frame.Content?.GetType().Name ?? "(null)";
            Console.WriteLine(arrived
                ? "PASS: the animated exit finished and the next page was navigated in."
                : $"FAIL: still showing {shown} - the exit animation never completed, " +
                  "so navigation is stuck.");
            return arrived;
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// Capture a toast and prove its three-second auto-close.
    ///
    /// The toast is a DispatcherTimer plus two animations over a hidden card,
    /// so a static render cannot show it and no build checks it. Show one on
    /// the real shell, render while it is up, then pump past the timeout and
    /// assert it collapsed itself.
    /// </summary>
    private static int CaptureToast(string path)
    {
        MainWindow window;
        try
        {
            window = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            window.Show();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL: could not open the manager: {ex.Message}");
            return 1;
        }

        try
        {
            PumpFor(700);

            var root = (FrameworkElement)window.Content;
            var host = FindByName<Zox.App.ToastHost>(root, "Toasts");

            // Off by default: Show() must draw nothing at all.
            Zox.App.App.Settings.ToastsEnabled = false;
            Zox.App.ToastHost.Show("Should not appear.", Zox.App.ToastKind.Ok);
            PumpFor(250);

            bool silent = host?.IsShowing == false;
            Console.WriteLine(silent
                ? "  settings : notifications off - Show() drew nothing"
                : "  settings : FAIL - a toast appeared with notifications off");

            // What the Settings toggle writes: opt in and show one.
            Zox.App.App.Settings.ToastsEnabled = true;
            Zox.App.ToastHost.Show("Injected 800 of 800 flag(s).", Zox.App.ToastKind.Ok);
            PumpFor(400);          // entrance finished, well inside the 3s window

            RenderContent(window, root, path);

            bool up = host?.IsShowing == true;
            Console.WriteLine(up
                ? "  toast    : visible at 0.4s"
                : "  toast    : FAIL - not visible 0.4s after Show()");

            PumpFor(3200);
            bool closed = host?.IsShowing == false;
            Console.WriteLine(closed
                ? "PASS: the toast auto-closed after three seconds."
                : "FAIL: the toast is still up after 3.6s.");

            return silent && up && closed ? 0 : 1;
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Pump the dispatcher for a wall-clock duration, letting WPF's
    /// animation clocks advance.</summary>
    private static void PumpFor(int milliseconds)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < deadline)
        {
            PumpDispatcher();
            System.Threading.Thread.Sleep(10);
        }
    }

    /// <summary>
    /// The launcher hub, measured off-screen.
    ///
    /// This exists because of a real bug the design found by clicking: a picker
    /// that appeared on click grew the bottom row, the centre row ran out of
    /// height, and the top of the ZOX wordmark was sheared off. Build, tests
    /// and every screenshot at rest were green throughout.
    ///
    /// The hub was later redesigned so the source picker is ALWAYS visible in
    /// the footer instead of appearing on demand, which removes the growth that
    /// caused the clipping. So the assertion is now simpler and still catches
    /// the same class of bug: measure the real hub at its OWN fixed size and
    /// prove the wordmark and the source row both land fully inside the window
    /// - not clipped, not squashed, not pushed off the edge. The size comes
    /// from the window, never a literal here: hardcoding 640x400 let the XAML
    /// grow to 440 and then 560 while this guard kept testing the old frame.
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

        // Never shown. Measure/Arrange is enough to give the template a real
        // layout pass without a window ever hitting a screen.
        var root = (FrameworkElement)hub.Content;
        var size = new Size(hub.Width, hub.Height);
        root.Measure(size);
        root.Arrange(new Rect(size));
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
            ("ZoxAccent         hero rule, status dot, focus/selection",
                Color.FromRgb(0x6A, 0xA6, 0xFF)),
            ("ZoxAccentLink     inline links",
                Color.FromRgb(0x7D, 0xB2, 0xFF)),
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
    /// Column resizing is wired by NAME inside DataGridColumnHeader: its
    /// OnApplyTemplate subscribes to the PART_*HeaderGripper thumbs. A custom
    /// header template without those thumbs silently disables drag-to-resize,
    /// and nothing in a screenshot shows it - so raise a real DragDelta and see
    /// whether the column actually moves.
    /// </summary>
    private static void CheckColumnResize(System.Windows.Controls.DataGrid grid)
    {
        var header = FindChildren(grid).OfType<System.Windows.Controls.Primitives.DataGridColumnHeader>()
            .FirstOrDefault(h => h.Column is not null
                                 && h.Column.CanUserResize
                                 && h.Column.ActualWidth > 0);
        if (header is null)
        {
            Console.WriteLine("  resize    : no resizable header found");
            return;
        }

        var grip = header.Template?.FindName("PART_RightHeaderGripper", header) as System.Windows.Controls.Primitives.Thumb;
        if (grip is null)
        {
            Console.WriteLine("  FAIL resize: the header template has no PART_RightHeaderGripper, so drag-to-resize is dead");
            return;
        }

        double before = header.Column.ActualWidth;
        grip.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(40, 0));
        PumpDispatcher();
        grid.UpdateLayout();

        double after = header.Column.ActualWidth;
        Console.WriteLine($"  resize    : '{header.Column.Header}' {before:F0} -> {after:F0}" +
                          (after > before + 1 ? "  PASS" : "  FAIL (the column did not move)"));
    }

    private static IEnumerable<DependencyObject> FindChildren(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in FindChildren(child))
                yield return nested;
        }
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
            // Brand layer
            "ZoxAccentBrush", "ZoxAccentLightBrush", "ZoxAccentDimBrush",
            "ZoxFaviconGeometry", "ZoxWordmarkGeometry",
            // Glass/material layer of the 2026-11-22 redesign. A StaticResource
            // that does not resolve throws at LOAD while the build stays green
            // (that is what shipped a window-less Zox — see gotcha 39).
            "GlassComposite", "GlassElevated", "GlassOverlay", "GlassHighlight",
            "SurfaceBase", "SurfaceCard", "SurfaceCardHover", "SurfaceElevated",
            "SurfaceOverlay", "ZoxContentFill", "ZoxSurfaceEdge", "DividerBrush",
            "CardBorder", "CardBorderHover", "CardBorderFocus",
            // Text ladder
            "TextPrimary", "TextSecondary", "TextTertiary", "TextQuaternary",
            // Styles the windows/pages resolve while loading
            "ZoxButtonBase", "ZoxButtonPrimary", "ZoxButtonSecondary",
            "ZoxButtonGhost", "ZoxTextBox", "ZoxComboBox", "ZoxRadioButton",
            "ZoxCard", "ZoxCaption", "ZoxPageHeading", "ZoxPageSubtitle",
            "ZoxBodySmall", "ZoxSkipLink", "ZoxSplashScrim", "ZoxProgressBar",
            "ZoxGridCheck", "ZoxNumberBox", "ZoxSearchBox", "ZoxRowIconButton",
            "ZoxFocusRing", "ZoxScrollThumbTemplate",
            "PageMargin", "CardPadding", "Radius2", "Radius3", "Radius4",
            "Radius5", "RadiusFull", "ShadowLevel1", "ShadowLevel2",
            "ShadowLevel3", "ShadowLevel4",
            // WPF-UI keys referenced by MainWindow / the pages
            "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush",
            "TextFillColorTertiaryBrush", "CardStrokeColorDefaultBrush",
            "CardBackgroundFillColorDefaultBrush", "ControlFillColorDefaultBrush",
            // the blue accent overrides and the Precision Dark surface ladder
            "SystemAccentColorBrush", "AccentFillColorDefaultBrush",
            "ZoxAccentStrongBrush", "ZoxPrimaryActionBrush", "ZoxPrimaryActionTextBrush",
            "ZoxImageScrim", "ZoxRailImageFill", "Surface1", "Surface2", "Surface3", "Surface4",
            "BorderControl", "TextDisabled",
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

    /// <summary>
    /// The UI typeface is embedded (Assets/Fonts/Inter-*.ttf) and named by an
    /// assembly-qualified pack URI. A wrong URI does not throw: WPF falls back
    /// to the system font and every screenshot looks plausible. Resolve the
    /// family and count its faces instead, so "the app is still in Segoe UI"
    /// can never pass unnoticed.
    /// </summary>
    private static bool CheckFonts(Application app)
    {
        Console.WriteLine();
        Console.WriteLine("=== embedded typeface ===");

        if (app.TryFindResource("ZoxFontUi") is not FontFamily family)
        {
            Console.WriteLine("FAIL: ZoxFontUi is not defined in the theme.");
            return false;
        }

        var weights = family.GetTypefaces().Select(t => t.Weight).ToList();
        Console.WriteLine($"  ZoxFontUi = {family.Source}");
        Console.WriteLine($"  typefaces resolved: {weights.Count} ({string.Join(", ", weights.Distinct())})");

        // Any resolvable face is not enough. The theme asks for Medium (buttons)
        // and SemiBold (headings); if those files are not offered as weights,
        // WPF silently substitutes Regular/Bold and the whole app reads heavier
        // and clunkier than the design intends. The Medium/SemiBold TTFs shipped
        // with a "Regular" selection flag and their own legacy family names, so
        // exactly that happened and only a weight count could reveal it.
        bool hasMedium = weights.Contains(FontWeights.Medium);
        bool hasSemiBold = weights.Contains(FontWeights.SemiBold);
        Console.WriteLine(hasMedium && hasSemiBold
            ? "PASS: the embedded UI font exposes Regular, Medium and SemiBold."
            : $"FAIL: the embedded UI font is missing weights (Medium={hasMedium}, SemiBold={hasSemiBold}) - WPF is substituting.");
        return weights.Count > 0 && hasMedium && hasSemiBold;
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
    /// (a capture taken with tools/capture-window.ps1) has no pure black in it at all.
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
    /// <summary>
    /// Give a detached Content root the inherited text settings its Window
    /// would normally supply. Every capture below measures window.Content on
    /// its own, which severs the visual tree: FontFamily and TextOptions are
    /// INHERITED attached values, so without this the renders quietly fall back
    /// to the system font and default hinting. That made a text-rendering change
    /// invisible in a before/after screenshot while the shipped app rendered
    /// differently - the picture has to match the window.
    /// </summary>
    private static void ApplyWindowTextDefaults(FrameworkElement root, Window window)
    {
        root.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, window.FontFamily);
        root.SetValue(TextOptions.TextFormattingModeProperty,
            window.GetValue(TextOptions.TextFormattingModeProperty));
        root.SetValue(TextOptions.TextRenderingModeProperty,
            window.GetValue(TextOptions.TextRenderingModeProperty));

    }

    /// <summary>
    /// Measure the hub with its real window chrome, then optionally render it.
    ///
    /// The caption buttons only exist after Show(), so every prior off-screen
    /// capture was blind to the one row the design actually complained about
    /// ("the header items are off center"). The window is positioned far off
    /// the desktop rather than hidden: a hidden window gets no layout pass.
    /// </summary>
    /// <summary>
    /// Mini mode with a real HWND, to check that the size in the XAML is the
    /// size the user gets (the design's screenshot showed dead space below the
    /// button).
    /// </summary>
    /// <summary>
    /// Show one dialog off-screen and report the size it actually gets.
    ///
    /// WPF-UI's FluentWindow style carries MinWidth/MinHeight defaults; a dialog
    /// whose own minimums are below them is silently inflated, and a fixed
    /// Height that is too short clips its content (the Add Flag dialog lost the
    /// bottom of its Value field this way). Neither is visible in a build log.
    /// </summary>
    private static int CaptureDialogLive(string name, string? path)
    {
        Window dialog;
        try
        {
            dialog = name switch
            {
                "AddFlagDialog" => new AddFlagDialog(),
                "ConfirmDialog" => new ConfirmDialog(),
                "ExportFlagsDialog" => new ExportFlagsDialog(),
                "PasteFlagsDialog" => new PasteFlagsDialog(),
                "CommunityPostDialog" => new CommunityPostDialog(new Zox.Core.Community.CommunityClient()),
                "CommunityReportDialog" => new CommunityReportDialog(),
                "ValueInputDialog" => new ValueInputDialog("FFlagDebugDisplayFPS", "bool", "true"),
                _ => throw new ArgumentException($"unknown dialog '{name}'"),
            };

            // The caller always fills these before ShowDialog; measuring the
            // dialog with three blank description lines understates its real
            // height and hides a clipped action row.
            if (dialog is ExportFlagsDialog export)
                export.SetCounts(full: 46, working: 12, notInjected: 34);

            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = -4000;
            dialog.Top = -4000;
            dialog.ShowActivated = false;
            dialog.ShowInTaskbar = false;
            dialog.Show();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED to show {name}: {ex.Message}");
            return 1;
        }

        try
        {
            Settle(dialog);
            var root = (FrameworkElement)dialog.Content;

            // The last grid row is the button bar; if the window is shorter
            // than that row's bottom edge, the content is being clipped.
            double lowest = 0;
            foreach (var element in Descendants(root).OfType<FrameworkElement>())
            {
                if (element.ActualHeight <= 0) continue;
                var at = element.TransformToAncestor(dialog).Transform(new Point(0, 0));
                lowest = Math.Max(lowest, at.Y + element.ActualHeight);
            }

            Console.WriteLine();
            Console.WriteLine($"=== {name} with a real window ===");
            Console.WriteLine($"  window  : {dialog.ActualWidth:F0}x{dialog.ActualHeight:F0}" +
                              $"  (Min {dialog.MinWidth:F0}x{dialog.MinHeight:F0})");
            Console.WriteLine($"  content : {root.ActualWidth:F0}x{root.ActualHeight:F0}, lowest ink {lowest:F0}");
            // Compare against the WINDOW, not the content root: a star row can
            // hand the content more height than the frame has, and then the
            // root reports the overflowing size as if nothing were wrong.
            Console.WriteLine(lowest <= dialog.ActualHeight + 0.5
                ? "PASS: all content fits inside the dialog."
                : $"FAIL: content runs {lowest - dialog.ActualHeight:F0}px past the dialog bottom.");

            if (path is not null)
                RenderContent(dialog, root, path);
        }
        finally
        {
            dialog.Close();
        }

        return 0;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var queue = new System.Collections.Generic.Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            yield return node;
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
    }

    /// <summary>
    /// The manager with a real HWND, on one page. DataGrid column widths and
    /// templates only settle once the window has a size, which is why the plain
    /// off-screen shot could show a collapsed star column.
    /// </summary>
    private static int CaptureManagerLive(string page, string? path, bool selectFirst,
                                          bool withArt, bool fullStrength)
    {
        // The skin has to be loaded BEFORE the window exists: MainWindow's ctor
        // calls Skin.Bind on its artwork Image. Without this the live capture
        // always rendered image mode as pure black.
        string? artwork = withArt ? ExtractShippedArtwork() : null;
        if (artwork is not null)
        {
            App.Settings.BackgroundImagePath = artwork;
            App.Settings.AppearanceMode = ZoxSettings.AppearanceModes.Image;
            // Review the artwork at the strength the design reviews it: 100%, no blur.
            // The settings defaults (35%, 20px) are for a fresh install, not a look.
            if (fullStrength)
            {
                App.Settings.BackgroundOpacity = 1.0;
                App.Settings.BackgroundBlur = 0.0;
            }
        }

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
            App.Settings.AppearanceMode = ZoxSettings.AppearanceModes.Pure;
        }

        Console.WriteLine($"  skin      : enabled={Skin.Enabled} image={(Skin.Background is not null)}" +
                          $" opacity={Skin.Opacity:F2} blur={Skin.Blur:F0} artwork={artwork is not null}");

        MainWindow window;
        try
        {
            window = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -4000,
                Top = -4000,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            window.Show();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED to show MainWindow: {ex.Message}");
            return 1;
        }

        try
        {
            Settle(window);
            window.ShowPage(page);
            Settle(window);

            var root = (FrameworkElement)window.Content;

            var grid = FindByName<System.Windows.Controls.DataGrid>(root, "BlackGrid")
                       ?? FindByName<System.Windows.Controls.DataGrid>(root, "FlagGrid");

            Console.WriteLine();
            Console.WriteLine($"=== manager live ({page}) ===");
            // The main screen has a memory target too (<100 MB), and it can only
            // be checked against a real window. Both numbers: what the page
            // costs, and what the page costs once the trim the window performs
            // after a navigation has run.
            var self = System.Diagnostics.Process.GetCurrentProcess();
            self.Refresh();
            Console.WriteLine($"  memory    : working set {self.WorkingSet64 / 1048576} MB"
                              + $"  (private {self.PrivateMemorySize64 / 1048576} MB)");
            if (grid is not null)
            {
                Console.WriteLine($"  grid {grid.Name}: {grid.ActualWidth:F0}x{grid.ActualHeight:F0}, rows {grid.Items.Count}");
                foreach (var column in grid.Columns)
                    Console.WriteLine($"    {column.Header ?? "(actions)",-12} width {column.ActualWidth,6:F0}");

                foreach (var head in FindChildren(grid)
                             .OfType<System.Windows.Controls.Primitives.DataGridColumnHeader>())
                {
                    var at = head.TransformToAncestor(grid).Transform(new Point(0, 0));
                    var tb = FindChildren(head).OfType<System.Windows.Controls.TextBlock>().FirstOrDefault();
                    Console.WriteLine($"    header '{head.Column?.Header}' at x {at.X:F0} w {head.ActualWidth:F0} vis {head.Visibility}" +
                                      $" content={head.Content ?? "null"} pad={head.Padding}" +
                                      $" text={(tb is null ? "none" : $"'{tb.Text}' {tb.ActualWidth:F0}x{tb.ActualHeight:F0} fg {tb.Foreground}")}");
                }

            }

            // Capture BEFORE the resize assertion: CheckColumnResize drags the
            // Flag column 40px wider on purpose, and doing that first made
            // every review screenshot show the table clipped at the card edge
            // (the columns had outgrown the grid by exactly the drag).
            if (path is not null)
                RenderContent(window, root, path);

            if (grid is not null)
                CheckColumnResize(grid);
        }
        finally
        {
            window.Close();
            if (artwork is not null)
            {
                try { File.Delete(artwork); } catch { /* temp file; harmless if it survives */ }
            }
        }

        return 0;
    }

    private static int CaptureCompactLive(string? path)
    {
        CompactWindow compact;
        try
        {
            compact = new CompactWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -4000,
                Top = -4000,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            compact.Show();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED to show CompactWindow: {ex.Message}");
            return 1;
        }

        try
        {
            Settle(compact);
            var root = (FrameworkElement)compact.Content;
            Console.WriteLine();
            Console.WriteLine("=== mini mode with a real window ===");
            Console.WriteLine($"  window    : {compact.ActualWidth:F0}x{compact.ActualHeight:F0}" +
                              $"  (Width/Height {compact.Width:F0}x{compact.Height:F0}," +
                              $" Min {compact.MinWidth:F0}x{compact.MinHeight:F0})");
            Console.WriteLine($"  content   : {root.ActualWidth:F0}x{root.ActualHeight:F0}");

            var hint = FindByName<FrameworkElement>(root, "HintText");
            // FindButtons only yields NAMED buttons; this one has no name.
            var button = FindChildren(root).OfType<System.Windows.Controls.Primitives.ButtonBase>()
                                              .FirstOrDefault(b => Equals(b.Content, "Open manager"));
            foreach (var (label, element) in new[] { ("hint", hint), ("button", button) })
            {
                if (element is null) continue;
                var at = element.TransformToAncestor(compact).Transform(new Point(0, 0));
                Console.WriteLine($"  {label,-8}  : y {at.Y:F1}..{at.Y + element.ActualHeight:F1}");
            }

            // The block used to be taller than the space under a 48px title bar,
            // so the wordmark was painted under the bar and the button ran off the
            // window. Assert every child of the block, not just the last one.
            bool fits = false;
            if (button?.Parent is System.Windows.Controls.Panel block)
            {
                double top = double.MaxValue, bottom = 0;
                foreach (System.Windows.UIElement child in block.Children)
                {
                    var at = child.TransformToAncestor(compact).Transform(new Point(0, 0));
                    top = Math.Min(top, at.Y);
                    bottom = Math.Max(bottom, at.Y + ((FrameworkElement)child).ActualHeight);
                }
                double barBottom = 30;
                fits = top >= barBottom && bottom <= compact.ActualHeight - 8;
                Console.WriteLine($"  block     : y {top:F1}..{bottom:F1}  (title bar ends {barBottom:F0}, window {compact.ActualHeight:F0})");
                Console.WriteLine(fits
                    ? "PASS: the mini block sits fully between the title bar and the bottom edge."
                    : "FAIL: the mini block is clipped by the title bar or the window edge.");

                // Mini mode's memory claim, measured rather than asserted. This is
                // the app's own WorkingSet.Trim path (via reflection, it is internal)
                // on the real CompactWindow: whatever it prints is the floor this
                // WPF process can honestly reach, not the number we would like.
                var trim = typeof(CompactWindow).Assembly.GetType("Zox.App.WorkingSet")
                    ?.GetMethod("Trim", System.Reflection.BindingFlags.Public |
                                       System.Reflection.BindingFlags.Static);
                var self = System.Diagnostics.Process.GetCurrentProcess();
                long before = self.WorkingSet64;
                // Trim(bool quiet = false): reflection needs the argument spelled
                // out, or Invoke throws TargetParameterCountException and the
                // whole probe dies before printing a number.
                trim?.Invoke(null, new object?[] { false });
                self.Refresh();
                long after = self.WorkingSet64;
                Console.WriteLine($"  memory    : working set {before / 1048576} MB -> {after / 1048576} MB" +
                                  $"  (private {self.PrivateMemorySize64 / 1048576} MB)" +
                                  (trim is null ? "  [trim not found]" : ""));
            }

            if (path is not null)
                RenderContent(compact, root, path);

            return fits ? 0 : 1;
        }
        finally
        {
            compact.Close();
        }
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 24; i++)
        {
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            System.Threading.Thread.Sleep(25);
        }
    }

    private static void RenderContent(Window window, FrameworkElement root, string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        string? dir = System.IO.Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);

        var dpi = VisualTreeHelper.GetDpi(window);
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = System.IO.File.Create(full))
            encoder.Save(stream);
        Console.WriteLine($"wrote {full}");
    }

    private static int CaptureHubLive(string? path)
    {
        LauncherWindow hub;
        try
        {
            hub = new LauncherWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -4000,
                Top = -4000,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            hub.Show();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED to show LauncherWindow: {ex.Message}");
            return 1;
        }

        try
        {
            // Let Loaded run, the template expand and the entrance motion settle
            // (the last is visual only - measurements do not need it).
            Settle(hub);

            var root = (FrameworkElement)hub.Content;
            Console.WriteLine();
            Console.WriteLine("=== hub with real window chrome ===");

            var contentAt = root.TransformToAncestor(hub).Transform(new Point(0, 0));
            Console.WriteLine($"  content origin      : {contentAt.X:F1},{contentAt.Y:F1}  ({root.ActualWidth:F0}x{root.ActualHeight:F0})");

            var links = FindByName<FrameworkElement>(root, "TopLinks");
            if (links is not null)
            {
                var at = links.TransformToAncestor(hub).Transform(new Point(0, 0));
                Console.WriteLine($"  About/Donate        : y {at.Y:F1}..{at.Y + links.ActualHeight:F1}  centre {at.Y + links.ActualHeight / 2:F1}");
            }

            foreach (var button in FindButtons(hub).Where(b => b.Name.StartsWith("PART_")))
            {
                var at = button.TransformToAncestor(hub).Transform(new Point(0, 0));
                Console.WriteLine($"  {button.Name,-20}: y {at.Y:F1}..{at.Y + button.ActualHeight:F1}  centre {at.Y + button.ActualHeight / 2:F1}  ({button.ActualWidth:F0}x{button.ActualHeight:F0})");
            }

            if (path is not null)
                RenderContent(hub, root, path);
        }
        finally
        {
            hub.Close();
        }

        return 0;
    }

    private static int CaptureHub(string path, bool withArt = true)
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
        string? artwork = withArt ? ExtractShippedArtwork() : null;
        if (artwork is not null)
        {
            App.Settings.BackgroundImagePath = artwork;
            App.Settings.AppearanceMode = ZoxSettings.AppearanceModes.Image;
        }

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
            App.Settings.AppearanceMode = ZoxSettings.AppearanceModes.Pure;

            if (artwork is not null)
            {
                try { File.Delete(artwork); } catch { /* temp file; harmless if it survives */ }
            }
        }

        var root = (FrameworkElement)hub.Content;
        ApplyWindowTextDefaults(root, hub);
        var size = new Size(hub.Width, hub.Height);
        root.Measure(size);
        root.Arrange(new Rect(size));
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

        var bitmap = new RenderTargetBitmap(
            (int)hub.Width, (int)hub.Height, 96, 96, PixelFormats.Pbgra32);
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
    /// <summary>Render the real mini-mode window off-screen at its own size.</summary>
    private static int CaptureCompact(string path)
    {
        CompactWindow window;
        try
        {
            window = new CompactWindow();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED to construct CompactWindow: {ex}");
            return 1;
        }

        var root = (FrameworkElement)window.Content;
        ApplyWindowTextDefaults(root, window);
        var size = new Size(window.Width, window.Height);
        root.Measure(size);
        root.Arrange(new Rect(0, 0, size.Width, size.Height));
        root.UpdateLayout();

        try
        {
            window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (mini Loaded handler failed: {ex.Message})");
        }

        PumpDispatcher();
        root.UpdateLayout();

        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var bitmap = new RenderTargetBitmap(
            (int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(full))
            encoder.Save(stream);

        Console.WriteLine($"wrote {full} (mini mode {size.Width}x{size.Height}) ({new FileInfo(full).Length / 1024} KB)");
        return 0;
    }

    private static int CaptureManager(string path, string page, bool withArt = true)
    {
        // A populated table is what the design has to be judged on, so the
        // sample rows go in before the page is laid out (they live in memory
        // and are never saved - see SeedSampleFlags).
        SeedSampleFlags();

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
        {
            App.Settings.BackgroundImagePath = artwork;
            App.Settings.AppearanceMode = ZoxSettings.AppearanceModes.Image;
        }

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
            App.Settings.AppearanceMode = ZoxSettings.AppearanceModes.Pure;

            if (artwork is not null)
            {
                try { File.Delete(artwork); } catch { /* temp file; harmless if it survives */ }
            }
        }

        var root = (FrameworkElement)window.Content;
        ApplyWindowTextDefaults(root, window);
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

        // Always drive the real navigation path, including the default page.
        // The Loaded handler's own Navigate("FastFlags") defers the pack-URI
        // load on an unshown window, so an old default-page special-case
        // captured an empty Frame. The capture must exercise the same click
        // path every other page uses.
        var goTo = typeof(MainWindow).GetMethod("GoToPage",
            BindingFlags.NonPublic | BindingFlags.Instance);
        goTo?.Invoke(window, new object[] { page });
        // ToggleSwitch moves its thumb with a storyboard, and a storyboard
        // needs wall-clock ticks before RenderTargetBitmap sees the new
        // position. One PumpDispatcher captured every switch at its OLD
        // position, which is a screenshot that lies about state.
        PumpFor(400);
        root.UpdateLayout();

        // Loaded is a DIRECT event: raising it on the window does nothing for a
        // page the Frame created afterwards, and a page that fills its table in
        // Loaded would render empty.
        if (FindByName<Frame>(root, "ContentFrame")?.Content is FrameworkElement shownPage)
        {
            shownPage.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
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
    /// Put a sample flag list into the shared store, so the tutorial images
    /// are screenshots of a POPULATED table.
    ///
    /// The old mock drew three invented rows and then tried to point at them,
    /// which is what produced the drifting highlight boxes. A real screenshot
    /// of an empty table teaches nothing either — every step would show blank
    /// space — so the capture gets the same rows, but through the real store
    /// and the real table.
    ///
    /// In memory on purpose. An earlier version redirected AppPaths at a temp
    /// folder and wrote a flags.json there, which does not work:
    /// <c>Zox.Core.Flags.FlagStore.Shared</c> binds its path the first time the type is
    /// touched, and by then it is already pointing somewhere else. And it
    /// never calls Save(), so the user's real %LOCALAPPDATA%\Zox is not
    /// opened at all — a capture tool that rewrites somebody's flags is not a
    /// capture tool.
    /// </summary>
    private static void SeedSampleFlags()
    {
        try
        {
            Zox.Core.Flags.FlagStore.Shared.Import(
            [
                Entry("FFlagDebugDisplayFPS", "true", "bool"),
                Entry("DFIntTaskSchedulerTargetFps", "60", "int"),
                Entry("FFlagLoadCoreModules", "false", "bool"),
                Entry("DFIntMaxFrameRate", "360", "int"),
                Entry("FFlagRenderGfxQuality", "4", "int"),
                Entry("DFIntMinimapScale", "1.5", "double"),
                Entry("FFlagEnableTelemetry", "false", "bool"),
                Entry("DFIntPreferredUILanguage", "en", "string"),
            ]);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (sample flags not seeded, capture will be empty: {ex.Message})");
        }
    }

    private static Zox.Core.Flags.FlagEntry Entry(string name, string value, string type) => new()
    {
        Name = name,
        Value = value,
        Type = type,
    };

    /// <summary>An optional numeric argument, with a default.</summary>
    private static double Arg(string[] args, int index, double fallback) =>
        index < args.Length && double.TryParse(args[index], out double value)
            ? value
            : fallback;

    /// <summary>
    /// The window every manager capture builds.
    ///
    /// One factory rather than two, because a capture that constructs the
    /// shell differently from the one it is comparing against is how a
    /// "before and after" ends up showing two different apps.
    /// </summary>
    private static MainWindow NewManagerWindow() => new();

    /// <summary>
    /// Render one page and save the region a NAMED element actually occupies.
    ///
    /// This replaces a version that took a fixed pixel rectangle, and that is
    /// the whole point: a rectangle is correct until someone moves a button,
    /// and then it quietly crops the wrong thing. Reading the bounds back out
    /// of the laid-out tree means the crop is correct by construction and
    /// keeps being correct after a layout change.
    ///
    /// <paramref name="growLeft"/> and friends widen the crop past the
    /// element's own edges, for steps that are about something just beside it
    /// (the checkbox column, the Status column).
    ///
    /// <paramref name="maxWidth"/> narrows a crop whose element is wider than
    /// the part you want — the NavigationView spans the rail and the page
    /// together, and there is no named element for just the rail.
    /// </summary>
    private static int CaptureElement(
        string path, string page, string elementName,
        double pad, double growLeft, double growRight,
        double growTop, double growBottom, double maxWidth,
        bool bringIntoView = false)
    {
        const double Width = 1180;
        const double Height = 760;
        const double Scale = 2.0;

        // No Application and no resource merging here: Main has already done
        // both, and WPF allows exactly one Application per AppDomain — a
        // second one throws before a single pixel is drawn.
        SeedSampleFlags();

        MainWindow window = NewManagerWindow();

        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(Width, Height));
        root.Arrange(new Rect(0, 0, Width, Height));
        root.UpdateLayout();

        window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        root.UpdateLayout();

        var goTo = typeof(MainWindow).GetMethod("GoToPage",
            BindingFlags.NonPublic | BindingFlags.Instance);
        goTo?.Invoke(window, new object[] { page });
        PumpDispatcher();
        root.UpdateLayout();

        // Raise Loaded on the page we just navigated to.
        //
        // Loaded is a DIRECT event, not a bubbling one, so raising it on the
        // window does nothing for a page the Frame created afterwards — and a
        // page that fills its table in Loaded then renders empty. This is the
        // same trap the whole harness is built around, one level down.
        //
        // FastFlagsPage.RebuildRows runs here, which is why an earlier version
        // of this capture produced a perfect screenshot of an empty table with
        // eight flags sitting in the store.
        if (FindByName<Frame>(root, "ContentFrame")?.Content is FrameworkElement shown)
        {
            shown.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            root.UpdateLayout();
        }

        // And make the table realise its rows: a DataGrid inside a window that
        // was never shown generates no row containers while virtualising,
        // which again looks exactly like "no data".
        if (FindByName<System.Windows.Controls.DataGrid>(root, "FlagGrid") is { } grid)
        {
            grid.EnableRowVirtualization = false;
            grid.EnableColumnVirtualization = false;
            root.UpdateLayout();
        }


        FrameworkElement? target = FindByName<FrameworkElement>(root, elementName);

        // A named control low in a long page (Settings' appearance card) is
        // laid out but clipped by the ScrollViewer. Scroll it into view first,
        // then measure it, so the crop is of the control and not of whatever
        // happens to sit at y=0.
        if (target is not null && bringIntoView)
        {
            target.BringIntoView();
            PumpDispatcher();
            root.UpdateLayout();
        }

        double x, y, w, h;

        if (target is null)
        {
            // Say so loudly rather than writing a plausible-looking crop of
            // the wrong region: a silently wrong tutorial image is worse than
            // no tutorial image.
            Console.WriteLine($"  FAILED: no element named '{elementName}' on page {page}.");
            return 1;
        }

        var topLeft = target.TranslatePoint(new Point(0, 0), root);
        x = topLeft.X - pad - growLeft;
        y = topLeft.Y - pad - growTop;
        w = target.ActualWidth + (pad * 2) + growLeft + growRight;
        h = target.ActualHeight + (pad * 2) + growTop + growBottom;

        // A max width is for elements that are wider than the thing you want:
        // the NavigationView is one element containing the rail AND the page,
        // and there is no named element for just the rail.
        if (maxWidth > 0)
            w = Math.Min(w, maxWidth);

        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);
        w = Math.Clamp(w, 1, Width - x);
        h = Math.Clamp(h, 1, Height - y);

        var shot = new RenderTargetBitmap(
            (int)(Width * Scale), (int)(Height * Scale), 96 * Scale, 96 * Scale,
            PixelFormats.Pbgra32);
        shot.Render(root);

        var cropped = new CroppedBitmap(
            shot,
            new Int32Rect(
                (int)(x * Scale), (int)(y * Scale),
                (int)(w * Scale), (int)(h * Scale)));

        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(cropped));

        using (var stream = File.Create(full))
            encoder.Save(stream);

        Console.WriteLine(
            $"wrote {full} ({elementName} on {page}: {w:F0}x{h:F0} at {Scale}x, " +
            $"{new FileInfo(full).Length / 1024} KB)");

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