using System.IO;
using System.Windows;
using System.Windows.Controls;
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
    private readonly FlagStore _flags = new();
    private readonly SettingsStore _settingsStore = new();

    public PresetsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _flags.Load();
        Refresh();
    }

    // ------------------------------------------------------------- list

    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();

    private void Refresh()
    {
        var rows = new List<PresetRow>();

        foreach (string name in _presets.List())
        {
            int count = _presets.Load(name).Count;
            rows.Add(new PresetRow(name, $"{count:N0} flag(s)"));
        }

        PresetList.ItemsSource = rows;

        // exactly one of list / empty state is visible
        bool any = rows.Count > 0;
        PresetList.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

        ListCountText.Text = any ? $"{rows.Count} saved" : "none yet";
        CurrentCountText.Text = _flags.Flags.Count == 0
            ? "The FastFlags list is empty — there is nothing to save yet."
            : $"Saves the {_flags.Flags.Count:N0} flag(s) in your FastFlags list.";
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

        int changed = merge ? _flags.Merge(entries) : _flags.Import(entries);

        if (!_flags.Save())
        {
            StatusText.Text = "The flags loaded, but flags.json could not be written.";
            return;
        }

        Refresh();
        StatusText.Text = merge
            ? $"Merged {changed:N0} flag(s) from {row.Name}."
            : $"Loaded {changed:N0} flag(s) from {row.Name}. Your list was replaced.";
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not PresetRow row)
            return;

        var answer = MessageBox.Show(
            $"Delete the preset \"{row.Name}\"?",
            "Zox", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
            return;

        if (_presets.Delete(row.Name))
        {
            App.Log.Info($"presets: deleted '{row.Name}'");
            Refresh();
            StatusText.Text = $"Deleted {row.Name}.";
        }
        else
        {
            StatusText.Text = $"Could not delete {row.Name}.";
        }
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

        var answer = MessageBox.Show(
            "Import flags, presets, offsets and settings from the Python injector?\n\n" +
            "Your current flag list will be REPLACED by the imported one.",
            "Import from Vanta", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes)
            return;

        var report = importer.ImportAll(_flags, _presets, App.Settings);

        // Everything the importer touched must be persisted, not just the flags.
        _flags.Save();
        _settingsStore.Save(App.Settings);

        Refresh();
        UpdateVantaDetail(report);

        App.Log.Info($"vanta: import — {report.Summary}");
        StatusText.Text = report.Summary;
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