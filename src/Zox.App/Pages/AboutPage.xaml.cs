using System.Diagnostics;
using System.IO;
using System.Reflection;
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
        DataPathText.Text = AppPaths.Instance.Root;
        StatusText.Text = $"Log file: {Path.Combine(AppPaths.Instance.LogsDir, "today")}.log";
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

    private void OnOpenDataFolder(object sender, RoutedEventArgs e) =>
        OpenFolder(AppPaths.Instance.Root);

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        AppPaths.Instance.EnsureDirectories();
        OpenFolder(AppPaths.Instance.LogsDir);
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