using Zox.Core.Cheats;
using Xunit;

namespace Zox.Core.Tests.Cheats;

/// <summary>
/// The mouse aim must turn its own units into the game's: mouse counts in, a
/// camera angle out. These tests drive a fake camera with a known gain, the same
/// way the real loop drives Roblox, and assert both that the gain is recovered
/// and that the aim converges onto the target.
/// </summary>
public sealed class MouseAimPlannerTests
{
    /// <summary>A camera whose yaw/pitch move by exactly one count/gain per
    /// mouse count — i.e. what Roblox does, minus the game.
    ///
    /// <paramref name="delayTicks"/> models the real client: input is read once
    /// a frame, so the camera has not moved on the tick right after a move is
    /// sent. The planner has to wait for it instead of measuring the first
    /// instant it looks.</summary>
    // Real Roblox: mouse right turns the view right, which DECREASES yaw in
    // the LookAngles convention, and mouse down decreases pitch. Both gains
    // are therefore negative; a positive one is a camera that moved on its
    // own and must be rejected.
    private sealed class FakeCamera(float yawGain, float pitchGain, int delayTicks = 0)
    {
        private readonly List<(int Dx, int Dy, int Left)> _pending = [];

        public AimAngles Angles { get; private set; }

        public void Move(int dx, int dy) => _pending.Add((dx, dy, delayTicks));

