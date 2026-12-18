namespace Zox.Core.Cheats;

/// <summary>Where the mouse aim is in its one-time calibration.</summary>
public enum MouseAimPhase
{
    /// <summary>Send a known horizontal move to measure yaw per mouse count.</summary>
    YawProbe,

    /// <summary>Send a known vertical move to measure pitch per mouse count.</summary>
    PitchProbe,

    /// <summary>Gain known; the planner can aim.</summary>
    Ready,
}

/// <summary>
/// Aim by moving the mouse instead of writing <c>Camera.Rotation</c>.
///
/// WHY BOTH EXIST. The camera write (see <see cref="GameSession.AimAt"/>) is exact
/// — it needs no sensitivity and no feedback — but it is a write into the
/// client's camera object, and the engine is free to rebuild that object from
/// its own state. A mouse move is what a person does, needs no memory write, and
/// is the mechanism the reference aimbot (Aimmy) uses, so if the camera write
/// does nothing on this build the aim still works.
///
/// THE ONE PROBLEM IS SENSITIVITY. "Turn 12 degrees" means nothing to SendInput;
/// it needs a count of mouse units, and the conversion depends on the game's
/// sensitivity and the user's DPI. So this measures it: send a known nudge, read
/// the camera's yaw before and after, and the ratio is the gain. Two probes
/// (yaw, pitch) and the loop is calibrated for that session. Nothing is stored,
/// so a sensitivity change is picked up next time the key is pressed.
///
/// The gain can be NEGATIVE — moving the mouse right can decrease yaw — and the
/// arithmetic below works with the sign either way.
/// </summary>
public sealed class MouseAimPlanner
{
    /// <summary>Mouse counts in each probe. Big enough to be measured, small
    /// enough that a wrong guess cannot throw the view around.</summary>
    public const int ProbeCounts = 60;

    /// <summary>A gain outside this range is not a camera: nothing moves
    /// (division by noise) or the view is already spinning.</summary>
    private const float MinGain = 50f;
    private const float MaxGain = 50_000f;

    /// <summary>
    /// Ticks to wait before believing the camera moved.
    ///
    /// THE BUG THIS FIXES. The probe used to be completed on the very next
    /// tick, four milliseconds after the move was sent, while the client reads
    /// input once a frame (~16 ms). Most probes therefore saw no movement and
    /// retried, and the ones that caught a *partially* applied move — or the
    /// user's own hand on the mouse — divided by a fraction of the real turn.
    /// That is why consecutive presses measured gains of 293, 337, 1348 and
    /// 2045 counts/rad: the aim then under- or over-shot by whichever factor it
    /// happened to measure.
    /// </summary>
    private const int SettleTicks = 8;

    /// <summary>How long a probe may wait for movement before it is re-sent.</summary>
    private const int MaxSettleTicks = 60;

    /// <summary>A turn smaller than this is hand jitter or an unapplied move,
    /// not a measurement (60 counts at 50 counts/rad was the floor anyway).</summary>
    private const float MinMeasuredRadians = 0.006f;

    private int _probeDx;
    private int _probeDy;
    private float _probeYaw;
    private float _probePitch;
    private bool _probeSent;
    private int _settleTicks;

    public MouseAimPhase Phase { get; private set; } = MouseAimPhase.YawProbe;

    /// <summary>Mouse counts per radian of camera yaw (signed).</summary>
    public float CountsPerRadianYaw { get; private set; }

    /// <summary>Mouse counts per radian of camera pitch (signed).</summary>
    public float CountsPerRadianPitch { get; private set; }

    public bool IsReady => Phase == MouseAimPhase.Ready;

    /// <summary>
    /// Drop an in-flight probe without forgetting a gain that was already
    /// measured. Losing the target mid-calibration used to call
    /// <see cref="Reset"/>, so every press re-ran the 60-count probe nudge and
    /// the view jerked each time the key was tapped.
    /// </summary>
    public void CancelProbe()
    {
        _probeSent = false;
        _probeDx = _probeDy = 0;
        _settleTicks = 0;
        if (Phase == MouseAimPhase.Ready)
            return;
        CountsPerRadianYaw = 0f;
        CountsPerRadianPitch = 0f;
        Phase = MouseAimPhase.YawProbe;
    }

