namespace Zox.Core.Cheats;

/// <summary>
/// Triggerbot: click the left mouse button while another player is under the
/// crosshair. The target finder is the aimbot's (same player read, same
/// projection); the only difference is the tiny circle around the cursor and
/// the cooldown between clicks.
/// </summary>
public static class Triggerbot
{
    /// <summary>F2 - free key next to the other input toggles.</summary>
    public const int DefaultHotkey = 0x71;

    public const float MinRadius = 0f;
    public const float MaxRadius = 100f;
    public const float DefaultRadius = 6f;

    public const int MinCooldownMs = 50;
    public const int MaxCooldownMs = 1000;
    public const int DefaultCooldownMs = 120;

    public static float ClampRadius(float radius) =>
        float.IsFinite(radius) ? Math.Clamp(radius, MinRadius, MaxRadius) : DefaultRadius;

    public static int ClampCooldownMs(int ms) =>
        Math.Clamp(ms, MinCooldownMs, MaxCooldownMs);
}
