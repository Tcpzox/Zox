namespace Zox.Core.Input;

/// <summary>
/// How a feature hotkey behaves: held down to act, or pressed once to flip on
/// and once more to flip off. Labels, not an enum, so settings.json stays
/// readable and Normalize can fall back on an unknown value.
/// </summary>
public static class HotkeyModes
{
    public const string Hold = "Hold the key";
    public const string Toggle = "Press to toggle";

    public static readonly string[] Labels = [Hold, Toggle];

    public const string DefaultLabel = Toggle;

    public static bool IsHold(string? mode) =>
        string.Equals(mode, Hold, StringComparison.Ordinal);

    public static bool IsKnown(string? mode) => mode is Hold or Toggle;

    public static string Normalize(string? mode) =>
        IsKnown(mode) ? mode! : DefaultLabel;
}
