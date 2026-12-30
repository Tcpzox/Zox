using System.Collections.ObjectModel;
using System.IO;                 // WPF projects don't get this implicitly
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Zox.App.Windows;
using Zox.Core.Flags;
using Zox.Core.Injection;
using Zox.Core.Launch;
using Zox.Core.Offsets;
using Zox.Core.Storage;
using Microsoft.Win32;

namespace Zox.App.Pages;

/// <summary>
/// The injector UI. Everything that touches a process runs on a background
/// thread; progress is marshalled back to the dispatcher.
///
/// Injection targets are the TICKED rows and nothing else — the old "nothing
/// ticked means all of them" fallback made one careless click write every flag
/// into the running process, which is exactly the accident the user asked to
/// make impossible. An empty tick set is an empty target and the button says so.
///
/// "Inject Flags" now retries once if the first attempt sees nothing running:
/// a freshly launched Roblox is sometimes still invisible to the process table
/// for a frame, and a single RetryNow is cheaper than a user clicking again.
/// </summary>
public partial class FastFlagsPage : UserControl
{
    private readonly FlagStore _store = FlagStore.Shared;
    private readonly ObservableCollection<FlagRow> _visible = [];
    private readonly List<FlagRow> _all = [];
    // The engine is process-wide, not per-page: see InjectionHost. This page
    // used to own one and dispose it on Unloaded, which killed injection for
    // every visit after the first.
    private readonly InjectionService _injector;

    private bool _busy;

    /// <summary>The value a value box held when it got focus, so Escape can
    /// put it back. The binding writes through on every keystroke, so without
    /// this a "cancelled" edit would still leave the typed value in the model.
    /// The status/detail come along because restoring the value must not leave
    /// the row claiming it still needs an injection.
    /// </summary>
    private string? _valueBeforeEdit;
    private FlagStatus _statusBeforeEdit;
    private string? _detailBeforeEdit;

    public FastFlagsPage()
    {
        InitializeComponent();

        _injector = InjectionHost.Service;
        _injector.ApplySettings(App.Settings);

        FlagGrid.ItemsSource = _visible;
        Loaded += OnLoaded;
    }

    // ------------------------------------------------------------ load

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RebuildRows();
        StatusLine.Text = InjectionHost.AttachAndDescribe();

