using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Navigation;
using System.Windows;
using System.Windows.Controls;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// About (Phase 8). Version and attribution, plus the two folders a support
/// question almost always needs — the data folder and the logs.
/// </summary>
public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();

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