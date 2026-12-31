// End-to-end UI smoke test for the manager shell. Not part of Zox.slnx.
//
//   dotnet run --project tools/UiSmoke
//
// Opens the real MainWindow off-screen, walks every navigation page, and for
// each page:
//   * asserts the page loaded and has a real laid-out size,
//   * opens every ComboBox (including both Settings tabs) and verifies the
//     popup opens, selection changes stick, and the original selection can be
//     restored,
//   * collects WPF data-binding errors raised while the page was live.
// Exits non-zero on any failure. All app-data writes go to a throwaway temp
// directory (AppPaths root override), so the user's real %LOCALAPPDATA%\Zox is
// never touched.

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Zox.App;
using Zox.App.Windows;
using Zox.Core.Storage;

internal static class Program
{
    private static readonly List<string> Failures = [];
    private static readonly List<string> Notes = [];

    private static readonly string[] Tags =
    [
        "Overview", "Multi", "Launch", "FastFlags", "FlagEditor", "Offsets", "Blacklist", "Presets",
        "Community", "ListFix", "Tweaks", "Unfair", "Logs", "Test",
        "Updates", "Settings", "About",
    ];

    [STAThread]
    private static int Main()
    {
        string scratch = Path.Combine(Path.GetTempPath(),
            "zox-uismoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        RedirectAppData(scratch);

        var listener = new BindingErrorListener();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);

        var app = new Application();
        var themes = new Wpf.Ui.Markup.ThemesDictionary();
        var themeProperty = themes.GetType().GetProperty("Theme")!;
        themeProperty.SetValue(themes, Enum.Parse(themeProperty.PropertyType, "Dark"));
        app.Resources.MergedDictionaries.Add(themes);
        app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
        foreach (var part in new[] { "Assets/Branding/ZoxBrand.xaml", "Assets/Branding/ZoxTheme.xaml" })
        {
            var uri = new Uri($"pack://application:,,,/Zox;component/{part}", UriKind.Absolute);
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = uri });
        }

        int combosChecked = 0;
        int combosSkipped = 0;
        try
        {
            var window = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -4000,
                Top = -4000,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            window.Show();
            Settle();
            window.UpdateLayout();

            foreach (string tag in Tags)
            {
                int bindingsBefore = listener.Errors.Count;
                try
                {
                    window.ShowPage(tag);
                    // Page changes animate (560 ms default). Wait past the
                    // transition before inspecting ContentFrame, or the
                    // previous page is still the one on screen.
                    PumpFor(750);
                    Settle();
                    window.UpdateLayout();

                    var frame = FindByName<Frame>(window, "ContentFrame");
                    if (frame?.Content is not FrameworkElement page)
                    {
                        Fail($"{tag}: no page in ContentFrame");
                        continue;
                    }

                    // Let the page's own Loaded work run, then lay it out.
                    page.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    Settle();
                    window.UpdateLayout();

                    if (page.ActualWidth <= 0 || page.ActualHeight <= 0)
                        Fail($"{tag}: page has zero size "
                             + $"({page.ActualWidth:F0}x{page.ActualHeight:F0})");

                    // Settings hides the Roblox tab until its button is clicked;
                    // exercise both panels.
                    if (tag == "Settings")
                    {
                        foreach (string tab in new[] { "Roblox", "Zox" })
                        {
                            var button = FindButtons(page)
                                .FirstOrDefault(b => (b.Content as string) == tab);
                            if (button is null)
                            {
                                Fail($"Settings: '{tab}' tab button not found");
                                continue;
                            }
                            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                            Settle();
                            window.UpdateLayout();
                            CheckCombos(tag + "/" + tab, page, ref combosChecked, ref combosSkipped);
                        }
                    }
                    else
                    {
                        CheckCombos(tag, page, ref combosChecked, ref combosSkipped);
                    }

                    Console.WriteLine($"PASS {tag,-12} {page.GetType().Name,-18} "
                                      + $"{page.ActualWidth:F0}x{page.ActualHeight:F0}");
                }
                catch (Exception ex)
                {
                    Fail($"{tag}: {ex.GetType().Name}: {ex.Message}");
                }

                if (listener.Errors.Count > bindingsBefore)
                {
                    int newErrors = listener.Errors.Count - bindingsBefore;
                    Notes.Add($"{tag}: {newErrors} binding error(s):");
                    for (int i = bindingsBefore; i < listener.Errors.Count; i++)
                        Notes.Add("  " + listener.Errors[i].Replace("\r", "").Replace("\n", " | "));
                }
            }

            window.Close();
        }
        catch (Exception ex)
        {
            Fail($"unhandled: {ex}");
        }

        Console.WriteLine();
        Console.WriteLine($"combos: checked {combosChecked}, skipped (empty/no items) {combosSkipped}");
        if (Notes.Count > 0)
        {
            Console.WriteLine("binding errors:");
            foreach (string note in Notes)
                Console.WriteLine("  " + note);
            Fail($"{Notes.Count} binding-error line(s) printed above");
        }

        try { Directory.Delete(scratch, recursive: true); } catch { /* temp only */ }

        if (Failures.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"FAIL ({Failures.Count})");
            foreach (string failure in Failures)
                Console.WriteLine("  " + failure);
            return 1;
        }

        Console.WriteLine("PASS: every page loaded, every dropdown opened and selected, no binding errors.");
        return 0;
    }

    /// <summary>Point AppPaths at the scratch folder via its private override
    /// field, before any Zox type resolves a path.</summary>
    private static void RedirectAppData(string scratch)
    {
        var field = typeof(AppPaths).GetField("_rootOverride",
            BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("AppPaths._rootOverride not found");
        field.SetValue(AppPaths.Instance, scratch);
    }

    private static void CheckCombos(string tag, DependencyObject page,
        ref int checkedCount, ref int skippedCount)
    {
        foreach (ComboBox combo in Descendants(page).OfType<ComboBox>())
        {
            string name = string.IsNullOrEmpty(combo.Name) ? "(unnamed)" : combo.Name;
            if (!combo.IsVisible)
            {
                skippedCount++;
                continue;
            }
            if (combo.Items.Count == 0)
            {
                skippedCount++;
                Console.WriteLine($"  skip {tag}.{name}: no items");
                continue;
            }

            int original = combo.SelectedIndex;
            try
            {
                combo.IsDropDownOpen = true;
                PumpFor(120);
                var popup = Descendants(combo).OfType<Popup>().FirstOrDefault()
                            ?? combo.Template?.FindName("PART_Popup", combo) as Popup;
                if (!combo.IsDropDownOpen || popup is null || !popup.IsOpen
                    || !combo.IsDropDownOpen)
                {
                    string parts = string.Join(",", TemplatePartNames(combo));
                    Fail($"{tag}.{name}: dropdown did not open (IsDropDownOpen={combo.IsDropDownOpen}, "
                         + $"popup={(popup is null ? "missing" : popup.IsOpen.ToString())}, "
                         + $"template parts=[{parts}])");
                }
                combo.IsDropDownOpen = false;
                PumpFor(60);

                int target = (original + 1) % combo.Items.Count;
                if (target == original)
                    target = (original + 1) % combo.Items.Count;
                combo.SelectedIndex = target;
                PumpFor(80);
                if (combo.SelectedIndex != target)
                    Fail($"{tag}.{name}: SelectedIndex did not stick "
                         + $"(wanted {target}, got {combo.SelectedIndex})");

                combo.SelectedIndex = original;
                PumpFor(60);
                if (combo.SelectedIndex != original)
                    Fail($"{tag}.{name}: could not restore selection {original} "
                         + $"(got {combo.SelectedIndex})");
            }
            catch (Exception ex)
            {
                Fail($"{tag}.{name}: {ex.GetType().Name}: {ex.Message}");
            }
            checkedCount++;
        }
    }

    private static IEnumerable<string> TemplatePartNames(Control control)
    {
        foreach (string candidate in new[] { "PART_Popup", "Popup", "PART_EditableTextBox", "DropDown" })
            if (control.Template?.FindName(candidate, control) is not null)
                yield return candidate;
    }

    private static void Fail(string message)
    {
        Failures.Add(message);
        Console.WriteLine("FAIL " + message);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (!seen.Add(node))
                continue;
            yield return node;
            if (node is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++)
                    queue.Enqueue(VisualTreeHelper.GetChild(node, i));
            }
            foreach (object child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject d)
                    queue.Enqueue(d);
        }
    }

    private static IEnumerable<ButtonBase> FindButtons(DependencyObject root) =>
        Descendants(root).OfType<ButtonBase>();

    private static T? FindByName<T>(DependencyObject root, string name) where T : FrameworkElement =>
        Descendants(root).OfType<T>().FirstOrDefault(e => e.Name == name);

    private static void Settle()
    {
        PumpDispatcher();
        PumpFor(120);
        PumpDispatcher();
    }

    private static void PumpFor(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(milliseconds),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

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

    private sealed class BindingErrorListener : TraceListener
    {
        public List<string> Errors { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
                Errors.Add(message!);
        }

        public override void WriteLine(string? message) => Write(message);
    }
}
