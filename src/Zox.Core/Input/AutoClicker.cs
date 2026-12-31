namespace Zox.Core.Input;

/// <summary>
/// The two ways the auto clicker responds to its hotkey.
///
/// Labels, not an enum: the choice is stored in settings.json as text and shown
/// in a combo box, and <see cref="Zox.Core.Storage.ZoxSettings.Normalize"/>
/// needs a known set to fall back to if the file was edited by hand.
/// </summary>
public static class AutoClickerModes
{
    /// <summary>Press once to start, press again to stop.</summary>
    public const string Toggle = "Press to start and stop";

    /// <summary>Click only while the hotkey is physically held.</summary>
    public const string Hold = "Click while held";

    public static readonly string[] Labels = [Toggle, Hold];

    public static string DefaultLabel => Toggle;

    public static bool IsKnown(string? label) => label is Toggle or Hold;

    public static bool IsHold(string? label) => label == Hold;
}

/// <summary>
/// Whether the clicker should be clicking right now, as a pure state machine.
///
/// The hook layer only needs the answer, so the rule lives here where it can be
/// tested: hold mode is a plain "is the key down" question, toggle mode flips on
/// each real press.
///
/// AUTO-REPEAT IS THE TRAP. Holding a key makes Windows send WM_KEYDOWN over and
/// over, and a toggle that acted on each one would flip dozens of times a
/// second — clicking out of control on a feature the user thinks is one press.
/// <see cref="OnKeyDown"/> therefore ignores a press while the key is already
/// held; only a real release re-arms it.
/// </summary>
public sealed class ClickerState
{
    private bool _keyHeld;

    public ClickerState(bool holdMode) => HoldMode = holdMode;

    /// <summary>True when the hotkey's release should stop the clicking.</summary>
    public bool HoldMode { get; }

    /// <summary>True while clicks are being sent.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Report a hotkey press; returns the new active state.</summary>
    public bool OnKeyDown()
    {
        if (_keyHeld)
            return IsActive;    // auto-repeat, not a new press

        _keyHeld = true;
        IsActive = HoldMode || !IsActive;
        return IsActive;
    }

    /// <summary>Report a hotkey release; returns the new active state.</summary>
    public bool OnKeyUp()
    {
        if (!_keyHeld)
            return IsActive;

        _keyHeld = false;
        if (HoldMode)
            IsActive = false;

        return IsActive;
    }

    /// <summary>Forget everything — used when the hotkey or mode changes.</summary>
    public void Reset()
    {
        _keyHeld = false;
        IsActive = false;
    }
}

/// <summary>
/// The auto clicker's numbers and its hotkey's name. Nothing here talks to
/// Win32; the hook and the click thread live in <c>Zox.App</c>.
/// </summary>
public static class AutoClicker
{
    public const int MinCps = 1;

    /// <summary>
    /// Raised from 20 to 100 on request. The floor of 1 ms between clicks in
    /// <see cref="IntervalMs"/> is what actually caps the loop, so 100 is the
    /// highest rate this implementation can honour.
    /// </summary>
    public const int MaxCps = 100;
    public const int DefaultCps = 8;

    /// <summary>F6: a key that is not WASD, not a game action, and not a
    /// Windows shortcut.</summary>
    public const int DefaultHotkey = 0x75;

    public static int ClampCps(int cps) => Math.Clamp(cps, MinCps, MaxCps);

    /// <summary>
    /// Milliseconds between clicks. Integer division is deliberate: it can only
    /// make the clicker slower than asked, never faster, and a loop that sleeps
    /// 0 ms would spin a core while clicking far above the requested rate.
    /// </summary>
    public static int IntervalMs(int cps) => Math.Max(1, 1000 / ClampCps(cps));

    /// <summary>
    /// A virtual-key code as something a person recognises — "F6", "E", "Space".
    /// Anything exotic falls back to its hex code, which is still specific enough
    /// to tell two bindings apart.
    /// </summary>
    public static string KeyName(int virtualKey)
    {
        if (virtualKey <= 0)
            return "None";

        if (virtualKey is >= 0x70 and <= 0x87)
            return $"F{virtualKey - 0x6F}";

        if (virtualKey is >= 0x41 and <= 0x5A)
            return ((char)virtualKey).ToString();

        if (virtualKey is >= 0x30 and <= 0x39)
            return ((char)virtualKey).ToString();

        return virtualKey switch
        {
            0x01 => "LMB",
            0x02 => "RMB",
            0x04 => "MMB",
            0x05 => "M4",
            0x06 => "M5",
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x10 => "Shift",
            0x11 => "Ctrl",
            0x12 => "Alt",
            0x14 => "Caps Lock",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "Page Up",
            0x22 => "Page Down",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2D => "Insert",
            0x2E => "Delete",
            0xA0 or 0xA1 => "Shift",
            0xA2 or 0xA3 => "Ctrl",
            0xA4 or 0xA5 => "Alt",
            _ => $"0x{virtualKey:X2}",
        };
    }
}
