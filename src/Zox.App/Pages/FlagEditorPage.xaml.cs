using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Zox.App.Windows;
using Zox.Core.Flags;

namespace Zox.App.Pages;

/// <summary>
/// Flag Editor. Two jobs, and until now it only did half of one.
///
/// 1. <b>Add a flag by hand</b> - name, value, type. This is the page's
///    namesake and there was no way to do it ANYWHERE in the app before: the
///    old page could only hand you flags that already existed in the
///    community tracker, so a flag Roblox does not ship yet was unreachable
///    from the UI. Type is inferred from the value the way Roblox infers it,
///    with an override for when inference is wrong.
/// 2. <b>Browse the tracker</b> and add from it with one click per row.
///
/// What the old design got wrong beyond that: you had to select rows and then
/// find a button, the value it wrote was always Roblox's default rather than
/// the one you wanted, and "Add all matches" would cheerfully add 500 flags.
/// Now the value in the row is editable before you add it, each row has its
/// own Add button, and bulk-add only appears once you have searched.
///
/// Filtering runs over an already-materialised dictionary - no JSON document
/// and no LINQ-per-keystroke over 23k entries.
/// </summary>
public partial class FlagEditorPage : UserControl
{
    /// <summary>One row in the official flag list.</summary>
    private sealed class OfficialRow : INotifyPropertyChanged
    {
        private string _value = "";
        private bool _added;

        public required string Name { get; init; }

        public string Value
        {
            get => _value;
            set
            {
                if (_value == value)
                    return;
                _value = value;
                Notify();
                Notify(nameof(Type));
            }
        }

        public bool Added
        {
            get => _added;
            set
            {
                if (_added == value)
                    return;
                _added = value;
                Notify(nameof(AddedVisibility));
                Notify(nameof(AddVisibility));
            }
        }

        /// <summary>Hidden or a vector tick - the "In your list" column. A
        /// Visibility, not a string: the glyph is drawn by the XAML as a Path,
        /// so it renders with the accent colour instead of a text-drawn ✓.</summary>
        public System.Windows.Visibility AddedVisibility =>
            _added ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

        /// <summary>The add button lives in the same cell as the tick, so it
        /// hides itself once the flag is in the list.</summary>
        public System.Windows.Visibility AddVisibility =>
            _added ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

        /// <summary>Inferred off the current value, so editing it updates this.</summary>
        public string Type => FlagTypes.InferType(_value);

        public ICommand AddCommand { get; }

        /// <summary>Set by the page; keeps the command free of lookups.</summary>
        public FlagEditorPage? Owner { get; init; }

        public OfficialRow() =>
            AddCommand = new RelayCommand(() => Owner?.AddRow(this));

