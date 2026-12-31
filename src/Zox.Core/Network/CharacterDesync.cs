using System.Globalization;

namespace Zox.Core.Network;

/// <summary>
/// The pure rules behind character desync, kept away from Win32 so the filter,
/// the packet classification and the pulse clock can be tested without a
/// driver:
///
///   * <see cref="BuildFilter"/> - the WinDivert filter for Roblox's UDP ports;
///   * <see cref="TryGetUdpPayload"/> - the UDP payload range of an IPv4/IPv6
///     packet, or false so the caller passes the packet through untouched;
///   * <see cref="IsMovementPayload"/> - the Smart Drop heuristic ported from
///     Spencer Macro Utilities' WinDivert lag switch: large payloads carrying
///     the movement packet id are dropped, small heartbeats and ACKs pass;
///   * <see cref="PulseIntervalMs"/> - how long the hold can run between
///     keep-alive pulses (a UDMUX server tolerates minutes, a direct RCC
///     server times out in about ten seconds);
///   * <see cref="ClassifyConnectingLine"/> - which kind of server Roblox's
///     own log line names.
/// </summary>
public static class CharacterDesync
{
    /// <summary>
    /// RakNet-like control traffic (ACKs, pings) is under this size; movement
    /// payloads in the reference implementation are 90 bytes and up.
    /// </summary>
    public const int MinPayloadLength = 90;

    /// <summary>How long one keep-alive window lets every packet through.</summary>
    public const int SafetyPulseMs = 250;

    /// <summary>UDMUX server: an outbound-only hold can go about five minutes between pulses.</summary>
    public const int UdmuxPulseIntervalMs = 290_000;

    /// <summary>Direct RCC server: the connection gives up after about ten seconds; pulse every 9.5 s.</summary>
    public const int RccPulseIntervalMs = 9_500;

    /// <summary>
    /// WinDivert filter for the client's own outbound UDP ports. Empty when
    /// no port is usable - the caller waits instead of opening an empty filter
    /// (an empty filter would compile to "false" and never capture anything).
    /// </summary>
    public static string BuildFilter(IEnumerable<int> udpPorts)
    {
        ArgumentNullException.ThrowIfNull(udpPorts);

        var ports = udpPorts
            .Where(static p => p is > 0 and <= 65535)
            .Distinct()
            .OrderBy(static p => p)
            .ToList();

        if (ports.Count == 0)
            return "";

        var clauses = ports.Select(static p =>
            "udp.SrcPort == " + p.ToString(CultureInfo.InvariantCulture));

        return "outbound and (" + string.Join(" or ", clauses) + ")";
    }

    /// <summary>
    /// The Smart Drop rule. A payload is a movement update when it is at least
    /// <see cref="MinPayloadLength"/> bytes, starts with the reference's
    /// 01 00 00 id-marker 01 11 header, and carries the outbound movement id
    /// (0x1F) - or the inbound id (0x17) for an inbound packet. Everything
    /// else, including a malformed or unknown shape, returns false and is
    /// passed through: the filter must never drop traffic it does not
    /// recognise.
    /// </summary>
    public static bool IsMovementPayload(ReadOnlySpan<byte> payload, bool outbound)
    {
        if (payload.Length < MinPayloadLength)
            return false;

        if (payload[0] != 0x01 || payload[1] != 0x00 || payload[2] != 0x00 ||
            payload[4] != 0x01 || payload[5] != 0x11)
            return false;

        return outbound ? payload[3] == 0x1F : payload[3] == 0x17;
    }

    /// <summary>
    /// The UDP payload slice of an IP packet, as WinDivert's network layer
    /// hands them over (the IP header is first). Returns false for anything
    /// that is not a whole, unfragmented UDP datagram - non-UDP, fragments,
    /// truncated headers - so the caller can reinject it unchanged.
    /// </summary>
    public static bool TryGetUdpPayload(ReadOnlySpan<byte> packet, out int offset, out int length)
    {
        offset = 0;
        length = 0;

        if (packet.Length < 20)
            return false;

        return (packet[0] >> 4) switch
        {
            4 => TryParseIPv4Udp(packet, out offset, out length),
            6 => TryParseIPv6Udp(packet, out offset, out length),
            _ => false,
        };
    }

