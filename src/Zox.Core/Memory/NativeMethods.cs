using System.Runtime.InteropServices;

namespace Zox.Core.Memory;

/// <summary>
/// Win32 P/Invoke layer — direct port of the ctypes bindings in
/// vanta_injector.py. Internal to Zox.Core; nothing else touches raw handles.
/// </summary>
internal static class NativeMethods
{
    public const uint PROCESS_ALL_ACCESS = 0x1F0FFF;

    /// <summary>
    /// The least rights the engine actually needs: VM_OPERATION | VM_READ |
    /// VM_WRITE | QUERY_INFORMATION. Used when ALL_ACCESS is refused — an
    /// anti-cheat or EDR can deny the broad mask while still allowing the
    /// exact operations a write requires.
    /// </summary>
    public const uint PROCESS_WRITE_RIGHTS = 0x0438;
    public const uint TH32CS_SNAPMODULE = 0x08;
    public const uint TH32CS_SNAPPROCESS = 0x02;
    public const uint PAGE_EXECUTE_READWRITE = 0x40;
    public const uint PAGE_EXECUTE_READ = 0x20;
    public const uint PAGE_READWRITE = 0x04;
    public const uint STILL_ACTIVE = 259;
    public const uint MEM_COMMIT = 0x1000;
    public const uint MEM_RESERVE = 0x2000;
    public const uint MEM_RELEASE = 0x8000;

    // CharSet.Unicode is REQUIRED, not cosmetic. Without it the ByValTStr
    // fields marshal as ANSI (1 byte/char) and the struct comes out 304 bytes
    // instead of 568 on x64 — CreateToolhelp32Snapshot's Process32FirstW then
    // fails outright with ERROR_NO_MORE_FILES (24) and process discovery
    // silently returns nothing. Caught by the live Roblox test on 2026-10-02;
    // every fake-based test passed while this was broken.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public int th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    // same CharSet requirement as PROCESSENTRY32W above
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MODULEENTRY32W
    {
        public uint dwSize;
        public uint th32ModuleID;
        public uint th32ProcessID;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExePath;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool Module32FirstW(IntPtr snap, ref MODULEENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool Module32NextW(IntPtr snap, ref MODULEENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool ReadProcessMemory(
        IntPtr h, nuint address, byte[] buffer, nint size, out nint read);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool WriteProcessMemory(
        IntPtr h, nuint address, byte[] buffer, nint size, out nint written);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool VirtualProtectEx(
        IntPtr h, nuint address, nint size, uint newProt, out uint oldProt);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetExitCodeProcess(IntPtr h, out uint code);

    /// <summary>
    /// The native write, which succeeds on pages where WriteProcessMemory is
    /// refused. Returns an NTSTATUS: 0 is success. This is the first attempt in
    /// <see cref="ProcessMemory.Write"/> — the kernel path does not go through
    /// the Win32 write's same checks, so it lands on a protected page that the
    /// plain call fails on.
    /// </summary>
    [DllImport("ntdll.dll")]
    public static extern int NtWriteVirtualMemory(
        IntPtr process, nuint address, byte[] buffer, nint size, out nint written);

    /// <summary>Native page-protection change; the ntdll twin of
    /// VirtualProtectEx, used by the NtProtect write method.</summary>
    [DllImport("ntdll.dll")]
    public static extern int NtProtectVirtualMemory(
        IntPtr process, ref nuint baseAddress, ref nuint regionSize,
        uint newProtect, out uint oldProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    public static extern IntPtr GetProcAddress(IntPtr module, string procName);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr VirtualAlloc(
        IntPtr address, nuint size, uint allocationType, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool VirtualFree(IntPtr address, nuint size, uint freeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool VirtualProtect(
        IntPtr address, nuint size, uint newProtect, out uint oldProtect);

    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr VirtualQueryEx(
        IntPtr process, nuint address, out MEMORY_BASIC_INFORMATION info, nint length);
}
