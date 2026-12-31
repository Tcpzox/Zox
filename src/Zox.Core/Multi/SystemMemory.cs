using System.Runtime.InteropServices;

namespace Zox.Core.Multi;

/// <summary>Physical memory snapshot for the Multi tab's RAM readout.</summary>
public readonly record struct SystemMemoryInfo(long TotalBytes, long AvailableBytes)
{
    public long UsedBytes => Math.Max(0, TotalBytes - AvailableBytes);
}

public static class SystemMemory
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    /// <summary>Total and currently available physical RAM; zeroes if the API fails.</summary>
    public static SystemMemoryInfo Read()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status))
                return default;
            long total = status.TotalPhys > long.MaxValue ? long.MaxValue : (long)status.TotalPhys;
            long available = status.AvailPhys > long.MaxValue ? long.MaxValue : (long)status.AvailPhys;
            return new SystemMemoryInfo(total, available);
        }
        catch
        {
            return default;
        }
    }
}
