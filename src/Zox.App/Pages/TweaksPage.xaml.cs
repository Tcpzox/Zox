using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zox.App.Windows;
using Zox.Core.Tweaks;
// Aliased, not a blanket using: Wpf.Ui.Controls also has a TextBlock, and
// importing the namespace would make every TextBlock in this file ambiguous.
// Only ToggleSwitch is wanted from there.
using ToggleSwitch = Wpf.Ui.Controls.ToggleSwitch;

namespace Zox.App.Pages;

/// <summary>
/// The Tweaks tab: a hard-coded list of small, reversible Windows tweaks.
///
/// THE LIST IS CODE. There is no catalog file, no repository setting and no
/// network call. An earlier build fetched the list from GitHub, which meant
/// somebody else's file could decide what Zox does to the machine; a bug
/// report has to point at a line you can read, and now it does —
/// <see cref="TweakSet"/>.
///
/// What a tweak is allowed to DO is decided in <c>Zox.Core.Tweaks</c>, not
/// here. This page only builds rows, wires switches and reports what happened.
///
/// Three kinds of row, because "tweak" was doing three different jobs in one
/// list and a switch for all three was a switch that lied for two of them:
///
///   A SWITCH    a reversible change Zox writes. Shows what Windows actually
///               says, so a tweak you turned on by hand still shows ON, and
///               turning it off puts it back the way Windows ships.
///   A RUN BUTTON something you DO once and that has no undo (flush the DNS
///               cache, reset Winsock, run the community tweak script).
///   AN OPEN LINK a Windows settings page Zox opens, because only you know the
///               right answer — benchmark HAGS yourself, pick a GPU.
///
/// Every row is built with an explicit two-column Grid and each child has its
/// column set with <see cref="Grid.SetColumn"/>. That is not ceremony: an
/// earlier version added both children without setting a column, so both landed
/// in column 0 and the switch drew on top of its own title.
///
/// State is READ BACK, never remembered. A switch shows what the registry
/// actually says, not what Zox last wrote, because someone can change these in
/// the Registry Editor and a switch that lied would be worse than no switch.
/// </summary>
public partial class TweaksPage : UserControl
{
    private readonly TweakApplier _applier = TweakApplier.CreateDefault();

    /// <summary>
    /// One row's live parts, kept in one object so the switch, the evidence
    /// line and the tweak they describe cannot drift apart. Three parallel
    /// dictionaries keyed by control identity was the first attempt and it was
    /// unreadable.
    /// </summary>
    private sealed class Row
    {
        public required TweakDefinition Tweak { get; init; }
        public ToggleSwitch? Switch { get; set; }
        public Button? Action { get; set; }
        public TextBlock? Detail { get; init; }

        /// <summary>
        /// True while Zox is writing this switch's position itself. Setting
        /// IsChecked raises Checked/Unchecked, which are the very handlers
        /// that APPLY a tweak — without this flag, merely opening the page
        /// would change the machine.
        /// </summary>
        public bool Updating { get; set; }
    }

    private readonly List<Row> _rows = [];

    /// <summary>Current filter text. Empty shows the whole catalog.</summary>
    private string _filter = "";

    /// <summary>True while a tweak is being applied, so a double-click cannot
    /// start two of the same thing.</summary>
    private bool _busy;

    public TweaksPage()
    {
        InitializeComponent();

        BuildList();
        RefreshAll();

        // Built and read in the constructor rather than on Loaded: the page is
        // constructed before the window is shown, so doing it here means the
        // switches are already truthful the first time the page draws.
    }

    // --------------------------------------------------------------- build

