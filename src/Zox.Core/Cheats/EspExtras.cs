namespace Zox.Core.Cheats;

/// <summary>The colour rules the ESP overlay offers for player boxes.</summary>
public static class EspColorRules
{
    public const string Accent = "Accent";
    public const string White = "White";
    public const string Health = "By health";
    public const string Distance = "By distance";

    public static readonly string[] Labels = [Accent, White, Health, Distance];

    public const string DefaultLabel = Accent;

    public static bool IsKnown(string? rule) => rule is Accent or White or Health or Distance;

    public static string Normalize(string? rule) => IsKnown(rule) ? rule! : DefaultLabel;

    /// <summary>
    /// RGB for one player under the rule. <paramref name="healthFraction"/>
    /// is 0..1, <paramref name="distanceAlpha"/> is the ESP fade value (1 =
    /// close, 0 = at the max distance).
    /// </summary>
    public static (byte R, byte G, byte B) Resolve(string? rule, float healthFraction, float distanceAlpha)
    {
        switch (Normalize(rule))
        {
            case White:
                return (0xF4, 0xF4, 0xF5);
            case Health:
                return healthFraction > 0.5f
                    ? ((byte)0x34, (byte)0xD3, (byte)0x99)
                    : healthFraction > 0.25f
                        ? ((byte)0xF5, (byte)0xC5, (byte)0x42)
                        : ((byte)0xF2, (byte)0x5F, (byte)0x5F);
            case Distance:
                return distanceAlpha > 0.66f
                    ? ((byte)0x34, (byte)0xD3, (byte)0x99)
                    : distanceAlpha > 0.33f
                        ? ((byte)0xF5, (byte)0xC5, (byte)0x42)
                        : ((byte)0xF2, (byte)0x5F, (byte)0x5F);
            default:
                return (0x6A, 0xA6, 0xFF);
        }
    }
}

/// <summary>
/// The small corner radar: where another player sits relative to the camera's
/// facing, clamped to the radar circle. Pure so the rotation and clamping are
/// tested without a screen.
/// </summary>
public static class EspRadar
{
    public const int MinRange = 50;
    public const int MaxRange = 500;
    public const int DefaultRange = 150;

    public static int ClampRange(int studs) => Math.Clamp(studs, MinRange, MaxRange);

    /// <summary>
    /// Screen-style offset for one player, in [-1, 1] units of the radar
    /// radius. Forward is up (negative Y), right is positive X. Zero when the
    /// player is out of range.
    /// </summary>
    public static (float X, float Y) Offset(Vec3 player, Vec3 camera, float yawRadians, float range)
    {
        if (range <= 0f)
            return (0f, 0f);

        float dx = player.X - camera.X;
        float dz = player.Z - camera.Z;
        float distance = MathF.Sqrt(dx * dx + dz * dz);
        if (!float.IsFinite(distance) || distance > range)
            return (0f, 0f);

        float cos = MathF.Cos(yawRadians);
        float sin = MathF.Sin(yawRadians);

        // Forward is -Z at yaw 0, right is +X; rotate the world offset into the
        // camera frame and flip Y so forward points up on screen.
        float right = dx * cos - dz * sin;
        float forward = -dx * sin - dz * cos;

        float x = right / range;
        float y = -forward / range;
        float length = MathF.Sqrt(x * x + y * y);
        if (length > 1f)
        {
            x /= length;
            y /= length;
        }

        return (x, y);
    }
}

/// <summary>
/// Object ESP filter: comma-separated name fragments, matched
/// case-insensitively. Empty filter means "nothing to draw" so the scanner can
/// skip the walk entirely rather than dump every part in the workspace.
/// </summary>
public static class EspObjectFilter
{
    public const int MaxTokens = 24;
    public const int MaxTokenLength = 48;

    public static string[] Parse(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return [];

        var tokens = new List<string>();
        foreach (string raw in filter.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            string token = raw.Trim();
            if (token.Length == 0)
                continue;
            if (token.Length > MaxTokenLength)
                token = token[..MaxTokenLength];
            tokens.Add(token);
            if (tokens.Count >= MaxTokens)
                break;
        }
        return [.. tokens];
    }

    public static bool Matches(string? name, IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0 || string.IsNullOrEmpty(name))
            return false;

        foreach (string token in tokens)
        {
            if (name.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
