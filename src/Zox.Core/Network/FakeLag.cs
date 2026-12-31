namespace Zox.Core.Network;

/// <summary>
/// Fake lag / ping spike: delay every outbound Roblox UDP packet by a fixed
/// number of milliseconds while the hotkey is active. The packet is queued in
/// the same WinDivert engine as character desync and reinjected in order, so
/// the server sees the same packets a little later instead of not at all.
/// </summary>
public static class FakeLag
{
    /// <summary>F3 - free key next to the other input toggles.</summary>
    public const int DefaultHotkey = 0x72;

    public const int MinDelayMs = 50;
    public const int MaxDelayMs = 500;
    public const int DefaultDelayMs = 200;

    public static int ClampDelayMs(int ms) => Math.Clamp(ms, MinDelayMs, MaxDelayMs);

    /// <summary>The delay the engine should apply this tick: zero unless the
    /// feature is armed and currently active.</summary>
    public static int EffectiveDelayMs(bool active, int configuredMs) =>
        active ? ClampDelayMs(configuredMs) : 0;
}
