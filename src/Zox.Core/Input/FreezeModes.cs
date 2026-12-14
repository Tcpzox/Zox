namespace Zox.Core.Input;

/// <summary>
/// How the Freeze hotkey behaves.
///
/// HOLD is the safe one: the client is suspended only while the key is down,
/// so a forgotten key cannot leave the game frozen. TOGGLE is the one the
/// reference macro client used.
/// </summary>
public static class FreezeModes
{
    /// <summary>Frozen while the key is down, resumed the moment it is released.</summary>
    public const string Hold = "Hold the key";

    /// <summary>Press once to freeze, press again to resume.</summary>
    public const string Toggle = "Press to toggle";

    public static readonly string[] Labels = [Hold, Toggle];

    public const string DefaultLabel = Toggle;

    public static bool IsHold(string? mode) =>
        string.Equals(mode, Hold, StringComparison.Ordinal);

    /// <summary>The stored value, or the default when it is not a known label.</summary>
    public static string Normalize(string? mode) =>
        Labels.Contains(mode, StringComparer.Ordinal) ? mode! : DefaultLabel;
}
