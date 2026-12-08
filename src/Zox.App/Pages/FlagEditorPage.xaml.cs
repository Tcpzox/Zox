using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Zox.App.Windows;
using Zox.Core.Flags;
using Zox.Core.Storage;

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

        /// <summary>
        /// The value the row starts with: the tracker's published default, or
        /// the table's own starting value for a name the tracker does not list.
        /// Set through the init accessor so it lands before any binding.
        /// </summary>
        public string InitialValue { init => SetValueSilently(value); }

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

    /// <summary>
    /// <see cref="_all"/>, narrowed to what the loaded offset table can place
    /// when the "Only flags with offsets" toggle is on. Rebuilt only when the
    /// toggle or the table changes, never per keystroke.
    /// </summary>
    private List<KeyValuePair<string, string>> _pool = [];

    /// <summary>Rows currently shown, kept so Add-all can see what it means.</summary>
    private List<OfficialRow> _visible = [];

    /// <summary>True while the constructor writes the controls' initial state.</summary>
    private bool _loading;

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

        _loading = true;
        OffsetOnlyToggle.IsChecked = App.Settings.FlagEditorOffsetsOnly;
        _loading = false;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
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

        // A refresh in the background (a Roblox update was detected and the new
        // build's table fetched) changes what the filter can place, so it is
        // worth re-running rather than leaving the list stale.
        InjectionHost.OffsetsUpdated -= OnOffsetsUpdated;
        InjectionHost.OffsetsUpdated += OnOffsetsUpdated;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) =>
        InjectionHost.OffsetsUpdated -= OnOffsetsUpdated;

    /// <summary>Background thread: the table was replaced, so the filter
    /// answers differently now.</summary>
    private void OnOffsetsUpdated() => Dispatcher.BeginInvoke(() =>
    {
        RebuildPool();
        ApplyFilter(SearchBox.Text);
    });

    /// <summary>
    /// The choice the owner asked for: follow the offset table picked in
    /// Settings, or list every flag Roblox ships. Saved immediately - there is
    /// no Save bar on this page.
    /// </summary>
    private void OnOffsetFilterChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        bool only = OffsetOnlyToggle.IsChecked == true;
        if (App.Settings.FlagEditorOffsetsOnly != only)
        {
            App.Settings.FlagEditorOffsetsOnly = only;
            try
            {
                new SettingsStore().Save(App.Settings);
            }
            catch (Exception ex)
            {
                App.Log.Error($"flag editor: could not save the offset filter: {ex.Message}");
            }
        }

        RebuildPool();
        ApplyFilter(SearchBox.Text);
    }

    // ------------------------------------------------------------- data

    private void LoadCachedList()
    {
        if (!_official.LoadFromDisk())
        {
            _all = [];
            RebuildPool();
            ApplyFilter("");
            StatusText.Text = "No cached official flag list yet - press Refresh list.";
            return;
        }

        SortFlags();
        StatusText.Text = _official.Describe();
        ApplyFilter(SearchBox.Text);
    }

    private void SortFlags()
    {
        _all = _official.Flags
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        RebuildPool();
    }

    /// <summary>
    /// The value a name that only the offset table knows starts with. bool is
    /// the safe guess: <c>ValueBuffer</c> refuses a bool write when the live
    /// value is not 0/1/-1, so a wrong guess is rejected rather than written.
    /// </summary>
    private const string TableOnlyValue = "true";

    /// <summary>
    /// Build the list the search runs over.
    ///
    /// "Only flags with offsets" means the table INJECTION resolves against -
    /// the merged one for whatever source Settings picked - not just the part
    /// of it the Roblox tracker also publishes. The two spell flags
    /// differently (the table drops the prefix: <c>Voxel</c>, the tracker says
    /// <c>FFlagVoxel</c>), so the tracker alone could only ever offer the
    /// overlap; the table's own names are listed too, once each.
    ///
    /// Resolution is the exact lookup, not the fuzzy ladder: the ladder's last
    /// step scans the whole table, which over 20k names is seconds of work and
    /// far too slow for a toggle.
    /// </summary>
    private void RebuildPool()
    {
        if (OffsetOnlyToggle.IsChecked != true)
        {
            _pool = _all;
            return;
        }

        var pool = new List<KeyValuePair<string, string>>();
        var covered = new HashSet<string>(StringComparer.Ordinal);

        // Tracker rows first: those carry the published value and the real
        // prefixed spelling, which is what the type is read from.
        foreach (var kv in _all)
        {
            if (InjectionHost.Offsets.Resolve(kv.Key) is null)
                continue;

            pool.Add(kv);
            covered.Add(FlagTypes.CleanPrefix(kv.Key));
        }

        // Then every name the table has that the tracker does not publish.
        foreach (var (name, _) in InjectionHost.Offsets.Resolver.Snapshot())
        {
            if (!LooksLikeAFlagName(name) || covered.Contains(FlagTypes.CleanPrefix(name)))
                continue;

            pool.Add(new KeyValuePair<string, string>(name, TableOnlyValue));
        }

        pool.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
        _pool = pool;
    }

    /// <summary>Keeps structural keys a dump may carry ("Camera::Rotation")
    /// out of a flag list — a flag name is letters, digits and underscores.</summary>
    private static bool LooksLikeAFlagName(string name) =>
        name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c == '_');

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

        _visible = _pool
            .Where(kv => query.Length == 0 ||
                         kv.Key.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(MaxRows)
            .Select(kv => new OfficialRow
            {
                Name = kv.Key,
                Owner = this,
                Added = have.Contains(kv.Key),
                // The pool already carries the value to show, so there is no
                // per-row lookup over the tracker for up to 500 rows.
                InitialValue = kv.Value,
            })
            .ToList();

        FlagGrid.ItemsSource = _visible;
        FlagGrid.Visibility = _visible.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        EmptyText.Visibility = _visible.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Text = _all.Count == 0
            ? "No official flag list cached yet. Press Refresh list to download it."
            : _pool.Count == 0
                ? "No offsets loaded yet - update offsets in Settings, or switch " +
                  "\"Only flags with offsets\" off."
                : $"Nothing matches \"{query}\".";

        // Bulk add only makes sense once the list has been narrowed: on an
        // empty filter it would mean "add every flag Roblox ships".
        AddAllButton.IsEnabled = query.Length > 0 && _visible.Count > 0;
        AddAllButton.Content = query.Length > 0
            ? $"Add all {_visible.Count:N0} match{(_visible.Count == 1 ? "" : "es")}"
            : "Add all matches";

        ResultCount.Text = _pool.Count == 0
            ? ""
            : $"{_visible.Count:N0} of {_pool.Count:N0} shown";

        UpdateListStatus(query);
    }

    private void UpdateListStatus(string? query = null)
    {
        int count = _flags.Flags.Count;
        ListStatusText.Text = count == 0
            ? "Your flag list is empty."
            : $"Your list holds {count:N0} flag(s).";

        query ??= SearchBox.Text;

        if (_pool.Count > _visible.Count && query.Length > 0)
        {
            ListStatusText.Text +=
                $" Showing {_visible.Count:N0} of {_pool.Count:N0} matching \"{query}\".";
        }
        else if (_pool.Count > _visible.Count)
        {
            ListStatusText.Text += " Search to narrow it down.";
        }

        if (OffsetOnlyToggle.IsChecked == true)
        {
            ListStatusText.Text +=
                $" Only flags the loaded offset table can place are listed " +
                $"({_pool.Count:N0} names from {InjectionHost.Offsets.Count:N0} table entries).";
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
