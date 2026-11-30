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
/// Transcribed from the project's ZOX_Windows_Tweaks.md, then extended with
/// the safe subset of two community catalogs. Where that document says a value should
/// be DELETED on undo rather than set to a "default" number, <c>Off</c> is
/// null here, because Windows' own default is the absence of the value —
/// writing 0 or 1 back would leave the machine in a state it was never in.
///
/// WHAT WAS DELIBERATELY NOT PORTED, and why:
///
///   * The "DO NOT IMPLEMENT AS AUTOMATIC TOGGLES" list (Win32PrioritySeparation,
///     NetworkThrottlingIndex, SystemResponsiveness, TcpAckFrequency, TCPNoDelay,
///     LargeSystemCache and the rest). Those are widely circulated, unvalidated,
///     and a few of them make a machine worse. A unit test enforces the ban.
///   * Service-disabling packs (DiagTrack, SysMain, Xbox services, Windows
///     Update). They are not "small reversible registry values": a stopped
///     service can be left disabled by a crash mid-apply, they break Windows
///     features the user may rely on, and the undo depends on remembering each
///     service's original start type. The entries that matter for gaming are
///     reachable as real, reversible registry toggles instead.
///   * Anything that weakens security or is effectively irreversible on a
///     normal machine: disabling Defender/SmartScreen, account lockout
///     policies, deleting restore points, disabling Windows Update.
///
/// Everything that IS here is one of: a user-scope registry value, a
/// machine-wide registry value that genuinely is machine-wide, a single
/// <c>powercfg</c> setting on the active plan, a power-plan switch, a visible
/// one-way command, or a PACK — a switch over a list of those entries.
///
/// A pack exists because the other apps present a whole category as one
/// switch. It is not a second catalog: its members are the same reviewed
/// entries listed below, and its state is read back from them. That keeps
/// "one switch per category" from becoming "one unreviewed batch script".
///
/// The additional latency entries are here too, as ordinary rows on the page.
/// </summary>
public static class TweakSet
{
    private const string Desktop = @"Control Panel\Desktop";
    private const string Mouse = @"Control Panel\Mouse";
    private const string Keyboard = @"Control Panel\Keyboard";
    private const string Personalize =
        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string WindowMetrics = @"Control Panel\Desktop\WindowMetrics";
    private const string GameConfigStore = @"System\GameConfigStore";
    private const string GameDvr = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string Advanced =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string VisualEffects =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects";
    private const string Search = @"Software\Microsoft\Windows\CurrentVersion\Search";
    private const string ContentDelivery =
        @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string CloudContent =
        @"Software\Policies\Microsoft\Windows\CloudContent";
    private const string AdvertisingInfo =
        @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo";
    private const string BackgroundApps =
        @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications";
    private const string Dsh = @"Software\Microsoft\Windows\CurrentVersion\Dsh";
    private const string ExplorerSerialize =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize";

    // Machine-wide. Each one is a Windows policy or a kernel setting Windows
    // documents; none of them is a value that only exists inside a tweak pack.
    private const string Kernel =
        @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel";
    private const string SessionPower =
        @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";
    private const string PowerThrottling =
        @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling";
    private const string GraphicsDrivers =
        @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string DataCollection =
        @"Software\Policies\Microsoft\Windows\DataCollection";
    private const string ErrorReporting =
        @"Software\Microsoft\Windows\Windows Error Reporting";
    private const string FileSystem =
        @"SYSTEM\CurrentControlSet\Control\FileSystem";
    private const string DnsCache =
        @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters";

    // Windows' own built-in plan GUIDs. The undo target is always a plan that
    // exists on every install, never one Zox created.
    private const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    // USB selective suspend lives under the USB subgroup; the aliases for it
    // are not available on every Windows build, so the GUIDs are used.
    private const string SubUsb = "2a737441-1930-4402-8d77-b2bebba308a3";
    private const string UsbSelectiveSuspend = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";

