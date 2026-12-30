using System.Diagnostics;
using Zox.Core.Logging;

namespace Zox.Core.Memory;

/// <summary>Roblox process discovery — port of find_pid() from v3.1.</summary>
public static class ProcessLocator
{
    public const string RobloxProcessName = "RobloxPlayerBeta.exe";

    // Several background pollers ask the same question (the watcher, the cheat
    // worker, the flag proxy, pages). A short shared TTL turns those into one
    // process enumeration per window without delaying detection visibly.
    private const long CacheTtlMs = 450;
    private static readonly object CacheGate = new();
    private static string _cacheName = "";
    private static uint[] _cachePids = [];
    private static long _cacheAt = long.MinValue;

    /// <summary>Forget the cached snapshot; the next call enumerates again.</summary>
    public static void InvalidateCache()
    {
        lock (CacheGate)
        {
            _cachePids = [];
            _cacheAt = long.MinValue;
        }
    }

    /// <summary>
    /// Every matching PID, NEWEST process first.
    ///
    /// WHY ORDER MATTERS. The Roblox desktop app (<c>RobloxPlayerBeta --app</c>,
    /// which is what Zox launches) is the same executable as the game. Joining a
    /// place starts a SECOND, newer process for the game and leaves the app
    /// shell running. Attaching to "the first match" therefore attaches to the
    /// shell - a client with a camera and a Players list that never has a
    /// character - so the ESP and the aimbot see nobody while the game is fine
    /// in the process next door.
    /// </summary>
    public static IReadOnlyList<uint> FindPids(string processName = RobloxProcessName)
    {
        long now = Environment.TickCount64;
        lock (CacheGate)
        {
            if (string.Equals(_cacheName, processName, StringComparison.Ordinal)
                && now - _cacheAt < CacheTtlMs)
                return _cachePids;
        }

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
        uint[] pids = found.ConvertAll(f => f.Pid).ToArray();
        lock (CacheGate)
        {
            _cacheName = processName;
            _cachePids = pids;
            _cacheAt = now;
        }
        return pids;
    }

    /// <summary>Newest PID whose exe name matches (case-insensitive), or 0.</summary>
    public static uint FindPid(string processName = RobloxProcessName)
    {
        IReadOnlyList<uint> pids = FindPids(processName);
        return pids.Count > 0 ? pids[0] : 0;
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
    private volatile InjectionMethod _method = InjectionMethod.Auto;
    private int _directFallbackLogged;
    private int _indirectFallbackLogged;
    private volatile string _lastWritePath = "";

    public ProcessMemory(EventSink? log = null) => _log = log;

    /// <summary>Last Win32 error from a failed write (0 = none).</summary>
    public int LastWin32Error => _lastWin32Error;

    /// <summary>
    /// Which primitive actually landed the last successful write (for example
    /// "NtWriteVirtualMemory", "Indirect syscall", "NtProtectVirtualMemory +
    /// NtWrite" or "VirtualProtectEx"). Empty before the first write. The
    /// injection doctor and method tester read this to show the real route.
    /// </summary>
    public string LastWritePath => _lastWritePath;

    private void NoteWritePath(string path)
    {
        if (string.Equals(_lastWritePath, path, StringComparison.Ordinal))
            return;
        _lastWritePath = path;
        _log?.Info($"write path: {path}");
    }

    /// <summary>Which write path this handle uses. Read by the worker,
    /// sweeper and cheat threads; set from the UI via ApplySettings.</summary>
    public InjectionMethod Method
    {
        get => _method;
        set => _method = value;
    }

    /// <summary>True when Write() already flips page protection itself, so
    /// the engine's VPEX fallback would only repeat the same attempt.</summary>
    public bool UsesProtectionFirst => _method is InjectionMethod.VirtualProtectEx
        or InjectionMethod.NtProtectVirtualMemory;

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
        if (_method == InjectionMethod.DirectSyscall
            && DirectSyscall.IsAvailable
            && DirectSyscall.TryRead(_handle, address, buf, size, out nint direct)
            && direct == size)
            return buf;
        if (_method == InjectionMethod.IndirectSyscall
            && IndirectSyscall.IsAvailable
            && IndirectSyscall.TryRead(_handle, address, buf, size, out nint indirect)
            && indirect == size)
            return buf;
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
        if (_method == InjectionMethod.DirectSyscall
            && DirectSyscall.IsAvailable
            && DirectSyscall.TryRead(_handle, address, buffer, count, out nint direct)
            && direct == count)
            return true;
        if (_method == InjectionMethod.IndirectSyscall
            && IndirectSyscall.IsAvailable
            && IndirectSyscall.TryRead(_handle, address, buffer, count, out nint indirect)
            && indirect == count)
            return true;
        return NativeMethods.ReadProcessMemory(
                   _handle, address, buffer, count, out nint got)
               && got == count;
    }

