using System.Runtime.InteropServices;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

public static partial class LocalOffsetDumper
{
    // ------------------------------------------------------------- win32 bits

    private readonly record struct Chunk(byte[] Bytes, int Index, long Address);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemInfo
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQueryEx(IntPtr handle, IntPtr address,
        out MemInfo info, nuint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr handle, IntPtr address,
        byte[] buffer, nuint size, out nuint read);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? cls, string? title);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr window, out Rect rect);

    private static (int W, int H) ClientSize()
    {
        foreach (string? title in new string?[] { "Roblox", "" })
        {
            IntPtr w = FindWindow(null, title);
            if (w == IntPtr.Zero)
                continue;
            if (GetClientRect(w, out var rect))
                return (rect.Right - rect.Left, rect.Bottom - rect.Top);
        }
        return (0, 0);
    }
}
