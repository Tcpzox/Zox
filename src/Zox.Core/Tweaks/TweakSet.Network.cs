using Microsoft.Win32;

namespace Zox.Core.Tweaks;

public static partial class TweakSet
{
    private static readonly TweakDefinition[] Network =
    [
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
    ];
}
