using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zox.App.Windows;
using Zox.Core.Diagnostics;
using Zox.Core.Flags;
using Zox.Core.Injection;
using Zox.Core.Launch;
using Zox.Core.Logging;
using Zox.Core.Memory;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Test &amp; health page: the first-run health check, the harmless live
/// write-method test, and the read-only injection doctor. Everything here
/// talks to Roblox through InjectionHost's gate; only "Test flag + Undo" and
/// "Run method test" write, and both restore the exact bytes they touched.
/// </summary>
public partial class TestPage : UserControl
{
    private readonly Dictionary<string, TextBlock> _healthStepBlocks =
        new(StringComparer.Ordinal);
    private bool _healthBusy;
    private bool _methodBusy;

    public TestPage()
    {
        InitializeComponent();
        RefreshTargets();
        FirstRunBanner.Visibility = App.Settings.HealthCheckDone
            ? Visibility.Collapsed
            : Visibility.Visible;
        Loaded += (_, _) =>
        {
            RefreshTargets();
            FirstRunBanner.Visibility = App.Settings.HealthCheckDone
                ? Visibility.Collapsed
                : Visibility.Visible;
        };
    }

    // ------------------------------------------------------------ targets

    /// <summary>
    /// Flags from the user's list; with an empty list the harmless probe
    /// flags are offered so the page is useful before importing anything.
    /// </summary>
    private static List<FlagEntry> BuildChoices()
    {
        var flags = FlagStore.Shared.Flags.ToList();
        if (flags.Count > 0)
            return flags;

        return
        [
            new FlagEntry("DFIntConnectionMTUSize", "1412", "int"),
            new FlagEntry("DFIntTaskSchedulerTargetFps", "60", "int"),
            new FlagEntry("FFlagDebugDisplayFPS", "true", "bool"),
        ];
    }

    private void RefreshTargets()
    {
        var choices = BuildChoices();
        string? methodPick = (MethodTargetCombo.SelectedItem as FlagEntry)?.Name;
        string? doctorPick = (DoctorFlagCombo.SelectedItem as FlagEntry)?.Name;

        MethodTargetCombo.ItemsSource = choices;
        DoctorFlagCombo.ItemsSource = choices;

        MethodTargetCombo.SelectedItem = choices.FirstOrDefault(f => f.Name == methodPick)
            ?? choices.FirstOrDefault();
        DoctorFlagCombo.SelectedItem = choices.FirstOrDefault(f => f.Name == doctorPick)
            ?? choices.FirstOrDefault();
    }

    // ------------------------------------------------------ health check

    private void SetHealthBusy(bool busy)
    {
        _healthBusy = busy;
        HealthRunButton.IsEnabled = !busy;
        HealthProbeButton.IsEnabled = !busy;
        FirstRunButton.IsEnabled = !busy;
    }

