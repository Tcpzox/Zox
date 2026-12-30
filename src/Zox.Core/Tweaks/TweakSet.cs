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
public static partial class TweakSet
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

    // Lazy so the per-partial catalog arrays are fully initialised no matter
    // which part's field initialisers the compiler runs first.
    private static readonly Lazy<TweakDefinition[]> AllLazy = new(
        () => [.. Packs ?? [], .. Gaming ?? [], .. Performance ?? [], .. Network ?? [],
               .. Appearance ?? [], .. BackgroundNoise ?? [], .. Wallpaper ?? [],
               .. ThirdParty ?? []]);

    /// <summary>Everything Zox can do from the Tweaks tab, in display order.</summary>
    public static IReadOnlyList<TweakDefinition> All => AllLazy.Value;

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
