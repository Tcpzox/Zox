namespace Zox.Core.Cheats;

/// <summary>
/// How the aimbot's hotkey behaves. Labels, not an enum: the choice lives in
/// settings.json as text, the UI shows it in a combo box, and
/// <c>ZoxSettings.Normalize</c> needs a known set to fall back to.
/// </summary>
public static class AimModes
{
    /// <summary>Hold the key to aim, release to stop — the safe default.</summary>
    public const string Hold = "Hold";

    /// <summary>Press once to start aiming, press again to stop.</summary>
    public const string Toggle = "Press to toggle";

    public static readonly string[] Labels = [Hold, Toggle];

    public static string DefaultLabel => Hold;

    public static bool IsKnown(string? label) => label is Hold or Toggle;

    public static bool IsToggle(string? label) => label == Toggle;
}

/// <summary>Result of one hotkey poll.</summary>
public readonly record struct AimGateResult(bool Active, bool Pressed);

/// <summary>
/// The aimbot's hotkey rule, separate from the Win32 that reads the key.
///
/// Two modes, the same pair the auto clicker has: hold (aim while the key is
/// down) and toggle (press once to aim, press again to stop).
///
/// AUTO-REPEAT IS THE TRAP HERE TOO. A held key sends key-down repeatedly, so a
/// toggle that acted on every key-down would switch dozens of times a second —
/// the aim would flicker and the user would call it "unstable". Only a real
/// press counts: a key-down while the key is already held is not a press.
/// </summary>
public sealed class AimGate
{
    private bool _keyHeld;
    private bool _toggleActive;

    public bool IsActive => _toggleActive;

    /// <summary>Poll once per tick. <c>Pressed</c> is true only on the rising
    /// edge, which is what hard-lock uses to re-acquire a target.</summary>
    public AimGateResult Update(bool keyDown, bool toggleMode)
    {
        bool pressed = keyDown && !_keyHeld;
        _keyHeld = keyDown;

        if (toggleMode)
        {
            if (pressed)
                _toggleActive = !_toggleActive;
            return new AimGateResult(_toggleActive, pressed);
        }

        _toggleActive = keyDown;
        return new AimGateResult(keyDown, pressed);
    }

    /// <summary>Forget the key state — used when the feature is switched off or
    /// the hotkey is rebound, so the next press is not mistaken for a repeat.</summary>
    public void Reset()
    {
        _keyHeld = false;
        _toggleActive = false;
    }
}
