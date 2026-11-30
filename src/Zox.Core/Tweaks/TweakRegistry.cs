using Microsoft.Win32;

namespace Zox.Core.Tweaks;

/// <summary>One registry value inside a tweak.</summary>
/// <param name="Path">Key path. Under the current-user hive unless
/// <paramref name="IsMachineWide"/>, which exists for the one tweak that
/// genuinely is machine-wide.</param>
/// <param name="Name">Value name.</param>
/// <param name="On">Written when the tweak is ON.</param>
/// <param name="Off">Written when the tweak is OFF, or null to DELETE the
/// value. Null is the honest undo for a value that did not exist before the
/// tweak touched it, and is what most of these want.</param>
/// <param name="Kind">Registry value type.</param>
/// <param name="IsMachineWide">True to write under HKLM. Only for values that
/// are genuinely machine-wide; everything else stays in HKCU so a tweak can
/// never do more than it says.</param>
public sealed record TweakValue(
    string Path,
    string Name,
    string On,
    string? Off = null,
    RegistryValueKind Kind = RegistryValueKind.DWord,
    bool IsMachineWide = false)
{
    /// <summary>
    /// Values Windows may already hold that mean the same ON state as
    /// <see cref="On"/>. Registry settings with a documented numeric range can
    /// also carry a high "managed by Windows" bit (NTFS uses 0x80000000), and
    /// reading that as OFF would be a switch that lies about a machine where
    /// the setting is already doing what the tweak asks.
    /// </summary>
    public IReadOnlyList<string> AlsoOn { get; init; } = [];
}

/// <summary>
/// A Windows power setting on the ACTIVE power scheme, addressed by the same
/// subgroup/setting aliases <c>powercfg</c> accepts (<c>SUB_PROCESSOR</c>,
/// <c>CPMINCORES</c>, or the raw GUIDs).
///
/// It is separate from <see cref="TweakValue"/> because power settings are not
/// stored under a registry value this code can name: <c>powercfg</c> is the
/// only supported way to read and write them, and reading one back is what
/// keeps the switch honest.
/// </summary>
/// <param name="Subgroup">Subgroup alias or GUID.</param>
/// <param name="Setting">Setting alias or GUID.</param>
/// <param name="On">AC value when the tweak is ON, decimal.</param>
/// <param name="Off">AC value restored when it is OFF — the Windows default
/// for that setting, not a made-up zero.</param>
public sealed record TweakPowerSetting(
    string Subgroup,
    string Setting,
    string On,
    string Off);

/// <summary>
/// A whole power plan switch. The GUIDs come from Windows' own built-in
/// plans, so the undo target is a plan that always exists.
/// </summary>
public sealed record TweakPowerPlan(string OnGuid, string OffGuid);

/// <summary>
/// One safe, reversible Windows tweak.
///
/// Every entry is a plain user-scope registry value, a visible command, or a
/// Windows settings page to open. Nothing installs, uninstalls, or deletes
/// user files, and nothing runs code that was not written here.
///
/// THE STATE RULE, which is the one that surprises people and is therefore
/// spelled out rather than implied: the switch shows what Windows actually
/// says, not what Zox last wrote. If you turned a tweak on by hand, or another
/// tool did, it shows ON. Turning it OFF then puts it back to how Windows
/// ships it — which means deleting the value, not writing the number the
/// documentation happens to call "0".
/// </summary>
public sealed class TweakDefinition
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public string Category { get; init; } = "General";

    /// <summary>True for a settings page Zox opens rather than a change it
    /// makes: things where only the user knows the right answer (pick a GPU,
    /// benchmark a feature yourself).</summary>
    public bool OpensPageOnly => OpensSettingsPage is { Length: > 0 };

    /// <summary>
    /// IDs of other tweaks this entry switches as one. A pack is how a
    /// category can be presented as a single switch, and it is
    /// also the only honest way to do it here: the members stay ordinary,
    /// reviewed tweaks, and the pack's state is read back from them rather
    /// than from anything the pack remembers.
    ///
    /// Members must be registry tweaks, never actions, pages or other packs —
    /// a pack that ran a one-way command or opened a settings page when
    /// switched OFF would be a switch that lies.
    /// </summary>
    public IReadOnlyList<string> Includes { get; init; } = [];

    /// <summary>True when this entry is a switch over <see cref="Includes"/>.</summary>
    public bool IsPack => Includes.Count > 0;

    /// <summary>A single AC power setting on the active scheme, or null.</summary>
    public TweakPowerSetting? PowerSetting { get; init; }

    /// <summary>A whole power plan to switch to, or null.</summary>
    public TweakPowerPlan? PowerPlan { get; init; }

    /// <summary>True when this tweak drives <c>powercfg</c> rather than the
    /// registry. Those rows still have a real read-back, unlike a command.</summary>
    public bool IsPower => PowerSetting is not null || PowerPlan is not null;

    /// <summary>Values this tweak writes. Empty means it is not a registry
    /// tweak and <see cref="ReadState"/> reports "cannot tell".</summary>
    public IReadOnlyList<TweakValue> Values { get; init; } = [];

    /// <summary>Command to run. Empty for anything that is not a command.</summary>
    public string Command { get; init; } = "";

    /// <summary>The command that undoes <see cref="Command"/>, or null when
    /// there is none. Null means "one way" and the page offers a Run button
    /// instead of a switch, so nothing promises an undo that does not exist.</summary>
    /// <remarks>
    /// This defaults to null, NOT to "". An empty string is a different
    /// answer from "not declared", and defaulting to it meant every one-way
    /// command in the set silently claimed to have an undo it did not have:
    /// the page drew a switch instead of a Run button, and unchecking it
    /// reported "there is nothing to put back" forever. A default that is
    /// wrong about the majority of entries is worse than no default at all.
    /// </remarks>
    public string? CommandRevert { get; init; }

    /// <summary>A Windows settings page this tweak points at, e.g.
    /// <c>ms-settings:gaming-gamemode</c>. Those are things only the user can
    /// decide (benchmark HAGS yourself, pick a GPU), so Zox opens the page
    /// rather than guessing.</summary>
    public string? OpensSettingsPage { get; init; }

    /// <summary>True when the tweak needs a restart or logoff to show up.</summary>
    public bool NeedsRestart { get; init; }

    /// <summary>True when the "action" is copying a command for the user to
    /// run themselves in an elevated terminal, NOT running it here.
    ///
    /// Zox has a real reason to stay out of the loop for some commands: a
    /// process that reaches out and pipes a remote script straight into
    /// PowerShell is exactly the behaviour antivirus heuristics flag, and a
    /// flagged Zox helps nobody. Handing over the text and letting the user
    /// run it themselves keeps the download off Zox's record.</summary>
    public bool CopyCommandOnly { get; init; }

    /// <summary>True for something you DO rather than something you switch:
    /// a one-way command (flush DNS, run CTT) or a settings page Zox opens.</summary>
    /// <remarks>
    /// "No undo" is null OR empty. Both mean the same thing to a reader and
    /// it would be a bug for one to be treated differently from the other.
    /// </remarks>
    public bool IsAction =>
        OpensPageOnly || (Command.Length > 0 && CommandRevert is not { Length: > 0 });

    public bool IsRegistry => Values.Count > 0 && Command.Length == 0;

    /// <summary>True when turning this OFF writes something. Settings pages and
    /// one-way commands have nothing to turn off, which is what stops the page
    /// offering them a switch that does nothing.</summary>
    public bool CanBeTurnedOff =>
        IsRegistry || IsPack || IsPower || (Command.Length > 0 && CommandRevert is { Length: > 0 });
}