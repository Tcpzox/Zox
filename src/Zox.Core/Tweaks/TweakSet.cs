using Microsoft.Win32;

namespace Zox.Core.Tweaks;

/// <summary>
/// The tweaks Zox ships with.
///
/// HARDCODED, deliberately. An earlier build fetched a catalog from a GitHub
/// repo, which meant a repository could describe things Zox would then do to
/// the machine. This list is code, reviewed with the code, and a bug report
/// points at a line you can read. There is no sync button and no remote list.
///
/// Transcribed from the owner's ZOX_Windows_Tweaks.md. Where that document
/// says a value should be DELETED on undo rather than set to a "default"
/// number, <c>Off</c> is null here, because Windows' own default is the
/// absence of the value — writing 0 or 1 back would leave the machine in a
/// state it was never in.
///
/// The document's "do not implement" list (Win32PrioritySeparation,
/// NetworkThrottlingIndex, TcpAckFrequency, IRQ and GPU priority keys, the
/// service-disabling packs and so on) is honoured in full. Those are folklore
/// values that change nothing measurable and are very hard to undo correctly.
/// </summary>
public static class TweakSet
{
    private const string Desktop = @"Control Panel\Desktop";
    private const string Mouse = @"Control Panel\Mouse";
    private const string Personalize =
        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string WindowMetrics = @"Control Panel\Desktop\WindowMetrics";
    private const string GameConfigStore = @"System\GameConfigStore";
    private const string GameDvr = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string Advanced =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string Search = @"Software\Microsoft\Windows\CurrentVersion\Search";
    private const string ContentDelivery =
        @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string CloudContent =
        @"Software\Policies\Microsoft\Windows\CloudContent";
    private const string AdvertisingInfo =
        @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo";

    /// <summary>
    /// The Chris Titus Tech WinUtil script, as published on christitus.com.
    ///
    /// It is NOT an official Microsoft tool, and the name says so. Included
    /// because the owner asked for it by name, and it is the one entry here
    /// that is NOT a small reversible change — it downloads and runs a
    /// third-party script. Hence COPY-ONLY: the row copies this command for
    /// the user to run in their own elevated terminal, and Zox itself never
    /// executes it. Zox does not review the script either, which is why the
    /// description says so rather than calling it "official".
    /// </summary>
    public const string OfficialCtt = "irm christitus.com/win | iex";

    /// <summary>Everything Zox can do from the Tweaks tab, in display order.</summary>
    public static IReadOnlyList<TweakDefinition> All { get; } =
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
            Description = "Worth testing on your own GPU — it wins for some people and loses for others.",
            Category = "Gaming",
            OpensSettingsPage = "ms-settings:display-advancedgraphics",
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

        // ---------------------------------------------------- performance
        new()
        {
            Id = "high-performance-plan",
            Title = "High performance power plan",
            Description = "Stops Windows from dropping the CPU clock between frames.",
            Category = "Performance",
            Command = "powercfg /setactive SCHEME_MIN",
            CommandRevert = "powercfg /setactive SCHEME_BALANCED",
        },
        new()
        {
            Id = "user-presence-qos",
            Title = "Disable User Presence QoS",
            Description = "Stops Windows throttling the client to save power while you are at it.",
            Category = "Performance",
            NeedsRestart = true,
            // HKLM on purpose: this one genuinely is machine-wide, and is the
            // only registry tweak outside HKCU. (It is not the only thing that
            // needs elevation — the netsh resets do too.)
            Values =
            [
                new(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling",
                    "DisableUserPresenceQos", "1", null,
                    RegistryValueKind.DWord, IsMachineWide: true),
            ],
        },

