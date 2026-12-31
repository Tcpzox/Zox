using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

public sealed partial class GameSession : IDisposable
{
    // ------------------------------------------------------------- esp

    /// <summary>
    /// Build one ESP frame: every other player projected to screen, with the
    /// box, health, distance, skeleton and (optionally) per-part silhouettes
    /// the overlay paints.
    /// </summary>
    public EspFrame BuildEsp(EspOptions options, Vec2 windowOrigin)
    {
        var view = ViewMatrix;
        var viewport = Viewport;

        // Read the players BEFORE the viewport check. The old order returned
        // early on a broken view matrix, so ReadPlayers never ran: the log said
        // "0 player(s)" and "found=False" even though the Players tree was
        // fine, which hid the real fault (a dead VisualEngine pointer) and made
        // the local player/noclip look broken too.
        var players = ReadPlayers();

        if (viewport.X <= 1f || viewport.Y <= 1f || !view.IsFinite)
            return new EspFrame
            {
                Viewport = viewport,
                WindowOrigin = windowOrigin,
                Options = options,
            };

        Vec3 cameraPosition = CameraPosition;
        var cameraAngles = GameMath.MatrixAngles(CameraRotation);
        float cameraYaw = float.IsFinite(cameraAngles.Yaw) ? cameraAngles.Yaw : 0f;
        var objects = options.Objects
            ? ReadObjects(options, view, viewport, cameraPosition)
            : [];
        var output = new List<EspPlayer>(players.Count);

        foreach (var player in players)
        {
            if (options.SkipLocal && player.Address == _localPlayer)
                continue;
            if (player.Root.IsZero || !player.Root.IsFinite)
                continue;

            float distance = cameraPosition.IsZero
                ? 0f
                : player.Root.DistanceTo(cameraPosition);

            float alpha = GameMath.DistanceAlpha(distance, options.MaxDistance);
            if (alpha <= 0.01f)
                continue;

            // A part's primitive can be stale or point at unrelated memory; a
            // part that is not near the character is not part of its box or rig.
            static bool Sane(PartInfo part, Vec3 root) =>
                part.Primitive > 0 && part.Position.IsFinite && !part.Position.IsZero &&
                part.Size.IsFinite &&
                MathF.Abs(part.Size.X) <= 64f && MathF.Abs(part.Size.Y) <= 64f &&
                MathF.Abs(part.Size.Z) <= 64f &&
                part.Position.DistanceTo(root) <= 64f;

            // Character extents from the parts themselves: top of the head to
            // the bottom of the feet, and the widest horizontal spread. The box
            // is then two projected centre-line points plus that geometry's
            // pixel ratio — never a union of raw part corners, which exploded
            // into a giant rectangle whenever a corner neared the camera plane.
            float topY = float.NegativeInfinity, bottomY = float.PositiveInfinity;
            float minPartX = float.PositiveInfinity, maxPartX = float.NegativeInfinity;
            float minPartZ = float.PositiveInfinity, maxPartZ = float.NegativeInfinity;
            int usableParts = 0;

            foreach (var part in player.Parts)
            {
                if (!Sane(part, player.Root))
                    continue;

                usableParts++;
                float halfY = MathF.Abs(part.Size.Y) * 0.5f;
                topY = MathF.Max(topY, part.Position.Y + halfY);
                bottomY = MathF.Min(bottomY, part.Position.Y - halfY);
                float halfX = MathF.Abs(part.Size.X) * 0.5f;
                float halfZ = MathF.Abs(part.Size.Z) * 0.5f;
                minPartX = MathF.Min(minPartX, part.Position.X - halfX);
                maxPartX = MathF.Max(maxPartX, part.Position.X + halfX);
                minPartZ = MathF.Min(minPartZ, part.Position.Z - halfZ);
                maxPartZ = MathF.Max(maxPartZ, part.Position.Z + halfZ);
            }

            if (usableParts == 0)
                continue;

            float worldHeight = topY - bottomY;
            float worldWidth = MathF.Max(maxPartX - minPartX, maxPartZ - minPartZ);
            if (!float.IsFinite(worldHeight) || worldHeight < 0.1f)
                continue;

            Vec3 topCenter = new(player.Root.X, topY, player.Root.Z);
            Vec3 bottomCenter = new(player.Root.X, bottomY, player.Root.Z);

            // 0.5 studs of depth: anything nearer is the camera sitting inside
            // the character and projects to screen-filling garbage.
            const float boxMinDepth = 0.5f;
            // TryCharacterBox returns the box CORNERS (min/max), not its size.
            if (!GameMath.TryCharacterBox(view, viewport, windowOrigin,
                    topCenter, bottomCenter, worldWidth, worldHeight, boxMinDepth,
                    out float minX, out float minY, out float maxX, out float maxY))
                continue;

            float boxX = minX;
            float boxY = minY;
            float boxW = maxX - minX;
            float boxH = maxY - minY;

            bool TryProject(Vec3 world, out Vec2 screen) =>
                GameMath.WorldToScreen(view, viewport, world, windowOrigin, out screen, boxMinDepth);

            Vec2 Project(Vec3 world) =>
                GameMath.WorldToScreen(view, viewport, world, windowOrigin, out var screen, boxMinDepth)
                    ? screen
                    : new Vec2(float.NaN, float.NaN);

            var hulls = new List<List<Vec2>>();

            if (options.Chams)
            {
                foreach (var part in player.Parts)
                {
                    if (!Sane(part, player.Root))
                        continue;

                    var partCorners = new List<Vec2>(8);
                    foreach (var corner in GameMath.BoxCorners(part.Position, part.Size))
                    {
                        if (TryProject(corner, out var screen))
                            partCorners.Add(screen);
                    }

                    // A hull missing corners is cut by the camera plane and
                    // would stretch across the screen. Skip it.
                    if (partCorners.Count < 8)
                        continue;

                    var hull = GameMath.ConvexHull(partCorners);
                    if (hull.Count >= 3)
                        hulls.Add(hull);
                }
            }

            Vec2 headPoint = player.Part("Head") is { } head &&
                             head.Position.IsFinite && !head.Position.IsZero &&
                             TryProject(head.Position, out var hp)
                ? hp
                : new Vec2(float.NaN, float.NaN);
            Vec2 rootPoint = TryProject(player.Root, out var rp) ? rp : new Vec2(float.NaN, float.NaN);

            var skeleton = options.Skeleton
                ? BuildSkeleton(player, Project, player.Root)
                : new List<(Vec2 From, Vec2 To)>();

            output.Add(new EspPlayer
            {
                Address = player.Address,
                Name = player.Name,
                World = player.Root,
                Health = player.Health,
                MaxHealth = player.MaxHealth,
                Distance = distance,
                Alpha = alpha,
                OnScreen = true,
                BoxX = boxX,
                BoxY = boxY,
                BoxW = boxW,
                BoxH = boxH,
                Head = headPoint,
                Root = rootPoint,
                Skeleton = skeleton,
                PartHulls = hulls,
            });
        }

        return new EspFrame
        {
            Players = output,
            Objects = objects,
            Viewport = viewport,
            WindowOrigin = windowOrigin,
            CameraPosition = cameraPosition,
            CameraYaw = cameraYaw,
            AimFovRadius = options.ShowAimFov ? options.AimFovRadius : 0f,
            Options = options,
        };
    }

