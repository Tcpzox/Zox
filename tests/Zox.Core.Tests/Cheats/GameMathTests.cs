using Zox.Core.Cheats;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// The projection and aim math. Every one of these conventions came from a
/// working external cheat, so the tests pin the CONVENTIONS, not merely the
/// arithmetic: a sign flip here aims the camera backwards.
/// </summary>
public class GameMathTests
{
    private static readonly Vec2 Viewport = new(1920, 1080);

    [Fact]
    public void A_point_on_the_view_axis_projects_to_the_centre()
    {
        // Identity view matrix: a point at (0,0,1) is in front, dead centre.
        var view = Mat4.FromRowMajor([
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 1, 0,
            0, 0, 0, 1,
        ]);

        Assert.True(GameMath.WorldToScreen(view, Viewport, new Vec3(0, 0, 1),
            Vec2.Zero, out var screen));

        Assert.Equal(960f, screen.X, 3);
        Assert.Equal(540f, screen.Y, 3);
    }

    [Fact]
    public void A_point_behind_the_camera_is_rejected_not_mirrored()
    {
        // w = -1: behind. Dividing by it would flip the point to the far side.
        var view = Mat4.FromRowMajor([
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 1, 0,
            0, 0, 0, -1,
        ]);

        Assert.False(GameMath.WorldToScreen(view, Viewport, new Vec3(0, 0, 1),
            Vec2.Zero, out _));
    }

    [Fact]
    public void Screen_y_grows_downward()
    {
        var view = Mat4.FromRowMajor([
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 1, 0,
            0, 0, 0, 1,
        ]);

        // +Y in clip space is up, so it must land ABOVE the centre row.
        Assert.True(GameMath.WorldToScreen(view, Viewport, new Vec3(0, 1, 1),
            Vec2.Zero, out var up));

        Assert.True(up.Y < 540f);
    }

    [Fact]
    public void The_window_origin_offsets_every_projected_point()
    {
        var view = Mat4.FromRowMajor([
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 1, 0,
            0, 0, 0, 1,
        ]);

        Assert.True(GameMath.WorldToScreen(view, Viewport, Vec3.Zero,
            new Vec2(100, 40), out var screen));

        Assert.Equal(1060f, screen.X, 3);
        Assert.Equal(580f, screen.Y, 3);
    }

    [Fact]
    public void Look_angles_round_trip_through_the_rotation_matrix()
    {
        foreach (var (yaw, pitch) in new[]
                 {
                     (0f, 0f), (0.5f, 0.2f), (-1.2f, -0.4f), (3f, 0.9f),
                 })
        {
            var matrix = GameMath.AnglesToMatrix(yaw, pitch);
            var back = GameMath.MatrixAngles(matrix);

            Assert.Equal(yaw, back.Yaw, 3);
            Assert.Equal(pitch, back.Pitch, 3);
        }
    }

    [Fact]
    public void Angles_to_a_target_reconstruct_the_target_direction()
    {
        var camera = new Vec3(10, 5, -3);
        var target = new Vec3(40, 9, 20);

        var angles = GameMath.LookAngles(camera, target);
        var matrix = GameMath.AnglesToMatrix(angles.Yaw, angles.Pitch);

        // The matrix's BACK column is the negative look direction.
        var direction = new Vec3(-matrix.M02, -matrix.M12, -matrix.M22);
        var expected = (target - camera) * (1f / (target - camera).Length);

        Assert.Equal(expected.X, direction.X, 3);
        Assert.Equal(expected.Y, direction.Y, 3);
        Assert.Equal(expected.Z, direction.Z, 3);
    }

    [Theory]
    [InlineData(0.1f, 3.1f)]
    [InlineData(3.1f, 0.1f)]
    [InlineData(-3.1f, 3.1f)]
    public void Yaw_takes_the_short_way_around(float from, float to)
    {
        float delta = GameMath.ShortestAngleDelta(from, to);

        Assert.InRange(delta, -MathF.PI, MathF.PI);

        // Turning by delta lands on the target, modulo a full revolution.
        float remainder = MathF.IEEERemainder(from + delta - to, MathF.PI * 2f);
        Assert.Equal(0f, remainder, 4);
    }

    [Fact]
    public void Smoothing_of_one_snaps_exactly()
    {
        var current = new AimAngles(0f, 0f);
        var target = new AimAngles(1f, 0.5f);

        Assert.Equal(target, GameMath.Smooth(current, target, 1f, 0.016f));
    }

    [Fact]
    public void Smoothing_approaches_but_never_overshoots()
    {
        var current = new AimAngles(0f, 0f);
        var target = new AimAngles(1f, 0f);

        var eased = GameMath.Smooth(current, target, 10f, 0.016f);

        Assert.True(eased.Yaw > 0f);
        Assert.True(eased.Yaw < 1f);

        // A stalled frame must not jump past the target either.
        var stalled = GameMath.Smooth(current, target, 10f, 100f);
        Assert.Equal(1f, stalled.Yaw, 3);
    }

