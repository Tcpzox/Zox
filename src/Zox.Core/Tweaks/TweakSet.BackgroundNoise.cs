using Microsoft.Win32;

namespace Zox.Core.Tweaks;

public static partial class TweakSet
{
    private static readonly TweakDefinition[] BackgroundNoise =
    [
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
    ];
}
