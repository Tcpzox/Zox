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
    bool IsMachineWide = false);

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
    /// makes: things where only the user knows the right answer (benchmark
    /// HAGS yourself, pick a GPU).</summary>
    public bool OpensPageOnly => OpensSettingsPage is { Length: > 0 };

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
        IsRegistry || (Command.Length > 0 && CommandRevert is { Length: > 0 });
}