using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zox.Core.Flags;
using Zox.Core.Launch;
using Zox.Core.Logging;
using Zox.Core.Offsets;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Overview: the landing page. Four stat cards (Roblox, Zox, flags, offsets)
/// and the last few log lines, so the state of the machine is readable without
/// opening each tab to find out.
///
/// Read-only on purpose. Every number here comes from the same stores the other
/// pages use; nothing is cached in this page between refreshes, and the log is
/// the live EventSink history rather than a re-parse of the log file.
/// </summary>
public partial class OverviewPage : UserControl
{
    /// <summary>One row in the activity list. Tone is decided here, from the
    /// event level, because the theme's status brushes are the only colours a
    /// log line is allowed to use.</summary>
    private sealed record ActivityRow(string Time, string Message, Brush Tone);

    private EventHandler<LogEvent>? _logHandler;

    public OverviewPage()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            Refresh();
            HookLiveActivity();
        };
        Unloaded += (_, _) => UnhookLiveActivity();
    }

    // ------------------------------------------------------------ refresh

    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();

    private void Refresh()
    {
        RefreshRoblox();
        RefreshZox();
        RefreshFlags();
        RefreshOffsets();
        RefreshActivity();
    }

    private void RefreshRoblox()
    {
        var install = new BootstrapperScanner().Resolve(
            App.Settings.LaunchSource, App.Settings.CustomRobloxPath);

        if (install is null)
        {
            RobloxInstall.Text = "No install found";
            RobloxVersion.Text = string.Empty;
            RobloxStatus.Text = "Scan found nothing under %LOCALAPPDATA%.";
            RobloxStatus.Foreground = Tone("TextTertiary");
            return;
        }

        RobloxInstall.Text = install.DisplayName;

        string version = install.VersionGuid ?? "";
        RobloxVersion.Text = version.Length == 0 ? "version unknown" : version;

        bool running = InjectionHost.IsRunning;
        RobloxStatus.Text = running ? "●  Running" : "○  Not running";
        RobloxStatus.Foreground = running
            ? Tone("StatusSuccessBrush")
            : Tone("TextTertiary");
    }

    private void RefreshZox()
    {
        var assembly = Assembly.GetExecutingAssembly();

        string informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion ?? "";

        if (informational.Length == 0)
            informational = assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        int plus = informational.IndexOf('+');
        ZoxVersion.Text = plus > 0 ? informational[..plus] : informational;

        AutoInjectState.Text = App.Settings.AutoInject ? "on" : "off";
        AppearanceState.Text = BackgroundResolver.ResolveMode(App.Settings)
            == ZoxSettings.AppearanceModes.Image
                ? "image"
                : "pure black";
    }

    private void RefreshFlags()
    {
        var store = new FlagStore();
        store.Load();
        FlagCount.Text = store.Flags.Count.ToString();

        int blacklisted = BlacklistStore.Shared.Names.Count;
        int presets = new PresetStore().List().Count;
        int ticked = store.Flags.Count(f => f.Status == FlagStatus.Ok);

        FlagMeta.Text = $"{ticked} OK · {blacklisted} blacklisted · {presets} preset{(presets == 1 ? "" : "s")}";
    }

    private void RefreshOffsets()
    {
        // OffsetManager loads the last-good cache in its constructor, so this
        // is also the number the engine will resolve against right now.
        OffsetCount.Text = InjectionHost.Offsets.Count.ToString();

        string sourceId = App.Settings.OffsetSource;
        string label = OffsetCatalog.Choices
            .FirstOrDefault(c => string.Equals(c.Id, sourceId, StringComparison.OrdinalIgnoreCase))?
            .Label ?? "Custom URL";

        OffsetMeta.Text = $"Source: {label}";
    }

    private void RefreshActivity()
    {
        var events = App.Log.Snapshot();
        int take = Math.Min(6, events.Count);
        var rows = new List<ActivityRow>(take);

        for (int i = events.Count - 1; i >= events.Count - take && i >= 0; i--)
        {
            var evt = events[i];
            rows.Add(new ActivityRow(
                evt.Timestamp.ToString("HH:mm:ss"),
                evt.Message,
                Tone(evt.Level switch
                {
                    LogLevel.Ok => "StatusSuccessBrush",
                    LogLevel.Warn => "StatusWarningBrush",
                    LogLevel.Error => "StatusErrorBrush",
                    _ => "TextSecondary",
                })));
        }

        ActivityList.ItemsSource = rows;
        NoActivity.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------- live activity

    /// <summary>
    /// Keep the activity list current while the page is open. The handler runs
    /// on whichever engine thread published, so the refresh is marshalled.
    /// </summary>
    private void HookLiveActivity()
    {
        if (_logHandler is not null)
            return;

        _logHandler = (_, _) => Dispatcher.BeginInvoke(RefreshActivity);
        App.Log.Event += _logHandler;
    }

    private void UnhookLiveActivity()
    {
        if (_logHandler is null)
            return;

        App.Log.Event -= _logHandler;
        _logHandler = null;
    }

    private Brush Tone(string key) =>
        TryFindResource(key) as Brush ?? Brushes.Gray;

    // ------------------------------------------------------------ actions

    private void OnViewAllLogs(object sender, RoutedEventArgs e) =>
        Windows.MainWindow.Instance?.ShowPage("Logs");
}