    /// <summary>
    /// Group <see cref="TweakSet.All"/> by category and make one card per
    /// group, in the order the categories first appear in the set — so editing
    /// TweakSet reorders the page and nothing else has to change.
    ///
    /// Rebuilt rather than hidden when the filter changes: a hidden row leaves
    /// its hairline divider behind, and toggling Visibility on two dozen
    /// elements is more moving parts than throwing the list away and drawing
    /// it again. Rebuilding also re-reads every switch, so the filtered view is
    /// never staler than the full one.
    /// </summary>
    private void BuildList()
    {
        Categories.Children.Clear();
        _rows.Clear();

        IEnumerable<TweakDefinition> matching = TweakSet.All;

        if (_filter.Length > 0)
        {
            matching = matching.Where(t =>
                t.Title.Contains(_filter, StringComparison.OrdinalIgnoreCase)
                || t.Description.Contains(_filter, StringComparison.OrdinalIgnoreCase)
                || t.Category.Contains(_filter, StringComparison.OrdinalIgnoreCase));
        }

        int shown = 0;

        foreach (var group in matching.GroupBy(t => t.Category))
        {
            Categories.Children.Add(new TextBlock
            {
                Style = ThemeStyle("ZoxSectionLabel"),
                Text = group.Key,
                Margin = new Thickness(0, 20, 0, 10),
            });

            var stack = new StackPanel();

            bool first = true;
            foreach (TweakDefinition tweak in group)
            {
                shown++;
                if (!first)
                {
                    stack.Children.Add(new Border
                    {
                        Style = ThemeStyle("ZoxDivider"),
                        Margin = new Thickness(20, 0, 20, 0),
                    });
                }

                first = false;
                stack.Children.Add(BuildRow(tweak));
            }

            Categories.Children.Add(new Border
            {
                Style = ThemeStyle("ZoxCard"),
                Margin = new Thickness(0, 0, 0, 12),
                Child = stack,
            });
        }

        FilterCount.Text = shown == TweakSet.All.Count
            ? $"{shown} tweaks · state read from Windows"
            : $"{shown} of {TweakSet.All.Count} tweaks shown";
    }

