using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Zox.Core.Flags;

namespace Zox.App.Pages;

/// <summary>
/// Presentation wrapper for <see cref="FlagEntry"/>. Keeps selection and the
/// status/offset label in the view layer so Zox.Core stays a plain model, and
/// raises change notifications so the table updates live during an inject.
///
/// The status colours live here rather than in XAML because they are a
/// function of the enum: one table, one place to change a shade, and a row
/// that has just been re-injected picks up the new brush with the new label.
/// </summary>
public sealed class FlagRow : INotifyPropertyChanged
{
    public FlagRow(FlagEntry entry) => Entry = entry;

    public FlagEntry Entry { get; }

    public string Name => Entry.Name;
    public string Type => Entry.Type;

    /// <summary>
    /// Editable in place. The rule lives on the model
    /// (<see cref="FlagEntry.SetValue"/>): re-infer the type off the new value
    /// and mark the flag Pending, since whatever is in the process is stale.
    /// </summary>
    public string Value
    {
        get => Entry.Value;
        set
        {
            if (Entry.Value == value)
                return;
            Entry.SetValue(value);
            Raise(nameof(Value));
            Raise(nameof(Type));
            RaiseStatus();
        }
    }

    public string StatusLabel => FlagStatusText.Label(Entry.Status);

    /// <summary>
    /// The status dot, with its gap baked in so an empty value leaves no hole.
    /// A pending row shows just the em dash: a dot beside the placeholder put a
    /// bullet in every row of an 800-row table and made "no state yet" look
    /// like a state.
    /// </summary>
    public string StatusDot => Entry.Status == FlagStatus.Pending
        ? string.Empty
        : "•\u00A0\u00A0";

    /// <summary>Pill fill — the status colour at ~14% opacity.</summary>
    public Brush StatusBackground => StatusPalette.Background(Entry.Status);

    /// <summary>Pill text — the status colour at full strength.</summary>
    public Brush StatusForeground => StatusPalette.Foreground(Entry.Status);

    public string OffsetLabel => Entry.Offset is { } o
        ? "0x" + o.ToString("x")
        : (Entry.Status == FlagStatus.NoOffset ? "—" : "");

    public string Detail => Entry.Detail ?? "";

    /// <summary>Drives the tooltip so an empty Detail does not open a blank box.</summary>
    public bool HasDetail => !string.IsNullOrWhiteSpace(Entry.Detail);

    private bool _selected = true;
    public bool Selected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; Raise(); } }
    }

    /// <summary>Pull the transient fields back out of the model after an inject.</summary>
    public void RefreshFromModel()
    {
        RaiseStatus();
        Raise(nameof(OffsetLabel));
        Raise(nameof(Detail));
        Raise(nameof(HasDetail));
        Raise(nameof(Value));
    }

    private void RaiseStatus()
    {
        Raise(nameof(StatusLabel));
        Raise(nameof(StatusDot));
        Raise(nameof(StatusBackground));
        Raise(nameof(StatusForeground));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One status → one colour pair. Pending is deliberately quiet: it is the
/// resting state of every freshly imported flag, and colouring it like a
/// failure would make a healthy list look broken.
///
/// The colours are READ FROM THE THEME, not restated here. This used to be a
/// private GitHub-flavoured set (#3FB950 / #F85149 / #D29922 / #DB6D28 /
/// #8B949E) that matched nothing in ZoxTheme.xaml, so the Status column was a
/// second, slightly different status palette sitting next to the real one.
/// Token leak: one system, one place a status colour is decided.
/// </summary>
internal static class StatusPalette
{
    /// <summary>Pill fill: the status colour at ~15%.</summary>
    private const byte FillAlpha = 0x26;

    private static readonly Pair Ok = Pair.FromTheme("StatusSuccessBrush", 0x4A, 0xDE, 0x9A);
    private static readonly Pair Fail = Pair.FromTheme("StatusErrorBrush", 0xFF, 0x6B, 0x6B);
    private static readonly Pair Warn = Pair.FromTheme("StatusWarningBrush", 0xF5, 0xB0, 0x3D);
    private static readonly Pair Quiet = Pair.FromTheme("StatusNeutralBrush", 0x94, 0xA3, 0xB8);

    public static Brush Foreground(FlagStatus status) => Pick(status).Text;

    public static Brush Background(FlagStatus status) => Pick(status).Fill;

    private static Pair Pick(FlagStatus status) => status switch
    {
        FlagStatus.Ok => Ok,
        // Roblox overwrote the value: a warning, not a hard failure.
        FlagStatus.Reverted => Warn,
        // Rejected by the engine and Unsafe (blocked by the value guards) are
        // failures; Skipped is deliberate and stays neutral like Pending.
        FlagStatus.Rejected => Fail,
        FlagStatus.Unsafe => Fail,
        _ => Quiet,
    };

    private sealed record Pair(Brush Text, Brush Fill)
    {
        public static Pair FromTheme(string key, byte r, byte g, byte b)
        {
            var color = Application.Current?.TryFindResource(key) is SolidColorBrush themed
                ? themed.Color
                : Color.FromRgb(r, g, b);

            return new Pair(
                Frozen(color),
                Frozen(Color.FromArgb(FillAlpha, color.R, color.G, color.B)));
        }

        private static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
