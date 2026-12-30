using Microsoft.Win32;

namespace Zox.Core.Tweaks;

public static partial class TweakSet
{
    private static readonly TweakDefinition[] Gaming =
    [
        // ---------------------------------------------------- gaming
        new()
        {
            Id = "game-dvr",
            Title = "Disable Game DVR",
            Description = "Stop Windows recording your gameplay in the background.",
            Category = "Gaming",
            Values =
            [
                new(GameConfigStore, "GameDVR_Enabled", "0", "1"),
                new(GameDvr, "AppCaptureEnabled", "0", "1"),
            ],
        },
        new()
        {
            Id = "fullscreen-optimizations",
            Title = "Disable fullscreen optimizations",
            Description = "Ask Windows to hand fullscreen games the raw display path " +
                          "instead of the compositor's borderless swap chain.",
            Category = "Gaming",
            NeedsRestart = true,
            Values = [new(GameConfigStore, "GameDVR_FSEBehaviorMode", "2", null)],
        },
        new()
        {
            Id = "game-mode",
            Title = "Game Mode",
            Description = "Windows' built-in gaming mode. Windows decides it, so Zox opens the page.",
            Category = "Gaming",
            OpensSettingsPage = "ms-settings:gaming-gamemode",
        },
        new()
        {
            Id = "windowed-optimizations",
            Title = "Windowed game optimizations",
            Description = "Lets a windowed game use the GPU properly.",
            Category = "Gaming",
            OpensSettingsPage = "ms-settings:display-advancedgraphics",
        },
        new()
        {
            Id = "hags",
            Title = "Hardware-accelerated GPU scheduling",
            Description = "Moves GPU scheduling into the driver. Worth testing on your own " +
                          "GPU — it wins for some people and loses for others.",
            Category = "Gaming",
            NeedsRestart = true,
            Values =
            [
                new(GraphicsDrivers, "HwSchMode", "2", "1",
                    RegistryValueKind.DWord, IsMachineWide: true),
            ],
        },
        new()
        {
            Id = "startup-apps",
            Title = "Startup apps",
            Description = "Open the startup list. Zox will not pick for you — drivers and audio software matter.",
            Category = "Gaming",
            OpensSettingsPage = "ms-settings:startupapps",
        },

        // ---------------------------------------------------- input
        new()
        {
            Id = "mouse-acceleration",
            Title = "Turn off mouse acceleration",
            Description = "A flat pointer curve, so your aim does not drift as you move.",
            Category = "Input",
            NeedsRestart = true,
            // Windows ships all three values on a clean install, so the undo
            // RESTORES them rather than deleting them: 1 = acceleration on,
            // 6/10 = the stock thresholds. Deleting them (the previous undo)
            // left the key in a state Windows never ships.
            Values =
            [
                new(Mouse, "MouseSpeed", "0", "1", RegistryValueKind.String),
                new(Mouse, "MouseThreshold1", "0", "6", RegistryValueKind.String),
                new(Mouse, "MouseThreshold2", "0", "10", RegistryValueKind.String),
            ],
        },
        new()
        {
            Id = "keyboard-delay",
            Title = "Shortest keyboard repeat delay",
            Description = "Stops the pause before a held key starts repeating. The repeat " +
                          "rate itself is unchanged.",
            Category = "Input",
            Values = [new(Keyboard, "KeyboardDelay", "0", "1", RegistryValueKind.String)],
        },
        new()
        {
            Id = "menu-delay",
            Title = "Instant menus",
            Description = "Removes the ~400 ms delay before menus and submenus open.",
            Category = "Input",
            Values = [new(Desktop, "MenuShowDelay", "0", "400", RegistryValueKind.String)],
        },
        new()
        {
            Id = "foreground-lock",
            Title = "Instant window focus",
            Description = "Removes the wait before the window you just clicked is allowed " +
                          "to take foreground focus. From a community catalog; the " +
                          "performance packs do not set this one.",
            Category = "Input",
            Values = [new(Desktop, "ForegroundLockTimeout", "0", "200000")],
        },
    ];
}