    private UIElement BuildRow(TweakDefinition tweak)
    {
        // Built in code, so the column index has to be SET on each child — a
        // Grid child with no Grid.Column lands in column 0. That was the bug
        // that put every switch on top of its own title.
        var grid = new Grid { Margin = new Thickness(20, 14, 20, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star),
        });
        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = GridLength.Auto,
        });

        var text = new StackPanel
        {
            Margin = new Thickness(0, 0, 18, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.Children.Add(new TextBlock
        {
            Style = ThemeStyle("ZoxRowTitle"),
            Text = tweak.Title,
            TextWrapping = TextWrapping.Wrap,
        });
        text.Children.Add(new TextBlock
        {
            Style = ThemeStyle("ZoxRowDescription"),
            Text = tweak.Description,
            TextWrapping = TextWrapping.Wrap,
        });

        // A registry tweak names the exact value it writes so a person can go
        // and check it themselves. That line is evidence, not decoration, and
        // it is where the half-applied warning surfaces.
        //
        // CopyCommandOnly rows get run instructions instead: the copy button
        // deliberately does nothing but fill the clipboard, so the row has to
        // carry the part the user still has to do themselves.
        bool copyOnly = tweak.CopyCommandOnly;
        bool pack = tweak.IsPack;
        var detail = new TextBlock
        {
            Style = ThemeStyle("ZoxRowDescription"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
            Foreground = (Brush)FindResource("ZoxTextFaint"),
            Text = tweak.IsRegistry
                ? DescribeValues(tweak)
                : pack
                    ? DescribePack(tweak)
                    : copyOnly
                        ? "Open a terminal as administrator (right-click Start → Terminal (Admin)), "
                          + "paste, press Enter. Zox does not run this for you — a launcher that "
                          + "downloads-and-executes scripts is exactly what antivirus flags."
                        : "",
            Visibility = tweak.IsRegistry || tweak.IsPower || pack || copyOnly
                ? Visibility.Visible
                : Visibility.Collapsed,
        };
        text.Children.Add(detail);

        Grid.SetColumn(text, 0);
        grid.Children.Add(text);

        var row = new Row { Tweak = tweak, Detail = detail };

        UIElement control = BuildControl(tweak, row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);

        _rows.Add(row);
        return grid;
    }

    private UIElement BuildControl(TweakDefinition tweak, Row row)
    {
        if (tweak.OpensPageOnly)
        {
            // "Open", not a switch: there is nothing here to read back, so a
            // switch would spring back every time it was clicked.
            var open = new Wpf.Ui.Controls.Button
            {
                Content = "Open",
                VerticalAlignment = VerticalAlignment.Center,
                CommandParameter = tweak,
                Style = ThemeStyle("ZoxButtonSecondary"),
                Height = 32,
                MinWidth = 80,
            };
            open.Click += OnOpenPage;
            row.Action = open;
            return open;
        }

        if (tweak.IsAction)
        {
            // A one-way command. A switch here would promise an undo that does
            // not exist, so it gets a button that says what it does.
            //
            // CopyCommandOnly is the special case where the button must NOT
            // run anything: Zox piping a remote script into PowerShell is the
            // pattern AV heuristics flag, so for those the button copies the
            // command and the row says how to run it yourself.
            var run = new Wpf.Ui.Controls.Button
            {
                Content = tweak.CopyCommandOnly ? "Copy command" : "Run",
                VerticalAlignment = VerticalAlignment.Center,
                CommandParameter = tweak,
                Style = ThemeStyle("ZoxButtonSecondary"),
                Height = 32,
                MinWidth = 80,
                ToolTip = tweak.NeedsRestart ? "Takes effect after a restart." : "",
            };
            run.Click += tweak.CopyCommandOnly ? OnCopyCommand : OnRunAction;
            row.Action = run;
            return run;
        }

        var toggle = new ToggleSwitch { VerticalAlignment = VerticalAlignment.Center };
        toggle.Checked += OnSwitchChanged;
        toggle.Unchecked += OnSwitchChanged;
        row.Switch = toggle;
        return toggle;
    }

    private Style ThemeStyle(string key) => (Style)FindResource(key);

    /// <summary>
    /// The registry path a tweak writes, spelled out for a person to check by
    /// hand in regedit.
    /// </summary>
    private static string DescribeValues(TweakDefinition tweak)
    {
        if (tweak.Values.Count == 1)
        {
            TweakValue v = tweak.Values[0];
            return $"{(v.IsMachineWide ? "HKLM" : "HKCU")}{Path.DirectorySeparatorChar}{v.Path}{Path.DirectorySeparatorChar}{v.Name} = {v.On}";
        }

        return $"{tweak.Values.Count} registry values";
    }

    /// <summary>
    /// A pack spells out its members by name, so "one switch" is never a
    /// mystery about what it is about to change.
    /// </summary>
    private static string DescribePack(TweakDefinition tweak) =>
        $"{tweak.Includes.Count} tweaks together: "
        + string.Join(", ", TweakSet.Members(tweak).Select(m => m.Title));

    // --------------------------------------------------------------- state

    /// <summary>
    /// Re-read every tweak from Windows and put the result on screen. Called
    /// on open and by "Re-read".
    /// </summary>
    private void RefreshAll()
    {
        foreach (Row row in _rows)
            RefreshState(row);
    }

    /// <summary>
    /// Put one row's switch and evidence line to what Windows actually says.
    /// </summary>
    private void RefreshState(Row row)
    {
        TweakState state = _applier.ReadState(row.Tweak);

        if (row.Switch is { } toggle)
        {
            row.Updating = true;
            try
            {
                toggle.IsChecked = state.Enabled;
            }
            finally
            {
                row.Updating = false;
            }
        }

        if (row.Detail is { } detail)
        {
            if (row.Tweak.IsRegistry)
            {
                // A half-applied tweak says so in words. A switch that reported
                // plain "off" for something that is partly on is the exact lie
                // this whole read-back exists to prevent.
                detail.Text = state.Partial
                    ? $"{DescribeValues(row.Tweak)} - {state.Detail}"
                    : state.Enabled
                        ? $"{DescribeValues(row.Tweak)} - on."
                        : $"{DescribeValues(row.Tweak)} - not set.";
            }
            else if (row.Tweak.IsPower)
            {
                // powercfg is the evidence here: the exact setting or the plan
                // Windows says is active right now.
                detail.Text = state.Detail;
            }
            else if (row.Tweak.IsPack)
            {
                // Members are evidence too: the row says which tweaks it
                // holds, and the state line says how many of them are on.
                detail.Text = $"{DescribePack(row.Tweak)} - {state.Detail}";
            }
        }
    }

    private void OnRefreshStates(object sender, RoutedEventArgs e)
    {
        RefreshAll();
        StatusText.Text = "Re-read from Windows.";
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        FilterHint.Visibility = FilterBox.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        _filter = FilterBox.Text.Trim();
        BuildList();
        RefreshAll();
    }

    // --------------------------------------------------------------- apply

    private void OnSwitchChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { IsChecked: bool on } toggle)
            return;

        Row? row = _rows.FirstOrDefault(r => ReferenceEquals(r.Switch, toggle));
        if (row is null || row.Updating)
            return;

        _ = ApplyAndReportAsync(row.Tweak, on);
    }

    /// <summary>
    /// CopyCommandOnly rows: put the command on the clipboard and say how to
    /// run it. Nothing is executed here, by design.
    /// </summary>
    private void OnCopyCommand(object sender, RoutedEventArgs e)
    {
        if (sender is not Wpf.Ui.Controls.Button { CommandParameter: TweakDefinition tweak })
            return;

        try
        {
            Clipboard.SetText(tweak.Command);
            StatusText.Text = "Copied. Open a terminal as administrator, paste, press Enter.";
            App.Log.Info($"tweaks: copied command for {tweak.Id} to clipboard");
        }
        catch (Exception ex)
        {
            // The clipboard can be briefly held by another process; show the
            // command itself as the fallback rather than a dead end.
            StatusText.Text = $"Could not copy ({ex.Message}). Command: {tweak.Command}";
        }
    }

    private async void OnRunAction(object sender, RoutedEventArgs e)
    {
        if (sender is not Wpf.Ui.Controls.Button { CommandParameter: TweakDefinition tweak })
            return;

        // "Run this on my machine" is the one action here with real
        // consequences, so the exact command line is shown before it happens,
        // in a themed dialog rather than a MessageBox.
        bool confirmed = ConfirmDialog.Ask(
            this,
            "This runs, straight away, with the rights Zox already has:\n\n"
                + tweak.Command
                + "\n\nIt is one-way - there is nothing to put back.",
            tweak.Title);

        if (!confirmed)
        {
            StatusText.Text = "Cancelled. Nothing ran.";
            return;
        }

        await ApplyAndReportAsync(tweak, true);
    }

    private async void OnOpenPage(object sender, RoutedEventArgs e)
    {
        if (sender is not Wpf.Ui.Controls.Button { CommandParameter: TweakDefinition tweak })
            return;

        await ApplyAndReportAsync(tweak, true);
    }

    /// <summary>
    /// Apply or revert one tweak, then put the truth back on screen.
    ///
    /// The work runs off the UI thread: a tweak can be
    /// <c>netsh winsock reset</c> or <c>irm christitus.com/win | iex</c>, and
    /// either can take many seconds. Doing that on the dispatcher freezes the
    /// whole window - including the switch the person just clicked, which is
    /// how "Zox stopped responding" happens on a page whose whole job is
    /// changing system state.
    /// </summary>
    private async Task ApplyAndReportAsync(TweakDefinition tweak, bool enabled)
    {
        if (_busy)
            return;

        _busy = true;
        RefreshEnabled();
        StatusText.Text = $"Working on {tweak.Title}...";

        try
        {
            TweakResult result = await Task.Run(() => _applier.Apply(tweak, enabled));

            App.Log.Info($"tweaks: {tweak.Id} -> {(enabled ? "on" : "off")} - {result.Message}");
            StatusText.Text = result.Message;

            // Read back rather than assume. Windows may have refused one value
            // of a multi-value tweak, and the switch has to show what happened
            // rather than what was asked for.
            Row? row = _rows.FirstOrDefault(r => ReferenceEquals(r.Tweak, tweak));
            if (row is not null)
                RefreshState(row);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not run that tweak: {ex.Message}";
            App.Log.Error($"tweaks: {tweak.Id} - {ex.Message}");

            // The change did not happen, so the switch must not say it did.
            Row? row = _rows.FirstOrDefault(r => ReferenceEquals(r.Tweak, tweak));
            if (row is not null)
                RefreshState(row);
        }
        finally
        {
            _busy = false;
            RefreshEnabled();
        }
    }

    /// <summary>
    /// Grey out the row controls while a tweak is running, so a second click
    /// cannot start the same command twice.
    /// </summary>
    private void RefreshEnabled()
    {
        foreach (Row row in _rows)
        {
            if (row.Switch is { } toggle)
                toggle.IsEnabled = !_busy;

            if (row.Action is { } action)
                action.IsEnabled = !_busy;
        }
    }
}
