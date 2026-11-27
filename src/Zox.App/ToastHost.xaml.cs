using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Zox.App;

/// <summary>What a toast is reporting. Only the dot changes colour.</summary>
public enum ToastKind
{
    Info,
    Ok,
    Warn,
    Error,
}

/// <summary>
/// The toast surface: one message at a time, a X to close it, and a three
/// second auto-close.
///
/// A new message REPLACES the one on screen rather than stacking - a second
/// toast arriving during an injection would otherwise leave two competing
/// results in the corner. Replacing also restarts the three-second clock, so
/// the message the user is actually reading gets its full time.
///
/// Hosts register themselves while they are loaded, so a page or the hub never
/// needs to know which window is up: <see cref="Show"/> picks the visible host
/// in the active window and falls back to the most recently registered one.
///
/// Every action still writes its full detail into the page's own status line;
/// the toast is the glanceable version, not a replacement for that record.
/// </summary>
public partial class ToastHost : UserControl
{
    /// <summary>How long a toast stays up. Long enough to read a count, short
    /// enough to never sit over the table.</summary>
    private const int AutoCloseMs = 3000;

    private static readonly List<ToastHost> Live = new();

    private DispatcherTimer? _timer;

    /// <summary>Bumped on every change so a stale animation completion can
    /// never hide the toast that replaced it.</summary>
    private int _generation;

    public ToastHost()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            if (!Live.Contains(this))
                Live.Add(this);
        };

        Unloaded += (_, _) =>
        {
            Live.Remove(this);
            _timer?.Stop();
            _timer = null;
        };
    }

    /// <summary>True while the card is on screen. Exposed so the off-screen
    /// review harness can prove the three-second auto-close without poking at
    /// private template parts.</summary>
    public bool IsShowing => Card.Visibility == Visibility.Visible;

    /// <summary>Show a message, replacing whatever is on screen.</summary>
    public static void Show(string message, ToastKind kind = ToastKind.Info)
    {
        // Off by default (Settings → Motion → Notifications): the toast is a
        // convenience over the status line, and this is the only gate every
        // call site goes through.
        if (!App.Settings.ToastsEnabled)
            return;

        if (string.IsNullOrWhiteSpace(message))
            return;

        Target()?.Present(message.Trim(), kind);
    }

    private static ToastHost? Target()
    {
        ToastHost? fallback = null;

        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var host = Live[i];
            if (!host.IsVisible)
                continue;

            fallback ??= host;

            if (Window.GetWindow(host) is { IsActive: true })
                return host;
        }

        return fallback;
    }

    private void Present(string message, ToastKind kind)
    {
        _generation++;
        _timer?.Stop();
        _timer = null;

        Message.Text = message;
        Dot.Foreground = Tone(kind);

        bool wasHidden = Card.Visibility != Visibility.Visible;
        Card.Visibility = Visibility.Visible;

        // An already-visible toast just swaps its text. Re-running the
        // entrance for every message made a burst of results blink.
        if (wasHidden)
            Motion.Enter(Card, delayMs: 0, blurRadius: 0, rise: 8);

        int generation = _generation;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AutoCloseMs) };
        _timer.Tick += (_, _) =>
        {
            if (generation == _generation)
                Dismiss();
        };
        _timer.Start();
    }

    private Brush Tone(ToastKind kind) => (kind switch
    {
        ToastKind.Ok => TryFindResource("StatusSuccessBrush"),
        ToastKind.Warn => TryFindResource("StatusWarningBrush"),
        ToastKind.Error => TryFindResource("StatusErrorBrush"),
        _ => TryFindResource("TextTertiary"),
    } as Brush) ?? Brushes.Gray;

    private void OnClose(object sender, RoutedEventArgs e) => Dismiss();

    private void Dismiss()
    {
        int generation = ++_generation;

        _timer?.Stop();
        _timer = null;

        if (Card.Visibility != Visibility.Visible)
            return;

        Motion.Exit(Card, () =>
        {
            if (generation == _generation)
                Card.Visibility = Visibility.Collapsed;
        }, blurRadius: 0, drift: 4);
    }
}
