using Microsoft.Win32;

namespace Zox.Core.Tweaks;

public static partial class TweakSet
{
    private static readonly TweakDefinition[] Packs =
    [
        // ---------------------------------------------------- packs
        // The performance page is five category switches. These are the
        // four that describe Windows changes (its custom power plan is left
        // alone on purpose). Each pack is only a list of IDs from this same
        // set, so switching it on does exactly what the member rows do, and
        // its switch shows what Windows says about all of them.
        new()
        {
            Id = "perf-frame-rate",
            Title = "Frame rate optimizations",
            Description = "The FPS category as one switch: Game DVR, visual " +
                          "effects, animations, transparency and thumbnail previews. " +
                          "Power-plan entries stay as their own rows.",
            Category = "Performance packs",
            Includes =
            [
                "game-dvr",
                "visual-effects-performance",
                "animations",
                "transparency",
                "thumbnail-cache",
            ],
        },
        new()
        {
            Id = "perf-latency",
            Title = "Latency reduction",
            Description = "The latency category as one switch: mouse " +
                          "acceleration, key repeat delay, menu delay, the global " +
                          "timer and power throttling.",
            Category = "Performance packs",
            Includes =
            [
                "mouse-acceleration",
                "keyboard-delay",
                "menu-delay",
                "timer-resolution",
                "power-throttling",
            ],
        },
        new()
        {
            Id = "perf-process-offload",
            Title = "Process count off-load",
            Description = "The background category as one switch: widgets, " +
                          "background apps, suggestions, diagnostic data, error reports, " +
                          "the startup delay and the advertising ID.",
            Category = "Performance packs",
            Includes =
            [
                "widgets",
                "background-apps",
                "suggested-apps",
                "smaller-telemetry",
                "error-reporting",
                "startup-delay",
                "advertising-id",
            ],
        },
        new()
        {
            Id = "perf-gpu-profile",
            Title = "GPU performance profile",
            Description = "The GPU category as one switch: hardware GPU " +
                          "scheduling and the fullscreen raw-display path. Vendor " +
                          "driver keys are not written, because they differ per " +
                          "adapter and can pin clocks in ways a game may not want.",
            Category = "Performance packs",
            Includes =
            [
                "hags",
                "fullscreen-optimizations",
            ],
        },
    ];
}
