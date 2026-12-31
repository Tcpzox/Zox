using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zox.Core.Multi;
using Zox.Core.Network;
using Zox.Core.Storage;

namespace Zox.App.Pages;

/// <summary>
/// Quick Launch: the pinned-places page. Also the home for the public server
/// browser (server hop) and auto-rejoin controls. Every list row is built in
/// code so the page has no bindings to go stale and no hidden combo boxes;
/// all network work is a single on-demand request with a 10 s timeout.
/// </summary>
public partial class QuickLaunchPage : UserControl
{
    private readonly QuickLaunchStore _store = new();
    private readonly RobloxServersClient _serversClient = new();
    private readonly List<LaunchFavourite> _favourites = [];
    private readonly List<RobloxServerInfo> _servers = [];

    private CancellationTokenSource? _fetchCts;
    private bool _loading;
    private bool _sessionHooked;
    private bool _serverPlaceTouched;
    private long _serverPlaceId;

    public QuickLaunchPage()
    {
        InitializeComponent();
        _loading = true;
        try
        {
            LoadFrom(App.Settings);
        }
        finally
        {
            _loading = false;
        }

        Loaded += (_, _) =>
        {
            if (!_sessionHooked)
            {
                LaunchSessionHost.Changed += OnSessionChanged;
                _sessionHooked = true;
            }
            RefreshSession();
        };
        Unloaded += (_, _) =>
        {
            if (_sessionHooked)
            {
                LaunchSessionHost.Changed -= OnSessionChanged;
                _sessionHooked = false;
            }
            _fetchCts?.Cancel();
        };

        ReloadFavourites();
        RenderServers();
        RefreshSession();
    }

    private void LoadFrom(ZoxSettings s)
    {
        AutoRejoinToggle.IsChecked = s.AutoRejoinEnabled;
        AutoRejoinDelayBox.Value = s.AutoRejoinDelaySeconds;
        AutoRejoinOptions.Visibility = s.AutoRejoinEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveSettings()
    {
        var s = App.Settings;
        s.Normalize();
        bool ok = new SettingsStore().Save(s);
        if (!ok)
            FavouriteStatusText.Text = "Could not write settings.json - check permissions on the Zox data folder.";
        App.RaiseSettingsChanged(s);
    }

    // ------------------------------------------------------------- session

    private void OnSessionChanged() => Dispatcher.BeginInvoke(RefreshSession);

    private void RefreshSession()
    {
        long place = LaunchSessionHost.CurrentPlaceId;
        string job = LaunchSessionHost.CurrentJobId;
        bool inServer = LaunchSessionHost.IsInServer;
        bool disconnected = LaunchSessionHost.IsDisconnected;

        if (place <= 0)
        {
            SessionDetailText.Text = "No Roblox session seen yet - join a game and it shows here.";
        }
        else if (inServer)
        {
            SessionDetailText.Text = $"In place {place} - server {LaunchFavourite.ShortJob(job)}.";
        }
        else if (disconnected)
        {
            SessionDetailText.Text = $"Disconnected from place {place}. Rejoin opens the same place again.";
        }
        else
        {
            SessionDetailText.Text = $"Place {place} seen - joining or between servers.";
        }

        RejoinButton.IsEnabled = place > 0;
        RejoinStatusText.Text = LaunchSessionHost.RejoinStatus;

        if (!_serverPlaceTouched && string.IsNullOrWhiteSpace(ServerPlaceBox.Text) && place > 0)
        {
            _loading = true;
            try { ServerPlaceBox.Text = place.ToString(CultureInfo.InvariantCulture); }
            finally { _loading = false; }
        }
    }

    private void OnRejoinNow(object sender, RoutedEventArgs e)
    {
        bool ok = LaunchSessionHost.RejoinNow(out string message);
        RejoinStatusText.Text = message;
        ToastHost.Show(message, ok ? ToastKind.Ok : ToastKind.Warn);
    }

    private void OnAutoRejoinChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var s = App.Settings;
        s.AutoRejoinEnabled = AutoRejoinToggle.IsChecked == true;
        s.AutoRejoinDelaySeconds = (int)(AutoRejoinDelayBox.Value ?? 3);
        SaveSettings();
        AutoRejoinDelayBox.Value = s.AutoRejoinDelaySeconds;
        AutoRejoinOptions.Visibility = s.AutoRejoinEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAutoRejoinDelayChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        var s = App.Settings;
        s.AutoRejoinDelaySeconds = (int)(AutoRejoinDelayBox.Value ?? 3);
        SaveSettings();
        AutoRejoinDelayBox.Value = s.AutoRejoinDelaySeconds;
    }

    // ----------------------------------------------------------- favourites

    private void ReloadFavourites()
    {
        _favourites.Clear();
        _favourites.AddRange(_store.Load());
        RenderFavourites();
    }

    private void RenderFavourites()
    {
        FavouritesPanel.Children.Clear();
        bool any = _favourites.Count > 0;
        FavouritesEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        FavouriteCountText.Text = any ? $"{_favourites.Count} pinned" : "none yet";

        foreach (var favourite in _favourites)
            FavouritesPanel.Children.Add(BuildFavouriteRow(favourite));
    }