    /// <summary>
    /// Write through the selected method. Auto is the adaptive chain:
    /// NtWriteVirtualMemory first, then an indirect syscall through ntdll's
    /// own syscall;ret gadget. If both are refused the engine's VPEX fallback
    /// (when enabled) tries NtProtectVirtualMemory + NtWrite and finally
    /// VirtualProtectEx. Every step sets <see cref="LastWritePath"/> so the
    /// log and the injection doctor can say which one landed.
    ///
    /// Virtual so tests can fake the backend.
    /// </summary>
    public virtual bool Write(nuint address, ReadOnlySpan<byte> data)
    {
        if (_handle == IntPtr.Zero || data.Length == 0)
            return false;

        byte[] bytes = data.ToArray();
        return _method switch
        {
            InjectionMethod.VirtualProtectEx => WriteWithProtection(address, bytes),
            InjectionMethod.NtProtectVirtualMemory => WriteWithNtProtect(address, bytes),
            _ => WriteBytes(address, bytes, _method),
        };
    }

    /// <summary>The primitive named by the active write method.</summary>
    private bool WriteBytes(nuint address, byte[] bytes, InjectionMethod method)
    {
        switch (method)
        {
            case InjectionMethod.WriteProcessMemory:
                return WriteWin32(address, bytes);
            case InjectionMethod.NtWriteVirtualMemory:
                return WriteNative(address, bytes);
            case InjectionMethod.DirectSyscall:
                if (DirectSyscall.IsAvailable)
                {
                    if (DirectSyscall.TryWrite(_handle, address, bytes,
                            out nint direct) && direct == bytes.Length)
                    {
                        NoteWritePath("Direct syscall");
                        return true;
                    }
                    return false;
                }
                WarnDirectUnavailable();
                return WriteNative(address, bytes) || WriteWin32(address, bytes);
            case InjectionMethod.IndirectSyscall:
                if (IndirectSyscall.IsAvailable)
                {
                    if (IndirectSyscall.TryWrite(_handle, address, bytes,
                            out nint indirect) && indirect == bytes.Length)
                    {
                        NoteWritePath("Indirect syscall");
                        return true;
                    }
                    return false;
                }
                WarnIndirectUnavailable();
                return WriteNative(address, bytes) || WriteWin32(address, bytes);
            case InjectionMethod.Auto:
                if (WriteNative(address, bytes))
                    return true;
                if (IndirectSyscall.IsAvailable
                    && IndirectSyscall.TryWrite(_handle, address, bytes,
                        out nint autoIndirect)
                    && autoIndirect == bytes.Length)
                {
                    NoteWritePath("Indirect syscall");
                    return true;
                }
                return false;
            default:
                return WriteNative(address, bytes) || WriteWin32(address, bytes);
        }
    }

    private bool WriteNative(nuint address, byte[] bytes)
    {
        int status = NativeMethods.NtWriteVirtualMemory(
            _handle, address, bytes, bytes.Length, out nint written);
        bool ok = status == 0 && written == bytes.Length;
        if (ok)
            NoteWritePath("NtWriteVirtualMemory");
        return ok;
    }

