using Microsoft.Win32;

namespace Zox.Core.Tweaks;

public static partial class TweakSet
{
    private static readonly TweakDefinition[] Performance =
    [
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
    ];
}
