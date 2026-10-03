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

    // ---- skin ----
    /// <summary>
    /// User-chosen window background image. Empty (the default) means "use the
    /// background shipped with the app". A relative path is resolved against
    /// <see cref="AppPaths.Root"/>, so a skin picked later survives the original
    /// file being moved or deleted from wherever it was browsed from.
    /// </summary>
    public string BackgroundImagePath { get; set; } = "";

    /// <summary>
    /// How strongly the background shows through, 0..1. The shipped artwork is
    /// bright enough to fight the foreground text, so the default is well under
    /// half. Set to 0 for a flat window.
    /// </summary>
    public double BackgroundOpacity { get; set; } = 0.35;

    // ---- motion ----
    /// <summary>
    /// Master switch for every animation in the app.
    ///
    /// Off means pages swap instantly and windows appear already resolved. It
    /// is a real user need — animation-sickness, and plain preference — so it
    /// has to be a setting rather than a build flag. Turning it off must leave
    /// every element fully visible: see <c>Motion.Enter</c>, which is where
    /// the trap lives.
    /// </summary>
    public bool AnimationsEnabled { get; set; } = true;

    /// <summary>
    /// How long one transition takes, in milliseconds.
    ///
    /// A single knob rather than per-effect timings: the whole point of
    /// <c>Motion</c> is that every window and page speaks the same timing, and
    /// splitting it per effect is how three copies of the same stagger table
    /// drift apart. Clamped to something that still reads as motion.
    /// </summary>
    public int AnimationDurationMs { get; set; } = 560;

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
        BackgroundImagePath ??= "";
        // NaN would survive Math.Clamp's comparisons and reach Opacity, which
        // throws on a non-finite value — guard it explicitly.
        if (double.IsNaN(BackgroundOpacity))
            BackgroundOpacity = 0.35;
        BackgroundOpacity = Math.Clamp(BackgroundOpacity, 0.0, 1.0);
        AnimationDurationMs = Math.Clamp(AnimationDurationMs, 80, 3000);
    }
}