        // ---------------------------------------------------- network
        new()
        {
            Id = "flush-dns",
            Title = "Flush DNS cache",
            Description = "Clears the resolved-name cache. Do it when a site resolves wrong.",
            Category = "Network",
            Command = "ipconfig /flushdns",
            CommandRevert = null,
        },
        new()
        {
            Id = "delivery-optimization",
            Title = "Delivery Optimization sharing",
            Description = "Stop other PCs on your network downloading your updates.",
            Category = "Network",
            OpensSettingsPage = "ms-settings:delivery-optimization",
        },
        new()
        {
            Id = "winsock-reset",
            Title = "Reset Winsock",
            Description = "Rebuilds the network stack. Reboot afterwards.",
            Category = "Network",
            NeedsRestart = true,
            Command = "netsh winsock reset",
            CommandRevert = null,
        },
        new()
        {
            Id = "tcpip-reset",
            Title = "Reset TCP/IP",
            Description = "Rebuilds the TCP/IP stack. Reboot afterwards.",
            Category = "Network",
            NeedsRestart = true,
            Command = "netsh int ip reset",
            CommandRevert = null,
        },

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

        // ---------------------------------------------------- background noise
        // Not folklore: each stops a real background surface Windows runs.
        new()
        {
            Id = "suggested-apps",
            Title = "Disable suggested apps and tips",
            Description = "Stops Windows suggesting apps and showing tips on Start and lock screen.",
            Category = "Appearance",
            Values =
            [
                new(ContentDelivery, "ContentDeliveryAllowed", "0", "1"),
                new(ContentDelivery, "OemPreInstalledAppsEnabled", "0", "1"),
                new(ContentDelivery, "PreInstalledAppsEnabled", "0", "1"),
                new(ContentDelivery, "SilentInstalledAppsEnabled", "0", "1"),
                new(ContentDelivery, "SubscribedContent-338388Enabled", "0", "1"),
                new(ContentDelivery, "SubscribedContent-338389Enabled", "0", "1"),
                new(ContentDelivery, "SubscribedContent-310093Enabled", "0", "1"),
                new(ContentDelivery, "SystemPaneSuggestionsEnabled", "0", "1"),
                new(CloudContent, "DisableSoftLanding", "1", null),
                new(CloudContent, "DisableWindowsSpotlightFeatures", "1", null),
            ],
        },
        new()
        {
            Id = "advertising-id",
            Title = "Disable advertising ID",
            Description = "Apps stop being handed an identifier for ad targeting.",
            Category = "Privacy",
            Values = [new(AdvertisingInfo, "Enabled", "0", "1")],
        },
        new()
        {
            Id = "narrator-hotkey",
            Title = "Disable the Narrator shortcut key",
            Description = "Stops Win+Ctrl+Enter from starting Narrator mid-game. Narrator itself is unchanged.",
            Category = "Gaming",
            // WinEnterLaunchEnabled is the documented shortcut switch under
            // Narrator\NoRoam (1 = on, the stock value). The previous entry
            // wrote a value that does not exist (Narrator\...\RapidOCR).
            Values =
            [
                new(@"Software\Microsoft\Narrator\NoRoam", "WinEnterLaunchEnabled", "0", "1"),
            ],
        },
        new()
        {
            Id = "thumbnail-cache",
            Title = "Always show icons, never thumbnails",
            Description = "Explorer stops generating thumbnail previews — snappier folders on low-end machines.",
            Category = "Appearance",
            Values = [new(Advanced, "IconsOnly", "1", "0")],
        },

        // ---------------------------------------------------- wallpaper
        new()
        {
            Id = "wallpaper-quality",
            Title = "Lossless wallpaper quality",
            Description = "Stop Windows recompressing your wallpaper as JPEG.",
            Category = "Wallpaper",
            Values = [new(Desktop, "JPEGImportQuality", "100", null)],
        },

        // ---------------------------------------------------- third party
        // CTT is COPY-ONLY, on purpose. Running "irm christitus.com/win | iex"
        // from inside Zox means a downloaded-and-executed remote script is on
        // Zox's record, and that is exactly the behaviour antivirus
        // heuristics flag — the owner has watched it happen. The user copies
        // the command and runs it in their own elevated terminal instead.
        new()
        {
            Id = "official-ctt",
            Title = "CTT WinUtil script (copy command)",
            Description = "Copies Chris Titus Tech's community tweak script command — Zox "
                          + "does not review or run it. Open a terminal as administrator, "
                          + "paste, press Enter.",
            Category = "Third party",
            Command = OfficialCtt,
            CommandRevert = null,
            CopyCommandOnly = true,
        },
    ];
}