    private bool WriteWin32(nuint address, byte[] bytes)
    {
        bool ok = NativeMethods.WriteProcessMemory(
            _handle, address, bytes, bytes.Length, out nint written);
        ok = ok && written == bytes.Length;
        if (ok)
            NoteWritePath("WriteProcessMemory (Win32)");
        else
            _lastWin32Error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        return ok;
    }

    private void WarnDirectUnavailable()
    {
        if (Interlocked.Exchange(ref _directFallbackLogged, 1) == 0)
            _log?.Warn("direct syscall unavailable - falling back to ntdll/Win32");
    }

    private void WarnIndirectUnavailable()
    {
        if (Interlocked.Exchange(ref _indirectFallbackLogged, 1) == 0)
            _log?.Warn("indirect syscall unavailable - falling back to ntdll/Win32");
    }

    /// <summary>
    /// VirtualProtectEx protection-flip write path used as the engine's last
    /// fallback (and as the primary path when the user picks VirtualProtectEx).
    /// Direct/indirect syscall methods use their own protect+write pair; the
    /// rest flip with VirtualProtectEx and write with the selected primitive.
    /// </summary>
    public virtual bool WriteWithProtection(nuint address, ReadOnlySpan<byte> data)
    {
        if (_handle == IntPtr.Zero || data.Length == 0)
            return false;

        byte[] bytes = data.ToArray();
        if (_method == InjectionMethod.DirectSyscall && DirectSyscall.IsAvailable)
            return WriteWithDirectProtect(address, bytes);
        if (_method == InjectionMethod.IndirectSyscall && IndirectSyscall.IsAvailable)
            return WriteWithIndirectProtect(address, bytes);

        if (!NativeMethods.VirtualProtectEx(_handle, address, bytes.Length,
                NativeMethods.PAGE_EXECUTE_READWRITE, out uint oldProt))
            return false;

        bool ok = false;
        try
        {
            InjectionMethod writeMethod = _method switch
            {
                InjectionMethod.VirtualProtectEx => InjectionMethod.Auto,
                InjectionMethod.NtProtectVirtualMemory => InjectionMethod.NtWriteVirtualMemory,
                _ => _method,
            };
            ok = WriteBytes(address, bytes, writeMethod);
        }
        finally
        {
            // Always put the page back, even when the write failed: leaving a
            // page executable-read-write is a bigger gift than the write.
            NativeMethods.VirtualProtectEx(_handle, address, bytes.Length, oldProt, out _);
        }
        if (ok)
            NoteWritePath("VirtualProtectEx");
        return ok;
    }

    /// <summary>
    /// NtProtectVirtualMemory (PAGE_READWRITE) -> NtWrite -> restore. Used as
    /// the primary path for the NtProtect method and as Auto's first protection
    /// fallback (before VirtualProtectEx).
    /// </summary>
    public virtual bool WriteWithNtProtect(nuint address, ReadOnlySpan<byte> data)
    {
        if (_handle == IntPtr.Zero || data.Length == 0)
            return false;

        byte[] bytes = data.ToArray();
        nuint baseAddress = address;
        nuint regionSize = (nuint)bytes.Length;
        int status = NativeMethods.NtProtectVirtualMemory(_handle, ref baseAddress,
            ref regionSize, NativeMethods.PAGE_READWRITE, out uint oldProt);
        if (status != 0)
            return false;

        bool ok = false;
        try
        {
            ok = WriteNative(address, bytes);
        }
        finally
        {
            nuint restoreAddress = address;
            nuint restoreSize = (nuint)bytes.Length;
            NativeMethods.NtProtectVirtualMemory(_handle, ref restoreAddress,
                ref restoreSize, oldProt, out _);
        }
        if (ok)
            NoteWritePath("NtProtectVirtualMemory + NtWrite");
        return ok;
    }

