using System.Runtime.InteropServices;

namespace Zox.App;

/// <summary>
/// Finds the local UDP ports the running Roblox client holds, so the WinDivert
/// filter captures only this client's game sockets and not every UDP socket on
/// the machine. Ports are matched by owning PID from the extended UDP tables
/// (IPv4 and IPv6) - the same lookup Spencer Macro Utilities uses to scope its
/// lag switch to the target process.
/// </summary>
internal static class RobloxNetwork
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int UdpTableOwnerPid = 1;
    private const uint ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(
        IntPtr buffer, ref int size, bool sort, int addressFamily, int tableClass, uint reserved);

    /// <summary>Distinct local UDP ports owned by any of <paramref name="pids"/>, ascending.</summary>
    public static int[] UdpPortsForPids(IReadOnlyCollection<uint> pids)
    {
        if (pids.Count == 0)
            return [];

        var ports = new SortedSet<int>();
        Collect(pids, AfInet, ports);
        Collect(pids, AfInet6, ports);
        return [.. ports];
    }

    private static void Collect(IReadOnlyCollection<uint> pids, int family, SortedSet<int> ports)
    {
        int size = 0;
        uint result = GetExtendedUdpTable(IntPtr.Zero, ref size, false, family, UdpTableOwnerPid, 0);
        if (result != ErrorInsufficientBuffer || size <= 0)
            return;

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            result = GetExtendedUdpTable(buffer, ref size, false, family, UdpTableOwnerPid, 0);
            if (result != 0)
                return;

            uint count = (uint)Marshal.ReadInt32(buffer, 0);

            // MIB_UDPROW_OWNER_PID:      dwLocalAddr, dwLocalPort, dwOwningPid (12 bytes)
            // MIB_UDP6ROW_OWNER_PID:     localAddr[16], dwLocalScopeId, dwLocalPort, dwOwningPid (28 bytes)
            int rowSize = family == AfInet ? 12 : 28;
            int portOffset = family == AfInet ? 4 : 20;
            int pidOffset = family == AfInet ? 8 : 24;

            int rows = Math.Min((int)count, (size - 4) / rowSize);
            for (int index = 0; index < rows; index++)
            {
                int row = 4 + index * rowSize;
                uint pid = (uint)Marshal.ReadInt32(buffer, row + pidOffset);
                if (!pids.Contains(pid))
                    continue;

                uint raw = (uint)Marshal.ReadInt32(buffer, row + portOffset);
                int port = (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));
                if (port is > 0 and <= 65535)
                    ports.Add(port);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
