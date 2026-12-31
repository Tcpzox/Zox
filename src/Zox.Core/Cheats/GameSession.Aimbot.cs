using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

public sealed partial class GameSession : IDisposable
{
    // ------------------------------------------------------------- aimbot

    /// <summary>
    /// Pick a target and return it, or null. <paramref name="cursor"/> is in
    /// the same pixel space as the projection, i.e. client-relative.
    /// </summary>
    public AimTarget? PickTarget(AimOptions options, Vec2 cursor, long preferPlayer = 0)
    {
        var view = ViewMatrix;
        var viewport = Viewport;

        // Read first so LastPlayerCount/LastPlayersNote are populated even when
        // the viewport is broken - the aim diagnostic then says whether there
        // were no players or no view.
        var players = ReadPlayers();
        if (viewport.X <= 1f || viewport.Y <= 1f || !view.IsFinite)
            return null;
        if (players.Count == 0)
            return null;

        return AimRules.PickBest(players, options, cursor,
            world => GameMath.WorldToScreen(view, viewport, world, Vec2.Zero, out var s) ? s : null,
            _localPlayer, preferPlayer, CameraPosition);
    }

    /// <summary>
    /// Re-read a locked target, or null when it is gone.
    ///
    /// THE BUG THIS FIXES. A lock used to keep the <see cref="AimTarget"/> it
    /// picked, whose <see cref="AimTarget.World"/> is a snapshot of where the
    /// part was at that instant. Every later tick aimed at that frozen point:
    /// a moving player walked out of it, and after a kill the aim kept turning
    /// to the exact spot the body died on, forever. The bone (and the player)
    /// are re-read here, the way the ESP re-reads positions every pass, and a
    /// dead or unreachable target is dropped so the caller can pick again.
    /// </summary>
    public AimTarget? RefreshTarget(AimTarget target, AimOptions options, Vec2 cursor)
    {
        if (target.Primitive <= 0)
            return null;

        PlayerSnapshot? owner = null;
        foreach (var player in ReadPlayers())
        {
            bool match = target.Player != 0
                ? player.Address == target.Player
                : string.Equals(player.Name, target.PlayerName, StringComparison.Ordinal);

            if (!match)
                continue;

            owner = player;
            break;
        }

        // Absent from the read pass, or dead: the lock is over. ReadPlayers
        // already drops health <= 0, so being absent covers both.
        if (owner is null)
            return null;

        Vec3 position = ProcessGameReader.ReadVec3(_reader,
            target.Primitive + Offsets.PrimitivePosition);
        if (position.IsZero || !position.IsFinite)
            return null;

        if (options.Prediction)
        {
            var velocity = ProcessGameReader.ReadVec3(_reader,
                target.Primitive + Offsets.PrimitiveVelocity);
            position = GameMath.Predict(position, velocity, options.PredictionFactor);
        }

        // Keep the screen point current too: it is what the log reports, and it
        // is the only way to tell "the aim moved" from "the target moved".
        Vec2 screen = target.Screen;
        float distance = target.ScreenDistance;
        var view = ViewMatrix;
        var viewport = Viewport;
        if (GameMath.WorldToScreen(view, viewport, position, Vec2.Zero, out var projected))
        {
            screen = projected;
            distance = (projected - cursor).Length;
        }

        return target with { World = position, Screen = screen, ScreenDistance = distance };
    }

    /// <summary>
    /// Aim at a world point, optionally smoothing from where the camera already
    /// looks. Returns false when there is no camera to write.
    /// </summary>
    public bool AimAt(Vec3 target, float smoothing, float deltaSeconds)
    {
        Vec3 cameraPosition = CameraPosition;
        if (cameraPosition.IsZero || !cameraPosition.IsFinite || !target.IsFinite)
            return false;

        var desired = GameMath.LookAngles(cameraPosition, target);
        if (!float.IsFinite(desired.Yaw) || !float.IsFinite(desired.Pitch))
            return false;

        var angles = GameMath.Smooth(GameMath.MatrixAngles(CameraRotation),
            desired, smoothing, deltaSeconds);

        return WriteCameraRotation(GameMath.AnglesToMatrix(angles.Yaw, angles.Pitch));
    }
}
