using System.Diagnostics;
using Zox.Core.Logging;

namespace Zox.Core.Memory;

/// <summary>Roblox process discovery — port of find_pid() from v3.1.</summary>
public static class ProcessLocator
{
    public const string RobloxProcessName = "RobloxPlayerBeta.exe";

    /// <summary>
    /// Every matching PID, NEWEST process first.
    ///
    /// WHY ORDER MATTERS. The Roblox desktop app (<c>RobloxPlayerBeta --app</c>,
    /// which is what Zox launches) is the same executable as the game. Joining a
    /// place starts a SECOND, newer process for the game and leaves the app
    /// shell running. Attaching to "the first match" therefore attaches to the
    /// shell — a client with a camera and a Players list that never has a
    /// character — so the ESP and the aimbot see nobody while the game is fine
    /// in the process next door.
    /// </summary>
    public static IReadOnlyList<uint> FindPids(string processName = RobloxProcessName)
    {
        string name = Path.GetFileNameWithoutExtension(processName);
        var found = new List<(uint Pid, DateTime Started)>();

        foreach (Process process in Process.GetProcessesByName(name))
        {
            try
            {
                found.Add(((uint)process.Id, process.StartTime));
            }
            catch (Exception)
            {
                // A process that vanished between enumeration and StartTime is
                // still worth attaching to if it is the only one; order it last.
                found.Add(((uint)process.Id, DateTime.MinValue));
            }
            finally
            {
                process.Dispose();
            }
        }

        found.Sort((a, b) => b.Started.CompareTo(a.Started));
        return found.ConvertAll(f => f.Pid);
    }

    /// <summary>First PID whose exe name matches (case-insensitive), or 0.</summary>
    public static uint FindPid(string processName = RobloxProcessName)
    {
        IntPtr snap = NativeMethods.CreateToolhelp32Snapshot(
            NativeMethods.TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
            return 0;

        try
        {
            var entry = new NativeMethods.PROCESSENTRY32W();
            entry.dwSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(
                typeof(NativeMethods.PROCESSENTRY32W));

            if (!NativeMethods.Process32FirstW(snap, ref entry))
                return 0;

            do
            {
                if (string.Equals(entry.szExeFile, processName, StringComparison.OrdinalIgnoreCase))
                    return entry.th32ProcessID;
            } while (NativeMethods.Process32NextW(snap, ref entry));

            return 0;
        }
        finally
        {
            NativeMethods.CloseHandle(snap);
        }
    }
}

/// <summary>
/// Handle to a live process + main-module base — port of the Memory class
/// from vanta_injector.py, including the hot-update guard: after a Roblox
/// update the same PID can host a NEW module at a different base, so the
/// cached base is re-verified on every attach. Writing stale-base offsets
/// would corrupt unrelated memory.
/// </summary>
public class ProcessMemory : IDisposable
{
    private readonly EventSink? _log;
    private IntPtr _handle;
    private uint _pid;
    private nuint _base;
    private uint _moduleSize;
    private int _lastWin32Error;

    public ProcessMemory(EventSink? log = null) => _log = log;

    /// <summary>Last Win32 error from a failed write (0 = none).</summary>
    public int LastWin32Error => _lastWin32Error;

    public virtual uint Pid => _pid;
    public virtual nuint BaseAddress => _base;
    public virtual uint ModuleSize => _moduleSize;
    public virtual bool IsAttached => _handle != IntPtr.Zero;

    /// <summary>
    /// Attach to a PID, resolving the Roblox module base. Retries briefly:
    /// a freshly launched client appears in the process table before its main
    /// module is enumerable, and the old three-try window sometimes expired
    /// inside that gap. Four tries at 600 ms covers the startup stall without
    /// making a genuinely dead client feel like a hang.
    /// </summary>
    public virtual bool Attach(uint pid, int retries = 4)
    {
        for (int attempt = 0; attempt < Math.Max(1, retries); attempt++)
        {
            if (TryAttach(pid))
                return true;
            if (attempt < retries - 1)
                Thread.Sleep(600);   // client may still be starting
        }
        Detach();
        return false;
    }

