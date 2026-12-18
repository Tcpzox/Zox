using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Zox.Core.Flags;
using Zox.Core.Injection;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Listfix: split the current list into parts, inject one part at a time, and
/// mark what the game did. This is the bisect tool for "one of my flags is
/// crashing Roblox".
///
/// Nothing here edits the flag list. A part is injected straight through
/// <see cref="InjectionHost"/> — the same engine and the same gate as the Flag
/// Manager — so only that part is written, and the Flag Manager's statuses are
/// the real per-flag outcome because the entries are shared references.
///
/// Verdicts live in <see cref="ListFixStore"/>, keyed by flag name. That is
/// what makes them survive a re-split: the user can start at 10 per part, mark
/// two parts crashed, drop to 5 and the marks still point at the same flags.
///
/// Blacklisted flags are excluded from the split entirely: the engine would
/// never write them, so a crash cannot be their fault, and including them would
/// waste a slot in every part.
/// </summary>
public partial class ListFixPage : UserControl
{
    private readonly FlagStore _store = FlagStore.Shared;
    private readonly ListFixStore _marks = ListFixStore.Shared;
    private readonly ObservableCollection<FlagRow> _partRows = [];

    private List<List<FlagEntry>> _parts = [];
    private List<FlagEntry> _candidates = [];
    private int _index;
    private bool _busy;
    private bool _syncingCombo;
    private bool _loadingToggle;

    public ListFixPage()
    {
        InitializeComponent();

        PartGrid.ItemsSource = _partRows;

        // Same "you have finished typing" signal the Settings number boxes use.
        PerPartBox.LostFocus += (_, _) => CommitPartSize();
        PerPartBox.PreviewKeyDown += OnPerPartKeyDown;

        TestModeToggle.Checked += OnTestModeChanged;
        TestModeToggle.Unchecked += OnTestModeChanged;

        Loaded += OnLoaded;
    }

    /// <summary>The part size currently in the box, clamped to something usable.</summary>
    private int PartSize
    {
        get
        {
            double? raw = PerPartBox.Value;
            if (raw is null || double.IsNaN(raw.Value) || raw.Value < ListFix.MinFlagsPerPart)
                return ListFix.DefaultFlagsPerPart;
            return (int)Math.Clamp(raw.Value,
                ListFix.MinFlagsPerPart, 9999);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        double? configured = PerPartBox.Value;
        if (configured is null || double.IsNaN(configured.Value))
            PerPartBox.Value = ListFix.DefaultFlagsPerPart;

        _loadingToggle = true;
        TestModeToggle.IsChecked = App.Settings.ListFixTestMode;
        _loadingToggle = false;

        RebuildParts();
        string attach = InjectionHost.AttachAndDescribe();
        StatusLine.Text = App.Settings.ListFixTestMode
            ? attach + " · Test mode is on — automatic injection and mini mode are paused."
            : attach;
    }

    /// <summary>
    /// Test mode is one switch over every automatic path: auto-inject on a
    /// Roblox restart, the post-launch inject, the launch flag file (flag proxy),
    /// and the auto mini/close hand-off. While on, a part can be tested by hand
    /// after a crash without the whole list being written again.
    /// </summary>
    private void OnTestModeChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingToggle || !IsLoaded)
            return;

        bool on = TestModeToggle.IsChecked == true;
        if (App.Settings.ListFixTestMode == on)
            return;

        App.Settings.ListFixTestMode = on;
        bool saved = new SettingsStore().Save(App.Settings);
        App.RaiseSettingsChanged(App.Settings);
        App.Log.Info(on
            ? "listfix: test mode on — auto-inject, post-launch inject, launch flag file and auto mini paused"
            : "listfix: test mode off — automatic behaviour restored");

