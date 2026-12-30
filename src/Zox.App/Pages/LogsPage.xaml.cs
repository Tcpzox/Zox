using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Zox.App.Windows;
using Zox.Core.Diagnostics;
using Zox.Core.Logging;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// The Logs page: what Zox has been doing, filtered by kind.
///
/// Sources, in order: the live <see cref="EventSink"/> history (what the
/// running process has published since it started) and, when that is empty
/// or a restart is being inspected, today's log file on disk. The filter is
/// the same closed vocabulary the Settings page saves
/// (<see cref="ZoxSettings.LogsFilter"/>): all, flag injection, errors, debug.
///
/// "Flag injection" is a filter over MEANING, not just level — the lines that
/// say what was injected, what resolved, what the watcher did — because a
/// user debugging their setup cares about those specifically. The match is
/// prefix-based over the log's own subsystem tags ("fastflags:", "auto-inject:",
/// "injection:", "watcher:", "offsets:"), which are stable because every
/// logger in the process writes through <see cref="EventSink"/>.
/// </summary>
public partial class LogsPage : UserControl
{
    /// <summary>Line prefixes that count as "flag injection" for the filter.</summary>
    private static readonly string[] InjectionPrefixes =
    [
        "fastflags:", "auto-inject", "injection:", "inject", "watcher:",
        "offsets:", "sweeper:", "launch:",
    ];

    private bool _loading = true;

    public LogsPage()
    {
        InitializeComponent();

        FilterCombo.ItemsSource = ZoxSettings.LogFilterLabels;
        Loaded += OnLoaded;
        Unloaded += (_, _) => App.Log.Event -= OnLogEvent;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Backfill from the live bus, then keep following it. Unsubscribed in
        // Unloaded, or leaving the page and returning stacks handlers.
        App.Log.Event -= OnLogEvent;
        App.Log.Event += OnLogEvent;

        int index = Array.IndexOf(ZoxSettings.LogFilterIds, App.Settings.LogsFilter);
        _loading = false;
        FilterCombo.SelectedIndex = index >= 0 ? index : 0;

        UpdateTooltip();
        Reload();
    }

    private void UpdateTooltip()
    {
        LogText.ToolTip = App.Settings.StreamMode
            ? "Log view (paths hidden in stream mode)"
            : "Zox's own log — the file lives in %LOCALAPPDATA%\\Zox\\logs";
        OpenFolderButton.ToolTip = App.Settings.StreamMode
            ? "Open log folder (disabled in stream mode)"
            : "Open Zox's log folder";
    }

    // ------------------------------------------------------------- rendering

    private void OnLogEvent(object? sender, LogEvent evt)
    {
        if (MatchesFilter(evt))
            Dispatcher.Invoke(AppendLine, evt);
    }

    private void AppendLine(LogEvent evt)
    {
        // Cap the box: a page that grows a million-character TextBuffer while
        // the sweeper logs every second is its own memory leak.
        if (LogText.Text.Length > 400_000)
            LogText.Text = LogText.Text[^200_000..];

        // Follow the tail, but only when the reader is already at the bottom —
        // someone scrolling up through history must not be yanked down.
        // Measure BEFORE appending: appending moves the extent and would make
        // an upward-scrolled reader look "at the bottom" for a moment.
        bool atBottom = LogText.VerticalOffset
                        >= LogText.ExtentHeight - LogText.ViewportHeight - 1;

        LogText.AppendText(Format(evt) + Environment.NewLine);

        if (atBottom)
            LogText.ScrollToEnd();
    }

    private void Reload()
    {
        LogText.Clear();

        var events = App.Log.Snapshot();
        IEnumerable<LogEvent> source = events;

        if (events.Count == 0)
            source = ReadLogFile();

        int shown = 0;
        var builder = new System.Text.StringBuilder();
        foreach (var evt in source)
        {
            if (!MatchesFilter(evt))
                continue;
            builder.AppendLine(Format(evt));
            shown++;
        }

        LogText.Text = builder.ToString();
        Summary.Text = shown == 0
            ? $"No {FilterLabel()} lines yet."
            : $"{shown} line(s) · showing {FilterLabel().ToLowerInvariant()}";
        LogText.ScrollToEnd();
    }

    /// <summary>Today's file, oldest first. Empty (or missing) reads as none.</summary>
    private IEnumerable<LogEvent> ReadLogFile()
    {
        string path = AppPaths.Instance.ActiveLogFile;
        if (!File.Exists(path))
            yield break;

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (IOException)
        {
            yield break;
        }

        foreach (string line in lines)
        {
            // The file format is "HH:mm:ss.fff [Level] message" — written by
            // App.AppendLogFile. Parse leniently: a line that does not match
            // is Info with the whole line as its message.
            if (TryParseLine(line, out LogEvent evt))
                yield return evt;
            else
                yield return new LogEvent(DateTimeOffset.Now, LogLevel.Info, line);
        }
    }