    /// <summary>
    /// The skeleton, as lines between named joints. R15 and R6 are separate
    /// rigs with different part names; an unknown rig gets no skeleton rather
    /// than meaningless lines across the screen.
    /// </summary>
    private static List<(Vec2 From, Vec2 To)> BuildSkeleton(PlayerSnapshot player,
        Func<Vec3, Vec2> project, Vec3 root)
    {
        var segments = new List<(Vec2, Vec2)>(12);
        var points = new Dictionary<string, Vec2>(StringComparer.Ordinal);

        foreach (var part in player.Parts)
        {
            if (part.Position.IsZero || !part.Position.IsFinite ||
                part.Position.DistanceTo(root) > 64f)
                continue;

            Vec2 projected = project(part.Position);
            if (projected.IsFinite)
                points[part.Name] = projected;
        }

        void Connect(string a, string b)
        {
            if (points.TryGetValue(a, out var pa) && points.TryGetValue(b, out var pb))
                segments.Add((pa, pb));
        }

        if (player.IsR15)
        {
            Connect("Head", "UpperTorso");
            Connect("UpperTorso", "LowerTorso");
            Connect("UpperTorso", "LeftUpperArm");
            Connect("LeftUpperArm", "LeftLowerArm");
            Connect("LeftLowerArm", "LeftHand");
            Connect("UpperTorso", "RightUpperArm");
            Connect("RightUpperArm", "RightLowerArm");
            Connect("RightLowerArm", "RightHand");
            Connect("LowerTorso", "LeftUpperLeg");
            Connect("LeftUpperLeg", "LeftLowerLeg");
            Connect("LeftLowerLeg", "LeftFoot");
            Connect("LowerTorso", "RightUpperLeg");
            Connect("RightUpperLeg", "RightLowerLeg");
            Connect("RightLowerLeg", "RightFoot");
        }
        else
        {
            Connect("Head", "Torso");
            Connect("Torso", "Left Arm");
            Connect("Torso", "Right Arm");
            Connect("Torso", "Left Leg");
            Connect("Torso", "Right Leg");
        }

        return segments;
    }

    public void Dispose()
    {
        _characters.Clear();
        _memory?.Dispose();
    }
}
