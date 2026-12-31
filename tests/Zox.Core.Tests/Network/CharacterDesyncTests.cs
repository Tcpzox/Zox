using Zox.Core.Network;
using Xunit;

namespace Zox.Core.Tests;

/// <summary>
/// <see cref="CharacterDesync"/> - the pure rules behind the WinDivert hold.
///
/// The parser is handed real IP packets (not just payloads) because that is
/// what WinDivert captures at the network layer. A wrong header length or a
/// fragment misread as a datagram would drop the wrong bytes, so every
/// malformed shape must return false and pass through untouched.
/// </summary>
public class CharacterDesyncTests
{
    // ---- filter ----------------------------------------------------------

    [Fact]
    public void BuildFilter_is_empty_for_no_ports()
    {
        Assert.Equal("", CharacterDesync.BuildFilter([]));
        Assert.Equal("", CharacterDesync.BuildFilter([0, -1, 70000]));
    }

    [Fact]
    public void BuildFilter_is_outbound_and_uses_sorted_distinct_ports()
    {
        string filter = CharacterDesync.BuildFilter([6000, 5000, 6000]);

        Assert.Equal(
            "outbound and (udp.SrcPort == 5000 or udp.SrcPort == 6000)",
            filter);
    }

    // ---- packet parsing --------------------------------------------------

    private static byte[] UdpPacket(byte[] payload, bool ipv6 = false)
    {
        if (ipv6)
        {
            var packet = new byte[40 + 8 + payload.Length];
            packet[0] = 0x60;
            packet[4] = (byte)((8 + payload.Length) >> 8);
            packet[5] = (byte)(8 + payload.Length);
            packet[6] = 17;
            packet[40 + 4] = (byte)((8 + payload.Length) >> 8);
            packet[40 + 5] = (byte)(8 + payload.Length);
            payload.CopyTo(packet, 48);
            return packet;
        }

        var v4 = new byte[20 + 8 + payload.Length];
        v4[0] = 0x45;
        v4[2] = (byte)(v4.Length >> 8);
        v4[3] = (byte)v4.Length;
        v4[9] = 17;
        v4[20 + 4] = (byte)((8 + payload.Length) >> 8);
        v4[20 + 5] = (byte)(8 + payload.Length);
        payload.CopyTo(v4, 28);
        return v4;
    }

    [Fact]
    public void TryGetUdpPayload_finds_the_payload_in_an_ipv4_packet()
    {
        byte[] payload = [1, 2, 3, 4, 5];
        byte[] packet = UdpPacket(payload);

        Assert.True(CharacterDesync.TryGetUdpPayload(packet, out int offset, out int length));
        Assert.Equal(28, offset);
        Assert.Equal(5, length);
        Assert.Equal(payload, packet.AsSpan(offset, length).ToArray());
    }

    [Fact]
    public void TryGetUdpPayload_finds_the_payload_in_an_ipv6_packet()
    {
        byte[] payload = [9, 8, 7, 6];
        byte[] packet = UdpPacket(payload, ipv6: true);

        Assert.True(CharacterDesync.TryGetUdpPayload(packet, out int offset, out int length));
        Assert.Equal(48, offset);
        Assert.Equal(4, length);
    }

    [Fact]
    public void TryGetUdpPayload_rejects_non_udp_ipv4()
    {
        byte[] packet = UdpPacket([1, 2, 3]);
        packet[9] = 6; // TCP

        Assert.False(CharacterDesync.TryGetUdpPayload(packet, out _, out _));
    }

    [Fact]
    public void TryGetUdpPayload_rejects_truncated_and_fragmented_packets()
    {
        Assert.False(CharacterDesync.TryGetUdpPayload([], out _, out _));
        Assert.False(CharacterDesync.TryGetUdpPayload(new byte[19], out _, out _));

        byte[] packet = UdpPacket([1, 2, 3]);
        packet[6] = 0x20; // more-fragments flag
        Assert.False(CharacterDesync.TryGetUdpPayload(packet, out _, out _));

        byte[] nonFirst = UdpPacket([1, 2, 3]);
        nonFirst[7] = 0x08; // fragment offset
        Assert.False(CharacterDesync.TryGetUdpPayload(nonFirst, out _, out _));
    }

