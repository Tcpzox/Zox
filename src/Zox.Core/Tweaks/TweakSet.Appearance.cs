using Microsoft.Win32;

namespace Zox.Core.Tweaks;

public static partial class TweakSet
{
    private static readonly TweakDefinition[] Appearance =
    [
        // ---------------------------------------------------- appearance
        new()
        {
            Id = "transparency",
            Title = "Disable transparency effects",
            Description = "Flatter windows, and less work for the GPU to composite them.",
            Category = "Appearance",
            Values = [new(Personalize, "EnableTransparency", "0", "1")],
        },
        new()
        {
            Id = "animations",
            Title = "Disable minimize/maximize animations",
            Description = "Windows stops animating windows as they minimize and restore. Sign out and back in to see it.",
            Category = "Appearance",
            NeedsRestart = true,
            Values = [new(WindowMetrics, "MinAnimate", "0", "1", RegistryValueKind.String)],
        },
        new()
        {
            Id = "dark-mode-apps",
            Title = "Dark mode for legacy apps",
            Description = "Ask apps that support it to draw dark even when Windows is light.",
            Category = "Appearance",
            Values = [new(Personalize, "AppsUseLightTheme", "0", "1")],
        },
        new()
        {
            Id = "taskbar-search",
            Title = "Hide the taskbar search box",
            Description = "A plain search icon instead of a search box.",
            Category = "Appearance",
            Values = [new(Search, "SearchboxTaskbarMode", "1", "2")],
        },
        new()
        {
            Id = "taskbar-align-left",
            Title = "Align taskbar to the left",
            Description = "Moves the Windows 11 taskbar buttons from the centre to the left, as Windows 10 had them.",
            Category = "Appearance",
            // TaskbarAl is ALIGNMENT (0 = left, 1 = centre), not button
            // grouping. Grouping is TaskbarGlomLevel, a different value this
            // tweak must not pretend to set.
            Values = [new(Advanced, "TaskbarAl", "0", "1")],
        },
        new()
        {
            Id = "widgets",
            Title = "Disable the widgets board",
            Description = "Removes the weather/widgets button and the news feed behind it.",
            Category = "Appearance",
            Values =
            [
                new(Dsh, "AllowNewsAndInterests", "0", "1"),
                new(Advanced, "TaskbarDa", "0", "1"),
            ],
        },
        new()
        {
            Id = "startup-delay",
            Title = "Remove the startup app delay",
            Description = "Explorer waits a few seconds before launching startup apps. This " +
                          "removes that wait.",
            Category = "Appearance",
            Values = [new(ExplorerSerialize, "StartupDelayInMSec", "0", null)],
        },
    ];
}
