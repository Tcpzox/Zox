using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;                 // WPF projects don't get this implicitly
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Zox.App.Windows;
using Zox.Core.Flags;
using Zox.Core.Injection;
using Zox.Core.Offsets;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// The injector UI. Everything that touches a process runs on a background
/// thread; progress is marshalled back to the dispatcher.
/// </summary>
public partial class FastFlagsPage : UserControl
{
    private readonly FlagStore _store = new();
    private readonly ObservableCollection<FlagRow> _visible = [];
    private readonly List<FlagRow> _all = [];
    // The engine is process-wide, not per-page: see InjectionHost. This page
    // used to own one and dispose it on Unloaded, which killed injection for
    // every visit after the first.
    private readonly InjectionService _injector;

    private bool _busy;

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
        UpdateSummary();
        StatusLine.Text = InjectionHost.AttachAndDescribe();
    }

    private void RebuildRows()
    {
        _all.Clear();
        foreach (var entry in _store.Flags)
            _all.Add(new FlagRow(entry));

        ApplyFilter();
    }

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
    }

    private void UpdateSummary()
    {
        int ok = _all.Count(r => r.Entry.Status == FlagStatus.Ok);
        Summary.Text = _all.Count == 0
            ? "No flags loaded — use Import, Merge or Paste."
            : $"{_all.Count} flags · {_visible.Count} shown · {ok} OK";
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        // No Watermark on WPF-UI 3.0.5's TextBox, so the placeholder is a
        // sibling TextBlock and has to be hidden by hand.
        SearchHint.Visibility = SearchBox.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        ApplyFilter();
    }

    // ------------------------------------------------------------ selection

    /// <summary>
    /// Rows to inject: the checked ones, or ALL of them when nothing is
    /// checked. Ported from the v3.1 behaviour, which people rely on.
    /// </summary>
    private List<FlagEntry> TargetFlags()
    {
        var checkedRows = _all.Where(r => r.Selected).ToList();
        return (checkedRows.Count > 0 ? checkedRows : _all)
            .Select(r => r.Entry)
            .ToList();
    }

    private void OnSelectAll(object sender, RoutedEventArgs e) => SetAll(true);
    private void OnSelectNone(object sender, RoutedEventArgs e) => SetAll(false);

    private void OnSelectInvert(object sender, RoutedEventArgs e)
    {
        foreach (var row in _all)
            row.Selected = !row.Selected;
    }

    private void SetAll(bool value)
    {
        foreach (var row in _all)
            row.Selected = value;
    }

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

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (AskForFlagFile() is not { } path)
            return;
        var flags = FlagsImporter.Parse(File.ReadAllText(path));
        if (flags.Count == 0)
        {
            StatusLine.Text = "That file contained no readable flags.";
            return;
        }
        _store.Import(flags);
        _store.Save();
        RebuildRows();
        StatusLine.Text = $"Imported {flags.Count} flag(s) from {Path.GetFileName(path)}.";
    }

    private void OnMerge(object sender, RoutedEventArgs e)
    {
        if (AskForFlagFile() is not { } path)
            return;
        var flags = FlagsImporter.Parse(File.ReadAllText(path));
        if (flags.Count == 0)
        {
            StatusLine.Text = "That file contained no readable flags.";
            return;
        }
        int changed = _store.Merge(flags);
        _store.Save();
        RebuildRows();
        StatusLine.Text = $"Merged {changed} change(s) from {Path.GetFileName(path)}.";
    }

    private void OnPaste(object sender, RoutedEventArgs e)
    {
        var dialog = new PasteFlagsDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Text))
            return;

        var flags = FlagsImporter.Parse(dialog.Text);
        if (flags.Count == 0)
        {
            StatusLine.Text = "That didn't parse as a flag list.";
            return;
        }

        int changed = dialog.Merge ? _store.Merge(flags) : _store.Import(flags);
        if (!dialog.Merge) changed = flags.Count;
        _store.Save();
        RebuildRows();
        StatusLine.Text = dialog.Merge
            ? $"Merged {changed} change(s) from pasted JSON."
            : $"Imported {flags.Count} flag(s) from pasted JSON.";
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        _store.Clear();
        _store.Save();
        RebuildRows();
        StatusLine.Text = "Cleared.";
    }

    // ------------------------------------------------------------ actions

    private async void OnInject(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var targets = TargetFlags();
        if (targets.Count == 0)
        {
            StatusLine.Text = "Nothing to inject — no flags loaded.";
            return;
        }

        await RunBusy("Injecting…", async progress =>
        {
            var result = await InjectionHost.InjectAsync(targets, progress);
            return $"{result.Completed} attempted · " +
                   $"{targets.Count(t => t.Status == FlagStatus.Ok)} OK";
        });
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

        await RunBusy("Restoring…", async progress =>
        {
            int n = await InjectionHost.UndoAsync(progress);
            foreach (var row in _all)
                row.Entry.Status = FlagStatus.Pending;
            return $"restored {n} value(s)";
        });
    }

    private async void OnVerify(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        await RunBusy("Verifying…", _ =>
        {
            int changed = _injector.VerifyAll(TargetFlags(), App.Settings.BoolSize);
            return Task.FromResult(changed == 0
                ? "everything still matches"
                : $"{changed} flag(s) changed — see the Status column");
        });
    }

    private async void OnUpdateOffsets(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        await RunBusy("Updating offsets…", async progress =>
        {
            var (ok, message) = await InjectionHost.Offsets.FetchAsync(force: true,
                urls: null, ct: default);
            foreach (var row in _all)
                row.Entry.Status = FlagStatus.Pending;
            return ok ? message : $"failed: {message}";
        });
    }

    /// <summary>Shared busy/progress wrapper so the four actions stay small.</summary>
    private async Task RunBusy(string label, Func<Progress<InjectionProgress>, Task<string>> work)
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
            summary = await Task.Run(() => work(progress));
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

            Progress.Visibility = Visibility.Collapsed;
            ProgressText.Visibility = Visibility.Collapsed;
            StatusLine.Text = summary;
            UpdateSummary();
        });

        _busy = false;
    }
}