namespace Zox.Core.Storage;

/// <summary>
/// User-adjustable settings. Defaults are a direct port of vanta_injector.py
/// DEFAULT_SETTINGS so behavior matches the proven v3.1 engine.
/// </summary>
public sealed class ZoxSettings
{
    // ---- write engine ----
    /// <summary>Bool writes: 1 byte (char) or 4 bytes (int32).</summary>
    public int BoolSize { get; set; } = 1;

    /// <summary>Strict settle-and-recheck after each write.</summary>
    public bool VerifyWrites { get; set; } = false;

    /// <summary>VirtualProtectEx fallback when a plain write fails.</summary>
    public bool VpexBypass { get; set; } = true;

    /// <summary>Milliseconds between queued write jobs.</summary>
    public int ProxyDelayMs { get; set; } = 3;

    /// <summary>Milliseconds between flag writes in sequential flows.</summary>
    public int WriteDelayMs { get; set; } = 20;

    /// <summary>Log batch size during injection.</summary>
    public int BatchSize { get; set; } = 50;

    // ---- re-assert sweeper ----
    public bool ReassertEnabled { get; set; } = true;

    /// <summary>Re-assert with no 30 s expiry.</summary>
    public bool ReassertForever { get; set; } = false;

    public int ReassertIntervalMs { get; set; } = 1200;

    // ---- offsets / injection ----
    /// <summary>Rescue missing flags via fuzzy offset matching.</summary>
    public bool FuzzyOffsets { get; set; } = true;

    /// <summary>Inject automatically when Roblox appears.</summary>
    public bool AutoInject { get; set; } = false;

    // ---- launcher (populated in later phases) ----
    /// <summary>Selected bootstrapper source id (roblox/voidstrap/frostap/custom).</summary>
    public string LaunchSource { get; set; } = "roblox";

    /// <summary>Custom RobloxPlayerBeta.exe path when LaunchSource == "custom".</summary>
    public string CustomRobloxPath { get; set; } = "";

    /// <summary>Clamp out-of-range values back into safe bounds.</summary>
    public void Normalize()
    {
        BoolSize = BoolSize == 4 ? 4 : 1;
        ProxyDelayMs = Math.Clamp(ProxyDelayMs, 0, 1000);
        WriteDelayMs = Math.Clamp(WriteDelayMs, 0, 10_000);
        BatchSize = Math.Clamp(BatchSize, 1, 1000);
        ReassertIntervalMs = Math.Clamp(ReassertIntervalMs, 200, 60_000);
        LaunchSource = string.IsNullOrWhiteSpace(LaunchSource) ? "roblox" : LaunchSource;
        CustomRobloxPath ??= "";
    }
}
