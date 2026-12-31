using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Zox.App.Windows;
using Zox.Core.Launch;
using Zox.Core.Multi;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Multi-account manager: saved Roblox accounts (cookies DPAPI-encrypted on
/// disk), multi-instance toggle, and launching selected accounts into one
/// place/server with a fresh auth ticket each, spaced by the configured delay.
/// </summary>
public partial class MultiPage : UserControl
{
    private sealed class MultiAccountRow : INotifyPropertyChanged
    {
        private static readonly Brush OkBrush = Resolve("StatusSuccessBrush", Colors.LightGreen);
        private static readonly Brush ErrorBrush = Resolve("StatusErrorBrush", Colors.IndianRed);
        private static readonly Brush NormalBrush = Resolve("TextSecondary", Colors.Gray);

        private static Brush Resolve(string key, Color fallback) =>
            Application.Current?.TryFindResource(key) as Brush
            ?? new SolidColorBrush(fallback);

        private bool _selected;
        private string _status = "";
        private bool _isError;

        public MultiAccount Account { get; }

        public MultiAccountRow(MultiAccount account)
        {
            Account = account;
        }

        public bool IsSelected
        {
            get => _selected;
            set
            {
                if (_selected == value)
                    return;
                _selected = value;
                OnPropertyChanged(nameof(IsSelected));
            }
        }

        public string Status
        {
            get => _status;
            set
            {
                if (_status == value)
                    return;
                _status = value;
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(StatusBrush));
            }
        }

        public bool IsError
        {
            get => _isError;
            set
            {
                if (_isError == value)
                    return;
                _isError = value;
                OnPropertyChanged(nameof(StatusBrush));
            }
        }

        public Brush StatusBrush => _isError ? ErrorBrush : (Status.Length > 0 ? OkBrush : NormalBrush);

        public string Title
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Account.Alias))
                    return Account.Alias.Trim();
                if (!string.IsNullOrWhiteSpace(Account.Username))
                    return "@" + Account.Username.Trim();
                return "Unchecked account";
            }
        }

        public string Detail
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(Account.Alias) && !string.IsNullOrWhiteSpace(Account.Username))
                    parts.Add("@" + Account.Username.Trim());
                if (Account.UserId > 0)
                    parts.Add("id " + Account.UserId);
                parts.Add("added " + Account.AddedUtc.ToLocalTime().ToString("yyyy-MM-dd"));
                return string.Join("  ·  ", parts);
            }
        }

        public void SetStatus(string text, bool error)
        {
            IsError = error;
            Status = text;
        }

        public void Refresh()
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Detail));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private sealed class DetectedClientItem
    {
        public RunningClient Client { get; }
        public string Label { get; }

        public DetectedClientItem(RunningClient client, string accountLabel)
        {
            Client = client;
            string ram = client.WorkingSetBytes is { } bytes ? $" · {FormatMemory(bytes)} RAM" : "";
            Label = $"{accountLabel} — place {client.PlaceId} · server {ShortJob(client.JobId)}{ram}";
        }

        private static string ShortJob(string job) =>
            job.Length <= 8 ? job : job[..8] + "…";

        public override string ToString() => Label;
    }

    private readonly MultiAccountStore _store = new();
    private readonly RobloxTicketClient _tickets = new();
    private readonly MultiLaunchService _launcher;
    private readonly SettingsStore _settingsStore = new();
    private readonly BootstrapperScanner _scanner = new();
    private readonly RobloxClientScanner _clientScanner = new();
    private readonly ObservableCollection<MultiAccountRow> _rows = [];

    private bool _loaded;
    private bool _launching;
    private bool _refreshingProfiles;
    private bool _scanningClients;
    private string _detectedSignature = "";
    private CancellationTokenSource? _launchCts;
    private readonly System.Windows.Threading.DispatcherTimer _clientWatchTimer = new()
    {
        Interval = TimeSpan.FromSeconds(5),
    };

    public MultiPage()
    {
        InitializeComponent();
        _launcher = new MultiLaunchService(_tickets);
        AccountList.ItemsSource = _rows;
        _clientWatchTimer.Tick += OnClientWatchTick;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        try
        {
            TargetBox.Text = App.Settings.MultiLastTarget;
            JobBox.Text = App.Settings.MultiLastJobId;
            DelayBox.Text = App.Settings.MultiLaunchDelaySeconds.ToString();
            RamTargetBox.Text = App.Settings.MultiRamTargetMb.ToString();
            MultiToggle.IsChecked = App.Settings.MultiInstanceEnabled;
        }
        finally
        {
            _loaded = true;
        }

        LoadAccounts();
        RefreshTargetSummary();
        UpdateMultiState();
        UpdateSelectionUi();
        _ = RefreshRunningClientsAsync();
        _clientWatchTimer.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _clientWatchTimer.Stop();
        _launchCts?.Cancel();
    }

    private void OnClientWatchTick(object? sender, EventArgs e)
    {
        if (!_loaded || _launching || _scanningClients)
            return;
        if (DetectedClientBox.IsDropDownOpen)
            return;
        _ = RefreshRunningClientsAsync(silent: true);
    }

    // ------------------------------------------------------------ accounts

    private void LoadAccounts()
    {
        _rows.Clear();
        foreach (var account in _store.Load())
        {
            var row = new MultiAccountRow(account);
            row.PropertyChanged += OnRowPropertyChanged;
            _rows.Add(row);
        }
        UpdateAccountsUi();
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MultiAccountRow.IsSelected))
            UpdateSelectionUi();
    }

    private void UpdateAccountsUi()
    {
        bool empty = _rows.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        AccountList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        UpdateSelectionUi();
    }

    private void UpdateSelectionUi()
    {
        int selected = _rows.Count(r => r.IsSelected);
        ListCountText.Text = _rows.Count == 0
            ? ""
            : $"{_rows.Count} account{(_rows.Count == 1 ? "" : "s")} · {selected} selected";
        bool allSelected = _rows.Count > 0 && selected == _rows.Count;
        SelectAllButton.Content = allSelected ? "Clear" : "Select all";
        SelectAllButton.IsEnabled = _rows.Count > 0 && !_launching;
        LaunchButton.IsEnabled = !_launching && selected > 0;
        LaunchButton.Content = selected > 0
            ? $"Launch selected ({selected})"
            : "Launch selected";
    }

    private void PersistAccounts()
    {
        var accounts = _rows.Select(r => r.Account).ToList();
        if (!_store.Save(accounts))
            SetPageStatus("Could not save the account list to disk.", error: true);
    }

    private void OnAddAccount(object sender, RoutedEventArgs e)
    {
        if (_launching)
            return;
        var dialog = new MultiAccountDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.ResultAccount is not { } account)
            return;

        if (_rows.Any(r => string.Equals(r.Account.Cookie, account.Cookie, StringComparison.Ordinal)))
        {
            SetPageStatus("That account is already in the list.", error: true);
            return;
        }

        AddAccountRow(account);
        PersistAccounts();
        SetPageStatus($"Added @{account.Username}.");
        App.Log.Info($"multi: added account {account.Username} ({account.UserId})");
    }

    private MultiAccountRow AddAccountRow(MultiAccount account)
    {
        var row = new MultiAccountRow(account);
        row.PropertyChanged += OnRowPropertyChanged;
        _rows.Add(row);
        UpdateAccountsUi();
        return row;
    }

    private async void OnImportCookies(object sender, RoutedEventArgs e)
    {
        if (_launching)
            return;
        var dialog = new MultiImportDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true)
            return;

        int added = 0;
        int duplicates = 0;
        foreach (string cookie in dialog.Cookies)
        {
            if (_rows.Any(r => string.Equals(r.Account.Cookie, cookie, StringComparison.Ordinal)))
            {
                duplicates++;
                continue;
            }
            AddAccountRow(new MultiAccount { Cookie = cookie });
            added++;
        }

        PersistAccounts();
        UpdateAccountsUi();
        SetPageStatus(added == 0
            ? "Nothing to import — every cookie was already in the list."
            : $"Imported {added} account{(added == 1 ? "" : "s")}" +
              (duplicates > 0 ? $" ({duplicates} already saved)." : ". Checking usernames…"));

        if (added > 0)
            await RefreshProfilesAsync();
    }

    private async Task RefreshProfilesAsync()
    {
        if (_refreshingProfiles)
            return;
        _refreshingProfiles = true;
        int checkedCount = 0;
        int rejected = 0;
        try
        {
            foreach (var row in _rows.ToList())
            {
                if (_launching)
                    break;
                if (row.Account.UserId > 0 && row.Account.Username.Length > 0)
                    continue;

                row.SetStatus("Checking cookie…", error: false);
                var user = await _tickets.GetAuthenticatedUserAsync(row.Account.Cookie);
                if (user is null)
                {
                    row.SetStatus("Cookie rejected or unreachable", error: true);
                    rejected++;
                    continue;
                }
                row.Account.Username = user.Name;
                row.Account.DisplayName = user.DisplayName;
                row.Account.UserId = user.Id;
                row.Refresh();
                row.SetStatus("", error: false);
                checkedCount++;
                PersistAccounts();
            }
        }
        finally
        {
            _refreshingProfiles = false;
        }

        if (rejected > 0)
            SetPageStatus($"Checked {checkedCount} account(s); {rejected} cookie(s) were rejected by Roblox.", error: true);
        else if (checkedCount > 0)
            SetPageStatus($"Checked {checkedCount} account(s).");
    }

    private void OnEditRow(object sender, RoutedEventArgs e)
    {
        if (_launching || (sender as FrameworkElement)?.Tag is not MultiAccountRow row)
            return;

        var dialog = new MultiAccountDialog(row.Account) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.ResultAccount is not { } updated)
            return;

        if (!string.Equals(updated.Cookie, row.Account.Cookie, StringComparison.Ordinal) &&
            _rows.Any(r => !ReferenceEquals(r, row) &&
                           string.Equals(r.Account.Cookie, updated.Cookie, StringComparison.Ordinal)))
        {
            SetPageStatus("That account is already in the list.", error: true);
            return;
        }

        row.Account.Alias = updated.Alias;
        row.Account.Username = updated.Username;
        row.Account.DisplayName = updated.DisplayName;
        row.Account.UserId = updated.UserId;
        row.Account.Cookie = updated.Cookie;
        row.Refresh();
        PersistAccounts();
        SetPageStatus($"Saved {row.Title}.");
    }

    private void OnDeleteRow(object sender, RoutedEventArgs e)
    {
        if (_launching || (sender as FrameworkElement)?.Tag is not MultiAccountRow row)
            return;

        if (!ConfirmDialog.Ask(this,
                $"Delete {row.Title} from the account list?\n\nThe saved cookie is removed from this PC.",
                "Delete account", ConfirmDialog.Danger.Destructive))
            return;

        row.PropertyChanged -= OnRowPropertyChanged;
        _rows.Remove(row);
        PersistAccounts();
        UpdateAccountsUi();
        SetPageStatus($"Deleted {row.Title}.");
        App.Log.Info($"multi: deleted account {row.Account.Username}");
    }

    private void OnToggleSelectAll(object sender, RoutedEventArgs e)
    {
        bool selectAll = _rows.Any(r => !r.IsSelected);
        foreach (var row in _rows)
            row.IsSelected = selectAll;
    }

    // ------------------------------------------------------------ target

    private void OnTargetChanged(object sender, TextChangedEventArgs e)
    {
        TargetHintPlaceholder.Visibility = TargetBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshTargetSummary();
    }

    private void OnTargetLostFocus(object sender, KeyboardFocusChangedEventArgs e) => PersistTarget();

    private void OnJobChanged(object sender, TextChangedEventArgs e) => RefreshTargetSummary();

    private void OnJobLostFocus(object sender, KeyboardFocusChangedEventArgs e) => PersistTarget();

    private void OnDelayLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        int delay = ParseDelay();
        DelayBox.Text = delay.ToString();
        App.Settings.MultiLaunchDelaySeconds = delay;
        _settingsStore.Save(App.Settings);
    }

    private int ParseDelay()
    {
        return int.TryParse(DelayBox.Text.Trim(), out int value)
            ? Math.Clamp(value, 0, 60)
            : 8;
    }

    private void OnRamTargetLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        int target = ParseRamTarget();
        RamTargetBox.Text = target.ToString();
        App.Settings.MultiRamTargetMb = target;
        _settingsStore.Save(App.Settings);
        MultiRamTrimmer.RetargetAll(target);
    }

    /// <summary>0 disables trimming; otherwise 16..4096 MB, defaulting to 0 on junk.</summary>
    private int ParseRamTarget()
    {
        if (!int.TryParse(RamTargetBox.Text.Trim(), out int value) || value <= 0)
            return 0;
        return Math.Clamp(value, MultiRamTrimmer.MinTargetForUiMb, MultiRamTrimmer.MaxTargetForUiMb);
    }

    private void PersistTarget()
    {
        if (!_loaded)
            return;
        App.Settings.MultiLastTarget = TargetBox.Text.Trim();
        App.Settings.MultiLastJobId = JobBox.Text.Trim();
        _settingsStore.Save(App.Settings);
    }

    // ------------------------------------------------------------ running clients

    private async void OnRefreshRunningClients(object sender, RoutedEventArgs e) =>
        await RefreshRunningClientsAsync();

    private async void OnTrimRunningClients(object sender, RoutedEventArgs e)
    {
        int target = ParseRamTarget();
        if (target <= 0)
        {
            SetPageStatus("Set a RAM target above 0 MB first.", error: true);
            return;
        }

        App.Settings.MultiRamTargetMb = target;
        _settingsStore.Save(App.Settings);
        TrimRunningButton.IsEnabled = false;
        try
        {
            var clients = await Task.Run(() => _clientScanner.Scan());
            int tracked = 0;
            foreach (var client in clients)
            {
                MultiRamTrimmer.Track(client.ProcessId, target);
                tracked++;
            }
            SetPageStatus(tracked == 0
                ? "No Roblox clients running to trim."
                : $"Trimming {tracked} Roblox client{(tracked == 1 ? "" : "s")} toward {target} MB working set.");
        }
        catch (Exception ex)
        {
            App.Log.Warn($"multi: trim running failed - {ex.Message}");
            SetPageStatus("Could not scan running Roblox clients.", error: true);
        }
        finally
        {
            TrimRunningButton.IsEnabled = !_launching;
        }
    }

    private string LabelForClient(RunningClient client)
    {
        if (client.UserId is > 0)
        {
            var match = _rows.FirstOrDefault(r => r.Account.UserId == client.UserId.Value);
            if (match is not null)
                return match.Title;
            return "User " + client.UserId.Value;
        }
        return "Roblox client";
    }

    private async Task RefreshRunningClientsAsync(bool silent = false)
    {
        if (_scanningClients)
            return;
        if (silent && _launching)
            return;
        _scanningClients = true;
        int? selectedPid = (DetectedClientBox.SelectedItem as DetectedClientItem)?.Client.ProcessId;
        if (!silent)
        {
            RefreshDetectedButton.IsEnabled = false;
            RefreshDetectedButton.Content = "Scanning…";
            DetectedHintText.Text = "Scanning running Roblox clients…";
        }
        try
        {
            var scan = await Task.Run(() =>
            {
                IReadOnlyList<RunningClient> found = _clientScanner.Scan();
                SystemMemoryInfo memory = SystemMemory.Read();
                return (found, memory);
            });
            IReadOnlyList<RunningClient> clients = scan.found;
            int runningCount = clients.Count;
            long robloxRam = 0;
            int ramCount = 0;
            foreach (var c in clients)
            {
                if (c.WorkingSetBytes is not { } bytes)
                    continue;
                robloxRam += bytes;
                ramCount++;
            }
            string robloxText = runningCount == 0
                ? "Roblox RAM: no clients running"
                : ramCount > 0
                    ? $"Roblox RAM: {FormatMemory(robloxRam)} across {runningCount} client{(runningCount == 1 ? "" : "s")}"
                    : $"Roblox RAM: {runningCount} client{(runningCount == 1 ? "" : "s")} running (usage unavailable)";
            string systemText = scan.memory.TotalBytes > 0
                ? $"system free {FormatGb(scan.memory.AvailableBytes)} of {FormatGb(scan.memory.TotalBytes)}"
                : "";
            string targetNote = App.Settings.MultiRamTargetMb > 0
                ? $" · alt target {App.Settings.MultiRamTargetMb} MB"
                : "";
            RamSummaryText.Text = (systemText.Length > 0 ? robloxText + " · " + systemText : robloxText) + targetNote;

            var items = clients
                .Where(c => c.CanJoin)
                .Select(c => new DetectedClientItem(c, LabelForClient(c)))
                .ToList();

            // Only rebuild the dropdown when something actually changed; a
            // silent refresh must not reset the user's selection every tick.
            string signature = string.Join("|", items.Select(i =>
                $"{i.Client.ProcessId}:{i.Client.PlaceId}:{i.Client.JobId}:{i.Client.WorkingSetBytes}"));
            if (!string.Equals(signature, _detectedSignature, StringComparison.Ordinal))
            {
                _detectedSignature = signature;
                DetectedClientBox.ItemsSource = items;
                if (items.Count > 0)
                {
                    var keep = items.FirstOrDefault(i => i.Client.ProcessId == selectedPid) ?? items[0];
                    DetectedClientBox.SelectedItem = keep;
                }
            }

            if (items.Count > 0)
            {
                // Empty target + a live client in a game: adopt its server so
                // "Launch selected" works without pressing Use server first.
                if (TargetBox.Text.Trim().Length == 0 && JobBox.Text.Trim().Length == 0)
                {
                    var auto = items[0].Client;
                    if (auto.PlaceId is > 0 && auto.JobId.Length > 0)
                    {
                        TargetBox.Text = auto.PlaceId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        JobBox.Text = auto.JobId;
                        PersistTarget();
                        RefreshTargetSummary();
                        SetPageStatus($"Target set to {LabelForClient(auto)}'s server: place {auto.PlaceId}, job {auto.JobId}.");
                    }
                }
            }
            else if (!silent || DetectedHintText.Text.Length == 0)
            {
                DetectedHintText.Text = runningCount > 0
                    ? $"{runningCount} Roblox client{(runningCount == 1 ? "" : "s")} running, but none is in a game yet. Join a game with one account, then Refresh."
                    : "No Roblox client is running. Open a game with one account, then Refresh.";
            }
        }
        catch (Exception ex)
        {
            App.Log.Warn($"multi: running client scan failed — {ex.Message}");
            if (!silent)
            {
                DetectedHintText.Text = "Could not scan running Roblox clients.";
                RamSummaryText.Text = "";
            }
        }
        finally
        {
            _scanningClients = false;
            if (!silent)
            {
                RefreshDetectedButton.Content = "Refresh";
                RefreshDetectedButton.IsEnabled = !_launching;
            }
            UpdateDetectedUi();
        }
    }

    private void OnDetectedClientChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateDetectedUi();
        if (DetectedClientBox.SelectedItem is not DetectedClientItem item)
            return;
        RunningClient client = item.Client;
        string memory = client.WorkingSetBytes is { } bytes
            ? $" · {FormatMemory(bytes)} RAM"
            : "";
        DetectedHintText.Text =
            $"{LabelForClient(client)} (PID {client.ProcessId}) · place {client.PlaceId} · server {client.JobId}{memory}";
    }

    private static string FormatMemory(long bytes) =>
        bytes >= 1024L * 1024 * 1024
            ? $"{bytes / (1024.0 * 1024.0 * 1024.0):0.0} GB"
            : $"{bytes / (1024.0 * 1024.0):0} MB";

    private static string FormatGb(long bytes) =>
        $"{bytes / (1024.0 * 1024.0 * 1024.0):0.0} GB";

    private void UpdateDetectedUi()
    {
        bool hasItems = DetectedClientBox.Items.Count > 0;
        DetectedClientBox.IsEnabled = !_launching && hasItems;
        UseDetectedButton.IsEnabled = !_launching && DetectedClientBox.SelectedItem is DetectedClientItem;
        if (!_scanningClients)
            RefreshDetectedButton.IsEnabled = !_launching;
    }

    private void OnUseDetectedServer(object sender, RoutedEventArgs e)
    {
        if (DetectedClientBox.SelectedItem is not DetectedClientItem item ||
            item.Client.PlaceId is not > 0 || item.Client.JobId.Length == 0)
        {
            SetPageStatus("Pick a running Roblox client that is connected to a server first.", error: true);
            return;
        }

        RunningClient client = item.Client;
        TargetBox.Text = client.PlaceId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        JobBox.Text = client.JobId;
        PersistTarget();
        RefreshTargetSummary();
        SetPageStatus($"Target set to {LabelForClient(client)}'s server: place {client.PlaceId}, job {client.JobId}.");
        App.Log.Info($"multi: target from running client pid {client.ProcessId} — place {client.PlaceId} job {client.JobId}");
    }

    private bool TryBuildTarget(out JoinTarget target, out string error)
    {
        if (!LaunchLink.TryParseTarget(TargetBox.Text, out target, out error))
            return false;
        string job = JobBox.Text.Trim();
        if (!target.IsPrivateServer && job.Length > 0)
            target = target with { JobId = job };
        return true;
    }

    private void RefreshTargetSummary()
    {
        if (TryBuildTarget(out var target, out string error))
        {
            TargetSummary.Text = "Ready: " + target.Describe();
            TargetSummary.Foreground = Application.Current?.TryFindResource("TextSecondary") as Brush;
        }
        else
        {
            TargetSummary.Text = TargetBox.Text.Trim().Length == 0
                ? "Enter a Place ID or game link."
                : error;
            TargetSummary.Foreground = TargetBox.Text.Trim().Length == 0
                ? Application.Current?.TryFindResource("TextTertiary") as Brush
                : Application.Current?.TryFindResource("StatusWarningBrush") as Brush;
        }
    }

    // ------------------------------------------------------------ launch

    private async void OnLaunchRow(object sender, RoutedEventArgs e)
    {
        if (_launching || (sender as FrameworkElement)?.Tag is not MultiAccountRow row)
            return;
        await LaunchRowsAsync([row]);
    }

    private async void OnLaunchSelected(object sender, RoutedEventArgs e)
    {
        if (_launching)
            return;
        var selected = _rows.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0)
        {
            SetPageStatus("Tick at least one account first.", error: true);
            return;
        }
        await LaunchRowsAsync(selected);
    }

    private void OnStopLaunch(object sender, RoutedEventArgs e)
    {
        _launchCts?.Cancel();
        SetPageStatus("Stopping after the current account…");
    }

    private async Task LaunchRowsAsync(IReadOnlyList<MultiAccountRow> rows)
    {
        if (_launching || rows.Count == 0)
            return;

        if (!TryBuildTarget(out var target, out string targetError))
        {
            SetPageStatus(targetError, error: true);
            return;
        }

        var install = _scanner.Resolve(App.Settings.LaunchSource, App.Settings.CustomRobloxPath)
                      ?? _scanner.Scan().FirstOrDefault();
        string robloxExe = install?.ExecutablePath ?? "";
        if (robloxExe.Length == 0 || !File.Exists(robloxExe))
        {
            SetPageStatus("RobloxPlayerBeta.exe was not found. Pick a valid install in Settings → Roblox.", error: true);
            return;
        }

        int delaySeconds = ParseDelay();
        DelayBox.Text = delaySeconds.ToString();
        App.Settings.MultiLaunchDelaySeconds = delaySeconds;
        int ramTarget = ParseRamTarget();
        RamTargetBox.Text = ramTarget.ToString();
        App.Settings.MultiRamTargetMb = ramTarget;
        PersistTarget();

        _launching = true;
        _launchCts = new CancellationTokenSource();
        CancellationToken ct = _launchCts.Token;
        UpdateLaunchUi();

        int succeeded = 0;
        string? firstError = null;
        int attempted = 0;
        int skipped = 0;
        int launchTotal = rows.Count;
        var skipRows = new HashSet<MultiAccountRow>();

        try
        {
            if (App.Settings.MultiInstanceEnabled)
            {
                MultiHost.EnsureHeld();
                var unlock = MultiHost.UnlockClients();
                UpdateMultiState();
                if (unlock.Unreachable > 0)
                {
                    SetPageStatus("Another Roblox window could not be unlocked (it may be running as administrator). Close it first — launching now could close it.", error: true);
                    return;
                }
            }

            // Skip accounts already sitting in this exact server (the detected
            // main account) so "select all + launch" fills the alts without
            // booting a duplicate client for the account that is already there.
            if (target.PlaceId > 0 && target.JobId.Length > 0)
            {
                try
                {
                    var scanned = await Task.Run(() => _clientScanner.Scan(), ct);
                    var inTarget = scanned.Where(c =>
                        c.CanJoin &&
                        c.PlaceId == target.PlaceId &&
                        string.Equals(c.JobId, target.JobId, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (inTarget.Count > 0)
                    {
                        foreach (var row in rows)
                        {
                            if (row.Account.UserId > 0 &&
                                inTarget.Any(c => c.UserId == row.Account.UserId))
                                skipRows.Add(row);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    App.Log.Warn($"multi: pre-launch client scan failed — {ex.Message}");
                }
            }
            launchTotal = rows.Count - skipRows.Count;

            App.Log.Info($"multi: launching {launchTotal} account(s) into {target.Describe()}, delay {delaySeconds}s, already-in-server {skipRows.Count}");
            SetPageStatus(launchTotal == 0
                ? "Every selected account is already in this server."
                : $"Launching {launchTotal} account(s) into {target.Describe()}…");

            for (int i = 0; i < rows.Count; i++)
            {
                if (ct.IsCancellationRequested)
                    break;

                var row = rows[i];
                attempted++;
                if (skipRows.Contains(row))
                {
                    skipped++;
                    row.SetStatus("Already in this server", error: false);
                    continue;
                }

                row.IsError = false;
                row.Status = "Launching…";

                var outcome = await _launcher.LaunchAsync(row.Account, target, robloxExe, ct);
                if (outcome.Ok)
                {
                    succeeded++;
                    row.SetStatus("Launched", error: false);
                    if (ramTarget > 0 && outcome.ProcessId > 0)
                        MultiRamTrimmer.Track(outcome.ProcessId, ramTarget);
                    App.Log.Ok($"multi: launched {row.Account.Username} (pid {outcome.ProcessId})");
                }
                else
                {
                    row.SetStatus(outcome.Message, error: true);
                    firstError ??= outcome.Message;
                    App.Log.Warn($"multi: {row.Account.Username} failed — {outcome.Message}");
                }

                SetPageStatus($"Launched {succeeded} of {launchTotal}…");

                if (i == rows.Count - 1 || ct.IsCancellationRequested)
                    continue;

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            foreach (var row in rows.Skip(attempted))
                row.SetStatus("Skipped", error: false);
        }
        catch (OperationCanceledException)
        {
            SetPageStatus($"Stopped — launched {succeeded} of {launchTotal}.", error: false);
        }
        catch (Exception ex)
        {
            App.Log.Error($"multi: launch sequence failed — {ex.Message}");
            SetPageStatus($"Launch failed: {ex.Message}", error: true);
        }
        finally
        {
            _launching = false;
            _launchCts?.Dispose();
            _launchCts = null;
            UpdateLaunchUi();
        }

        if (!ct.IsCancellationRequested)
        {
            string summary = skipped > 0
                ? $"Launched {succeeded} of {launchTotal} account(s) · {skipped} already in this server."
                : $"Launched {succeeded} of {rows.Count} account(s).";
            if (firstError is not null)
                summary += $" First error: {firstError}";
            SetPageStatus(summary, error: succeeded < launchTotal);
        }
    }

    private void UpdateLaunchUi()
    {
        StopButton.Visibility = _launching ? Visibility.Visible : Visibility.Collapsed;
        TargetBox.IsEnabled = !_launching;
        JobBox.IsEnabled = !_launching;
        DelayBox.IsEnabled = !_launching;
        RamTargetBox.IsEnabled = !_launching;
        TrimRunningButton.IsEnabled = !_launching;
        UpdateDetectedUi();
        UpdateSelectionUi();
    }

    // ------------------------------------------------------------ multi-instance

    private void OnMultiToggled(object sender, RoutedEventArgs e)
    {
        if (!_loaded)
            return;
        bool enabled = MultiToggle.IsChecked == true;
        App.Settings.MultiInstanceEnabled = enabled;
        _settingsStore.Save(App.Settings);
        MultiHost.Apply(App.Settings);
        UpdateMultiState();
        App.Log.Info($"multi: multi-instance {(enabled ? "enabled" : "disabled")}");
    }

    private void UpdateMultiState()
    {
        if (!App.Settings.MultiInstanceEnabled)
        {
            MultiStateText.Text = "Off — Roblox runs as a single client. Launching several accounts will not work.";
            MultiStateText.Foreground = Application.Current?.TryFindResource("TextTertiary") as Brush;
            return;
        }

        bool held = MultiHost.MutexHeld;
        MultiStateText.Text = held
            ? "Active — Zox is holding the Roblox single-instance lock. Existing clients are unlocked before each launch."
            : "Armed — another program (often an already-open Roblox client) currently holds the Roblox lock. Zox takes it as soon as it is free, and unlocks running clients before launching.";
        MultiStateText.Foreground = held
            ? Application.Current?.TryFindResource("StatusSuccessBrush") as Brush
            : Application.Current?.TryFindResource("StatusWarningBrush") as Brush;
    }

    private void OnCloseAllRoblox(object sender, RoutedEventArgs e)
    {
        if (_launching)
            return;
        var closer = new RobloxCloser(log: App.Log);
        int running = closer.Running;
        if (running == 0)
        {
            SetPageStatus("No Roblox clients are running.");
            return;
        }
        if (!ConfirmDialog.Ask(this,
                $"Close {running} running Roblox client{(running == 1 ? "" : "s")}?\n\nAny game session ends immediately.",
                "Close all Roblox", ConfirmDialog.Danger.Destructive))
            return;

        int closed = closer.CloseAll();
        App.Log.Ok($"multi: closed {closed} of {running} Roblox client(s)");
        if (App.Settings.MultiInstanceEnabled)
            MultiHost.EnsureHeld();
        UpdateMultiState();
        SetPageStatus(closed > 0
            ? $"Closed {closed} Roblox client{(closed == 1 ? "" : "s")}."
            : "Could not close Roblox — it may need administrator rights.", error: closed == 0);
    }

    private void SetPageStatus(string text, bool error = false)
    {
        PageStatusText.Text = text;
        PageStatusText.Foreground = error
            ? Application.Current?.TryFindResource("StatusErrorBrush") as Brush
            : Application.Current?.TryFindResource("TextSecondary") as Brush;
    }
}
