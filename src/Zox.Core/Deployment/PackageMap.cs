namespace Zox.Core.Deployment;

/// <summary>
/// Where each package's contents are extracted, relative to the version
/// directory. Concept ported from Bloxstrap (MIT, Copyright MaximumADHD).
///
/// HOW THIS TABLE WAS OBTAINED — read before editing:
///
/// Bloxstrap's own RobloxPlayerData.cs declares a map containing exactly ONE
/// entry, { "RobloxApp.zip", "" }. That was wrong to copy. Checking a real
/// install (Voidstrap, %LOCALAPPDATA%\Voidstrap\RblxVersions\version-02c37bc5…)
/// showed RobloxApp.zip holds only FOUR files — RobloxPlayerBeta.exe/.dll,
/// RobloxCrashHandler.exe, COPYRIGHT.txt — and none of content/, shaders/,
/// ssl/, ExtraContent/ or PlatformContent/. Installing only that entry yields
/// an unplayable client.
///
/// So every row below was derived empirically on 2026-10-02 by opening each
/// cached package zip in Voidstrap's Downloads cache and matching its entries
/// against the extracted tree. Representative proofs:
///   content-avatar.zip      (abilities, animations, character.rbxm)
///                         -> content/avatar
///   content-terrain.zip    (materials.json, materialTransitions.json)
///                         -> PlatformContent/pc/terrain
///   content-platform-fonts.zip (NotoSansCJKjp-Regular.otf)
///                         -> PlatformContent/pc/fonts
///   shaders.zip (shaders_*.pack) -> shaders ;  ssl.zip (cacert.pem) -> ssl
///
/// Trust the on-disk evidence over any reference implementation, and re-derive
/// from a fresh install if Roblox reshuffles its layout.
/// </summary>
public static class PackageMap
{
    private static readonly Dictionary<string, string> Map =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // --- binaries, extracted flat into the version directory ---
            ["RobloxApp.zip"] = "",
            ["WebView2.zip"] = "",                      // WebView2Loader.dll

            // --- shared content ---
            ["content-avatar.zip"] = "content/avatar",
            ["content-configs.zip"] = "content/configs",
            ["content-fonts.zip"] = "content/fonts",
            ["content-models.zip"] = "content/models",
            ["content-sky.zip"] = "content/sky",
            ["content-sounds.zip"] = "content/sounds",
            // both texture packages merge into ONE directory
            ["content-textures2.zip"] = "content/textures",
            ["content-textures3.zip"] = "content/textures",

            // --- per-platform content ---
            ["content-terrain.zip"] = "PlatformContent/pc/terrain",
            ["content-platform-fonts.zip"] = "PlatformContent/pc/fonts",
            ["content-platform-dictionaries.zip"] =
                "PlatformContent/pc/shared_compression_dictionaries",

            // --- extra content ---
            ["extracontent-places.zip"] = "ExtraContent/places",
            ["extracontent-luapackages.zip"] = "ExtraContent/LuaPackages",
            ["extracontent-translations.zip"] = "ExtraContent/translations",
            ["extracontent-models.zip"] = "ExtraContent/models",
            ["extracontent-textures.zip"] = "ExtraContent/textures",

            // --- misc ---
            ["shaders.zip"] = "shaders",
            ["ssl.zip"] = "ssl",
        };

    /// <summary>
    /// Packages deliberately NOT in the map, with the reason. Anything absent
    /// from <see cref="Map"/> is skipped at install time, so keeping these out
    /// is the whole point — do not add them.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> IntentionallySkipped =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // the stock bootstrapper binary itself, not install content
            ["RobloxPlayerInstaller.exe"] = "installer executable, never extracted",
            // handled conditionally by RobloxInstaller.EnsureWebView2Async —
            // only extracted when the runtime is actually missing
            ["WebView2RuntimeInstaller.zip"] = "conditional; see RobloxInstaller",
        };

    /// <summary>
    /// Subdirectory for a package, or null when it must NOT be extracted.
    /// Null is a deliberate skip, not "extract to root".
    /// </summary>
    public static string? DirectoryFor(string packageName) =>
        Map.TryGetValue(packageName, out string? dir) ? dir : null;

    /// <summary>True when the package belongs in a normal install.</summary>
    public static bool ShouldExtract(string packageName) =>
        DirectoryFor(packageName) is not null;

    /// <summary>Why a package is skipped, or null if it isn't.</summary>
    public static string? SkipReason(string packageName) =>
        IntentionallySkipped.TryGetValue(packageName, out string? why) ? why : null;

    public static IReadOnlyDictionary<string, string> All => Map;
}