        StatusLine.Text = on
            ? "Test mode on — auto-inject, post-launch inject, the launch flag file and auto mini are paused. Inject parts by hand."
            : saved
                ? "Test mode off — automatic behaviour restored."
                : "Test mode off for this session, but settings.json could not be written.";
    }

    private void OnPerPartKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        CommitPartSize();
    }

    private void CommitPartSize()
    {
        if (_busy || !IsLoaded)
            return;

        int size = PartSize;
        if (PerPartBox.Value != size)
            PerPartBox.Value = size;

        RebuildParts();
        StatusLine.Text = _parts.Count == 0
            ? "Nothing to split."
            : $"{_candidates.Count} flag(s) split into {_parts.Count} part(s) of up to {size}.";
    }

    // ---------------------------------------------------------------- split

    private void RebuildParts()
    {
        _candidates = _store.Flags
            .Where(f => !BlacklistStore.Shared.Contains(f.Name))
            .ToList();
        int excluded = _store.Flags.Count - _candidates.Count;

        _parts = ListFix.Split(_candidates, PartSize);
        _index = _parts.Count == 0
            ? 0
            : Math.Clamp(_index, 0, _parts.Count - 1);

        EmptyHeading.Text = _store.Flags.Count == 0
            ? "No flags yet"
            : "Nothing to inject";
        EmptyMessage.Text = _store.Flags.Count == 0
            ? "Import a flag list in the Flag Manager, then come back here."
            : "Every flag is blacklisted — remove one on the Blacklist tab to include it here.";

        SplitSummary.Text = _parts.Count == 0
            ? "No parts."
            : $"{Count(_candidates.Count, "flag")} → " +
              $"{Count(_parts.Count, "part")} of up to {PartSize}.";
        SplitHint.Text = excluded == 0
            ? "Blacklisted flags are left out — they are never injected."
            : $"{Count(excluded, "blacklisted flag")} left out — " +
              "they are never injected.";

        UpdateMarkSummary();
        ShowPart();
    }

    private void UpdateMarkSummary() =>
        MarkSummary.Text = _marks.PassedCount == 0 && _marks.CrashedCount == 0
            ? "No marks yet."
            : $"{_marks.PassedCount} marked passed · {_marks.CrashedCount} marked crashed";

    private static string Count(int count, string noun) =>
        $"{count} {noun}{(count == 1 ? "" : "s")}";

    /// <summary>Redraw the current part, its verdict and the jump list.</summary>
    private void ShowPart()
    {
        PerPartBox.IsEnabled = !_busy;
        SyncCombo();
        _partRows.Clear();

        if (_parts.Count == 0)
        {
            PartLabel.Text = "No parts";
            RangeText.Text = "";
            VerdictText.Text = "";
            PartGrid.Visibility = Visibility.Hidden;
            EmptyState.Visibility = Visibility.Visible;

            PrevButton.IsEnabled = false;
            NextButton.IsEnabled = false;
            PartCombo.IsEnabled = false;
            InjectButton.IsEnabled = false;
            MarkPassedButton.IsEnabled = false;
            MarkCrashedButton.IsEnabled = false;
            ClearMarkButton.IsEnabled = false;
            return;
        }

        var part = _parts[_index];
        foreach (var entry in part)
            _partRows.Add(new FlagRow(entry));

        var (first, last) = ListFix.Range(_index, _candidates.Count, PartSize);
        PartLabel.Text = $"Part {_index + 1} of {_parts.Count}";
        RangeText.Text = $"flags {first}–{last} of {_candidates.Count}";

        var verdict = _marks.VerdictOf(part.Select(f => f.Name));
        ApplyVerdict(verdict);

        PartGrid.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;

        PrevButton.IsEnabled = !_busy && _index > 0;
        NextButton.IsEnabled = !_busy && _index < _parts.Count - 1;
        PartCombo.IsEnabled = !_busy && _parts.Count > 1;
        InjectButton.IsEnabled = !_busy;
        MarkPassedButton.IsEnabled = !_busy;
        MarkCrashedButton.IsEnabled = !_busy;
        ClearMarkButton.IsEnabled = !_busy;
    }

    /// <summary>Rebuild the jump list, with each part's current verdict in its label.</summary>
    private void SyncCombo()
    {
        _syncingCombo = true;
        try
        {
            var labels = new List<string>(_parts.Count);
            for (int i = 0; i < _parts.Count; i++)
            {
                var verdict = _marks.VerdictOf(_parts[i].Select(f => f.Name));
                labels.Add($"Part {i + 1} · {_parts[i].Count} flag(s) · " +
                           ListFixStore.Label(verdict));
            }

            PartCombo.ItemsSource = labels;
            PartCombo.SelectedIndex = _parts.Count == 0 ? -1 : _index;
        }
        finally
        {
            _syncingCombo = false;
        }
    }

    private void ApplyVerdict(PartVerdict verdict)
    {
        string key = verdict switch
        {
            PartVerdict.Passed => "StatusSuccessBrush",
            PartVerdict.Crashed => "StatusErrorBrush",
            PartVerdict.PartlyPassed => "StatusWarningBrush",
            _ => "TextTertiary",
        };

        VerdictText.Foreground = TryFindResource(key) as Brush ?? Brushes.Gray;
        // The dot only appears once there is a verdict: an "untested" part is
        // not a state worth drawing a status dot for.
        VerdictText.Text = verdict == PartVerdict.Untested
            ? "untested"
            : "●  " + ListFixStore.Label(verdict);
    }

    // ----------------------------------------------------------- paging

    private void OnPrev(object sender, RoutedEventArgs e) => Move(-1);

    private void OnNext(object sender, RoutedEventArgs e) => Move(+1);

    private void Move(int delta)
    {
        if (_busy)
            return;

        int next = _index + delta;
        if (next < 0 || next >= _parts.Count)
            return;

        _index = next;
        ShowPart();
    }

    private void OnPartSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCombo || _busy)
            return;

        int selected = PartCombo.SelectedIndex;
        if (selected < 0 || selected >= _parts.Count || selected == _index)
            return;

        _index = selected;
        ShowPart();
    }

    // ------------------------------------------------------------ marks

    private void OnMarkPassed(object sender, RoutedEventArgs e) =>
        MarkPart(PartVerdict.Passed);

    private void OnMarkCrashed(object sender, RoutedEventArgs e) =>
        MarkPart(PartVerdict.Crashed);

    private void OnClearMark(object sender, RoutedEventArgs e)
    {
        if (_busy || _parts.Count == 0)
            return;

        _marks.Clear(_parts[_index].Select(f => f.Name));
        bool saved = _marks.Save();
        if (!saved)
            App.Log.Error("listfix: listfix.json could not be written");

        UpdateMarkSummary();
        ShowPart();

        StatusLine.Text = saved
            ? $"Cleared the mark on part {_index + 1}."
            : "Cleared for this session, but listfix.json could not be written.";
        ToastHost.Show(StatusLine.Text, saved ? ToastKind.Ok : ToastKind.Warn);
    }

    private void MarkPart(PartVerdict verdict)
    {
        if (_busy || _parts.Count == 0)
            return;

        var names = _parts[_index].Select(f => f.Name).ToList();
        if (verdict == PartVerdict.Passed)
            _marks.MarkPassed(names);
        else
            _marks.MarkCrashed(names);

        bool saved = _marks.Save();
        if (!saved)
            App.Log.Error("listfix: listfix.json could not be written");

        UpdateMarkSummary();
        ShowPart();

        string label = ListFixStore.Label(verdict);
        StatusLine.Text = saved
            ? $"Part {_index + 1} marked {label} ({names.Count} flag(s))."
            : $"Part {_index + 1} marked {label} for this session, but listfix.json could not be written.";
        App.Log.Info($"listfix: part {_index + 1} marked {label} " +
                     $"({names.Count} flag(s))");
        ToastHost.Show(StatusLine.Text, saved ? ToastKind.Ok : ToastKind.Warn);
    }

    // ---------------------------------------------------------- injection

    private async void OnInjectPart(object sender, RoutedEventArgs e)
    {
        if (_busy || _parts.Count == 0)
            return;

        var part = _parts[_index];

        // The engine only attempts flags whose status is Pending. A bisect is
        // the one place where re-writing an already-confirmed part is the point,
        // so queue this part again rather than letting it be skipped.
        foreach (var flag in part)
        {
            flag.Status = FlagStatus.Pending;
            flag.Detail = null;
        }

        SetBusy(true, $"Injecting part {_index + 1}…");

        int wrote = 0;
        int failed = 0;
        string summary;

        try
        {
            var progress = new Progress<InjectionProgress>(p =>
            {
                Progress.Value = p.Fraction;
                ProgressText.Text = $"Part {_index + 1}: {p.Completed}/{p.Total} · " +
                                    $"{p.Name} → {FlagStatusText.Label(p.Status)}";
            });

            var result = await InjectionHost.InjectAsync(part, progress);

            // A just-launched client can still be invisible to the process
            // table for a moment; one retry is cheaper than a second click.
            if (result.Completed == 0 && InjectionHost.IsRunning)
            {
                await Task.Delay(800);
                result = await InjectionHost.InjectAsync(part, progress);
            }
            else if (result.Completed == 0 && !InjectionHost.IsAttached)
            {
                await Task.Delay(900);
                result = await InjectionHost.InjectAsync(part, progress);
            }

            int ok = part.Count(f => f.Status == FlagStatus.Ok);
            failed = part.Count(f => f.Status
                is FlagStatus.Rejected or FlagStatus.Reverted
                or FlagStatus.Unsafe or FlagStatus.NoOffset);
            wrote = ok;

            summary = result.Completed == 0
                ? "Nothing was written — Roblox may not be running, or the " +
                  "offset table is empty (Update Offsets)."
                : $"Part {_index + 1}: {ok} of {part.Count} flag(s) confirmed" +
                  (failed > 0 ? $", {failed} failed." : ".");
        }
        catch (Exception ex)
        {
            summary = $"Injection failed: {ex.Message}";
            App.Log.Error($"listfix: {ex.Message}");
        }

        SetBusy(false, summary);
        ShowPart();

        // Say the outcome even when nothing was written. Leaving the
        // "Injecting part…" label up after a failure was worse than no status.
        StatusLine.Text = wrote > 0
            ? summary + " Mark this part once you know whether the game stayed up."
            : summary;

        ToastHost.Show(summary,
            wrote == 0 ? ToastKind.Error
            : failed > 0 ? ToastKind.Warn
            : ToastKind.Ok);
    }

    private void SetBusy(bool busy, string label)
    {
        _busy = busy;

        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ProgressText.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Progress.Value = 0;

        if (!busy)
            return;

        ProgressText.Text = label;
        StatusLine.Text = label;

        InjectButton.IsEnabled = false;
        PrevButton.IsEnabled = false;
        NextButton.IsEnabled = false;
        PartCombo.IsEnabled = false;
        MarkPassedButton.IsEnabled = false;
        MarkCrashedButton.IsEnabled = false;
        ClearMarkButton.IsEnabled = false;
        PerPartBox.IsEnabled = false;
    }
}
