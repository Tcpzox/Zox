namespace Zox.Core.Input;

/// <summary>
/// What the key macro presses: one keyboard key, or a mouse button.
///
/// Labels, not an enum: the choice is stored in settings.json as text and shown
/// in a combo box, and <see cref="Zox.Core.Storage.ZoxSettings.Normalize"/> needs
/// a known set to fall back to when the file was edited by hand.
/// </summary>
public static class KeyMacroTargets
{
    public const string Keyboard = "Keyboard key";
    public const string LeftMouse = "Left mouse";
    public const string RightMouse = "Right mouse";

    public static readonly string[] Labels = [Keyboard, LeftMouse, RightMouse];

    public static string DefaultLabel => Keyboard;

    public static bool IsKnown(string? label) => Array.IndexOf(Labels, label) >= 0;

    public static bool IsMouse(string? label) => label is LeftMouse or RightMouse;

    public static bool IsRightMouse(string? label) => label == RightMouse;
}

/// <summary>The two ways one macro press behaves.</summary>
public static class KeyMacroModes
{
    /// <summary>Hold the key down, release it, then wait for the next press.</summary>
    public const string Hold = "Hold, then release";

    /// <summary>Tap the key as fast as the interval allows.</summary>
    public const string Spam = "Spam (tap)";

    /// <summary>Hold W and tap Space: the reference client's walkhop.</summary>
    public const string Walkhop = "Walkhop (hold W, tap Space)";

    public static readonly string[] Labels = [Hold, Spam, Walkhop];

    public static string DefaultLabel => Hold;

    public static bool IsKnown(string? label) => label is Hold or Spam or Walkhop;

    public static bool IsSpam(string? label) => label == Spam;

    public static bool IsWalkhop(string? label) => label == Walkhop;

    /// <summary>W — the forward key the walkhop holds.</summary>
    public const int WalkKey = 0x57;

    /// <summary>Space — the key the walkhop taps.</summary>
    public const int JumpKey = 0x20;
}

/// <summary>
/// The key macro's numbers, its hotkey and the timing plan a worker loop runs.
///
/// Nothing here talks to Win32; the hook and the send loop live in
/// <c>Zox.App/KeyMacroService.cs</c>. The plan is a pure function so the
/// "hold for Y every Z seconds" rule is testable without a keyboard.
/// </summary>
public static class KeyMacro
{
    /// <summary>F7: not WASD, not a game action, not a Windows shortcut.</summary>
    public const int DefaultHotkey = 0x76;

    /// <summary>E: a key most games already use for an action.</summary>
    public const int DefaultKey = 0x45;

    public const int MinHoldMs = 20;
    public const int MaxHoldMs = 10_000;
    public const int DefaultHoldMs = 150;

    public const int MinIntervalMs = 20;
    public const int MaxIntervalMs = 60_000;
    public const int DefaultIntervalMs = 1000;

    /// <summary>A spam tap is long enough for the game to see a key down and up.</summary>
    private const int SpamTapMs = 15;

    public static int ClampHoldMs(int value) => Math.Clamp(value, MinHoldMs, MaxHoldMs);

    public static int ClampIntervalMs(int value) =>
        Math.Clamp(value, MinIntervalMs, MaxIntervalMs);

    /// <summary>
    /// The time the key stays down and the time it stays up, for one cycle.
    ///
    /// Hold mode holds for Y unless that is longer than the interval, in which
    /// case the interval wins — a hold longer than the gap would never release
    /// the key. Spam mode always taps briefly; the rest of the interval is the
    /// gap. Both gaps have a floor so a 20 ms interval cannot spin a core with
    /// a zero-length wait.
    /// </summary>
    public static (int DownMs, int UpMs) Phases(bool spam, int holdMs, int intervalMs)
    {
        int interval = ClampIntervalMs(intervalMs);
        int hold = ClampHoldMs(holdMs);

        int down = spam ? Math.Min(SpamTapMs, interval) : Math.Min(hold, interval);
        int up = Math.Max(5, interval - down);
        return (Math.Max(1, down), up);
    }
}
