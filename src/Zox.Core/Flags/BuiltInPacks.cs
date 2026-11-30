namespace Zox.Core.Flags;

/// <summary>One shipped flag bundle, applied as a merge into the user's list.</summary>
/// <param name="Id">Stable id, used in log lines and tests.</param>
/// <param name="Name">Label on the Presets card.</param>
/// <param name="Description">What the pack does, in the user's words.</param>
/// <param name="Flags">The flags to merge.</param>
public sealed record FlagPack(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<FlagEntry> Flags);

/// <summary>
/// FastFlag bundles Zox ships with, so a user does not have to find and type
/// a working set by hand.
///
/// The only pack here is a verified low-graphics allowlist, checked against
/// Roblox's own FFlag list. It is reproduced deliberately: those flags were
/// already tested against real clients, which is exactly what a hand-typed
/// list usually is not. It is a
/// LOW-GRAPHICS pack — texture quality, grass, CSG LOD and MSAA are turned
/// down to buy frame time — so the card says so instead of calling it "FPS
/// boost" and letting people be surprised by the visuals.
///
/// The list is code, not a remote file: a downloaded preset would let somebody
/// else decide which flags Zox writes. Nothing here is a memory offset; these
/// are the same client flags a user could type into the Flag Editor.
/// </summary>
public static class BuiltInPacks
{
    private static FlagEntry Bool(string name, string value) =>
        new(name, value, "bool");

    private static FlagEntry Int(string name, string value) =>
        new(name, value, "int");

    /// <summary>The shipped packs, in display order.</summary>
    public static IReadOnlyList<FlagPack> All { get; } =
    [
        new(
            Id: "performance",
            Name: "Performance pack",
            Description: "17 flags that lower texture detail, grass, CSG level-of-detail " +
                         "and MSAA to buy frame time. Visuals get simpler; this is not a " +
                         "free FPS button.",
            Flags:
            [
                Bool("FFlagHandleAltEnterFullscreenManually", "False"),
                Bool("FFlagDebugGraphicsPreferD3D11", "True"),
                Bool("FFlagDebugGraphicsPreferVulkan", "False"),
                Bool("FFlagDebugGraphicsPreferOpenGL", "False"),
                Int("FIntDebugForceMSAASamples", "1"),
                Bool("DFFlagTextureQualityOverrideEnabled", "True"),
                Int("DFIntTextureQualityOverride", "0"),
                Int("DFIntDebugFRMQualityLevelOverride", "1"),
                Bool("FFlagDebugSkyGray", "True"),
                Int("FIntFRMMinGrassDistance", "0"),
                Int("FIntFRMMaxGrassDistance", "0"),
                Int("FIntGrassMovementReducedMotionFactor", "0"),
                Bool("DFFlagDebugPauseVoxelizer", "True"),
                Int("DFIntCSGLevelOfDetailSwitchingDistance", "0"),
                Int("DFIntCSGLevelOfDetailSwitchingDistanceL12", "0"),
                Int("DFIntCSGLevelOfDetailSwitchingDistanceL23", "0"),
                Int("DFIntCSGLevelOfDetailSwitchingDistanceL34", "0"),
            ]),
    ];
}