    [Fact]
    public void TryGetUdpPayload_rejects_a_udp_length_claiming_more_than_the_packet()
    {
        byte[] packet = UdpPacket([1, 2, 3]);
        // UDP length field larger than the captured frame: clamp, never read past the end.
        packet[20 + 5] = 200;

        Assert.True(CharacterDesync.TryGetUdpPayload(packet, out int offset, out int length));
        Assert.Equal(28, offset);
        Assert.Equal(3, length);
    }

    // ---- smart drop ------------------------------------------------------

    private static byte[] MovementPayload(int size = 96, byte marker = 0x1F)
    {
        var payload = new byte[size];
        payload[0] = 0x01;
        payload[1] = 0x00;
        payload[2] = 0x00;
        payload[3] = marker;
        payload[4] = 0x01;
        payload[5] = 0x11;
        return payload;
    }

    [Fact]
    public void IsMovementPayload_matches_the_reference_outbound_signature()
    {
        Assert.True(CharacterDesync.IsMovementPayload(MovementPayload(), outbound: true));
        Assert.False(CharacterDesync.IsMovementPayload(MovementPayload(), outbound: false));
    }

    [Fact]
    public void IsMovementPayload_matches_the_inbound_signature_only_inbound()
    {
        byte[] payload = MovementPayload(marker: 0x17);

        Assert.True(CharacterDesync.IsMovementPayload(payload, outbound: false));
        Assert.False(CharacterDesync.IsMovementPayload(payload, outbound: true));
    }

    [Fact]
    public void IsMovementPayload_passes_small_heartbeats_and_acks()
    {
        // Under the 90-byte floor, even with the right header bytes.
        byte[] small = MovementPayload(size: 89);

        Assert.False(CharacterDesync.IsMovementPayload(small, outbound: true));
    }

    [Fact]
    public void IsMovementPayload_passes_unknown_headers()
    {
        byte[] payload = MovementPayload();
        payload[4] = 0x02;

        Assert.False(CharacterDesync.IsMovementPayload(payload, outbound: true));
    }

    // ---- pulse clock -----------------------------------------------------

    [Fact]
    public void PulseTimer_is_not_pulsing_before_the_interval()
    {
        var timer = new DesyncPulseTimer(9_500);
        timer.Reset(1_000);

        Assert.False(timer.IsPulsing(1_000));
        Assert.False(timer.IsPulsing(10_499));
    }

    [Fact]
    public void PulseTimer_opens_a_250ms_window_at_the_interval_then_resumes()
    {
        var timer = new DesyncPulseTimer(9_500);
        timer.Reset(1_000);

        Assert.True(timer.IsPulsing(10_500));
        Assert.True(timer.IsPulsing(10_749));
        Assert.False(timer.IsPulsing(10_750));
        Assert.Equal(20_250, timer.NextPulseAtMs);
    }

    [Fact]
    public void PulseTimer_follows_the_interval_switch_from_udmux_to_rcc()
    {
        var timer = new DesyncPulseTimer(CharacterDesync.UdmuxPulseIntervalMs);
        timer.IntervalMs = CharacterDesync.RccPulseIntervalMs;
        timer.Reset(0);

        Assert.Equal(CharacterDesync.RccPulseIntervalMs, timer.NextPulseAtMs);
        Assert.True(timer.IsPulsing(CharacterDesync.RccPulseIntervalMs));
    }

    // ---- server kind -----------------------------------------------------

    [Fact]
    public void ClassifyConnectingLine_ignores_lines_that_are_not_connecting()
    {
        Assert.Null(CharacterDesync.ClassifyConnectingLine(""));
        Assert.Null(CharacterDesync.ClassifyConnectingLine("Joining game..."));
    }

    [Fact]
    public void ClassifyConnectingLine_distinguishes_udmux_from_direct_rcc()
    {
        Assert.False(CharacterDesync.ClassifyConnectingLine(
            "Connecting to UDMUX server 1.2.3.4:5678 and RCC server 5.6.7.8:9000"));
        Assert.True(CharacterDesync.ClassifyConnectingLine(
            "Connecting to RCC server 5.6.7.8:9000"));
    }
}