        public void SetValueSilently(string value)
        {
            _value = value;
            Notify(nameof(Value));
            Notify(nameof(Type));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Notify([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Minimal ICommand; the app has no MVVM framework reference.</summary>
    private sealed class RelayCommand : ICommand
    {
        private readonly Action _go;
        public RelayCommand(Action go) => _go = go;
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => _go();
    }

    private readonly OfficialFlagStore _official = new();
    private readonly FlagStore _flags = FlagStore.Shared;

    /// <summary>Everything the tracker knows, sorted once.</summary>
    private List<KeyValuePair<string, string>> _all = [];

    /// <summary>Rows currently shown, kept so Add-all can see what it means.</summary>
    private List<OfficialRow> _visible = [];

    /// <summary>Cap on rows bound at once. The tracker has 23k entries.</summary>
    private const int MaxRows = 500;

    public FlagEditorPage()
    {
        InitializeComponent();

        NewFlagName.TextChanged += (_, _) => UpdateNewFlagHints();
        // The hint is a sibling TextBlock under a transparent TextBox, so it has
        // to hide while the field is focused too - otherwise the caret blinks
        // straight through the first letters of "Flag name, e.g. ...".
        NewFlagName.GotFocus += (_, _) => UpdateNewFlagHints();
        NewFlagName.LostFocus += (_, _) => UpdateNewFlagHints();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // No _flags.Load() here. This used to re-read flags.json so "In your
        // list" would be honest — but with the store SHARED that call now
        // re-reads the file over the top of the live list and throws away
        // anything edited on the Flag Editor page since (a value you typed and
        // had not saved yet, for one). The shared store is already loaded and
        // saved on every mutation, so it is current by construction.
        LoadCachedList();
        UpdateNewFlagHints();
    }

    // ------------------------------------------------------------- data

    private void LoadCachedList()
    {
        if (!_official.LoadFromDisk())
        {
            _all = [];
            ApplyFilter("");
            StatusText.Text = "No cached official flag list yet - press Refresh list.";
            return;
        }

        SortFlags();
        StatusText.Text = _official.Describe();
        ApplyFilter(SearchBox.Text);
    }

    private void SortFlags() =>
        _all = _official.Flags
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        RefreshButton.IsEnabled = false;
        StatusText.Text = "Downloading the official flag list...";

        try
        {
            var (ok, message) = await _official.RefreshAsync();

            if (ok)
            {
                SortFlags();
                ApplyFilter(SearchBox.Text);
                StatusText.Text = message;
                ToastHost.Show(message, ToastKind.Ok);
            }
            else
            {
                // Keep whatever we had: a failed refresh must not empty the page.
                StatusText.Text = $"Refresh failed - {message} Showing the cached list.";
                ToastHost.Show("Refresh failed — showing the cached list.", ToastKind.Warn);
            }
        }
        catch (Exception ex)
        {
            App.Log.Error($"flag editor: refresh threw - {ex.Message}");
            StatusText.Text = $"Refresh failed: {ex.Message}";
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    // ----------------------------------------------------------- filtering

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        // No Watermark on WPF-UI 3.0.5's TextBox, so the placeholder is a
        // sibling TextBlock and has to be hidden by hand.
        SearchHint.Visibility = SearchBox.Text.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        ApplyFilter(SearchBox.Text);
    }

    private void ApplyFilter(string? query)
    {
        query = (query ?? "").Trim();

        var have = _flags.Flags
            .Select(f => f.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        _visible = _all
            .Where(kv => query.Length == 0 ||
                         kv.Key.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(MaxRows)
            .Select(kv => new OfficialRow
            {
                Name = kv.Key,
                Owner = this,
                Added = have.Contains(kv.Key),
            })
            .ToList();

        // SetValueSilently rather than through Value: the default is only being
        // displayed, and pushing it through the property would fire a pointless
        // notification per row across up to 500 of them.
        foreach (var row in _visible)
        {
            if (_official.Flags.TryGetValue(row.Name, out string? v))
                row.SetValueSilently(v);
        }

        FlagGrid.ItemsSource = _visible;
        FlagGrid.Visibility = _visible.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        EmptyText.Visibility = _visible.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Text = _all.Count == 0
            ? "No official flag list cached yet. Press Refresh list to download it."
            : $"Nothing matches \"{query}\".";

        // Bulk add only makes sense once the list has been narrowed: on an
        // empty filter it would mean "add every flag Roblox ships".
        AddAllButton.IsEnabled = query.Length > 0 && _visible.Count > 0;
        AddAllButton.Content = query.Length > 0
            ? $"Add all {_visible.Count:N0} match{(_visible.Count == 1 ? "" : "es")}"
            : "Add all matches";

        ResultCount.Text = _all.Count == 0
            ? ""
            : $"{_visible.Count:N0} of {_all.Count:N0} shown";

        UpdateListStatus(query);
    }

    private void UpdateListStatus(string? query = null)
    {
        int count = _flags.Flags.Count;
        ListStatusText.Text = count == 0
            ? "Your flag list is empty."
            : $"Your list holds {count:N0} flag(s).";

        query ??= SearchBox.Text;

        if (_all.Count > _visible.Count && query.Length > 0)
        {
            ListStatusText.Text +=
                $" Showing {_visible.Count:N0} of {_all.Count:N0} matching \"{query}\".";
        }
        else if (_all.Count > _visible.Count)
        {
            ListStatusText.Text += " Search to narrow it down.";
        }
    }

    // ------------------------------------------------ add a flag by hand

    private void OnNewFlagValueChanged(object sender, TextChangedEventArgs e) =>
        UpdateNewFlagHints();

    private void OnNewFlagTypeChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateNewFlagHints();

    /// <summary>Live feedback on the composer: what type, and does it exist.</summary>
    private void UpdateNewFlagHints()
    {
        // NewFlagValue carries Text="true" in XAML, so its TextChanged fires
        // DURING InitializeComponent - before the hint elements declared after
        // it have been constructed. Bail rather than dereference null; the
        // constructor calls this again once the tree is whole.
        if (NewFlagTypeHint is null || NewFlagType is null || NewFlagHint is null)
            return;

        NewFlagHint.Visibility = NewFlagName.Text.Length == 0
                                 && !NewFlagName.IsKeyboardFocusWithin
            ? Visibility.Visible
            : Visibility.Collapsed;

        string value = NewFlagValue.Text;
        NewFlagValueHint.Visibility = value.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        string name = NewFlagName.Text.Trim();
        if (name.Length == 0)
        {
            NewFlagTypeHint.Text =
                "The type is read off the value; override it if Roblox disagrees.";
            return;
        }

        bool exists = _flags.Flags.Any(f =>
            string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

        NewFlagTypeHint.Text = exists
            ? $"Already in your list - adding it sets it to {value}."
            : $"Type: {ResolveType(value)} - inferred from the value.";
    }

    /// <summary>The chosen type, or one inferred from the value when Auto.</summary>
    private string ResolveType(string value)
    {
        string tag = (NewFlagType.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
        return tag == "auto" ? FlagTypes.InferType(value) : tag;
    }

    private void OnNewFlagKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        // Enter adds without the caret ending up on the button afterwards.
        e.Handled = true;
        AddCustom();
    }

    private void OnAddCustom(object sender, RoutedEventArgs e) => AddCustom();

    private void AddCustom()
    {
        string name = NewFlagName.Text.Trim();

        if (name.Length == 0)
        {
            StatusText.Text = "Give the flag a name first.";
            NewFlagName.Focus();
            return;
        }

        string value = NewFlagValue.Text.Trim();
        if (value.Length == 0)
            value = "true";

        Commit([new FlagEntry(name, value, ResolveType(value))], null, fromComposer: true);
    }

    // ------------------------------------------------------------- adding

    /// <summary>Add one tracker row, using whatever value it is holding.</summary>
    private void AddRow(OfficialRow row) =>
        Commit([new FlagEntry(row.Name, row.Value, row.Type)], null);

    private void OnAddAllMatches(object sender, RoutedEventArgs e)
    {
        if (_visible.Count == 0)
            return;

        if (_visible.Count >= MaxRows &&
            !Confirm($"That would add {_visible.Count:N0} flags at once."))
        {
            return;
        }

        var entries = _visible.Select(r => new FlagEntry(r.Name, r.Value, r.Type));
        Commit(entries, $"Added {_visible.Count:N0} flags from the official list.");
    }

    /// <summary>Shared write path: merge, save, refresh, report.</summary>
    private void Commit(IEnumerable<FlagEntry> entries, string? successMessage,
                        bool fromComposer = false)
    {
        var list = entries.ToList();

        // Merge, never replace: this page ADDS to the working list, and
        // silently clearing the user's flags to paste in a search result would
        // be unforgivable.
        int changed = _flags.Merge(list);

        if (!_flags.Save())
        {
            StatusText.Text =
                "Flags were added in memory but flags.json could not be written.";
            return;
        }

        ApplyFilter(SearchBox.Text);
        UpdateListStatus();

        StatusText.Text = successMessage
            ?? (changed == 0
                ? $"{list[0].Name} was already in your list with that value."
                : $"Added {list[0].Name} = {list[0].Value} ({list[0].Type}).");

        App.Log.Info($"flag editor: added {changed} of {list.Count} " +
                     $"({string.Join(", ", list.Take(3).Select(f => f.Name))})");

        ToastHost.Show(StatusText.Text, changed == 0 ? ToastKind.Info : ToastKind.Ok);

        // Keep the composer hot for the next flag - a list you can type into
        // one after another is the whole point of a composer.
        if (fromComposer)
        {
            NewFlagName.Text = "";
            NewFlagName.Focus();
        }
    }

    /// <summary>
    /// Bulk-add confirmation. Takes the page so the dialog can centre on the
    /// window that raised it — a stock MessageBox centred on the screen is
    /// worse than useless when the page it belongs to is one of six.
    /// </summary>
    private bool Confirm(string message) =>
        ConfirmDialog.Ask(this,
            message + Environment.NewLine + Environment.NewLine + "Add them all?",
            "Add all matches",
            ConfirmDialog.Danger.None);
}