    private static bool TryParseIPv4Udp(ReadOnlySpan<byte> packet, out int offset, out int length)
    {
        offset = 0;
        length = 0;

        int headerLength = (packet[0] & 0x0F) * 4;
        if (headerLength < 20 || packet.Length < headerLength)
            return false;

        if (packet[9] != 17) // UDP
            return false;

        int totalLength = (packet[2] << 8) | packet[3];
        if (totalLength < headerLength + 8)
            return false;

        int end = Math.Min(packet.Length, totalLength);

        // A fragment other than a whole datagram cannot be classified safely.
        int flagsAndFragment = (packet[6] << 8) | packet[7];
        if ((flagsAndFragment & 0x3FFF) != 0)
            return false;

        return TryParseUdp(packet, headerLength, end, out offset, out length);
    }

    private static bool TryParseIPv6Udp(ReadOnlySpan<byte> packet, out int offset, out int length)
    {
        offset = 0;
        length = 0;

        if (packet.Length < 40)
            return false;

        int payloadLength = (packet[4] << 8) | packet[5];
        int end = payloadLength == 0
            ? packet.Length
            : Math.Min(packet.Length, 40 + payloadLength);

        int next = packet[6];
        int position = 40;

        // Walk a short chain of extension headers; stop at UDP or at anything
        // that cannot be bounded cleanly.
        for (int guard = 0; guard < 8; guard++)
        {
            if (next == 17)
                return TryParseUdp(packet, position, end, out offset, out length);

            switch (next)
            {
                case 0:  // hop-by-hop options
                case 43: // routing
                case 60: // destination options
                {
                    if (position + 2 > end)
                        return false;

                    int extensionLength = (packet[position + 1] + 1) * 8;
                    if (position + extensionLength > end)
                        return false;

                    next = packet[position];
                    position += extensionLength;
                    break;
                }
                case 44: // fragment
                {
                    if (position + 8 > end)
                        return false;

                    int fragment = (packet[position + 2] << 8) | packet[position + 3];
                    bool moreFragments = (fragment & 0x0001) != 0;
                    bool hasOffset = (fragment & 0xFFF8) != 0;
                    if (moreFragments || hasOffset)
                        return false;

                    next = packet[position];
                    position += 8;
                    break;
                }
                case 51: // authentication header
                {
                    if (position + 2 > end)
                        return false;

                    int headerLength = (packet[position + 1] + 2) * 4;
                    if (position + headerLength > end)
                        return false;

                    next = packet[position];
                    position += headerLength;
                    break;
                }
                default:
                    return false;
            }
        }

        return false;
    }

    private static bool TryParseUdp(
        ReadOnlySpan<byte> packet, int udpOffset, int end, out int offset, out int length)
    {
        offset = 0;
        length = 0;

        if (udpOffset + 8 > end)
            return false;

        int udpLength = (packet[udpOffset + 4] << 8) | packet[udpOffset + 5];
        if (udpLength < 8)
            return false;

        int payloadOffset = udpOffset + 8;
        int payloadEnd = Math.Min(end, udpOffset + udpLength);
        if (payloadEnd < payloadOffset)
            return false;

        offset = payloadOffset;
        length = payloadEnd - payloadOffset;
        return true;
    }

    /// <summary>Milliseconds between keep-alive pulses for the server kind.</summary>
    public static int PulseIntervalMs(bool rcc) =>
        rcc ? RccPulseIntervalMs : UdmuxPulseIntervalMs;

    /// <summary>
    /// Reads one Roblox log line. Returns null when the line is not a
    /// "Connecting to ..." line, false when it names both UDMUX and RCC
    /// (the UDMUX server case in the reference parser), and true for a direct
    /// RCC address.
    /// </summary>
    public static bool? ClassifyConnectingLine(string line)
    {
        if (string.IsNullOrEmpty(line) ||
            !line.Contains("Connecting to ", StringComparison.Ordinal))
            return null;

        bool udmux = line.Contains("UDMUX", StringComparison.Ordinal);
        bool rcc = line.Contains("RCC", StringComparison.Ordinal);

        return !(udmux && rcc);
    }
}