        /// <summary>Apply whatever the client has processed by now.</summary>
        public void Advance()
        {
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var (dx, dy, left) = _pending[i];
                if (left > 0)
                {
                    _pending[i] = (dx, dy, left - 1);
                    continue;
                }

                _pending.RemoveAt(i);
                Angles = new AimAngles(Angles.Yaw + dx / yawGain,
                    Angles.Pitch + dy / pitchGain);
            }
        }
    }

    /// <summary>Run the planner exactly as CheatHost does: keep completing a
    /// probe until it reports finished, then send the next one, then aim.</summary>
    private static void Drive(MouseAimPlanner planner, FakeCamera camera, int ticks,
        AimAngles target, float smoothing, int maxStep)
    {
        bool probeInFlight = false;

        for (int i = 0; i < ticks; i++)
        {
            camera.Advance();

            if (!planner.IsReady)
            {
                if (probeInFlight)
                {
                    probeInFlight = !planner.CompleteProbe(camera.Angles);
                    continue;
                }

                var (px, py) = planner.NextProbe(camera.Angles);
                if (px != 0 || py != 0)
                {
                    camera.Move(px, py);
                    probeInFlight = true;
                }

                continue;
            }

            var (dx, dy) = planner.Plan(camera.Angles, target, smoothing, 0.016f, maxStep);
            camera.Move(dx, dy);
        }
    }

    [Fact]
    public void Calibration_recovers_the_camera_gain()
    {
        var planner = new MouseAimPlanner();
        var camera = new FakeCamera(yawGain: -1200f, pitchGain: -900f);

        Drive(planner, camera, ticks: 60, new AimAngles(0.2f, 0.1f), smoothing: 1f, maxStep: 60);

        Assert.Equal(MouseAimPhase.Ready, planner.Phase);
        Assert.Equal(-1200f, planner.CountsPerRadianYaw, 1f);
        Assert.Equal(-900f, planner.CountsPerRadianPitch, 1f);
    }

    [Fact]
    public void A_lagging_camera_is_measured_after_the_move_applies()
    {
        // The real client applies mouse input on its next frame. Measuring on
        // the following tick found no turn, and measuring a partially applied
        // one gave gains that differed by 4x between presses — the aim then
        // over- or under-shot by whatever ratio it happened to catch.
        var planner = new MouseAimPlanner();
        var camera = new FakeCamera(yawGain: -700f, pitchGain: -550f, delayTicks: 6);

        Drive(planner, camera, ticks: 120, new AimAngles(0.2f, 0.1f), smoothing: 1f, maxStep: 60);

        Assert.True(planner.IsReady);
        Assert.Equal(-700f, planner.CountsPerRadianYaw, 1f);
        Assert.Equal(-550f, planner.CountsPerRadianPitch, 1f);
    }

    [Fact]
    public void Aim_converges_onto_the_target()
    {
        var planner = new MouseAimPlanner();
        var camera = new FakeCamera(yawGain: -800f, pitchGain: -650f);
        var target = new AimAngles(0.4f, -0.15f);

        Drive(planner, camera, ticks: 200, target, smoothing: 1f, maxStep: 60);

        Assert.True(MathF.Abs(GameMath.ShortestAngleDelta(camera.Angles.Yaw, target.Yaw)) < 0.01f,
            $"yaw {camera.Angles.Yaw} vs {target.Yaw}");
        Assert.True(MathF.Abs(camera.Angles.Pitch - target.Pitch) < 0.01f,
            $"pitch {camera.Angles.Pitch} vs {target.Pitch}");
    }

    [Fact]
    public void A_negative_gain_is_handled()
    {
        // Some setups invert an axis; the arithmetic must not assume a sign.
        var planner = new MouseAimPlanner();
        var camera = new FakeCamera(yawGain: -1000f, pitchGain: -700f);
        var target = new AimAngles(0.3f, 0.2f);

        Drive(planner, camera, ticks: 200, target, smoothing: 1f, maxStep: 60);

        Assert.True(planner.IsReady);
        Assert.True(MathF.Abs(GameMath.ShortestAngleDelta(camera.Angles.Yaw, target.Yaw)) < 0.01f);
        Assert.True(MathF.Abs(camera.Angles.Pitch - target.Pitch) < 0.01f);
    }

    [Fact]
    public void A_camera_moving_the_wrong_way_is_never_accepted()
    {
        // The field failure: mouse-look was off, the probe move was dropped,
        // and the camera drifted the other way. The old probe accepted that
        // as +2022/rad, which inverted every correction. A positive gain is
        // not a measurement of our mouse and must never become Ready.
        var planner = new MouseAimPlanner();
        var camera = new FakeCamera(yawGain: 2000f, pitchGain: 800f);

        Drive(planner, camera, ticks: 400, new AimAngles(0.2f, 0.1f), 1f, 60);

        Assert.False(planner.IsReady);
        Assert.Equal(0f, planner.CountsPerRadianYaw);
        Assert.True(planner.ProbeNote.Length > 0, "the operator is told the camera is not turning");
    }

    [Fact]
    public void A_stalled_probe_recovers_once_the_mouse_turns_the_camera()
    {
        // Stall first (mouse not in look), then a real negative gain: the
        // planner must start measuring afresh and clear the note.
        var planner = new MouseAimPlanner();
        var stalled = new FakeCamera(yawGain: 2000f, pitchGain: 800f);
        Drive(planner, stalled, ticks: 400, new AimAngles(0.2f, 0.1f), 1f, 60);
        Assert.False(planner.IsReady);
        Assert.True(planner.ProbeNote.Length > 0);

        planner.Reset();
        Assert.Equal("", planner.ProbeNote);

        var camera = new FakeCamera(yawGain: -600f, pitchGain: -800f);
        Drive(planner, camera, ticks: 120, new AimAngles(0.2f, 0.1f), 1f, 60);

        Assert.True(planner.IsReady);
        Assert.Equal(-600f, planner.CountsPerRadianYaw, 1f);
        Assert.Equal(-800f, planner.CountsPerRadianPitch, 1f);
        Assert.Equal("", planner.ProbeNote);
    }

    [Fact]
    public void One_step_is_capped()
    {
        var planner = new MouseAimPlanner();
        var camera = new FakeCamera(yawGain: -500f, pitchGain: -500f);

        Drive(planner, camera, ticks: 60, new AimAngles(0.1f, 0.1f), smoothing: 1f, maxStep: 60);

        // A huge error must still leave as one capped move, not a teleport.
        var (dx, _) = planner.Plan(new AimAngles(0f, 0f), new AimAngles(3f, 0f), 1f, 0.016f, 60);
        Assert.InRange(dx, -60, 60);

        var (bounded, _) = planner.Plan(new AimAngles(0f, 0f), new AimAngles(3f, 0f), 1f, 0.016f, 5);
        Assert.InRange(bounded, -5, 5);
    }

    [Fact]
    public void Nothing_moves_before_calibration()
    {
        var planner = new MouseAimPlanner();

        var (dx, dy) = planner.Plan(new AimAngles(0f, 0f), new AimAngles(1f, 1f), 1f, 0.016f, 60);

        Assert.Equal(0, dx);
        Assert.Equal(0, dy);
        Assert.False(planner.IsReady);
    }

    [Fact]
    public void Cancelling_a_probe_keeps_a_completed_gain()
    {
        // Losing the target inside the FOV circle used to Reset the planner,
        // so every re-acquire sent another 60-count probe nudge and jerked the
        // view. The gain is a session fact; only the probe in flight is dropped.
        var planner = new MouseAimPlanner();
        var camera = new FakeCamera(yawGain: -1200f, pitchGain: -900f);

        Drive(planner, camera, ticks: 60, new AimAngles(0.2f, 0.1f), smoothing: 1f, maxStep: 60);
        Assert.True(planner.IsReady);

        planner.CancelProbe();

        Assert.True(planner.IsReady);
        Assert.Equal(-1200f, planner.CountsPerRadianYaw, 1f);
        Assert.Equal(-900f, planner.CountsPerRadianPitch, 1f);
    }

    [Fact]
    public void Cancelling_a_partial_probe_restarts_at_the_yaw_probe()
    {
        var planner = new MouseAimPlanner();
        var (px, py) = planner.NextProbe(new AimAngles(0f, 0f));
        Assert.Equal((60, 0), (px, py));

        planner.CancelProbe();

        Assert.Equal(MouseAimPhase.YawProbe, planner.Phase);
        var again = planner.NextProbe(new AimAngles(0f, 0f));
        Assert.Equal((60, 0), again);
        Assert.False(planner.IsReady);
    }

    [Fact]
    public void Smoothing_makes_the_first_step_smaller()
    {
        var planner = new MouseAimPlanner();
        var camera = new FakeCamera(yawGain: -1000f, pitchGain: -1000f);

        Drive(planner, camera, ticks: 60, new AimAngles(0.1f, 0.1f), smoothing: 1f, maxStep: 60);

        var current = new AimAngles(0f, 0f);
        var target = new AimAngles(0.5f, 0f);

        var (instant, _) = planner.Plan(current, target, 1f, 0.016f, 10_000);
        var (smooth, _) = planner.Plan(current, target, 10f, 0.016f, 10_000);

        Assert.True(Math.Abs(smooth) < Math.Abs(instant));
        Assert.True(Math.Abs(smooth) > 0);
    }
}
