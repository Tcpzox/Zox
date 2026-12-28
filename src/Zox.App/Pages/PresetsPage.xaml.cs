using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Zox.App.Windows;
using Zox.Core.Flags;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Presets (Phase 8). Named flag sets, plus the one-time migration from the
/// Python injector.
///
/// "Replace" and "Merge" are deliberately separate buttons: loading a preset
/// over the top of your list is destructive, and quietly merging instead would
/// be worse — you would end up with flags you did not ask for and no way to
/// tell which.
/// </summary>
public partial class PresetsPage : UserControl
{
    /// <summary>One row in the preset list.</summary>
    private sealed record PresetRow(string Name, string Detail);

    private readonly PresetStore _presets = new();
    private readonly FlagStore _flags = FlagStore.Shared;
    private readonly SettingsStore _settingsStore = new();

    public PresetsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // No Load() — the shared store is already current, and re-reading the
        // file here would discard unsaved edits made on the flag pages.
        Refresh();
    }

    // ------------------------------------------------------------- pack

    /// <summary>
    /// Merge the shipped pack into the flag list.
    ///
    /// Merge, not replace: the user's own flags are why they opened this page,
    /// and silently dropping them to install a preset is the same data-loss
    /// shape the preset buttons already avoid. The confirmation names the count
    /// and says that same-named values are overwritten, because that part IS
    /// destructive.
    /// </summary>
    private void OnApplyPack(object sender, RoutedEventArgs e)
    {
        FlagPack pack = BuiltInPacks.All[0];

        bool confirmed = ConfirmDialog.Ask(
            this,
            $"Merge {pack.Flags.Count} flags from the {pack.Name} into your flag list?\n\n"
                + "Nothing already in your list is removed.",
            pack.Name);

        if (!confirmed)
        {
            StatusText.Text = "Cancelled. Your flag list is unchanged.";
            return;
        }

        // Same name, different value is the user's call, not the pack's.
        if (!MergePrompt.Confirm(this, _flags, pack.Flags,
                out bool overwrite, out var conflicts))
        {
            StatusText.Text = "Cancelled. Your flag list is unchanged.";
            return;
        }

        int changed = _flags.Merge(pack.Flags, overwrite);

        if (!_flags.Save())
        {
            StatusText.Text = "Merged in memory, but the flag file could not be written.";
            App.Log.Error($"presets: pack {pack.Id} merged but save failed");
            return;
        }

        App.Log.Info($"presets: merged pack {pack.Id} ({changed} changed)");
        Refresh();
        StatusText.Text = $"Merged {pack.Name}: {changed} flag(s) added or updated."
            + MergePrompt.DescribeKept(overwrite, conflicts);
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
    }

    // ------------------------------------------------------------- list

    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();

    private void Refresh()
    {
        FlagPack pack = BuiltInPacks.All[0];
        PackTitle.Text = pack.Name;
        PackDetail.Text = pack.Description;

        var rows = new List<PresetRow>();

        foreach (string name in _presets.List())
        {
            int count = _presets.Load(name).Count;
            rows.Add(new PresetRow(name, $"{count:N0} flag(s)"));
        }

        PresetList.ItemsSource = rows;

        // exactly one of list / empty state is visible
        bool any = rows.Count > 0;
        PresetScroller.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

        ListCountText.Text = any ? $"{rows.Count} saved" : "none yet";
        CurrentCountText.Text = _flags.Flags.Count == 0
            ? "Your flag list is empty — there is nothing to save yet."
            : $"Saves the {_flags.Flags.Count:N0} flag(s) in your flag list.";
    }

    // ------------------------------------------------------------- save

    /// <summary>
    /// WPF-UI 3.0.5's TextBox has no Watermark, so the "Preset name" prompt is
    /// a sibling TextBlock and has to be hidden as soon as you type.
    /// </summary>
    private void OnNameChanged(object sender, TextChangedEventArgs e) =>
        NameHint.Visibility = NewPresetName.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void OnSave(object sender, RoutedEventArgs e)
    {
        string name = NewPresetName.Text.Trim();

        if (!PresetStore.IsValidName(name))
        {
            StatusText.Text =
                "That name cannot be used. Letters, numbers, spaces and - _ ( ) . only, " +
                "and no more than 64 characters.";
            return;
        }

        if (_flags.Flags.Count == 0)
        {
            StatusText.Text = "There are no flags to save yet.";
            return;
        }

        bool existed = _presets.Exists(name);

        if (!_presets.Save(name, _flags.Flags))
        {
            StatusText.Text = $"Could not write the preset {name}. Check permissions on the Zox data folder.";
            App.Log.Error($"presets: save failed for '{name}'");
            return;
        }

        NewPresetName.Text = "";
        App.Log.Info($"presets: saved '{name}' ({_flags.Flags.Count} flags)");
        Refresh();
        StatusText.Text = existed
            ? $"Replaced the preset {name}."
            : $"Saved {name}.";
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
    }

    // ------------------------------------------------------------- load / delete

    private void OnLoadReplace(object sender, RoutedEventArgs e) => LoadPreset(sender, merge: false);

    private void OnLoadMerge(object sender, RoutedEventArgs e) => LoadPreset(sender, merge: true);

    private void LoadPreset(object sender, bool merge)
    {
        if ((sender as FrameworkElement)?.Tag is not PresetRow row)
            return;

        var entries = _presets.Load(row.Name);
        if (entries.Count == 0)
        {
            StatusText.Text = $"The preset {row.Name} could not be read.";
            return;
        }

        // Replace wipes the user's working list. Confirm before doing it, and say how
        // many flags are at stake — the same rule the Flag Editor's Import and
        // Clear follow, so "replace" means the same thing on every page.
        if (!merge && _flags.Flags.Count > 0 && !ConfirmDialog.Ask(this,
                $"Replace all {_flags.Flags.Count:N0} flag(s) in your list with the {row.Name} preset?",
                "Load preset"))
        {
            return;
        }

        // Merge only: same-named flags with a different value are the user's call.
        bool overwrite = true;
        IReadOnlyList<FlagEntry> conflicts = [];
        if (merge && !MergePrompt.Confirm(this, _flags, entries,
                out overwrite, out conflicts))
        {
            StatusText.Text = "Load cancelled. Your flag list is unchanged.";
            return;
        }

        int changed = merge
            ? _flags.Merge(entries, overwrite)
            : _flags.Import(entries);

        if (!_flags.Save())
        {
            StatusText.Text = "The flags loaded, but flags.json could not be written.";
            return;
        }

        Refresh();
        StatusText.Text = merge
            ? $"Merged {changed:N0} flag(s) from {row.Name}."
                + MergePrompt.DescribeKept(overwrite, conflicts)
            : $"Loaded {changed:N0} flag(s) from {row.Name}. Your list was replaced.";
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not PresetRow row)
            return;

        if (!ConfirmDialog.Ask(this,
                $"Delete the preset \"{row.Name}\"? This cannot be undone.",
                "Delete preset", ConfirmDialog.Danger.Destructive))
        {
            return;
        }

        if (_presets.Delete(row.Name))
        {
            App.Log.Info($"presets: deleted '{row.Name}'");
            Refresh();
            StatusText.Text = $"Deleted {row.Name}.";
            ToastHost.Show(StatusText.Text, ToastKind.Ok);
        }
        else
        {
            StatusText.Text = $"Could not delete {row.Name}.";
            ToastHost.Show(StatusText.Text, ToastKind.Error);
        }
    }

    // ------------------------------------------------------------- export / import

    /// <summary>
    /// Save one preset to a file the user picks. The file is the plain flag
    /// object form, so it can be imported back here or read by the old Python
    /// injector without any conversion.
    /// </summary>
    private void OnExportPreset(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not PresetRow row)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Export preset",
            FileName = row.Name + ".zoxpreset",
            Filter = "Zox preset (*.zoxpreset)|*.zoxpreset|JSON (*.json)|*.json",
            DefaultExt = ".zoxpreset",
            AddExtension = true,
        };
        if (dialog.ShowDialog() != true)
            return;

        string? error = _presets.Export(row.Name, dialog.FileName);
        if (error is not null)
        {
            StatusText.Text = error;
            ToastHost.Show(error, ToastKind.Error);
            return;
        }

        App.Log.Info($"presets: exported '{row.Name}' to {dialog.FileName}");
        StatusText.Text = $"Exported {row.Name} to {dialog.FileName}.";
        ToastHost.Show(StatusText.Text, ToastKind.Ok);
    }

    /// <summary>
    /// Load a .zoxpreset / .json flag file from anywhere on disk as a new
    /// preset. Import never overwrites: a taken name gets " (2)", " (3)"…
    /// appended and the saved name is reported back.
    /// </summary>
    private void OnImportPreset(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import preset",
            Filter = "Zox preset (*.zoxpreset;*.json)|*.zoxpreset;*.json|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true)
            return;

        var (name, message) = _presets.Import(dialog.FileName);
        StatusText.Text = message;

        if (name is null)
        {
            ToastHost.Show(message, ToastKind.Warn);
            return;
        }

        App.Log.Info($"presets: imported '{name}' from {dialog.FileName}");
        Refresh();
        ToastHost.Show(message, ToastKind.Ok);
    }

    // ------------------------------------------------------------- vanta import

    private void OnImportVanta(object sender, RoutedEventArgs e)
    {
        var importer = new VantaImporter();

        if (!importer.SourceExists)
        {
            VantaDetail.Text = $"Nothing to import — no folder at {importer.SourceRoot}.";
            StatusText.Text = "No Python injector data folder was found.";
            return;
        }

        VantaDetail.Text = $"Found at {importer.SourceRoot}.";

        if (!ConfirmDialog.Ask(this,
                "Import flags, presets, offsets and settings from the Python " +
                "injector? Your current flag list will be REPLACED by the imported one.",
                "Import from Python injector"))
        {
            return;
        }

        var report = importer.ImportAll(_flags, _presets, App.Settings);

        // Everything the importer touched must be persisted, not just the flags.
        _flags.Save();
        _settingsStore.Save(App.Settings);

        Refresh();
        UpdateVantaDetail(report);

        App.Log.Info($"python-injector: import — {report.Summary}");
        StatusText.Text = report.Summary;
        ToastHost.Show(report.Summary, ToastKind.Ok);
    }

    private void UpdateVantaDetail(ImportReport report)
    {
        string detail = string.Join("  ·  ", report.Steps.Select(s =>
            $"{s.Label}: {(s.Ok ? s.Detail : "skipped — " + s.Detail)}"));

        VantaDetail.Text = report.Steps.Count == 0
            ? "Nothing was imported."
            : detail;
    }
}