    /// <summary>Forget the gain. Called when the aim key is pressed again, so a
    /// sensitivity or DPI change is measured afresh instead of trusted.</summary>
    public void Reset()
    {
        Phase = MouseAimPhase.YawProbe;
        CountsPerRadianYaw = 0f;
        CountsPerRadianPitch = 0f;
        _probeSent = false;
        _probeDx = _probeDy = 0;
        _settleTicks = 0;
    }

    /// <summary>
    /// The move to send this tick while calibrating, and the camera it was
    /// measured from. Returns (0,0) while a probe is still in flight.
    /// </summary>
    public (int Dx, int Dy) NextProbe(in AimAngles current)
    {
        if (_probeSent || Phase == MouseAimPhase.Ready)
            return (0, 0);

        _probeYaw = current.Yaw;
        _probePitch = current.Pitch;
        _probeDx = Phase == MouseAimPhase.YawProbe ? ProbeCounts : 0;
        _probeDy = Phase == MouseAimPhase.PitchProbe ? ProbeCounts : 0;
        _probeSent = true;
        _settleTicks = 0;

        return (_probeDx, _probeDy);
    }

    /// <summary>
    /// Read the camera after a probe and turn it into a gain.
    ///
    /// Called every tick while a probe is in flight, and returns true when this
    /// probe is finished (the phase advanced, or the probe was abandoned). It
    /// deliberately waits <see cref="SettleTicks"/> calls before measuring, and
    /// keeps waiting while the turn is still too small to be real, so the gain
    /// is the ratio of the *sent* counts to the *fully applied* turn.
    /// </summary>
    public bool CompleteProbe(in AimAngles now)
    {
        if (!_probeSent)
            return true;                         // nothing in flight

        if (++_settleTicks < SettleTicks)
            return false;                        // input not applied yet

        if (Phase == MouseAimPhase.YawProbe)
        {
            float delta = GameMath.ShortestAngleDelta(_probeYaw, now.Yaw);
            if (MathF.Abs(delta) < MinMeasuredRadians)
                return WaitOrRetry();

            float gain = _probeDx / delta;
            if (!float.IsFinite(gain) || MathF.Abs(gain) < MinGain || MathF.Abs(gain) > MaxGain)
                return WaitOrRetry();            // not plausible

            CountsPerRadianYaw = gain;
            Phase = MouseAimPhase.PitchProbe;
            _probeSent = false;
            return true;
        }

        if (Phase == MouseAimPhase.PitchProbe)
        {
            float delta = now.Pitch - _probePitch;
            if (MathF.Abs(delta) < MinMeasuredRadians)
                return WaitOrRetry();

            float gain = _probeDy / delta;
            if (!float.IsFinite(gain) || MathF.Abs(gain) < MinGain || MathF.Abs(gain) > MaxGain)
                return WaitOrRetry();

            CountsPerRadianPitch = gain;
            Phase = MouseAimPhase.Ready;
            _probeSent = false;
            return true;
        }

        return true;
    }

    /// <summary>Keep waiting for the camera to move; after too long, drop the
    /// probe so <see cref="NextProbe"/> sends a fresh one.</summary>
    private bool WaitOrRetry()
    {
        if (_settleTicks < MaxSettleTicks)
            return false;

        _probeSent = false;
        return true;
    }

    /// <summary>
    /// The move that turns the camera toward <paramref name="target"/>.
    ///
    /// The angle step uses the same <see cref="GameMath.Smooth"/> curve as the
    /// camera write, so "smoothing 1 = instant, 20 = slow" means the same thing
    /// in both modes. <paramref name="maxStep"/> caps one tick's move: a bad
    /// projection or a teleport cannot spin the view before the next frame
    /// re-reads the camera and corrects it.
    /// </summary>
    public (int Dx, int Dy) Plan(in AimAngles current, in AimAngles target,
        float smoothing, float deltaSeconds, int maxStep)
    {
        if (!IsReady)
            return (0, 0);

        var next = GameMath.Smooth(current, target, smoothing, deltaSeconds);
        float dYaw = GameMath.ShortestAngleDelta(current.Yaw, next.Yaw);
        float dPitch = next.Pitch - current.Pitch;

        int dx = ToCounts(dYaw * CountsPerRadianYaw, maxStep);
        int dy = ToCounts(dPitch * CountsPerRadianPitch, maxStep);
        return (dx, dy);
    }

    private static int ToCounts(float counts, int maxStep)
    {
        if (!float.IsFinite(counts))
            return 0;

        int value = (int)MathF.Round(counts);
        int limit = Math.Max(1, maxStep);
        return Math.Clamp(value, -limit, limit);
    }
}