    private bool TryAttach(uint pid)
    {
        // same PID already attached? re-verify the cached base (hot-update guard)
        if (_handle != IntPtr.Zero && _pid == pid && _base != 0)
        {
            var (b, s) = GetModuleInfo(pid, ProcessLocator.RobloxProcessName);
            if (b != 0)
            {
                if (b == _base)
                    return true;
                _log?.Warn($"Roblox module moved (hot-update?): base {_base:X} -> {b:X}");
                _base = b;
                _moduleSize = s;
                return true;
            }
            Detach();
            return false;
        }

        Detach();
        IntPtr h = NativeMethods.OpenProcess(NativeMethods.PROCESS_ALL_ACCESS, false, pid);
        if (h == IntPtr.Zero)
        {
            int allAccessError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();

            // ALL_ACCESS is the convenient mask, not the required one. Some
            // configurations refuse it while permitting the four rights the
            // engine actually uses — retry narrow before calling the attach
            // dead.
            h = NativeMethods.OpenProcess(NativeMethods.PROCESS_WRITE_RIGHTS, false, pid);
            if (h == IntPtr.Zero)
            {
                _lastWin32Error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                return false;
            }

            _log?.Info($"attached with limited rights (0x{NativeMethods.PROCESS_WRITE_RIGHTS:X}) " +
                       $"— PROCESS_ALL_ACCESS was denied (Win32 {allAccessError})");
        }

        var (baseAddr, size) = GetModuleInfo(pid, ProcessLocator.RobloxProcessName);
        if (baseAddr == 0)
        {
            NativeMethods.CloseHandle(h);
            return false;
        }

        _handle = h;
        _pid = pid;
        _base = baseAddr;
        _moduleSize = size;
        return true;
    }

    /// <summary>(base, size) of the named module inside a process, or (0, 0).</summary>
    private static (nuint Base, uint Size) GetModuleInfo(uint pid, string moduleName)
    {
        IntPtr snap = NativeMethods.CreateToolhelp32Snapshot(
            NativeMethods.TH32CS_SNAPMODULE, pid);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
            return (0, 0);

        try
        {
            var entry = new NativeMethods.MODULEENTRY32W();
            entry.dwSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(
                typeof(NativeMethods.MODULEENTRY32W));

            if (!NativeMethods.Module32FirstW(snap, ref entry))
                return (0, 0);

            do
            {
                if (string.Equals(entry.szModule, moduleName, StringComparison.OrdinalIgnoreCase))
                    return ((nuint)entry.modBaseAddr, entry.modBaseSize);
            } while (NativeMethods.Module32NextW(snap, ref entry));

            return (0, 0);
        }
        finally
        {
            NativeMethods.CloseHandle(snap);
        }
    }

    public void Detach()
    {
        if (_handle != IntPtr.Zero)
        {
            try { NativeMethods.CloseHandle(_handle); } catch { /* closing a dead handle is fine */ }
        }
        _handle = IntPtr.Zero;
        _pid = 0;
        _base = 0;
        _moduleSize = 0;
    }

    /// <summary>Read size bytes at address, or null on failure/partial read.</summary>
    public virtual byte[]? Read(nuint address, int size)
    {
        if (_handle == IntPtr.Zero || size <= 0)
            return null;
        var buf = new byte[size];
        if (!NativeMethods.ReadProcessMemory(_handle, address, buf, size, out nint got)
            || got != size)
            return null;
        return buf;
    }

    /// <summary>
    /// Read into a caller-owned buffer, so hot loops (the ESP projects hundreds
    /// of points a frame) do not allocate a byte[] per read. Virtual so tests
    /// can fake the backend.
    /// </summary>
    public virtual bool ReadInto(nuint address, byte[] buffer, int count)
    {
        if (_handle == IntPtr.Zero || count <= 0 || buffer.Length < count)
            return false;
        return NativeMethods.ReadProcessMemory(
                   _handle, address, buffer, count, out nint got)
               && got == count;
    }

