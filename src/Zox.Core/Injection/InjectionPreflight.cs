namespace Zox.Core.Injection;

/// <summary>
/// What a read-only preflight found before any write. Counts only: the UI
/// needs a sentence, not a second copy of every flag's status.
/// </summary>
public sealed record InjectionPreflight(
    bool Attached,
    int Total,
    int Ready,
    int NoOffset,
    int Unsafe,
    int Collision,
    int Blacklisted,
    string? Message = null)
{
    /// <summary>Everything that would not be written, for the summary line.</summary>
    public int Blocked => Math.Max(0, Total - Ready);

    public static InjectionPreflight Empty(string message) =>
        new(false, 0, 0, 0, 0, 0, 0, message);
}