    private static bool TryParseLine(string line, out LogEvent evt)
    {
        evt = default;
        if (line.Length < 15 || line[8] != ' ' || line[9] != '[')
            return false;

        if (!DateTimeOffset.TryParseExact(line.AsSpan(0, 8), "HH:mm:ss",
                null, System.Globalization.DateTimeStyles.AssumeLocal,
                out DateTimeOffset time))
            return false;

        int close = line.IndexOf(']', 10);
        if (close < 0)
            return false;

        string level = line[10..close];
        LogLevel parsed = level switch
        {
            "Debug" => LogLevel.Debug,
            "Info" => LogLevel.Info,
            "Ok" => LogLevel.Ok,
            "Warn" => LogLevel.Warn,
            "Error" => LogLevel.Error,
            _ => LogLevel.Info,
        };

        string message = close + 2 <= line.Length ? line[(close + 2)..] : "";
        evt = new LogEvent(time, parsed, message);
        return true;
    }

    private static string Format(LogEvent evt) =>
        $"{evt.Timestamp:HH:mm:ss} [{evt.Level}] {evt.Message}";

    // --------------------------------------------------------------- filter

    private bool MatchesFilter(LogEvent evt)
    {
        return FilterCombo.SelectedIndex switch
        {
            // "Flag injection": the subsystems that exist to serve injection.
            1 => evt.Level != LogLevel.Debug && IsInjectionLine(evt.Message),
            // Errors only.
            2 => evt.Level == LogLevel.Error || evt.Level == LogLevel.Warn,
            // Debug level (hidden from the other views).
            3 => evt.Level == LogLevel.Debug,
            // Everything.
            _ => true,
        };
    }

    private static bool IsInjectionLine(string message)
    {
        foreach (string prefix in InjectionPrefixes)
        {
            if (message.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private string FilterLabel() =>
        FilterCombo.SelectedIndex >= 0
            ? ZoxSettings.LogFilterLabels[FilterCombo.SelectedIndex]
            : "All";

    // -------------------------------------------------------------- actions

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        // The page's filter IS the setting — one decision, shown in both
        // places, no "did the Settings page get it" question to answer.
        int index = FilterCombo.SelectedIndex;
        if (index >= 0 && index < ZoxSettings.LogFilterIds.Length
            && App.Settings.LogsFilter != ZoxSettings.LogFilterIds[index])
        {
            App.Settings.LogsFilter = ZoxSettings.LogFilterIds[index];
            new SettingsStore().Save(App.Settings);
        }

        Reload();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Reload();

    private void OnClearLog(object sender, RoutedEventArgs e)
    {
        string path = AppPaths.Instance.ActiveLogFile;
        string displayPath = App.Settings.StreamMode
            ? "active log file"
            : path;

        if (!ConfirmDialog.Ask(this,
                $"Clear the in-memory history and empty today's log file?\n\n{displayPath}\n\nOlder daily log files will stay.",
                "Clear log",
                ConfirmDialog.Danger.Warning))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
                File.WriteAllText(path, string.Empty);
        }
        catch (Exception ex)
        {
            Summary.Text = $"Could not clear today's log file: {ex.Message}";
            return;
        }

        App.Log.Clear();
        Reload();
        Summary.Text = "Log cleared.";
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (LogText.Text.Length == 0)
        {
            Summary.Text = "Nothing to copy yet.";
            return;
        }

        try
        {
            Clipboard.SetText(LogText.Text);
            Summary.Text = $"Copied {LogText.Text.Length:N0} characters.";
        }
        catch (Exception ex)
        {
            Summary.Text = $"Could not copy: {ex.Message}";
        }
    }

    /// <summary>
    /// One paste for a bug report: app and client build, both offset tables
    /// with struct-offset freshness, the privacy-conscious device report
    /// (Windows, CPU, RAM, GPU, Roblox client), and the last 200 shown log
    /// lines. Built by Core's SupportBundle so the format is tested without
    /// WPF. The old Device tab's content lives here now.
    /// </summary>
    private void OnCopyDiagnostics(object sender, RoutedEventArgs e)
    {
        try
        {
            string appVersion = System.Reflection.Assembly.GetExecutingAssembly()
                .GetName().Version?.ToString(3) ?? "?";
            string device = DeviceReportReader.Read(
                appVersion, App.Settings.LaunchSource, App.Settings.CustomRobloxPath).Text;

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
                LogLines = (LogText.Text ?? "").Split('\n'),
                MaxLogLines = SupportBundle.DefaultMaxLogLines,
            });

            Clipboard.SetText(bundle);
            Summary.Text = "Copied support bundle (build, offsets, device, log tail).";
        }
        catch (Exception ex)
        {
            Summary.Text = $"Could not copy support bundle: {ex.Message}";
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (App.Settings.StreamMode)
        {
            Summary.Text = "Cannot open log folder in stream mode.";
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                AppPaths.Instance.LogsDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Summary.Text = $"Could not open the folder: {ex.Message}";
        }
    }

    private void OnLogTextChanged(object sender, TextChangedEventArgs e)
    {
        // Exists only so the XAML hook has a target; the follow-the-tail
        // behaviour lives in AppendLine where the intent is visible.
    }
}