    /// <summary>
    /// The write chain: NtWriteVirtualMemory first, then WriteProcessMemory.
    /// Both return the same "all bytes landed" guarantee.
    ///
    /// WHY TWO. Roblox (and any anti-cheat in front of it) refuses a plain
    /// WriteProcessMemory on some of its pages while the native call still
    /// succeeds — the Win32 wrapper is the one being watched. NtWrite is tried
    /// first because it also works on the pages the wrapper would refuse; the
    /// Win32 call remains as the fallback for the (rare) handle where the
    /// native path is blocked but the documented one is not.
    ///
    /// Virtual so tests can fake the backend.
    /// </summary>
    public virtual bool Write(nuint address, ReadOnlySpan<byte> data)
    {
        if (_handle == IntPtr.Zero || data.Length == 0)
            return false;

        byte[] bytes = data.ToArray();

        int status = NativeMethods.NtWriteVirtualMemory(
            _handle, address, bytes, bytes.Length, out nint nativeWritten);
        if (status == 0 && nativeWritten == bytes.Length)
            return true;

        bool ok = NativeMethods.WriteProcessMemory(
            _handle, address, bytes, bytes.Length, out nint written);
        ok = ok && written == bytes.Length;
        if (!ok)
            _lastWin32Error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        return ok;
    }

    /// <summary>VirtualProtectEx to RWX, write, restore protection — the fallback path.</summary>
    public virtual bool WriteWithProtection(nuint address, ReadOnlySpan<byte> data)
    {
        if (_handle == IntPtr.Zero || data.Length == 0)
            return false;

        byte[] bytes = data.ToArray();
        if (!NativeMethods.VirtualProtectEx(_handle, address, bytes.Length,
                NativeMethods.PAGE_EXECUTE_READWRITE, out uint oldProt))
            return false;

        bool ok = false;
        try
        {
            int status = NativeMethods.NtWriteVirtualMemory(
                _handle, address, bytes, bytes.Length, out nint nativeWritten);
            ok = status == 0 && nativeWritten == bytes.Length;

            if (!ok)
            {
                ok = NativeMethods.WriteProcessMemory(
                         _handle, address, bytes, bytes.Length, out nint written)
                     && written == bytes.Length;
            }
        }
        finally
        {
            // Always put the page back, even when the write failed: leaving a
            // page executable-read-write is a bigger gift than the write.
            NativeMethods.VirtualProtectEx(_handle, address, bytes.Length, oldProt, out _);
        }
        return ok;
    }

    /// <summary>A committed, readable memory region of the process.</summary>
    public readonly record struct MemoryRegion(nuint Base, nuint Size, uint Protect, bool Writable);

    /// <summary>
    /// Committed readable regions of the process, used by the local flag
    /// scanner. Empty for a fake that does not override it.
    /// </summary>
    public virtual IReadOnlyList<MemoryRegion> ReadableRegions()
    {
        var list = new List<MemoryRegion>();
        if (_handle == IntPtr.Zero)
            return list;

        const uint readableBits = 0x02 | 0x04 | 0x08 | 0x20 | 0x40 | 0x80;
        const uint writableBits = 0x04 | 0x08 | 0x40 | 0x80;
        nuint at = 0x10000;
        nuint limit = (nuint)0x0000_7FFF_FFFF_FFFFUL;

        while (at < limit)
        {
            if (NativeMethods.VirtualQueryEx(_handle, at, out var info,
                    (nint)System.Runtime.InteropServices.Marshal.SizeOf<
                        NativeMethods.MEMORY_BASIC_INFORMATION>()) == IntPtr.Zero)
                break;

            ulong size = (ulong)info.RegionSize.ToInt64();
            if (size == 0)
                break;

            uint protect = info.Protect;
            if (info.State == NativeMethods.MEM_COMMIT
                && (protect & 0x01) == 0            // PAGE_NOACCESS
                && (protect & 0x100) == 0           // PAGE_GUARD
                && (protect & readableBits) != 0)
            {
                list.Add(new MemoryRegion((nuint)info.BaseAddress.ToInt64(), (nuint)size,
                    protect, (protect & writableBits) != 0));
            }

            at += (nuint)size;
        }

        return list;
    }

    /// <summary>Process still alive? (exit code STILL_ACTIVE == 259). Virtual so tests can fake liveness.</summary>
    public virtual bool IsAlive()
    {
        if (_handle == IntPtr.Zero)
            return false;
        return NativeMethods.GetExitCodeProcess(_handle, out uint code)
            && code == NativeMethods.STILL_ACTIVE;
    }

    public void Dispose() => Detach();
}