    /// <summary>Direct syscall NtProtectVirtualMemory -> direct NtWrite -> restore.</summary>
    private bool WriteWithDirectProtect(nuint address, byte[] bytes)
    {
        if (!DirectSyscall.TryProtect(_handle, address, (nuint)bytes.Length,
                NativeMethods.PAGE_READWRITE, out uint oldProt))
            return false;

        bool ok = false;
        try
        {
            ok = DirectSyscall.TryWrite(_handle, address, bytes, out nint written)
                 && written == bytes.Length;
        }
        finally
        {
            DirectSyscall.TryProtect(_handle, address, (nuint)bytes.Length,
                oldProt, out _);
        }
        if (ok)
            NoteWritePath("Direct syscall + protect");
        return ok;
    }

    /// <summary>Indirect syscall NtProtectVirtualMemory -> indirect NtWrite -> restore.</summary>
    private bool WriteWithIndirectProtect(nuint address, byte[] bytes)
    {
        if (!IndirectSyscall.TryProtect(_handle, address, (nuint)bytes.Length,
                NativeMethods.PAGE_READWRITE, out uint oldProt))
            return false;

        bool ok = false;
        try
        {
            ok = IndirectSyscall.TryWrite(_handle, address, bytes, out nint written)
                 && written == bytes.Length;
        }
        finally
        {
            IndirectSyscall.TryProtect(_handle, address, (nuint)bytes.Length,
                oldProt, out _);
        }
        if (ok)
            NoteWritePath("Indirect syscall + protect");
        return ok;
    }

    /// <summary>State/protection of one memory region, from VirtualQueryEx.</summary>
    public readonly record struct PageProtectionInfo(
        nuint BaseAddress, nuint RegionSize, uint State, uint Protect, uint Type)
    {
        public bool Committed => State == NativeMethods.MEM_COMMIT;
        public bool Guard => (Protect & 0x100) != 0;
        public bool Writable => (Protect & 0xCC) != 0;   // RW / WRITECOPY / EXEC_RW / EXEC_WRITECOPY
        public bool Executable => (Protect & 0xF0) != 0; // EXECUTE* family
        public string ProtectionName => DescribeProtection(Protect);
    }

    /// <summary>Human-readable PAGE_* name plus guard/no-cache flags.</summary>
    public static string DescribeProtection(uint protect)
    {
        uint baseProtect = protect & 0xFF;
        string name = baseProtect switch
        {
            0x01 => "PAGE_NOACCESS",
            0x02 => "PAGE_READONLY",
            0x04 => "PAGE_READWRITE",
            0x08 => "PAGE_WRITECOPY",
            0x10 => "PAGE_EXECUTE",
            0x20 => "PAGE_EXECUTE_READ",
            0x40 => "PAGE_EXECUTE_READWRITE",
            0x80 => "PAGE_EXECUTE_WRITECOPY",
            _ => $"PAGE_0x{baseProtect:X2}",
        };
        if ((protect & 0x100) != 0) name += " | PAGE_GUARD";
        if ((protect & 0x200) != 0) name += " | PAGE_NOCACHE";
        if ((protect & 0x400) != 0) name += " | PAGE_WRITECOMBINE";
        return name;
    }

    /// <summary>Query the target region's protection. Null when fake/unmapped.</summary>
    public virtual PageProtectionInfo? QueryPage(nuint address)
    {
        if (_handle == IntPtr.Zero)
            return null;
        nint size = System.Runtime.InteropServices.Marshal.SizeOf<
            NativeMethods.MEMORY_BASIC_INFORMATION>();
        if (NativeMethods.VirtualQueryEx(_handle, address, out var info, size) == IntPtr.Zero)
            return null;
        return new PageProtectionInfo(
            (nuint)info.BaseAddress.ToInt64(),
            (nuint)info.RegionSize.ToInt64(),
            info.State, info.Protect, info.Type);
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
