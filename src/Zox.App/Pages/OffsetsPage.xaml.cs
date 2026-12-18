using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Zox.Core.Cheats;
using Zox.Core.Offsets;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Offsets: one place for the two tables. Flag offsets feed injection and come
/// from the source picked in Settings; struct offsets feed the Unfair tools and
/// can be fetched online or dumped from the running Roblox client.
/// </summary>
public partial class OffsetsPage : UserControl
{
    private sealed record OffsetRow(string Key, string Hex, string Decimal);

    private bool _busy;
    private bool _loading;

    public OffsetsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        InjectionHost.OffsetsUpdated += OnOffsetsUpdated;
        CheatHost.Changed += OnCheatChanged;
        RefreshAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        InjectionHost.OffsetsUpdated -= OnOffsetsUpdated;
        CheatHost.Changed -= OnCheatChanged;
    }

    private void OnOffsetsUpdated() => Dispatcher.BeginInvoke(RefreshFlagDetail);
    private void OnCheatChanged() => Dispatcher.BeginInvoke(RefreshStructDetail);

    private void RefreshAll()
    {
        RefreshFlagDetail();
        RefreshStructDetail();
    }

    // ------------------------------------------------------------ flag offsets

    private void RefreshFlagDetail()
    {
        try
        {
            var offsets = InjectionHost.Offsets;
            if (offsets.Count == 0)
            {
                FlagDetail.Text = "Empty — press Update to fetch a table.";
                return;
            }

            string source = offsets.Metadata.Source;
            string detail = source.Length == 0
                ? $"{offsets.Count:N0} entries, updated {offsets.Metadata.UpdatedDate}."
                : $"{offsets.Count:N0} entries from {source}, updated {offsets.Metadata.UpdatedDate}.";

            string table = offsets.TableClientVersion;
            string client = InjectionHost.ClientVersion;
            detail += table.Length == 0
                ? "\nBuild unknown."
                : client.Length == 0
                    ? $"\nMade for {table}."
                    : string.Equals(table, client, StringComparison.OrdinalIgnoreCase)
                        ? "\nMatches your client."
                        : $"\nMade for {table}, but your client is {client}.";

            FlagDetail.Text = detail;
        }
        catch (Exception ex)
        {
            FlagDetail.Text = $"Could not read the flag offset table: {ex.Message}";
        }
    }

    private async void OnUpdateFlagOffsets(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        _busy = true;
        FlagUpdateButton.IsEnabled = false;
        FlagDumpButton.IsEnabled = false;
        StructUpdateButton.IsEnabled = false;
        DumpButton.IsEnabled = false;
        FlagStatus.Text = "Fetching flag offsets…";

        string message;
        try
        {
            string client = InjectionHost.ClientVersion;
            var (ok, msg) = await InjectionHost.Offsets.FetchAsync(
                force: true,
                urls: InjectionHost.OffsetUrlsFor(client),
                clientVersion: App.Settings.PreferClientVersion
                    ? client
                    : null);

            message = ok ? msg : $"failed: {msg}";

            if (ok)
            {
                App.Settings.OffsetTableClientVersion =
                    InjectionHost.Offsets.TableClientVersion;
                new SettingsStore().Save(App.Settings);
            }
        }
        catch (Exception ex)
        {
            message = $"failed: {ex.Message}";
            App.Log.Error($"offsets page: flag refresh — {ex.Message}");
        }

        FlagStatus.Text = "Flag offsets: " + message;
        FlagUpdateButton.IsEnabled = true;
        FlagDumpButton.IsEnabled = true;
        StructUpdateButton.IsEnabled = true;
        DumpButton.IsEnabled = true;
        _busy = false;
        RefreshFlagDetail();
    }

    /// <summary>
    /// Scan the running client for flag offsets, apply + cache them, then share
    /// them to the board for this build so other users download instead of
    /// dumping when the normal offset sources are stale after an update.
    /// </summary>
    private async void OnDumpFlagOffsets(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        string version = InjectionHost.ClientVersion;
        if (!CommunityFlagOffsets.IsValidVersion(version))
        {
            FlagStatus.Text = "Flag offsets: no Roblox build found — check the install in Settings.";
            return;
        }

        var names = InjectionHost.Offsets.Resolver.Snapshot().Keys.ToList();
        if (names.Count == 0)
        {
            FlagStatus.Text = "Flag offsets: update once first so Zox knows the flag names to look for.";
            return;
        }

        _busy = true;
        FlagUpdateButton.IsEnabled = false;
        FlagDumpButton.IsEnabled = false;
        StructUpdateButton.IsEnabled = false;
        DumpButton.IsEnabled = false;
        FlagStatus.Text = "Scanning Roblox memory for flag names and offsets…";
        App.Log.Info($"offsets page: local flag dump started for {version}");

        FlagDumpResult result = await Task.Run(() =>
            LocalFlagDumper.DumpRunning(version, names,
                line => App.Log.Info($"flag dump: {line}")));

        if (!result.Ok)
        {
            FlagStatus.Text = result.Message;
            App.Log.Warn($"offsets page: local flag dump failed — {result.Message}");
            _busy = false;
            FlagUpdateButton.IsEnabled = true;
            FlagDumpButton.IsEnabled = true;
            StructUpdateButton.IsEnabled = true;
            DumpButton.IsEnabled = true;
            ToastHost.Show(result.Message, ToastKind.Warn);
            return;
        }

        bool applied = InjectionHost.Offsets.ApplyLocalDump(result.Offsets, version);
        if (applied)
        {
            App.Settings.OffsetTableClientVersion = InjectionHost.Offsets.TableClientVersion;
            new SettingsStore().Save(App.Settings);
            InjectionHost.NotifyOffsetsUpdated();
        }

        RefreshFlagDetail();
        FlagStatus.Text = applied
            ? $"Flag offsets: {result.Message} Sharing with the board…"
            : "Flag offsets: dump was valid but could not be applied.";
        ToastHost.Show(result.Message, applied ? ToastKind.Ok : ToastKind.Warn);

        if (applied)
        {
            var (ok, share) = await CommunityFlagOffsets.UploadAsync(version, result.Offsets);
            if (ok)
            {
                App.Log.Info($"offsets page: {share}");
                FlagStatus.Text = $"Flag offsets: {result.Message} {share}.";
                ToastHost.Show("Shared with the community — others get these flag offsets automatically.", ToastKind.Ok);
            }
            else
            {
                App.Log.Warn($"offsets page: flag share skipped — {share}");
                FlagStatus.Text = $"Flag offsets: {result.Message} Share skipped ({share}).";
            }
        }

        _busy = false;
        FlagUpdateButton.IsEnabled = true;
        FlagDumpButton.IsEnabled = true;
        StructUpdateButton.IsEnabled = true;
        DumpButton.IsEnabled = true;
    }

    // ---------------------------------------------------------- struct offsets

    private void RefreshStructDetail()
    {
        try
        {
            string version = CheatHost.OffsetVersion;
            string client = InjectionHost.ClientVersion;
            int count = CheatHost.OffsetCount;

            string detail = count == 0
                ? "Using the built-in table."
                : $"{count} keys loaded.";
            detail += version.Length == 0
                ? "\nBuild unknown."
                : client.Length == 0
                    ? $"\nMade for {version}."
                    : string.Equals(version, client, StringComparison.OrdinalIgnoreCase)
                        ? $"\nMatches your client."
                        : $"\nMade for {version}, but your client is {client}.";

            StructDetail.Text = detail;

            var rows = CheatHost.OffsetsSnapshot()
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new OffsetRow(
                    kv.Key,
                    "0x" + kv.Value.ToString("X"),
                    kv.Value.ToString("N0")))
                .ToList();
            StructGrid.ItemsSource = rows;
        }
        catch (Exception ex)
        {
            StructDetail.Text = $"Could not read the struct offset table: {ex.Message}";
        }
    }

    /// <summary>Open the Dumper9000 help link in the user's browser.</summary>
    private void OnLinkNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        if (e.Uri is null)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log.Error($"offsets page: could not open {e.Uri} — {ex.Message}");
        }
    }

    private void SetStructBusy(bool busy)
    {
        _busy = busy;
        FlagUpdateButton.IsEnabled = !busy;
        FlagDumpButton.IsEnabled = !busy;
        StructUpdateButton.IsEnabled = !busy;
        DumpButton.IsEnabled = !busy;
    }

    private async void OnUpdateStructOffsets(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        SetStructBusy(true);
        StructStatus.Text = "Fetching struct offsets…";

        var (ok, message) = await CheatHost.UpdateOffsetsAsync();

        StructStatus.Text = message;
        SetStructBusy(false);
        RefreshStructDetail();
        ToastHost.Show(message, ok ? ToastKind.Ok : ToastKind.Warn);
    }

    private async void OnDumpLocally(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        SetStructBusy(true);
        StructStatus.Text = "Scanning the running Roblox client…";
        App.Log.Info("offsets page: local dump started");

        LocalDumpResult result;
        try
        {
            string version = InjectionHost.ClientVersion;
            result = await Task.Run(() =>
                LocalOffsetDumper.DumpRunning(version, line => App.Log.Info($"dump: {line}")));
        }
        catch (Exception ex)
        {
            App.Log.Error($"offsets page: local dump threw — {ex.Message}");
            result = new LocalDumpResult(false, $"Dump failed: {ex.Message}",
                new Dictionary<string, ulong>(), []);
        }

        if (!result.Ok)
        {
            App.Log.Warn($"offsets page: local dump failed — {result.Message}");
            StructStatus.Text = result.Message;
            SetStructBusy(false);
            ToastHost.Show(result.Message, ToastKind.Warn);
            return;
        }

        var (applied, message) = CheatHost.ApplyLocalDump(result.Values);
        StructStatus.Text = message;
        SetStructBusy(false);
        RefreshStructDetail();
        ToastHost.Show(message, applied ? ToastKind.Ok : ToastKind.Warn);

        if (applied && result.Values.Count > 0)
        {
            // Share ONLY the keys this dump verified locally. Uploading the
            // merged active table was how a stale key from another build (the
            // dead VisualEngine pointer) got republished as if it were verified
            // for this build; the dumper now fails unless its core keys are in
            // result.Values, so this is a complete, checked table.
            string version = InjectionHost.ClientVersion;
            var values = new Dictionary<string, ulong>(result.Values);
            _ = ShareDumpAsync(version, values);
        }
    }

    /// <summary>
    /// Share a working dump so every other Zox user with the same Roblox build
    /// gets it automatically. Background and best-effort: a failed upload
    /// never changes the local result.
    /// </summary>
    private async Task ShareDumpAsync(string version, Dictionary<string, ulong> values)
    {
        try
        {
            var (ok, shareMessage) = await CommunityOffsets.UploadAsync(version, values);
            if (ok)
            {
                App.Log.Info($"offsets page: {shareMessage}");
                ToastHost.Show("Shared with the community — others get these offsets automatically.", ToastKind.Ok);
            }
            else
            {
                App.Log.Warn($"offsets page: share skipped — {shareMessage}");
            }
        }
        catch (Exception ex)
        {
            App.Log.Warn($"offsets page: share failed — {ex.Message}");
        }
    }
}
