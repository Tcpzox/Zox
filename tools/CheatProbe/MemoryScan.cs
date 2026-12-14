using System.Runtime.InteropServices;

namespace CheatProbe;

/// <summary>
/// Find every instance of a class in a process, by scanning committed private
/// memory for the class-descriptor pointer that every Instance stores at +24.
///
/// This exists because one pointer is not enough: the Roblox desktop app runs
/// the LuaApp UI in a real engine of its own, so FakeDataModel can name the
/// app's DataModel while the game's lives somewhere else entirely.
/// </summary>
public static class MemoryScan
{
    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessVmRead = 0x0010;

    private const uint MemCommit = 0x1000;
    private const uint MemPrivate = 0x20000;
    private const uint MemImage = 0x1000000;

    private const uint PageNoAccess = 0x01;
    private const uint PageGuard = 0x100;

    private const int InstanceClassDescriptor = 24;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQueryEx(IntPtr handle, IntPtr address,
        out MemoryBasicInformation info, nuint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr handle, IntPtr address,
        byte[] buffer, nuint size, out nuint read);

    /// <summary>Every 8-byte-aligned place in private memory that holds
    /// <paramref name="value"/>. Used to find what references a known object.</summary>
    public static List<long> FindValue(uint pid, long value, Action<string> log) =>
        Scan(pid, BitConverter.GetBytes(value), 0, includeImages: true, log);

    /// <summary>
    /// Addresses of objects whose +24 field equals <paramref name="descriptor"/>,
    /// which is the static class descriptor for one class. Only committed
    /// private (heap) pages are scanned; the image is not where instances live.
    /// </summary>
    public static List<long> FindByDescriptor(uint pid, long descriptor, Action<string> log) =>
        Scan(pid, BitConverter.GetBytes(descriptor), InstanceClassDescriptor, false, log);

    private static List<long> Scan(uint pid, byte[] needle, int instanceOffset,
        bool includeImages, Action<string> log)
    {
        var hits = new List<long>();
        IntPtr handle = OpenProcess(ProcessQueryInformation | ProcessVmRead, false, pid);
        if (handle == IntPtr.Zero)
        {
            log($"scan: could not open pid {pid}");
            return hits;
        }

        try
        {
            const int chunkSize = 4 * 1024 * 1024;
            var buffer = new byte[chunkSize];

            long address = 0;
            long scannedMb = 0;
            int regions = 0;

            while (address < 0x7FFF_FFFF_FFFF)
            {
                if (VirtualQueryEx(handle, (IntPtr)address, out var info,
                        (nuint)Marshal.SizeOf<MemoryBasicInformation>()) == 0)
                    break;

                long baseAddress = (long)info.BaseAddress;
                long regionSize = (long)info.RegionSize;
                if (regionSize <= 0)
                    break;

                uint wanted = includeImages ? MemPrivate | MemImage : MemPrivate;
                bool readable = (info.State & MemCommit) != 0 &&
                                (info.Type & wanted) != 0 &&
                                (info.Protect & PageNoAccess) == 0 &&
                                (info.Protect & PageGuard) == 0;

                if (readable && regionSize >= 0x10000)
                {
                    regions++;
                    for (long offset = 0; offset < regionSize; offset += chunkSize)
                    {
                        int size = (int)Math.Min(chunkSize, regionSize - offset);
                        if (!ReadProcessMemory(handle, (IntPtr)(baseAddress + offset),
                                buffer, (nuint)size, out nuint got))
                            continue;

                        scannedMb += size / (1024 * 1024);
                        int count = (int)got - needle.Length + 1;
                        for (int i = 0; i < count; i++)
                        {
                            if (buffer[i] != needle[0] || buffer[i + 1] != needle[1] ||
                                buffer[i + 2] != needle[2] || buffer[i + 3] != needle[3])
                                continue;

                            int at = i;
                            if (BitConverter.ToInt64(buffer, at) !=
                                BitConverter.ToInt64(needle, 0))
                                continue;

                            long instance = baseAddress + offset + at - instanceOffset;
                            if (instance > 0)
                                hits.Add(instance);
                        }
                    }
                }

                long next = baseAddress + regionSize;
                if (next <= address)
                    break;
                address = next;
            }

            log($"scan: {regions} region(s), {scannedMb} MB, {hits.Count} hit(s)");
        }
        finally
        {
            CloseHandle(handle);
        }

        return hits;
    }
}
