using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Navigation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// About (Phase 8). Version and attribution, plus the two folders a support
/// question almost always needs — the data folder and the logs.
/// </summary>
public partial class AboutPage : UserControl
{
    private readonly SupportAdTracker _supportAd = new();
    private readonly DispatcherTimer _supportAdTimer;

    public AboutPage()
    {
        InitializeComponent();

        _supportAdTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _supportAdTimer.Tick += (_, _) => UpdateSupportAdTimer();
        Loaded += (_, _) =>
        {
            // The hub's Donate button writes the same click file; reload on
            // every visit so both surfaces always agree on the countdown.
            _supportAd.Reload();
            UpdateSupportAdTimer();
        };
        Unloaded += (_, _) => _supportAdTimer.Stop();

        VersionText.Text = AppVersion();
        RuntimeText.Text = Environment.Version.ToString();
        DataPathText.Text = App.Settings.StreamMode
            ? "Data folder (location hidden in stream mode)"
            : AppPaths.Instance.Root;
        StatusText.Text = App.Settings.StreamMode
            ? "Log file (location hidden in stream mode)"
            : $"Log file: {AppPaths.Instance.ActiveLogFile}";

        if (App.Settings.StreamMode)
        {
            OpenDataFolderButton.IsEnabled = false;
            OpenLogsButton.IsEnabled = false;
        }
    }

    private static string AppVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();

        string informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion ?? "";

        if (informational.Length == 0)
            informational = assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        // the SDK appends "+<commit sha>"; nobody wants to read that
        int plus = informational.IndexOf('+');
        return plus > 0 ? informational[..plus] : informational;
    }

    /// <summary>
    /// "Support with ad": opens the one ad-support link at most once every
    /// 24 hours and shows the remaining countdown below it after a click.
    /// Clicking during the cooldown does nothing (no browser opened).
    /// </summary>
    private void OnSupportAdNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;

        _supportAd.Reload();
        TimeSpan remaining = _supportAd.Remaining;
        if (remaining > TimeSpan.Zero)
        {
            StatusText.Text =
                $"Support link already clicked - next click available in {SupportAdTracker.FormatCountdown(remaining)}.";
            UpdateSupportAdTimer();
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(SupportAd.Url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log.Error($"about: could not open {SupportAd.Url} - {ex.Message}");
            StatusText.Text = $"Could not open the support link: {ex.Message}";
            return;
        }

        _supportAd.TryRecordClick(out _);
        StatusText.Text = "Opened the support link - next click available in 24 hours.";
        App.Log.Info("about: support ad link opened");
        UpdateSupportAdTimer();
    }

    private void UpdateSupportAdTimer()
    {
        TimeSpan left = _supportAd.Remaining;
        if (left <= TimeSpan.Zero)
        {
            _supportAdTimer.Stop();
            SupportAdTimerText.Visibility = Visibility.Collapsed;
            SupportAdTimerText.Text = "";
            return;
        }

        SupportAdTimerText.Text =
            $"Next click available in {SupportAdTracker.FormatCountdown(left)}";
        SupportAdTimerText.Visibility = Visibility.Visible;
        if (!_supportAdTimer.IsEnabled)
            _supportAdTimer.Start();
    }

    private void OnOpenDataFolder(object sender, RoutedEventArgs e)
    {
        if (App.Settings.StreamMode)
        {
            StatusText.Text = "Cannot open data folder in stream mode.";
            return;
        }
        OpenFolder(AppPaths.Instance.Root);
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        if (App.Settings.StreamMode)
        {
            StatusText.Text = "Cannot open logs folder in stream mode.";
            return;
        }
        AppPaths.Instance.EnsureDirectories();
        OpenFolder(AppPaths.Instance.LogsDir);
    }

    /// <summary>
    /// Open a Hyperlink's URI in the user's browser.
    ///
    /// <see cref="System.Windows.Controls.Hyperlink.NavigateUri"/> alone does
    /// NOT do this for a <c>NavigateUri</c> that is an http URI — WPF's own
    /// handling covers file:// and a few schemes and silently does nothing for
    /// the rest, which is why a link can look perfect and do nothing.
    /// </summary>
    private void OnLinkNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;

        if (e.Uri is null)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            // No browser, a policy block, a shell that refuses: say so instead
            // of leaving a link that silently does nothing.
            App.Log.Error($"about: could not open {e.Uri} — {ex.Message}");
            StatusText.Text = $"Could not open the link: {ex.Message}";
        }
    }

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // Explorer can fail for reasons that are not worth crashing over
            // (no shell, a policy block, a path the user cannot see).
            App.Log.Error($"about: could not open {path} — {ex.Message}");
            StatusText.Text = $"Could not open {path}: {ex.Message}";
        }
    }
}