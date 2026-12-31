using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Zox.Core.Cheats;

namespace Zox.App;

/// <summary>
/// Compact player list laid over the Roblox client: nearest players first,
/// each row showing name, distance and health. Unlike the ESP overlay this
/// window accepts clicks, so clicking a row makes that player the aimbot and
/// triggerbot's priority target; clicking the same row again clears it.
///
/// It carries WS_EX_NOACTIVATE so clicking a row does not pull focus away from
/// the game, and it only rebuilds its rows when the displayed numbers change.
/// The data is the same EspFrame the overlay paints - no extra memory reads.
/// </summary>
public sealed class PlayerListWindow : Window
{
    private const int MaxRows = 12;
    private const double WidthDip = 196;
    private const double MarginDip = 12;

    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x80;
    private const int WsExNoActivate = 0x08000000;

    private static readonly Brush Plate = Freeze(new SolidColorBrush(Color.FromArgb(0xD9, 0x0A, 0x0A, 0x0C)));
    private static readonly Brush RowSelected = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 0x6A, 0xA6, 0xFF)));
    private static readonly Brush RowHover = Freeze(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush Primary = Freeze(new SolidColorBrush(Color.FromRgb(0xED, 0xED, 0xEF)));
    private static readonly Brush Secondary = Freeze(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xCE)));
    private static readonly Brush Tertiary = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x92)));

    private readonly StackPanel _rows = new();
    private string _signature = "";
    private bool _allowClose;
    private long _priority;

    private sealed record Target(long Address, string Name);

    public PlayerListWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.Height;
        Width = WidthDip;
        Left = -9999;
        Top = -9999;

        var plate = new Border
        {
            Background = Plate,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6, 6, 6, 6),
            SnapsToDevicePixels = true,
        };
        plate.Child = _rows;
        Content = plate;

        SourceInitialized += (_, _) =>
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            long style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
            SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style | WsExToolWindow | WsExNoActivate));
        };
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        bool shuttingDown = Application.Current is null ||
                            Application.Current.Dispatcher.HasShutdownStarted;
        if (!_allowClose && !shuttingDown)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    public void CloseForGood()
    {
        _allowClose = true;
        Close();
    }

    /// <summary>Update the list from the newest ESP frame. Must run on the UI thread.</summary>
    public void UpdateFrame(EspFrame frame, Rect rect, long priority)
    {
        if (rect.Width < 2 || rect.Height < 2)
        {
            if (IsVisible)
                Hide();
            return;
        }

        var players = new List<EspPlayer>(frame.Players.Count);
        foreach (var player in frame.Players)
        {
            if (player.Address != 0 && player.Health > 0f)
                players.Add(player);
        }
        if (players.Count == 0)
        {
            if (IsVisible)
                Hide();
            return;
        }

        players.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        if (players.Count > MaxRows)
            players.RemoveRange(MaxRows, players.Count - MaxRows);

        bool priorityVisible = priority != 0 && players.Exists(p => p.Address == priority);
        long shownPriority = priorityVisible ? priority : 0;

        var signature = new System.Text.StringBuilder(64);
        signature.Append(shownPriority).Append('|');
        foreach (var player in players)
        {
            signature.Append(player.Address).Append(':')
                .Append(Math.Round(player.Distance)).Append(':')
                .Append(Math.Round(player.Health)).Append(';');
        }

        if (_signature != signature.ToString())
        {
            _signature = signature.ToString();
            _priority = shownPriority;
            Rebuild(players, shownPriority);
        }

        if (!IsVisible)
            Show();

        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
        double sy = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;
        Left = rect.X / sx + MarginDip;
        Top = rect.Y / sy + MarginDip;
        Width = WidthDip;
    }

    private void Rebuild(List<EspPlayer> players, long priority)
    {
        _rows.Children.Clear();

        var header = new TextBlock
        {
            Text = priority != 0 ? "PLAYERS - TARGET LOCKED" : "PLAYERS",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Tertiary,
            Margin = new Thickness(8, 2, 8, 4),
        };
        _rows.Children.Add(header);

        foreach (var player in players)
        {
            bool selected = priority != 0 && player.Address == priority;
            _rows.Children.Add(BuildRow(player, selected));
        }
    }

    private Border BuildRow(EspPlayer player, bool selected)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(player.Name) ? "?" : player.Name,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Primary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(name, 0);
        grid.Children.Add(name);

        var numbers = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 0, 0),
        };
        numbers.Children.Add(new TextBlock
        {
            Text = $"{Math.Round(player.Distance)}m",
            FontSize = 11,
            Foreground = Secondary,
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        numbers.Children.Add(new TextBlock
        {
            Text = $"{Math.Round(player.Health)} hp",
            FontSize = 10,
            Foreground = Tertiary,
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        Grid.SetColumn(numbers, 1);
        grid.Children.Add(numbers);

        var row = new Border
        {
            Background = selected ? RowSelected : Brushes.Transparent,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 1, 0, 1),
            Cursor = Cursors.Hand,
            Tag = new Target(player.Address, player.Name),
            Child = grid,
        };
        row.MouseEnter += (_, _) => { if (!selected) row.Background = RowHover; };
        row.MouseLeave += (_, _) => { if (!selected) row.Background = Brushes.Transparent; };
        row.MouseLeftButtonUp += OnRowClicked;
        return row;
    }

    private void OnRowClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: Target target })
        {
            CheatHost.SetPriorityTarget(target.Address, target.Name);
            e.Handled = true;
        }
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
}