        // The table can be replaced in the background now (a Roblox update is
        // detected and the new build's offsets fetched). Rows that only failed
        // because they had no offset are worth retrying then, without asking
        // the user to press anything.
        InjectionHost.OffsetsUpdated -= OnOffsetsUpdated;
        InjectionHost.OffsetsUpdated += OnOffsetsUpdated;
        Unloaded -= OnPageUnloaded;
        Unloaded += OnPageUnloaded;
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e) =>
        InjectionHost.OffsetsUpdated -= OnOffsetsUpdated;

    /// <summary>Background thread: the refresh runs off the UI.</summary>
    private void OnOffsetsUpdated() => Dispatcher.BeginInvoke(() =>
    {
        foreach (var row in _all)
        {
            if (row.Entry.Status is FlagStatus.NoOffset or FlagStatus.Unsafe)
                row.Entry.Status = FlagStatus.Pending;
        }

        UpdateSummary();
        StatusLine.Text = InjectionHost.Offsets.TableClientVersion.Length > 0
            ? $"Offsets updated for {InjectionHost.Offsets.TableClientVersion} — " +
              "flags that had no offset can be injected now."
            : "Offsets updated — flags that had no offset can be injected now.";
    });

    private void RebuildRows()
    {
        // Preserve ticks across a rebuild (import, merge, remove): a user who
        // carefully unticked ten flags should not lose that to one removal.
        // First build starts from the FlagRow default (ticked), which keeps
        // "Inject Flags" behaving like it always has on a fresh list.
        var ticks = _all.ToDictionary(
            r => r.Name, r => r.Selected, StringComparer.OrdinalIgnoreCase);

        _all.Clear();
        foreach (var entry in _store.Flags)
            _all.Add(new FlagRow(entry)
            {
                Selected = ticks.GetValueOrDefault(entry.Name, true),
            });

        ApplyFilter();
    }

    /// <summary>
    /// Narrow the table to the search box's contents.
    ///
    /// The search text is the ONLY filter left. The All/New segment beside it
    /// was removed on deliberately — it looked like a mode switch and its
    /// "New" half only ever re-expressed the Status column, which is already on
    /// screen. Keeping one narrowing control is worth more than two that
    /// overlap.
    /// </summary>
    private void ApplyFilter()
    {
        string q = SearchBox.Text.Trim();
        _visible.Clear();

        foreach (var row in _all)
        {
            if (q.Length > 0
                && row.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                && row.Value.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            _visible.Add(row);
        }

        UpdateSummary();
        SyncHeader();
    }

    /// <summary>
    /// The line under the heading: how much is loaded, how much is shown, and
    /// — since a run can finish with 300 attempts and 0 successes — how many
    /// actually made it. The counts carry the status colours so the failure
    /// total is visible without reading the table.
    /// </summary>
    private void UpdateSummary()
    {
        int ok = _all.Count(r => r.Entry.Status == FlagStatus.Ok);
        int failed = _all.Count(r => r.Entry.Status
            is FlagStatus.Rejected or FlagStatus.Reverted
            or FlagStatus.Unsafe or FlagStatus.NoOffset);
        int skipped = _all.Count(r => r.Entry.Status == FlagStatus.Skipped);
        int ticked = _all.Count(r => r.Selected);

        EmptyState.Visibility = _all.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        Summary.Inlines.Clear();

        if (_all.Count == 0)
        {
            Summary.Text = "No flags loaded — use Import, Merge, Paste or Add flag.";
            return;
        }

        Summary.Inlines.Add(new Run(
            $"{_all.Count} flags · {_visible.Count} shown · {ticked} ticked · "));
        Summary.Inlines.Add(new Run($"{ok} OK")
        {
            Foreground = StatusPalette.Foreground(FlagStatus.Ok),
            FontWeight = FontWeights.SemiBold,
        });

        if (failed > 0)
        {
            Summary.Inlines.Add(new Run(" · "));
            Summary.Inlines.Add(new Run($"{failed} failed")
            {
                Foreground = StatusPalette.Foreground(FlagStatus.Rejected),
                FontWeight = FontWeights.SemiBold,
            });
        }

        if (skipped > 0)
        {
            Summary.Inlines.Add(new Run(" · "));
            Summary.Inlines.Add(new Run($"{skipped} blacklisted")
            {
                Foreground = StatusPalette.Foreground(FlagStatus.Skipped),
                FontWeight = FontWeights.SemiBold,
            });
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => UpdateSearchHint();

    private void OnSearchGotFocus(object sender, RoutedEventArgs e) => UpdateSearchHint();

    /// <summary>
    /// No Watermark on WPF-UI 3.0.5's TextBox, so the placeholder is a sibling
    /// TextBlock and has to be hidden by hand - including while the box is
    /// focused, or the caret blinks through the word "Search".
    /// </summary>
    private void UpdateSearchHint()
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0
                                && !SearchBox.IsKeyboardFocusWithin
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        // Filter only on Enter key
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ApplyFilter();
            FlagGrid.Focus();
        }
    }

    private void OnSearchLostFocus(object sender, RoutedEventArgs e)
    {
        // Filter when leaving the search box
        ApplyFilter();
        FlagGrid.Focus();
        UpdateSearchHint();
    }

    // ------------------------------------------------------- bulk selection

    /// <summary>Set while the header checkbox is being updated from code, so
    /// that assigning IsChecked does not fire the bulk-select handler.</summary>
    private bool _syncingHeader;

    /// <summary>The header checkbox: tick selects every SHOWN flag, untick
    /// clears the shown ones. Hidden rows keep whatever they had.</summary>
    private void OnHeaderToggle(object sender, RoutedEventArgs e)
    {
        if (_syncingHeader)
            return;
        if (sender is ToggleButton check)
            SetVisible(check.IsChecked == true);
    }

    /// <summary>Mirror the shown rows in the header box: on only when every
    /// shown row is ticked, so it never claims a selection that is not there.</summary>
    private void SyncHeader()
    {
        if (SelectAllCheck is null)
            return;

        _syncingHeader = true;
        SelectAllCheck.IsChecked = _visible.Count > 0 && _visible.All(r => r.Selected);
        _syncingHeader = false;
    }

    private void OnRowSelectionChanged(object sender, RoutedEventArgs e) => SyncHeader();

    private void SetVisible(bool value)
    {
        foreach (var row in _visible)
            row.Selected = value;
    }

    /// <summary>Rows to inject: the ticked ones, full stop.</summary>
    private List<FlagEntry> TargetFlags() =>
        _all.Where(r => r.Selected).Select(r => r.Entry).ToList();

    // ------------------------------------------------------------ import

    private string? AskForFlagFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a flag list",
            Filter = "Flag lists (*.json;*.txt)|*.json;*.txt|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>What the repair pass did, as a parenthetical for the status line.</summary>
    private static string Describe(FlagsImporter.ParseReport report) =>
        report.Fixes.Count == 0
            ? ""
            : " (auto-fixed: " + string.Join("; ", report.Fixes) + ")";

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (AskForFlagFile() is not { } path)
            return;

        // Import REPLACES the list — say so and ask before destroying work.
        if (_store.Flags.Count > 0 && !ConfirmDialog.Ask(this,
                $"Replace all {_store.Flags.Count} flag(s) in your list with the " +
                $"contents of {Path.GetFileName(path)}?",
                "Import flags",
                ConfirmDialog.Danger.Warning))
        {
            return;
        }

        var report = FlagsImporter.ParseWithReport(File.ReadAllText(path));
        if (report.Entries.Count == 0)
        {
            StatusLine.Text = "That file contained no readable flags.";
            return;
        }
        _store.Import(report.Entries);
        _store.Save();
        RebuildRows();
        StatusLine.Text = $"Imported {report.Entries.Count} flag(s) from " +
                          $"{Path.GetFileName(path)}.{Describe(report)}";
        ToastHost.Show(StatusLine.Text, ToastKind.Ok);
    }

    private void OnMerge(object sender, RoutedEventArgs e)
    {
        if (AskForFlagFile() is not { } path)
            return;

        var report = FlagsImporter.ParseWithReport(File.ReadAllText(path));
        if (report.Entries.Count == 0)
        {
            StatusLine.Text = "That file contained no readable flags.";
            return;
        }
        // Same names are added/updated, but a DIFFERENT value is a decision:
        // overwrite it, keep what the list already has, or cancel the merge.
        if (!MergePrompt.Confirm(this, _store, report.Entries,
                out bool overwrite, out var conflicts))
        {
            StatusLine.Text = "Merge cancelled — your flag list is unchanged.";
            return;
        }

        int changed = _store.Merge(report.Entries, overwrite);
        _store.Save();
        RebuildRows();
        StatusLine.Text = $"Merged {changed} change(s) from " +
                          $"{Path.GetFileName(path)}." +
                          MergePrompt.DescribeKept(overwrite, conflicts) +
                          Describe(report);
        ToastHost.Show(StatusLine.Text, ToastKind.Ok);
    }

    private void OnPaste(object sender, RoutedEventArgs e)
    {
        var dialog = new PasteFlagsDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Text))
            return;

        // Unchecked "Merge" means replace — confirm before destroying work.
        if (!dialog.Merge && _store.Flags.Count > 0 && !ConfirmDialog.Ask(this,
                $"Replace all {_store.Flags.Count} flag(s) in your list with the pasted flags?",
                "Paste flags",
                ConfirmDialog.Danger.Warning))
        {
            return;
        }

        var report = FlagsImporter.ParseWithReport(dialog.Text);
        if (report.Entries.Count == 0)
        {
            StatusLine.Text = "That didn't parse as a flag list.";
            return;
        }

        // Only the merge path can collide with names already in the list, so
        // only it needs the overwrite question.
        bool overwrite = true;
        IReadOnlyList<FlagEntry> conflicts = [];
        if (dialog.Merge && !MergePrompt.Confirm(this, _store, report.Entries,
                out overwrite, out conflicts))
        {
            StatusLine.Text = "Paste cancelled — your flag list is unchanged.";
            return;
        }

        int changed = dialog.Merge
            ? _store.Merge(report.Entries, overwrite)
            : _store.Import(report.Entries);
        _store.Save();
        RebuildRows();
        StatusLine.Text = (dialog.Merge
            ? $"Merged {changed} change(s) from pasted JSON."
                + MergePrompt.DescribeKept(overwrite, conflicts)
            : $"Imported {report.Entries.Count} flag(s) from pasted JSON.")
            + Describe(report);
        ToastHost.Show(StatusLine.Text, ToastKind.Ok);
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        if (_store.Flags.Count == 0)
        {
            StatusLine.Text = "Nothing to clear — the list is already empty.";
            return;
        }

        // Undoable in the UI sense only: Undo restores injected VALUES, it
        // cannot bring back deleted flags. So the warning stays blunt.
        if (!ConfirmDialog.Ask(this,
                $"Remove all {_store.Flags.Count} flag(s) from your list? This cannot be undone.",
                "Clear flags",
                ConfirmDialog.Danger.Destructive))
        {
            return;
        }

        _store.Clear();
        _store.Save();
        RebuildRows();
        StatusLine.Text = "Cleared.";
        ToastHost.Show("Flag list cleared.", ToastKind.Ok);
    }

    private void OnRemoveRow(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FlagRow row)
            return;

        // One row, and it is still listed: the X is a fast path, not a
        // confirmation prompt. Asking "are you sure?" per row would make bulk
        // tidying unbearable, and the flag is one click away in an import.
        if (!_store.Remove(row.Name))
            return;

        _store.Save();
        RebuildRows();
        StatusLine.Text = $"Removed {row.Name}.";
        App.Log.Info($"fastflags: removed {row.Name}");
        ToastHost.Show(StatusLine.Text, ToastKind.Ok);
    }

    /// <summary>
    /// Add this row's flag to the blacklist. The flag stays in the list and
    /// keeps its value — only injection skips it — so this is reversible from
    /// the Blacklist tab rather than a disguised delete.
    /// </summary>
    private void OnBlacklistRow(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FlagRow row)
            return;

        var blacklist = BlacklistStore.Shared;
        if (blacklist.Contains(row.Name))
        {
            StatusLine.Text = $"{row.Name} is already on the blacklist.";
            return;
        }

        if (!blacklist.Add(row.Name))
            return;

        bool saved = blacklist.Save();
        if (!saved)
            App.Log.Error("fastflags: blacklist.json could not be written");

        // Reflect the decision immediately; the status is transient, like every
        // other injection outcome.
        row.Entry.Status = FlagStatus.Skipped;
        row.Entry.Detail = BlacklistStore.SkipDetail;
        row.RefreshFromModel();
        ApplyFilter();

        StatusLine.Text = saved
            ? $"{row.Name} blacklisted — injection will skip it."
            : $"{row.Name} blacklisted for this session, but the blacklist file could not be written.";
        ToastHost.Show(StatusLine.Text, saved ? ToastKind.Ok : ToastKind.Warn);
        App.Log.Info($"fastflags: blacklisted {row.Name}");
    }

    /// <summary>
    /// Type one flag by hand. Merge, not add: typing a name that already
    /// exists is how you fix its value, and a second row with the same name
    /// would be two rows claiming one address.
    /// </summary>
    private void OnAddFlag(object sender, RoutedEventArgs e)
    {
        var dialog = new AddFlagDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true)
            return;

        var entry = new FlagEntry(dialog.FlagName, dialog.FlagValue);
        bool existed = _store.Flags.Any(f =>
            string.Equals(f.Name, entry.Name, StringComparison.OrdinalIgnoreCase));

        _store.Merge([entry]);
        _store.Save();
        RebuildRows();

        StatusLine.Text = existed
            ? $"{entry.Name} updated to {entry.Value} ({entry.Type})."
            : $"Added {entry.Name} = {entry.Value} ({entry.Type}).";
        App.Log.Info($"fastflags: {(existed ? "updated" : "added")} {entry.Name}");
        ToastHost.Show(StatusLine.Text, ToastKind.Ok);
    }

    /// <summary>
    /// Write the ticked flags into the install's ClientAppSettings.json.
    /// This is the launch-time path: no process, no offsets, no attach — just
    /// the file the client reads on startup.
    /// </summary>
    private void OnWriteLaunchFile(object sender, RoutedEventArgs e)
    {
        var targets = TargetFlags();
        if (targets.Count == 0)
        {
            StatusLine.Text = "No flags are ticked — tick the flags to write " +
                              "into the launch file.";
            return;
        }

        var scanner = new BootstrapperScanner();
        var install = scanner.Resolve(App.Settings.LaunchSource,
            App.Settings.CustomRobloxPath);
        if (install is null)
        {
            StatusLine.Text = "No Roblox installation found — pick one in Settings.";
            return;
        }

        if (!ClientAppSettings.Write(install, targets, out string message))
        {
            StatusLine.Text = message;
            App.Log.Warn($"fastflags: {message}");
            return;
        }

        StatusLine.Text = message + " — the client reads it on its next start.";
        App.Log.Ok($"fastflags: {message}");
        ToastHost.Show(message, ToastKind.Ok);
    }

    /// <summary>
    /// Page-level keys: Ctrl+F jumps to the filter, Delete removes the
    /// selected rows. Delete is ignored while a text box has focus, because
    /// there it is a character edit and stealing it would make the value
    /// column unusable.
    /// </summary>
    private void OnPageKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Delete || Keyboard.FocusedElement is TextBox)
            return;

        var rows = FlagGrid.SelectedItems.OfType<FlagRow>().ToList();
        if (rows.Count == 0)
            return;

        foreach (var row in rows)
            _store.Remove(row.Name);

        _store.Save();
        RebuildRows();
        StatusLine.Text = rows.Count == 1
            ? $"Removed {rows[0].Name}."
            : $"Removed {rows.Count} flags.";
        App.Log.Info($"fastflags: removed {rows.Count} row(s) with Delete");
        e.Handled = true;
    }

    // -------------------------------------------------------------- copy

    /// <summary>
    /// "Copy flags" — the export pipeline without the file. Copies the SHOWN
    /// flags (the filter box is the picker: search "fps", copy just those) in
    /// the same array JSON that Import/Merge/Paste read, so what lands on the
    /// clipboard pastes straight back into Zox or any other tool.
    /// </summary>
    private void OnCopyFlags(object sender, RoutedEventArgs e)
    {
        // Rows, not the store: same order and filtering as the table, so what
        // the user sees is exactly what gets copied. Duplicates collapse via
        // GroupBy — a name appearing twice would paste back as one entry.
        var entries = _visible
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First().Entry)
            .ToList();

        if (entries.Count == 0)
        {
            StatusLine.Text = _store.Flags.Count == 0
                ? "Nothing to copy — the list is empty."
                : "No flags match the filter — nothing to copy.";
            return;
        }

        SetClipboard(FlagExporter.ToJson(entries));
        StatusLine.Text = $"Copied {entries.Count} flag(s) as JSON" +
                          (_visible.Count == _all.Count ? "." : " (shown only).");
        App.Log.Info($"fastflags: copied {entries.Count} flag(s) to clipboard");
        ToastHost.Show(StatusLine.Text, ToastKind.Ok);
    }

    /// <summary>Per-row copy: one flag's {name, value, type} as JSON.</summary>
    private void OnCopyRow(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FlagRow row)
            return;

        var one = new FlagEntry
        {
            Name = row.Name,
            Value = row.Value,
            // Name first: copying an FFlag whose value is "1" must produce a
            // bool, not an int that another tool then writes four bytes for.
            Type = FlagTypes.InferTypeForName(row.Name, row.Value),
        };

        SetClipboard(FlagExporter.ToJson(new[] { one }));
        StatusLine.Text = $"Copied {row.Name} = {row.Value}.";
    }

    /// <summary>
    /// Clipboard writes throw COMException when the clipboard is busy (another
    /// process has it open); retry briefly instead of surfacing that to the
    /// user as a failure they can do nothing about.
    /// </summary>
    private static void SetClipboard(string text)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return;
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 4)
            {
                Thread.Sleep(60);
            }
        }
    }

    // ------------------------------------------------------- quick inject

    /// <summary>
    /// Double-click a row — or press Enter in its value box — and THAT flag
    /// injects on its own, without tick-selecting anything. The gesture is the
    /// point, so it must reach the engine even when the row is unticked.
    /// Ticks keep governing the Inject button; the gesture overrides them for
    /// exactly one flag.
    /// </summary>
    private async void OnQuickInject(FlagRow row)
    {
        if (_busy || row is null)
            return;

        // The blacklist outranks the shortcut too. Without this the engine
        // would skip the write and the status line would blame Roblox or the
        // offset table for something the user chose deliberately.
        if (BlacklistStore.Shared.Contains(row.Name))
        {
            row.Entry.Status = FlagStatus.Skipped;
            row.Entry.Detail = BlacklistStore.SkipDetail;
            row.RefreshFromModel();
            ApplyFilter();
            StatusLine.Text =
                $"{row.Name} is blacklisted — remove it on the Blacklist tab to inject it.";
            return;
        }

        // Commit an edit that is still sitting in the value box: UpdateSource-
        // Trigger=PropertyChanged already flushes on every keystroke, so the
        // model is current — this is belt and braces for the IME path.
        row.Entry.SetValue(row.Value);
        _valueBeforeEdit = null;

        // Persist it too. Enter injects without the box losing focus, so the
        // LostFocus save would never run and the typed value would vanish on
        // the next reload (or be discarded by the shell's Save).
        if (!_store.Save())
            App.Log.Error("fastflags: flags.json could not be written after a value edit");

        var one = new List<FlagEntry> { row.Entry };

        bool wrote = false;
        string summary = await RunBusy($"Injecting {row.Name}…", async progress =>
        {
            var result = await InjectionHost.InjectAsync(one, progress);

            if (result.Completed == 0)
            {
                if (InjectionHost.IsRunning)
                {
                    await Task.Delay(800);
                    result = await InjectionHost.InjectAsync(one, progress);
                }
                else if (!InjectionHost.IsAttached)
                {
                    await Task.Delay(900);
                    result = await InjectionHost.InjectAsync(one, progress);
                }
            }

            wrote = result.Completed > 0;
            return result.Completed > 0
                ? $"{row.Name} → {FlagStatusText.Label(row.Entry.Status)}"
                : $"{row.Name} did not write — Roblox may not be running, or the offset table is empty (Update Offsets).";
        });

        ToastHost.Show(summary, wrote ? ToastKind.Ok : ToastKind.Error);
    }

    /// <summary>Double-click on a row enters edit mode for that flag's value.</summary>
    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FlagGrid.SelectedItem is FlagRow row)
        {
            // Put the row into edit mode - the Value column's CellEditingTemplate
            // will be displayed, and the PreviewKeyDown handler will inject on Enter.
            FlagGrid.CurrentItem = row;
            FlagGrid.CurrentCell = new DataGridCellInfo(row, FlagGrid.Columns[2]); // Value column index 2

            // Begin edit mode on the current cell
            FlagGrid.BeginEdit();
        }
    }

    /// <summary>
    /// Enter in the value box injects that row's flag. PreviewKeyDown rather
    /// than KeyDown because a TextBox consumes plain Enter before bubbling —
    /// the preview tunnel gives the page the first look. Escape puts the value
    /// back and leaves edit mode.
    /// </summary>
    private void OnValueGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FlagRow row })
        {
            _valueBeforeEdit = row.Value;
            _statusBeforeEdit = row.Entry.Status;
            _detailBeforeEdit = row.Entry.Detail;
        }
    }

    /// <summary>
    /// Leaving a value box writes the list. The value itself has already been
    /// written into the model on every keystroke; without this the disk copy
    /// stayed on the old value, and the shell's Save used to re-read that copy
    /// and throw the edit away.
    /// </summary>
    private void OnValueCommitted(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FlagRow })
            return;

        _valueBeforeEdit = null;
        if (!_store.Save())
            App.Log.Error("fastflags: flags.json could not be written after a value edit");
    }

    /// <summary>
    /// Checkbox toggle commits the value to disk. The TwoWay binding updated
    /// the model, but the store needs to save it persistently.
    /// </summary>
    private void OnBoolValueChanged(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FlagRow })
            _ = _store.Save();
    }

    private void OnValueKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (sender is FrameworkElement { DataContext: FlagRow row })
            {
                e.Handled = true;
                OnQuickInject(row);
            }
        }
        else if (e.Key == Key.Escape)
        {
            // Cancel really cancels: the binding already wrote the typed text
            // into the model, so restore the value that was there on focus.
            if (sender is TextBox textBox)
            {
                e.Handled = true;

                if (textBox.DataContext is FlagRow row && _valueBeforeEdit is { } original)
                {
                    if (row.Value != original)
                    {
                        row.Entry.SetValue(original);
                        // SetValue marked it Pending; a cancelled edit never
                        // changed anything, so put the real status back too.
                        row.Entry.Status = _statusBeforeEdit;
                        row.Entry.Detail = _detailBeforeEdit;
                        row.RefreshFromModel();
                    }

                    _valueBeforeEdit = null;
                }

                FlagGrid.CancelEdit(DataGridEditingUnit.Cell);
            }
        }
    }

    // ------------------------------------------------------------- export

    /// <summary>
    /// "Export…" asks which part of the list to write — full list, passed only,
    /// or failed only — and which shape to write it in: Zox's typed JSON, or
    /// the name → value object most trackers use. One toolbar button instead of
    /// one per choice; each scope option shows its own live count so the
    /// decision is made on numbers rather than on guesses about what "working"
    /// covers.
    /// </summary>
    private void OnExportAsk(object sender, RoutedEventArgs e)
    {
        if (_all.Count == 0)
        {
            StatusLine.Text = "Nothing to export — the list is empty.";
            return;
        }

        var entries = _all.Select(r => r.Entry).ToList();
        var ask = new ExportFlagsDialog { Owner = Window.GetWindow(this) };
        ask.SetCounts(
            full: entries.Count,
            working: FlagExporter.Count(entries, FlagExportKind.Working),
            notInjected: FlagExporter.Count(entries, FlagExportKind.NotInjected));

        if (ask.ShowDialog() != true)
            return;

        Export(ask.Kind, ask.Format);
    }

    /// <summary>
    /// Write one part of the list to a JSON file the user chooses.
    ///
    /// The split is decided by <see cref="FlagEntry.Status"/>, which only an
    /// injection run populates. The empty halves are caught before the file
    /// dialog — with an empty "working" message rather than a silent empty
    /// file — but Full always has the whole list behind it.
    /// </summary>
    private void Export(FlagExportKind kind, FlagExportFormat format)
    {
        var entries = FlagExporter.Select(_all.Select(r => r.Entry), kind);

        if (entries.Count == 0)
        {
            StatusLine.Text = kind == FlagExportKind.Working
                ? "Nothing is confirmed working yet — inject first, then export the results."
                : "Nothing to export — every flag is confirmed working.";
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = $"Export {FlagExporter.Label(kind)} flags as " +
                    FlagExporter.FormatLabel(format),
            FileName = FlagExporter.SuggestFileName(kind, format),
            Filter = FlagExporter.FileDialogFilter,
            AddExtension = true,
            OverwritePrompt = true,
            DefaultExt = ".json",
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            File.WriteAllText(dialog.FileName,
                FlagExporter.ToJson(entries, format));
        }
        catch (Exception ex)
        {
            StatusLine.Text = $"Could not write that file: {ex.Message}";
            App.Log.Error($"fastflags: export failed — {ex.Message}");
            return;
        }

        StatusLine.Text =
            $"Exported {entries.Count} {FlagExporter.Label(kind)} flag(s) as " +
            $"{FlagExporter.FormatLabel(format)} to {Path.GetFileName(dialog.FileName)}.";
        App.Log.Info($"fastflags: exported {entries.Count} " +
            $"{FlagExporter.Label(kind)} flag(s) as {FlagExporter.FormatLabel(format)}");
        ToastHost.Show(StatusLine.Text, ToastKind.Ok);
    }

    // ------------------------------------------------------------ actions

    /// <summary>
    /// Read-only preview / dry run. Shows the diff report and only starts an
    /// injection if the user presses "Inject selected" inside the dialog.
    /// </summary>
    private async void OnPreview(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var targets = TargetFlags();
        if (targets.Count == 0)
        {
            StatusLine.Text = "No flags are ticked - tick the flags to preview.";
            return;
        }

        var report = await PreviewTargetsAsync(targets);
        if (report is null)
            return;

        var dialog = new PreviewDialog { Owner = Window.GetWindow(this) };
        dialog.SetReport(report);
        if (dialog.ShowDialog() == true)
            await InjectTargetsAsync(targets);
    }

    private async void OnInject(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var targets = TargetFlags();
        if (targets.Count == 0)
        {
            StatusLine.Text = "No flags are ticked - tick the flags to inject, " +
                              "or use the header toggle to tick them all.";
            return;
        }

        if (App.Settings.PreviewBeforeInject)
        {
            var report = await PreviewTargetsAsync(targets);
            if (report is null)
                return;

            var dialog = new PreviewDialog { Owner = Window.GetWindow(this) };
            dialog.SetReport(report);
            if (dialog.ShowDialog() != true)
            {
                StatusLine.Text = "Injection cancelled from preview - nothing was written.";
                return;
            }
        }

        await InjectTargetsAsync(targets);
    }

    private async Task<InjectionDiffReport?> PreviewTargetsAsync(List<FlagEntry> targets)
    {
        try
        {
            var report = await InjectionHost.DiffAsync(targets);
            StatusLine.Text = report.Summary;
            return report;
        }
        catch (Exception ex)
        {
            StatusLine.Text = $"Preview failed: {ex.Message}";
            App.Log.Error($"fastflags: preview failed - {ex.Message}");
            return null;
        }
    }

    private async Task InjectTargetsAsync(List<FlagEntry> targets)
    {
        bool wrote = false;
        string summary = await RunBusy("Injecting.", async progress =>
        {
            var result = await InjectionHost.InjectAsync(targets, progress);

            // The reason travels with the count. "328 attempted · 0 OK" on its
            // own was four different failures wearing the same sentence; the
            // table/client versions are what turn it into a next step.
            string reason = InjectionOutcome.Describe(targets, result.Completed,
                InjectionHost.Offsets.TableClientVersion,
                InjectionHost.ClientVersion);

            // If nothing ran at all, give Roblox one more chance to appear.
            if (result.Completed == 0 && InjectionHost.IsRunning)
            {
                await Task.Delay(800);
                result = await InjectionHost.InjectAsync(targets, progress);
                reason = InjectionOutcome.Describe(targets, result.Completed,
                    InjectionHost.Offsets.TableClientVersion,
                    InjectionHost.ClientVersion);
            }
            else if (result.Completed == 0 && !InjectionHost.IsAttached)
            {
                // The client is not even visible to the engine yet — the most
                // common fast-path signal for "just launched". Retry once under
                // the gate rather than asking the user to click again.
                await Task.Delay(900);
                result = await InjectionHost.InjectAsync(targets, progress);
                if (result.Completed == 0)
                {
                    // Still nothing — engine-level attach failed, not just a timing
                    // miss, so the message stays the honest one and we do not loop.
                    reason = InjectionOutcome.Describe(targets, result.Completed,
                        InjectionHost.Offsets.TableClientVersion,
                        InjectionHost.ClientVersion);
                }
                else
                {
                    reason = InjectionOutcome.Describe(targets, result.Completed,
                        InjectionHost.Offsets.TableClientVersion,
                        InjectionHost.ClientVersion);
                }
            }

            wrote = result.Completed > 0;
            return reason;
        });

        ToastHost.Show(summary, wrote ? ToastKind.Ok : ToastKind.Error);
    }

    private async void OnUndo(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        if (!_injector.HasUndo)
        {
            StatusLine.Text = "Nothing to undo.";
            return;
        }

        int restored = 0;
        string summary = await RunBusy("Restoring…", async progress =>
        {
            int n = await InjectionHost.UndoAsync(progress);
            restored = n;
            foreach (var row in _all)
                row.Entry.Status = FlagStatus.Pending;
            return $"restored {n} value(s)";
        });

        ToastHost.Show(summary, restored > 0 ? ToastKind.Ok : ToastKind.Info);
    }

    private async void OnVerify(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var targets = TargetFlags();
        if (targets.Count == 0)
        {
            StatusLine.Text = "No flags are ticked — nothing to verify.";
            return;
        }

        bool matched = false;
        string summary = await RunBusy("Verifying…", _ =>
        {
            int changed = _injector.VerifyAll(targets, App.Settings.BoolSize);
            matched = changed == 0;
            return Task.FromResult(changed == 0
                ? "everything still matches"
                : $"{changed} flag(s) changed — see the Status column");
        });

        ToastHost.Show(summary, matched ? ToastKind.Ok : ToastKind.Warn);
    }

    private async void OnUpdateOffsets(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var targets = TargetFlags();

        bool updated = false;
        string summary = await RunBusy("Updating offsets…", async progress =>
        {
            var (ok, message) = await InjectionHost.Offsets.FetchAsync(force: true,
                urls: InjectionHost.ChosenOffsetUrls,
                clientVersion: App.Settings.PreferClientVersion
                    ? InjectionHost.ClientVersion
                    : null,
                ct: default);

            if (!ok)
            {
                // The fetch failed but the table survived — wiping statuses
                // here used to turn every OK flag into a lie.
                return $"fetch failed ({message}) — keeping the current table";
            }

            // Remember the winner's build so a restart knows what the table
            // is for; the Settings page's freshness line shows it.
            App.Settings.OffsetTableClientVersion =
                InjectionHost.Offsets.TableClientVersion;
            new SettingsStore().Save(App.Settings);

            // Only re-attempt flags whose outcome is now stale information.
            foreach (var row in _all)
            {
                if (row.Entry.Status is FlagStatus.NoOffset
                    or FlagStatus.Unsafe or FlagStatus.Reverted)
                    row.Entry.Status = FlagStatus.Pending;
            }
            updated = true;
            return $"{message} · {targets.Count} flag(s) queued for re-inject";
        });

        ToastHost.Show(summary, updated ? ToastKind.Ok : ToastKind.Warn);
    }

    /// <summary>Shared busy/progress wrapper so the four actions stay small.</summary>
    private async Task<string> RunBusy(string label, Func<Progress<InjectionProgress>, Task<string>> work)
    {
        _busy = true;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 0;
        ProgressText.Visibility = Visibility.Visible;
        ProgressText.Text = label;
        StatusLine.Text = label;

        var progress = new Progress<InjectionProgress>(p =>
        {
            Progress.Value = p.Fraction;
            ProgressText.Text = $"{label} {p.Completed}/{p.Total} · {p.Name} → {FlagStatusText.Label(p.Status)}";
        });

        string summary;
        try
        {
            summary = await work(progress);
        }
        catch (Exception ex)
        {
            summary = $"failed: {ex.Message}";
            App.Log.Error($"fastflags: {ex.Message}");
        }

        await Dispatcher.InvokeAsync(() =>
        {
            foreach (var row in _all)
                row.RefreshFromModel();

            // statuses changed, so the table's own summary has to be re-derived
            ApplyFilter();

            Progress.Visibility = Visibility.Collapsed;
            ProgressText.Visibility = Visibility.Collapsed;
            StatusLine.Text = summary;
        });

        _busy = false;
        return summary;
    }
}