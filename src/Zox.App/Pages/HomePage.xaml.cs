using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Zox.Core.Launch;
using Zox.Core.Memory;
using Zox.Core.Offsets;

namespace Zox.App.Pages;

/// <summary>
/// Dashboard: real engine state, not mock text.
///
/// Everything that can block (process scan, offset cache read, network
/// fetch) runs on a background thread and marshals results back — a frozen
/// window here would be the first thing a user notices.
/// </summary>
public partial class HomePage : UserControl
{
    public HomePage()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        VersionText.Text =
            $"Zox {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";
    }

    /// <summary>Force a re-read. Wired to the Refresh quick action.</summary>
    public void Refresh() => _ = Task.Run(async () =>
    {
        var roblox = await Task.Run(ReadRoblox);
        var offsets = await Task.Run(ReadOffsetsAsync);

        await Dispatcher.InvokeAsync(() =>
        {
            Apply(roblox, offsets);
        });
    });

    // ------------------------------------------------------------ data

    private static (bool Running, string Detail, string Pill) ReadRoblox()
    {
        try
        {
            bool running = ProcessLocator.FindPid() != 0;
            var installs = new BootstrapperScanner().Scan();

            if (installs.Count == 0)
                return (running, "No Roblox installation found.",
                        running ? "RUNNING" : "NOT FOUND");

            var first = installs[0];
            string detail = $"{first.DisplayName} · {first.VersionGuid ?? "unknown version"}"
                          + (installs.Count > 1 ? $"  (+{installs.Count - 1} more)" : "");
            return (running, detail, running ? "RUNNING" : "INSTALLED");
        }
        catch (Exception ex)
        {
            return (false, $"Scan failed: {ex.Message}", "ERROR");
        }
    }

    private static async Task<(string Detail, string Pill)> ReadOffsetsAsync()
    {
        try
        {
            using var mgr = new OffsetManager(log: App.Log);
            if (mgr.Count == 0)
            {
                // nothing cached — try once, non-blocking for the UI
                var (ok, message) = await mgr.FetchAsync();
                if (!ok)
                    return ($"No offsets cached and the fetch failed ({message}).", "NO DATA");
                return ($"{mgr.Count:N0} entries · {mgr.Metadata.Source}", "FRESH");
            }

            string age = mgr.Metadata.UpdatedDate;
            return ($"{mgr.Count:N0} entries · cached {age} · {mgr.Metadata.Source}",
                    mgr.LoadedFromCache ? "CACHED" : "FRESH");
        }
        catch (Exception ex)
        {
            return ($"Offset check failed: {ex.Message}", "ERROR");
        }
    }

    // ------------------------------------------------------------ render

    private void Apply((bool Running, string Detail, string Pill) roblox,
                       (string Detail, string Pill) offsets)
    {
        RobloxDetail.Text = roblox.Detail;
        RobloxPill.Text = roblox.Pill;

        OffsetsDetail.Text = offsets.Detail;
        OffsetsPill.Text = offsets.Pill;

        EngineDetail.Text =
            $"VPEX fallback {(App.Settings.VpexBypass ? "on" : "off")} · " +
            $"re-assert {(App.Settings.ReassertEnabled ? "on" : "off")} · " +
            $"bool size {App.Settings.BoolSize}B · " +
            $"source {App.Settings.LaunchSource}";
        EnginePill.Text = "READY";
    }

    // ------------------------------------------------------------ actions

    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();

    private void OnOpenFastFlags(object sender, RoutedEventArgs e) =>
        RequestNavigate("FastFlags");

    private void OnOpenSettings(object sender, RoutedEventArgs e) =>
        RequestNavigate("Settings");

    /// <summary>Raised when a quick action wants the shell to switch pages.
    /// MainWindow subscribes on navigation — an event rather than a static
    /// callback so nothing leaks between windows.</summary>
    public event Action<string>? NavigateRequested;

    private void RequestNavigate(string tag) => NavigateRequested?.Invoke(tag);
}