    private void SetStep(string name, int state, string detail)
    {
        if (!_healthStepBlocks.TryGetValue(name, out TextBlock? block))
        {
            block = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 5),
                FontSize = 12.5,
            };
            _healthStepBlocks[name] = block;
            HealthStepsPanel.Children.Add(block);
        }

        string tag = state switch
        {
            0 => "OK",
            1 => "WARN",
            2 => "FAIL",
            _ => "--",
        };
        block.Text = $"[{tag}] {name}: {detail}";

        string key = state switch
        {
            0 => "StatusSuccessBrush",
            1 => "StatusWarningBrush",
            2 => "StatusErrorBrush",
            _ => "StatusNeutralBrush",
        };
        block.Foreground = TryFindResource(key) as Brush
            ?? TryFindResource("TextSecondary") as Brush
            ?? Brushes.Gray;
    }

    private static void MarkHealthCheckDone()
    {
        if (App.Settings.HealthCheckDone)
            return;
        App.Settings.HealthCheckDone = true;
        try
        {
            new SettingsStore().Save(App.Settings);
        }
        catch (Exception ex)
        {
            App.Log.Warn($"test: could not save health-check state - {ex.Message}");
        }
    }

    private async void OnRunHealthCheck(object sender, RoutedEventArgs e)
    {
        if (_healthBusy)
            return;

        SetHealthBusy(true);
        HealthStatusText.Text = "Running health check...";
        try
        {
            // 1. Roblox install (disk scan off the UI thread).
            var scanner = new BootstrapperScanner();
            RobloxInstall? install = null;
            try
            {
                install = await Task.Run(() => scanner.Resolve(
                    App.Settings.LaunchSource, App.Settings.CustomRobloxPath));
            }
            catch (Exception ex)
            {
                App.Log.Warn($"test: Roblox install scan failed - {ex.Message}");
            }

            if (install is null)
            {
                SetStep("Roblox install", 2,
                    "No Roblox installation found - check the install in Settings.");
            }
            else
            {
                bool running = ProcessLocator.FindPid() != 0;
                SetStep("Roblox install", running ? 0 : 1,
                    $"{install.DisplayName} (build {install.VersionGuid}) - "
                    + (running ? "Roblox is running." : "Roblox is not running yet."));
            }

            // 2. Offsets: fetch when stale, then report count + table match.
            bool refreshed = await InjectionHost.EnsureOffsetsFreshAsync(TimeSpan.FromSeconds(20));
            int count = InjectionHost.Offsets.Count;
            string table = InjectionHost.Offsets.TableClientVersion;
            string client = InjectionHost.ClientVersion;

            if (count == 0)
            {
                SetStep("Offsets", 2, "No flag offset table is loaded.");
            }
            else if (table.Length == 0
                || (client.Length > 0
                    && !string.Equals(table, client, StringComparison.OrdinalIgnoreCase)))
            {
                SetStep("Offsets", 1,
                    $"{count} entries, table for {(table.Length > 0 ? table : "unknown build")}, "
                    + $"client {(client.Length > 0 ? client : "unknown")} - "
                    + (refreshed ? "refreshed but still not matching." : "update may be needed."));
            }
            else
            {
                SetStep("Offsets", 0,
                    $"{count} entries for {table}"
                    + (refreshed ? " (updated for this client)." : " (matches the client)."));
            }

            // 3. Attach.
            var (attached, attachMessage) = await InjectionHost.TryAttachAsync();
            SetStep("Attach", attached ? 0 : 2, attachMessage);

            // 4. The optional harmless write + Undo.
            if (!_healthStepBlocks.ContainsKey("Test flag"))
            {
                SetStep("Test flag", 3,
                    "Not run - press \"Test flag + Undo\" to write one harmless value and restore it.");
            }

            MarkHealthCheckDone();
            FirstRunBanner.Visibility = Visibility.Collapsed;

            int passed = _healthStepBlocks.Values.Count(b => b.Text.StartsWith("[OK]", StringComparison.Ordinal));
            HealthStatusText.Text = attached
                ? "Health check finished - attach works. Run \"Test flag + Undo\" to check writes too."
                : "Health check finished - Roblox is not attached; start Roblox and run it again.";
            ToastHost.Show(HealthStatusText.Text,
                attached ? ToastKind.Ok : ToastKind.Warn);
            App.Log.Info($"test: health check finished (attached={attached}, steps ok={passed})");
        }
        catch (Exception ex)
        {
            HealthStatusText.Text = $"Health check failed: {ex.Message}";
            App.Log.Error($"test: health check failed - {ex}");
        }
        finally
        {
            SetHealthBusy(false);
        }
    }

    /// <summary>
    /// Offer one harmless flag write, read it back, then Undo it and confirm
    /// the original value returned. Uses a separate FlagEntry, and UndoOne so
    /// other injected flags are never touched.
    /// </summary>
    private async void OnTestFlag(object sender, RoutedEventArgs e)
    {
        if (_healthBusy)
            return;

        if (!ConfirmDialog.Ask(this,
                "Temporarily write one harmless flag into Roblox, read it back, then " +
                "immediately restore its original value?\n\n" +
                "The probe tries DFIntConnectionMTUSize, DFIntTaskSchedulerTargetFps, " +
                "then FFlagDebugDisplayFPS.",
                "Test flag write + Undo"))
            return;

        SetHealthBusy(true);
        HealthStatusText.Text = "Testing one flag write and Undo...";
        try
        {
            var (attached, attachMessage) = await InjectionHost.TryAttachAsync();
            if (!attached)
            {
                SetStep("Test flag", 2, attachMessage);
                HealthStatusText.Text = attachMessage;
                return;
            }

            string[] candidates =
            [
                "DFIntConnectionMTUSize",
                "DFIntTaskSchedulerTargetFps",
                "FFlagDebugDisplayFPS",
            ];

            FlagEntry? probe = null;
            foreach (string name in candidates)
            {
                ulong? offset = App.Settings.FuzzyOffsets
                    ? InjectionHost.Offsets.ResolveFuzzy(name)
                    : InjectionHost.Offsets.Resolve(name);
                if (offset is null || offset.Value == 0)
                    continue;

                bool isBool = name.StartsWith("FFlag", StringComparison.OrdinalIgnoreCase);
                probe = new FlagEntry(name, isBool ? "true" : "0", isBool ? "bool" : "int");
                break;
            }

            if (probe is null)
            {
                SetStep("Test flag", 2,
                    "None of the harmless probe flags have an offset in the loaded table - update the flag offsets first.");
                HealthStatusText.Text = "Test flag could not run: no probe flag offset.";
                return;
            }

            string? before = await InjectionHost.ReadCurrentAsync(probe);
            if (before is null)
            {
                SetStep("Test flag", 2, $"Could not read the current value of {probe.Name}.");
                HealthStatusText.Text = "Test flag could not read the current value.";
                return;
            }

            string target;
            if (probe.Type == "bool")
            {
                bool current = string.Equals(before.Trim(), "true", StringComparison.OrdinalIgnoreCase)
                    || before.Trim() == "1";
                target = current ? "false" : "true";
            }
            else
            {
                target = int.TryParse(before, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int current)
                    ? (current + 1).ToString(CultureInfo.InvariantCulture)
                    : "1412";
            }

            probe.Value = target;
            probe.Status = FlagStatus.Pending;
            probe.Detail = null;

            await InjectionHost.InjectAsync([probe]);
            bool wrote = probe.Status == FlagStatus.Ok;
            string? after = wrote ? await InjectionHost.ReadCurrentAsync(probe) : null;
            bool readBack = after is not null && string.Equals(
                after.Trim(), target, StringComparison.OrdinalIgnoreCase);

            bool undone = wrote && await InjectionHost.UndoOneAsync(probe);
            string? restored = await InjectionHost.ReadCurrentAsync(probe);
            bool restoredOk = restored is not null
                && string.Equals(restored.Trim(), before.Trim(), StringComparison.OrdinalIgnoreCase);

            bool allOk = wrote && readBack && undone && restoredOk;
            string detail = allOk
                ? $"{probe.Name}: {before} -> {target}, read back, restored to {restored}."
                : $"{probe.Name}: wrote={wrote} ({probe.Detail ?? "ok"}), readBack={readBack} "
                  + $"(got {after ?? "unreadable"}), undone={undone}, "
                  + $"restored={restored ?? "unreadable"} (was {before}).";

            SetStep("Test flag", allOk ? 0 : 2, detail);
            HealthStatusText.Text = allOk
                ? "Test write + Undo succeeded - the flag went in, was read back, and came back out."
                : "Test write + Undo failed - see the Test flag step.";
            MarkHealthCheckDone();
            FirstRunBanner.Visibility = Visibility.Collapsed;
            App.Log.Info($"test: probe {detail}");
            ToastHost.Show(HealthStatusText.Text, allOk ? ToastKind.Ok : ToastKind.Error);
        }
        catch (Exception ex)
        {
            SetStep("Test flag", 2, $"Test threw: {ex.Message}");
            HealthStatusText.Text = $"Test flag failed: {ex.Message}";
            App.Log.Error($"test: flag probe failed - {ex}");
        }
        finally
        {
            SetHealthBusy(false);
        }
    }

    // ------------------------------------------------- method test

    private async void OnRunMethodTest(object sender, RoutedEventArgs e)
    {
        if (_methodBusy)
            return;
        if (MethodTargetCombo.SelectedItem is not FlagEntry flag)
        {
            MethodStatusText.Text = "Pick a target flag first.";
            return;
        }

        _methodBusy = true;
        MethodTestButton.IsEnabled = false;
        MethodStatusText.Text = $"Testing every write method against {flag.Name}...";
        try
        {
            var (rows, message) = await InjectionHost.TestWriteMethodsAsync(flag);
            MethodGrid.ItemsSource = rows;
            MethodStatusText.Text = message;

            if (rows.Count == 0)
            {
                ToastHost.Show(message, ToastKind.Warn);
            }
            else
            {
                int ok = rows.Count(r => r.DirectOk);
                ToastHost.Show(
                    $"{ok}/{rows.Count} methods wrote directly to {flag.Name}"
                    + (ok == rows.Count ? "." : "; see the table for fallbacks."),
                    ok == rows.Count ? ToastKind.Ok : ToastKind.Warn);
            }
        }
        catch (Exception ex)
        {
            MethodStatusText.Text = $"Method test failed: {ex.Message}";
            App.Log.Error($"test: method test failed - {ex}");
            ToastHost.Show(MethodStatusText.Text, ToastKind.Error);
        }
        finally
        {
            _methodBusy = false;
            MethodTestButton.IsEnabled = true;
        }
    }

    // ------------------------------------------------- doctor

    private async void OnDiagnose(object sender, RoutedEventArgs e)
    {
        if (DoctorFlagCombo.SelectedItem is not FlagEntry flag)
        {
            DoctorOutput.Text = "Pick a flag first.";
            return;
        }

        DoctorButton.IsEnabled = false;
        DoctorOutput.Text = $"Diagnosing {flag.Name}...";
        try
        {
            InjectionDiagnosis diagnosis = await InjectionHost.DiagnoseAsync(flag);
            DoctorOutput.Text = diagnosis.Text;
        }
        catch (Exception ex)
        {
            DoctorOutput.Text = $"Diagnosis failed: {ex.Message}";
            App.Log.Error($"test: diagnose failed - {ex}");
        }
        finally
        {
            DoctorButton.IsEnabled = true;
        }
    }

    // ------------------------------------------------- support bundle

    private void OnCopyBundle(object sender, RoutedEventArgs e)
    {
        try
        {
            string appVersion = Assembly.GetExecutingAssembly()
                .GetName().Version?.ToString(3) ?? "?";
            string device = DeviceReportReader.Read(
                appVersion, App.Settings.LaunchSource, App.Settings.CustomRobloxPath).Text;

            var lines = App.Log.Snapshot()
                .Select(evt => $"{evt.Timestamp:HH:mm:ss} [{evt.Level}] {evt.Message}")
                .ToList();

            string bundle = SupportBundle.Build(new SupportBundleInput
            {
                AppVersion = appVersion,
                Now = DateTimeOffset.Now,
                RobloxRunning = InjectionHost.IsRunning,
                ClientVersion = InjectionHost.ClientVersion,
                FlagOffsetCount = InjectionHost.Offsets.Count,
                FlagOffsetSource = InjectionHost.Offsets.Metadata.Source,
                FlagOffsetTableVersion = InjectionHost.Offsets.TableClientVersion,
                StructOffsetCount = CheatHost.OffsetCount,
                StructOffsetVersion = CheatHost.OffsetVersion,
                StructOffsetsFreshness = CheatHost.OffsetsFreshnessNote,
                DeviceReport = device,
                LogLines = lines,
                MaxLogLines = SupportBundle.DefaultMaxLogLines,
            });

            Clipboard.SetText(bundle);
            HealthStatusText.Text = "Copied support bundle (build, offsets, device, log tail).";
            ToastHost.Show(HealthStatusText.Text, ToastKind.Ok);
        }
        catch (Exception ex)
        {
            HealthStatusText.Text = $"Could not copy support bundle: {ex.Message}";
            App.Log.Error($"test: support bundle copy failed - {ex.Message}");
        }
    }
}
