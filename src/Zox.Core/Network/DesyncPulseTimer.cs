namespace Zox.Core.Network;

/// <summary>
/// The keep-alive pulse clock for character desync.
///
/// A hold that suppresses movement updates forever would eventually be dropped
/// by the server, so the reference implementation lets every packet through for
/// 250 ms at an interval (about five minutes for UDMUX, 9.5 s for a direct RCC
/// server) and then resumes the hold. This type only answers "is this packet
/// inside a pulse window right now?" - the capture loop asks it once per
/// packet and drops only outside a pulse.
///
/// One thread (the capture thread) calls <see cref="IsPulsing"/>; the UI
/// thread may read <see cref="NextPulseAtMs"/> for the countdown.
/// </summary>
public sealed class DesyncPulseTimer
{
    private readonly int _pulseMs;
    private int _intervalMs;
    private long _nextPulseAt;
    private long _pulseUntil;

    public DesyncPulseTimer(int intervalMs, int pulseMs = CharacterDesync.SafetyPulseMs)
    {
        _pulseMs = Math.Max(1, pulseMs);
        _intervalMs = Math.Max(1, intervalMs);
    }

    /// <summary>Interval between pulses. Written when the server kind changes.</summary>
    public int IntervalMs
    {
        get => Volatile.Read(ref _intervalMs);
        set => Volatile.Write(ref _intervalMs, Math.Max(1, value));
    }

    /// <summary>The 250 ms window length, for the status text.</summary>
    public int PulseMs => _pulseMs;

    /// <summary>When the next pulse window opens, in the same clock as the argument to Reset.</summary>
    public long NextPulseAtMs => Interlocked.Read(ref _nextPulseAt);

    /// <summary>Start a fresh schedule: the first pulse is one interval from now.</summary>
    public void Reset(long nowMs)
    {
        Interlocked.Exchange(ref _nextPulseAt, nowMs + IntervalMs);
        Interlocked.Exchange(ref _pulseUntil, long.MinValue);
    }

    /// <summary>
    /// True while every packet must be passed through. Called once per packet;
    /// the first call at or after the scheduled moment opens the 250 ms window.
    /// </summary>
    public bool IsPulsing(long nowMs)
    {
        long next = Interlocked.Read(ref _nextPulseAt);
        if (nowMs >= next)
        {
            long until = nowMs + _pulseMs;
            Interlocked.Exchange(ref _pulseUntil, until);
            Interlocked.Exchange(ref _nextPulseAt, until + IntervalMs);
            return true;
        }

        return nowMs < Interlocked.Read(ref _pulseUntil);
    }
}
