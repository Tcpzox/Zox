using Microsoft.Win32;

namespace Zox.Core.Tweaks;

public static partial class TweakSet
{
    private static readonly TweakDefinition[] Wallpaper =
    [
        // ---------------------------------------------------- wallpaper
        new()
        {
            Id = "wallpaper-quality",
            Title = "Lossless wallpaper quality",
            Description = "Stop Windows recompressing your wallpaper as JPEG.",
            Category = "Wallpaper",
            Values = [new(Desktop, "JPEGImportQuality", "100", null)],
        },
    ];
}