    /// <summary>
    /// The Chris Titus Tech WinUtil script, as published on christitus.com.
    ///
    /// It is NOT an official Microsoft tool, and the name says so. Included
    /// because the design asked for it by name, and it is the one entry here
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

        // ---------------------------------------------------- performance
        new()
        {
            Id = "high-performance-plan",
            Title = "High performance power plan",
            Description = "Stops Windows from dropping the CPU clock between frames.",
            Category = "Performance",
            PowerPlan = new(HighPerformanceGuid, BalancedGuid),
        },
        new()
        {
            Id = "core-parking",
            Title = "Keep all CPU cores awake",
            Description = "Stops Windows parking idle cores, so a frame spike cannot land on " +
                          "a core that is still waking up.",
            Category = "Performance",
            PowerSetting = new("SUB_PROCESSOR", "CPMINCORES", "100", "0"),
        },
        new()
        {
            Id = "cpu-min-state",
            Title = "Pin minimum processor state",
            Description = "Keeps the CPU at 100% of its minimum state instead of clocking down " +
                          "between frames.",
            Category = "Performance",
            PowerSetting = new("SUB_PROCESSOR", "PROCTHROTTLEMIN", "100", "5"),
        },
        new()
        {
            Id = "usb-selective-suspend",
            Title = "Disable USB selective suspend",
            Description = "Stops Windows suspending the USB bus while you are using a mouse, " +
                          "keyboard or controller.",
            Category = "Performance",
            PowerSetting = new(SubUsb, UsbSelectiveSuspend, "0", "1"),
        },
        new()
        {
            Id = "disk-sleep",
            Title = "Never sleep the disk",
            Description = "Stops the drive spinning down mid-session. Most noticeable on " +
                          "mechanical drives and external storage.",
            Category = "Performance",
            PowerSetting = new("SUB_DISK", "DISKIDLE", "0", "1200"),
        },
        new()
        {
            Id = "power-throttling",
            Title = "Disable power throttling",
            Description = "Stops Windows demoting background apps (including the game's " +
                          "helpers) to low-power cores.",
            Category = "Performance",
            Values =
            [
                new(PowerThrottling, "PowerThrottlingOff", "1", "0",
                    RegistryValueKind.DWord, IsMachineWide: true),
            ],
        },
        new()
        {
            Id = "timer-resolution",
            Title = "Global high-resolution timer",
            Description = "Restores Windows 10's machine-wide 0.5 ms timer. Windows 11 22H2+ " +
                          "scopes timer requests per process, which can make a game's own " +
                          "request a no-op. Takes effect after a restart.",
            Category = "Performance",
            NeedsRestart = true,
            Values =
            [
                new(Kernel, "GlobalTimerResolutionRequests", "1", null,
                    RegistryValueKind.DWord, IsMachineWide: true),
            ],
        },
        new()
        {
            Id = "fast-startup",
            Title = "Disable fast startup",
            Description = "A real shutdown instead of Windows' hybrid hibernate. Fixes driver " +
                          "and timer state that survives a normal \"shut down\".",
            Category = "Performance",
            NeedsRestart = true,
            Values =
            [
                new(SessionPower, "HiberbootEnabled", "0", "1",
                    RegistryValueKind.DWord, IsMachineWide: true),
            ],
        },
        new()
        {
            Id = "visual-effects-performance",
            Title = "Visual effects for performance",
            Description = "Windows' own \"Adjust for best performance\" preset — no shadows, " +
                          "fades or window animations to composite.",
            Category = "Performance",
            Values = [new(VisualEffects, "VisualFXSetting", "2", "0")],
        },
        new()
        {
            Id = "ntfs-bookkeeping",
            Title = "Reduce NTFS bookkeeping",
            Description = "Stops NTFS recording last-access times and creating legacy 8.3 " +
                          "short names, which is disk work on every file operation. " +
                          "From a community catalog; the performance packs do not set these.",
            Category = "Performance",
            NeedsRestart = true,
            Values =
            [
                // 0x80000001 is Windows' "user managed, disabled" form of the
                // same setting; it is what a current install already holds, so
                // it counts as ON. The undo writes 0 rather than deleting: when
                // this value is absent Windows re-creates its managed form,
                // which would snap the switch back on after a re-read.
                new(FileSystem, "NtfsDisableLastAccessUpdate", "1", "0",
                    RegistryValueKind.DWord, IsMachineWide: true)
                {
                    AlsoOn = ["-2147483647", "2147483649"],
                },
                // 2 = the per-volume default (user managed); 0 would force 8.3
                // names on for every volume, which is not how Windows ships.
                new(FileSystem, "NtfsDisable8dot3NameCreation", "1", "2",
                    RegistryValueKind.DWord, IsMachineWide: true),
            ],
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
            Id = "dns-cache-tuning",
            Title = "Tune the DNS resolver cache",
            Description = "Enlarges Windows' DNS cache and caps how long entries live. " +
                          "From a community catalog; the performance packs do not set these. Takes " +
                          "effect after the DNS Client service restarts.",
            Category = "Network",
            NeedsRestart = true,
            Values =
            [
                new(DnsCache, "CacheHashTableBucketSize", "1", null,
                    RegistryValueKind.DWord, IsMachineWide: true),
                new(DnsCache, "CacheHashTableSize", "384", null,
                    RegistryValueKind.DWord, IsMachineWide: true),
                new(DnsCache, "MaxCacheEntryTtlLimit", "64000", null,
                    RegistryValueKind.DWord, IsMachineWide: true),
                new(DnsCache, "MaxSOACacheEntryTtlLimit", "301", null,
                    RegistryValueKind.DWord, IsMachineWide: true),
            ],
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
            Id = "smaller-telemetry",
            Title = "Limit diagnostic data",
            Description = "Sets the Windows telemetry policy to its lowest level. Windows may " +
                          "raise it again after an update; the switch reads what the policy " +
                          "actually says, so it will show that.",
            Category = "Privacy",
            Values =
            [
                new(DataCollection, "AllowTelemetry", "0", null,
                    RegistryValueKind.DWord, IsMachineWide: true),
            ],
        },
        new()
        {
            Id = "error-reporting",
            Title = "Disable Windows Error Reporting",
            Description = "Stops crash reports being collected and uploaded in the background.",
            Category = "Privacy",
            Values =
            [
                new(ErrorReporting, "Disabled", "1", null,
                    RegistryValueKind.DWord, IsMachineWide: true),
            ],
        },
        new()
        {
            Id = "background-apps",
            Title = "Disable background apps",
            Description = "Stops Store apps running in the background when you are not using them.",
            Category = "Privacy",
            Values = [new(BackgroundApps, "GlobalUserDisabled", "1", null)],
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
        // heuristics flag — the design has watched it happen. The user copies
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

    private static readonly Lazy<Dictionary<string, TweakDefinition>> Index = new(
        () => All.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase));

    /// <summary>Look a tweak up by id, or null. Used by packs.</summary>
    public static TweakDefinition? Find(string id) =>
        Index.Value.TryGetValue(id, out TweakDefinition? tweak) ? tweak : null;

    /// <summary>
    /// A pack's members, in declared order. Unknown ids are skipped rather
    /// than throwing — a typo makes the pack smaller and the invariant test
    /// fails loudly, while the app keeps drawing a page instead of dying.
    /// Nested packs are skipped too: a pack containing a pack would recurse,
    /// and the test forbids it outright.
    /// </summary>
    public static IReadOnlyList<TweakDefinition> Members(TweakDefinition pack) =>
        pack.Includes
            .Select(Find)
            .Where(t => t is not null && !t.IsPack)
            .Select(t => t!)
            .ToList();
}