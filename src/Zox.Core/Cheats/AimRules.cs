using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

/// <summary>
/// Target selection, as pure rules over already-read data.
///
/// Selection is screen-space: the nearest projected part to the cursor that is
/// inside the FOV circle. That is what makes the aim feel like it "sees" what
/// you see — a world-space nearest target can be behind you or through a wall.
/// </summary>
public static class AimRules
{
    public static bool InFov(Vec2 point, Vec2 cursor, float radius, bool useFov)
    {
        if (!useFov)
            return true;
        if (radius <= 0f || !float.IsFinite(radius))
            return false;
        return (point - cursor).Length <= radius;
    }

    /// <summary>
    /// Where to aim on this character. Nearest = the part closest to the root
    /// (the torso), which is the most forgiving; a named part is exact.
    ///
    /// Prediction is applied per part, from that part's own velocity.
    /// </summary>
    public static (Vec3 World, long Primitive)? AimPoint(PlayerSnapshot player,
        AimOptions options)
    {
        PartInfo? chosen = options.TargetPart switch
        {
            AimParts.Head => player.Part("Head"),
            AimParts.HumanoidRootPart => player.Part("HumanoidRootPart"),
            AimParts.LeftUpperArm => player.Part("LeftUpperArm"),
            AimParts.RightUpperArm => player.Part("RightUpperArm"),
            _ => NearestPart(player),
        };

        chosen ??= NearestPart(player);
        if (chosen is null)
            return null;

        Vec3 world = options.Prediction
            ? GameMath.Predict(chosen.Position, chosen.Velocity, options.PredictionFactor)
            : chosen.Position;

        if (world.IsZero || !world.IsFinite)
            return null;

        return (world, chosen.Primitive);
    }

    private static PartInfo? NearestPart(PlayerSnapshot player)
    {
        PartInfo? best = null;
        float bestDistance = float.MaxValue;

        foreach (var part in player.Parts)
        {
            if (part.Position.IsZero || !part.Position.IsFinite)
                continue;

            float d = part.Position.DistanceTo(player.Root);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = part;
            }
        }

        // A character with no usable part positions still has a root.
        return best ?? player.Part("HumanoidRootPart");
    }

    /// <summary>
    /// The target nearest the cursor inside the FOV circle, or null.
    /// <paramref name="projects"/> turns a world point into client pixels.
    /// </summary>
    public static AimTarget? PickBest(
        IReadOnlyList<PlayerSnapshot> players,
        AimOptions options,
        Vec2 cursor,
        Func<Vec3, Vec2?> project,
        long localPlayer = 0,
        long preferPlayer = 0,
        Vec3 origin = default)
    {
        AimTarget? best = null;
        AimTarget? preferred = null;
        float bestDistance = float.MaxValue;

        foreach (var player in players)
        {
            if (localPlayer != 0 && player.Address == localPlayer)
                continue;
            if (player.Root.IsZero || !player.Root.IsFinite)
                continue;
            if (options.IgnoreNames is { Count: > 0 } &&
                TargetFilters.Matches(player.Name, options.IgnoreNames))
                continue;

            var aimPoint = AimPoint(player, options);
            if (aimPoint is null)
                continue;

            var (world, primitive) = aimPoint.Value;
            if (options.MaxDistance > 0f && float.IsFinite(options.MaxDistance) &&
                origin.IsFinite && world.DistanceTo(origin) > options.MaxDistance)
                continue;

            if (project(world) is not { } screen)
                continue;

            float distance = (screen - cursor).Length;
            if (!InFov(screen, cursor, options.FovRadius, options.UseFov))
                continue;

            var target = new AimTarget(player.Name, primitive, world, screen, distance,
                player.Address);

            // The player list's picked target wins as long as it is actually
            // visible inside the circle; otherwise the normal nearest rule runs.
            if (preferPlayer != 0 && player.Address == preferPlayer)
                preferred = target;

            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            best = target;
        }

        return preferred ?? best;
    }
}

/// <summary>
/// Target-filter name fragments: comma or semicolon separated, trimmed,
/// case-insensitive substring match, bounded in count and length so a hand-
/// edited settings file cannot grow the per-tick scan without limit.
/// </summary>
public static class TargetFilters
{
    public const int MaxTokens = 24;
    public const int MaxTokenLength = 48;

    private static readonly string[] Empty = [];

    public static string[] Parse(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return Empty;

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
        return tokens.Count == 0 ? Empty : [.. tokens];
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
