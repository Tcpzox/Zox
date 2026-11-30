using System.Windows;
using System.Windows.Controls;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Updates. Two ways, both here so the choice is in one place: automatic
/// (checked once per launch, the default) or manual ("Update now").
///
/// The page never blocks: a check runs on the network thread and reports
/// through <see cref="UpdateHost.Changed"/>, so the status line and the button
/// follow whatever the check found.
/// </summary>
public partial class UpdatePage : UserControl
{
    private bool _loading;

    public UpdatePage()
    {
        InitializeComponent();

        _loading = true;
        AutoUpdateToggle.IsChecked = App.Settings.AutoUpdateEnabled;
        _loading = false;

        UpdateHost.Changed += OnHostChanged;
        Unloaded += (_, _) => UpdateHost.Changed -= OnHostChanged;

        Render();
    }

    private void OnHostChanged() =>
        Dispatcher.BeginInvoke(Render);

    private void Render()
    {
        VersionText.Text = UpdateHost.CurrentVersion;
        StatusText.Text = UpdateHost.State;

        // The second choice, shown only when there is something to install.
        bool available = UpdateHost.AvailableVersion is not null
                         && UpdateHost.AvailableVersion != UpdateHost.CurrentVersion;
        UpdateButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.Content = UpdateHost.AvailableVersion is { } version
            ? $"Update to {version}"
            : "Update now";
    }

    /// <summary>
    /// The choice the owner asked for: automatic, or manual only. Saving is
    /// immediate (there is no Save bar on this page), and turning automatic
    /// back on checks right away instead of waiting for the next launch.
    /// </summary>
    private void OnAutoUpdateChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        bool enabled = AutoUpdateToggle.IsChecked == true;
        if (App.Settings.AutoUpdateEnabled == enabled)
            return;

        App.Settings.AutoUpdateEnabled = enabled;
        try
        {
            new SettingsStore().Save(App.Settings);
        }
        catch (Exception ex)
        {
            App.Log.Error($"update: could not save the auto-update choice: {ex.Message}");
        }

        App.Log.Info($"update: automatic updates {(enabled ? "on" : "off")}");

        if (enabled)
            _ = UpdateHost.CheckAsync(install: true);
    }

    /// <summary>Check only: this is the manual choice, so finding an update must not install it.</summary>
    private void OnCheck(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Checking…";
        _ = UpdateHost.CheckAsync(install: false);
    }

    private void OnUpdateNow(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Updating…";
        _ = UpdateHost.InstallNowAsync();
    }
}