    private Border BuildFavouriteRow(LaunchFavourite favourite)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = favourite.Name,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("TextPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = favourite.Describe(),
            FontSize = 11.5,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = Brush("TextTertiary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(text, 0);
        grid.Children.Add(text);

        var launch = new Wpf.Ui.Controls.Button
        {
            Content = "Launch",
            Style = (Style)FindResource("ZoxButtonSecondary"),
            Height = 32,
            MinWidth = 84,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Tag = favourite,
        };
        launch.Click += OnLaunchFavourite;
        Grid.SetColumn(launch, 1);
        grid.Children.Add(launch);

        var delete = new Wpf.Ui.Controls.Button
        {
            Content = "Delete",
            Style = (Style)FindResource("ZoxButtonGhost"),
            Height = 32,
            MinWidth = 72,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Tag = favourite,
        };
        delete.Click += OnDeleteFavourite;
        Grid.SetColumn(delete, 2);
        grid.Children.Add(delete);

        return new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            Child = grid,
            SnapsToDevicePixels = true,
        };
    }

    private void OnAddPin(object sender, RoutedEventArgs e)
    {
        LaunchFavourite? item = QuickLaunchStore.Build(
            QuickNameBox.Text, QuickTargetBox.Text, QuickCodeBox.Text, out string error);
        if (item is null)
        {
            FavouriteStatusText.Text = error;
            return;
        }

        if (_favourites.Exists(f =>
                f.PlaceId == item.PlaceId &&
                string.Equals(f.JobId, item.JobId, StringComparison.Ordinal) &&
                string.Equals(f.LinkCode, item.LinkCode, StringComparison.Ordinal) &&
                string.Equals(f.AccessCode, item.AccessCode, StringComparison.Ordinal)))
        {
            FavouriteStatusText.Text = "That place is already pinned.";
            return;
        }

        _favourites.Insert(0, item);
        if (!_store.Save(_favourites))
        {
            _favourites.RemoveAt(0);
            FavouriteStatusText.Text = "Could not write favourites.json - check permissions on the Zox data folder.";
            return;
        }

        QuickNameBox.Text = "";
        QuickTargetBox.Text = "";
        QuickCodeBox.Text = "";
        FavouriteStatusText.Text = $"Pinned {item.Name}.";
        RenderFavourites();
    }

    private void OnLaunchFavourite(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not LaunchFavourite favourite)
            return;

        bool ok = LaunchSessionHost.TryOpenDeepLink(favourite.ToTarget(), out string message);
        FavouriteStatusText.Text = message;
        ToastHost.Show(message, ok ? ToastKind.Ok : ToastKind.Error);
    }

    private void OnDeleteFavourite(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not LaunchFavourite favourite)
            return;

        _favourites.Remove(favourite);
        bool saved = _store.Save(_favourites);
        FavouriteStatusText.Text = saved
            ? $"Removed {favourite.Name}."
            : "Removed here, but favourites.json could not be written.";
        RenderFavourites();
    }

    // -------------------------------------------------------- server browser

    private void OnServerPlaceChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
            return;
        _serverPlaceTouched = true;
    }

    private async void OnFetchServers(object sender, RoutedEventArgs e)
    {
        if (!LaunchLink.TryParseTarget(ServerPlaceBox.Text, out JoinTarget target, out string error))
        {
            ServerStatusText.Text = error;
            return;
        }

        _fetchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _fetchCts = cts;

        FetchServersButton.IsEnabled = false;
        ServerStatusText.Text = $"Fetching servers for place {target.PlaceId}...";
        try
        {
            var result = await _serversClient.FetchAsync(target.PlaceId, null, 100, cts.Token);
            if (!IsLoaded || cts.IsCancellationRequested)
                return;

            _serverPlaceId = target.PlaceId;
            _servers.Clear();
            _servers.AddRange(result.Servers);
            ServerStatusText.Text = result.Message;
            RenderServers();
        }
        finally
        {
            if (ReferenceEquals(_fetchCts, cts))
            {
                FetchServersButton.IsEnabled = true;
                _fetchCts = null;
            }
            cts.Dispose();
        }
    }

    private void RenderServers()
    {
        ServersPanel.Children.Clear();
        bool any = _servers.Count > 0;
        ServersEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        if (!any)
            return;

        foreach (var server in _servers)
            ServersPanel.Children.Add(BuildServerRow(server));
    }

    private Border BuildServerRow(RobloxServerInfo server)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = $"Server {LaunchFavourite.ShortJob(server.Id)}",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("TextPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = server.Describe(),
            FontSize = 11.5,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = Brush("TextTertiary"),
        });
        Grid.SetColumn(text, 0);
        grid.Children.Add(text);

        var join = new Wpf.Ui.Controls.Button
        {
            Content = "Join",
            Style = (Style)FindResource("ZoxButtonSecondary"),
            Height = 32,
            MinWidth = 84,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Tag = server,
        };
        join.Click += OnJoinServer;
        Grid.SetColumn(join, 1);
        grid.Children.Add(join);

        return new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            Child = grid,
            SnapsToDevicePixels = true,
        };
    }

    private void OnJoinServer(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not RobloxServerInfo server || _serverPlaceId <= 0)
            return;

        var target = new JoinTarget { PlaceId = _serverPlaceId, JobId = server.Id };
        bool ok = LaunchSessionHost.TryOpenDeepLink(target, out string message);
        ServerStatusText.Text = message;
        ToastHost.Show(message, ok ? ToastKind.Ok : ToastKind.Error);
    }

    private Brush Brush(string key) => (Brush)FindResource(key);
}
