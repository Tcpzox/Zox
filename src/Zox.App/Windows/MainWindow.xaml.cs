using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Wpf.Ui.Controls;
using Zox.App.Pages;
using Zox.Core.Memory;

namespace Zox.App.Windows;

/// <summary>
/// Main shell (Phase 6): NavigationView sidebar + titlebar + bottom action
/// bar, hosting pages in a Frame.
///
/// Navigation is driven from code-behind rather than NavigationView's
/// TargetPageType, because four of the five pages are placeholders that all
/// resolve to <see cref="PlaceholderPage"/> — the tag decides what the
/// placeholder calls itself.
/// </summary>
public partial class MainWindow : FluentWindow
{
    /// <summary>Tag of the page currently shown; NavigationEventArgs carries no
    /// parameter, so the Frame's navigation parameter can't be read back here.</summary>
    private string _currentTag = "";

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // land on Home. IsActive is only settable on the concrete type —
        // INavigationViewItem exposes it read-only.
        if (Nav.MenuItems.Count > 0 && Nav.MenuItems[0] is NavigationViewItem first)
        {
            first.IsActive = true;
            Navigate("Home");
        }
        UpdateStatusChip();
        App.Log.Info($"main: shell opened (v{AppVersion})");
    }

    // ------------------------------------------------------------ navigation

    private void OnNavSelectionChanged(NavigationView sender, object args)
    {
        if (sender.SelectedItem is NavigationViewItem item)
            Navigate(item.TargetPageTag ?? "Home");
    }

    /// <summary>Select a sidebar entry by tag; used by Home's quick actions.</summary>
    private void SelectByTag(string tag)
    {
        foreach (var entry in Nav.MenuItems)
        {
            if (entry is NavigationViewItem item && item.TargetPageTag == tag)
            {
                item.IsActive = true;       // raises SelectionChanged
                return;
            }
        }
    }

    private void Navigate(string tag)
    {
        _currentTag = tag;

        Uri page = tag switch
        {
            "Home" => new Uri("pack://application:,,,/Pages/HomePage.xaml", UriKind.Absolute),
            "FastFlags" => new Uri("pack://application:,,,/Pages/FastFlagsPage.xaml", UriKind.Absolute),
            _ => new Uri("pack://application:,,,/Pages/PlaceholderPage.xaml", UriKind.Absolute),
        };

        // Frame caches by source; only navigate when the page actually changes
        if (ContentFrame.CurrentSource?.AbsoluteUri == page.AbsoluteUri)
            return;

        ContentFrame.Navigate(page);
    }

    private void OnFrameNavigated(object sender, NavigationEventArgs e)
    {
        switch (e.Content)
        {
            case PlaceholderPage placeholder:
                placeholder.Configure(_currentTag);
                break;
            case HomePage home:
                home.NavigateRequested += SelectByTag;
                break;
        }
        UpdateStatusChip();
    }

    // ------------------------------------------------------------ status

    private void UpdateStatusChip()
    {
        bool running = ProcessLocator.FindPid() != 0;
        StatusChip.Text = running
            ? "●  Roblox running"
            : "○  Roblox not running";
        StatusChip.Foreground = running
            ? (System.Windows.Media.Brush)FindResource("ZoxAccentLightBrush")
            : (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush");
    }

    // ------------------------------------------------------------ actions

    private void OnSaveAndLaunch(object sender, RoutedEventArgs e)
    {
        App.Log.Info("main: Save and Launch (no-op until Phase 7 wires the engine)");
        StatusChip.Text = "Save and Launch arrives with the FastFlags page";
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        App.Log.Info("main: Save (no-op until Phase 8)");
        StatusChip.Text = "Saved";
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}