    [Fact]
    public void Prediction_leads_a_moving_target_and_ignores_a_still_one()
    {
        var still = GameMath.Predict(new Vec3(1, 2, 3), Vec3.Zero, 1f);
        Assert.Equal(new Vec3(1, 2, 3), still);

        var moving = GameMath.Predict(new Vec3(0, 0, 0), new Vec3(100, 0, 0), 1f);
        Assert.Equal(1.6f, moving.X, 3);
    }

    [Fact]
    public void Screen_bounds_of_projected_corners_are_the_union()
    {
        Assert.True(GameMath.TryScreenBounds(
            [new Vec2(10, 20), new Vec2(30, 5), new Vec2(20, 40)],
            out float minX, out float minY, out float maxX, out float maxY));

        Assert.Equal(10, minX);
        Assert.Equal(5, minY);
        Assert.Equal(30, maxX);
        Assert.Equal(40, maxY);
    }

    [Fact]
    public void Screen_bounds_of_nothing_are_reported_as_nothing()
    {
        Assert.False(GameMath.TryScreenBounds(
            [new Vec2(float.NaN, 0), new Vec2(0, float.PositiveInfinity)],
            out _, out _, out _, out _));
    }

    [Fact]
    public void Convex_hull_wraps_the_outer_points_and_drops_the_inside_one()
    {
        var hull = GameMath.ConvexHull(
        [
            new Vec2(0, 0), new Vec2(10, 0), new Vec2(10, 10),
            new Vec2(0, 10), new Vec2(5, 5),
        ]);

        Assert.Equal(4, hull.Count);
        Assert.DoesNotContain(new Vec2(5, 5), hull);
    }

    private static readonly Mat4 Perspective = Mat4.FromRowMajor([
        1, 0, 0, 0,
        0, 1, 0, 0,
        0, 0, 1, 0,
        0, 0, 1, 0,
    ]);

    [Fact]
    public void Character_box_comes_from_head_and_feet_plus_its_proportions()
    {
        Assert.True(GameMath.TryCharacterBox(Perspective, Viewport, Vec2.Zero,
            new Vec3(0, 1, 10), new Vec3(0, -1, 10), worldWidth: 2f, worldHeight: 2f,
            minDepth: 0.5f, out float x0, out float y0, out float x1, out float y1));

        // Height is 2 studs at depth 10 -> 108 px; a 1:1 character makes a 108 px
        // wide box centred on the screen.
        Assert.Equal(960f, (x0 + x1) * 0.5f, 2);
        Assert.Equal(108f, y1 - y0, 2);
        Assert.Equal(108f, x1 - x0, 2);
        Assert.Equal(486f, y0, 2);
    }

    [Fact]
    public void Character_box_is_rejected_near_the_camera_plane_instead_of_exploding()
    {
        // A point 0.05 studs from the eye projects tens of thousands of pixels
        // away. That is the giant rectangle the old corner union drew.
        Assert.False(GameMath.TryCharacterBox(Perspective, Viewport, Vec2.Zero,
            new Vec3(0, 1, 0.05f), new Vec3(0, -1, 10), 2f, 2f, 0.5f,
            out _, out _, out _, out _));

        Assert.False(GameMath.TryCharacterBox(Perspective, Viewport, Vec2.Zero,
            new Vec3(0, 3, 1), new Vec3(0, -3, 1), 1f, 1f, 0.5f,
            out _, out _, out _, out _));
    }

    [Fact]
    public void A_point_closer_than_the_min_depth_is_rejected()
    {
        Assert.False(GameMath.WorldToScreen(Perspective, Viewport, new Vec3(0, 0, 0.2f),
            Vec2.Zero, out _, minDepth: 0.5f));
        Assert.True(GameMath.WorldToScreen(Perspective, Viewport, new Vec3(0, 0, 2f),
            Vec2.Zero, out _, minDepth: 0.5f));
    }

    [Theory]
    [InlineData(0f, 2000f, 1f)]
    [InlineData(1000f, 2000f, 1f)]         // still inside the 70 % plateau
    [InlineData(1700f, 2000f, 0.5f)]
    [InlineData(2000f, 2000f, 0f)]
    [InlineData(3000f, 2000f, 0f)]
    [InlineData(500f, 0f, 1f)]             // no limit configured
    public void Distance_fade_is_one_until_the_last_third(float distance,
        float limit, float alpha) =>
        Assert.Equal(alpha, GameMath.DistanceAlpha(distance, limit), 3);
}
