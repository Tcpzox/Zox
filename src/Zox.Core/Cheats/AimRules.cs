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
        long localPlayer = 0)
    {
        AimTarget? best = null;
        float bestDistance = float.MaxValue;

        foreach (var player in players)
        {
            if (localPlayer != 0 && player.Address == localPlayer)
                continue;
            if (player.Root.IsZero || !player.Root.IsFinite)
                continue;

            var aimPoint = AimPoint(player, options);
            if (aimPoint is null)
                continue;

            var (world, primitive) = aimPoint.Value;
            if (project(world) is not { } screen)
                continue;

            float distance = (screen - cursor).Length;
            if (!InFov(screen, cursor, options.FovRadius, options.UseFov))
                continue;
            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            best = new AimTarget(player.Name, primitive, world, screen, distance,
                player.Address);
        }

        return best;
    }
}
