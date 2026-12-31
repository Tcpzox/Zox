using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Zox.Core.Multi;

/// <summary>
/// Holds <c>ROBLOX_singletonMutex</c> on a dedicated thread. Win32 mutex
/// ownership is per-thread: the thread that acquired it must be the one that
/// releases it, and it must stay alive holding the name or the next client
/// becomes single-instance again. Disposing signals that thread to release.
/// </summary>
public sealed class SingletonMutexHolder : IDisposable
{
    public const string MutexName = "ROBLOX_singletonMutex";

    private const uint WaitObject0 = 0x00000000;
    private const uint WaitAbandoned = 0x00000080;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateMutexW(IntPtr attributes, bool initialOwner, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReleaseMutex(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private readonly ManualResetEventSlim _release = new(false);
    private readonly TaskCompletionSource<bool> _acquired = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _name;
    private Thread? _thread;
    private volatile bool _held;
    private int _disposed;

    public SingletonMutexHolder(string? name = null)
    {
        _name = string.IsNullOrEmpty(name) ? MutexName : name;
    }

    /// <summary>True while this process owns the Roblox singleton mutex.</summary>
    public bool IsHeld => _held;

    /// <summary>
    /// Start the owner thread and wait briefly for the mutex. False means
    /// another process (an already-open Roblox client or a tool) owns it.
    /// </summary>
    public bool TryAcquire(TimeSpan? waitTimeout = null)
    {
        if (_held)
            return true;
        if (_thread is not null)
            return false;

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "zox-multi-singleton",
        };
        _thread.Start();
        bool finished = _acquired.Task.Wait(waitTimeout ?? TimeSpan.FromSeconds(3));
        return finished && _acquired.Task.IsCompletedSuccessfully && _acquired.Task.Result;
    }

    private void Run()
    {
        IntPtr handle = CreateMutexW(IntPtr.Zero, false, _name);
        if (handle == IntPtr.Zero)
        {
            _acquired.TrySetResult(false);
            return;
        }

        uint wait = WaitForSingleObject(handle, 0);
        if (wait != WaitObject0 && wait != WaitAbandoned)
        {
            CloseHandle(handle);
            _acquired.TrySetResult(false);
            return;
        }

        _held = true;
        _acquired.TrySetResult(true);

        _release.Wait();
        ReleaseMutex(handle);
        CloseHandle(handle);
        _held = false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _release.Set();
        try
        {
            if (_thread is not null && _thread.IsAlive && !_thread.Join(1000))
            {
                // Background thread; process exit reclaims it either way.
            }
        }
        catch
        {
            // best effort
        }
        _release.Dispose();
    }
}

public sealed record UnlockReport(int Closed, int Unreachable, bool EventStillPresent);

/// <summary>
/// Releases the modern Roblox single-instance lock (<c>ROBLOX_singletonEvent</c>)
/// without closing any client: the Event handle inside each Roblox process is
/// duplicated with DUPLICATE_CLOSE_SOURCE, which removes the name from the
/// session namespace while the client keeps running. The next client then
/// starts normally instead of signalling the old one to exit.
/// </summary>
public static class SingletonEventUnlocker
{
    public const string EventName = "ROBLOX_singletonEvent";
    public const string MutexName = "ROBLOX_singletonMutex";

    private const uint ProcessDupHandle = 0x0040;
    private const uint DuplicateSameAccess = 0x00000002;
    private const uint DuplicateCloseSource = 0x00000001;
    private const uint SystemExtendedHandleInformation = 0x40;
    private const uint ObjectNameInformation = 1;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const uint EventModifyState = 0x0002;
    private const int ErrorFileNotFound = 2;
    private const int ErrorInvalidHandle = 6;
    private const int HandleSnapshotMaxBytes = 256 * 1024 * 1024;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemHandleEntryEx
    {
        public IntPtr Object;
        public IntPtr UniqueProcessId;
        public IntPtr HandleValue;
        public uint GrantedAccess;
        public ushort CreatorBackTraceIndex;
        public ushort ObjectTypeIndex;
        public uint HandleAttributes;
        public uint Reserved;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(
        uint infoClass, IntPtr info, uint length, out uint returnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryObject(
        IntPtr handle, uint infoClass, IntPtr info, uint length, out uint returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(
        IntPtr sourceProcess, IntPtr sourceHandle, IntPtr targetProcess,
        out IntPtr targetHandle, uint access, bool inherit, uint options);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEventW(
        IntPtr attributes, bool manualReset, bool initialState, string? name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenEventW(uint access, bool inherit, string name);

    /// <summary>
    /// Test-only: exercise the handle snapshot, event type discovery and
    /// object-name read against a named event created in this process. Proves
    /// the native layouts on the running OS without touching Roblox.
    /// </summary>
    internal static (bool SnapshotOk, bool TypeIndexFound, bool NameRead) SelfTest(string eventName)
    {
        IntPtr named = CreateEventW(IntPtr.Zero, true, false, eventName);
        if (named == IntPtr.Zero)
            return (false, false, false);
        try
        {
            var (entries, typeIndex) = SnapshotWithEventTypeIndex();
            if (entries is null || entries.Count == 0)
                return (false, false, false);
            if (typeIndex is null)
                return (true, false, false);

            IntPtr selfPid = (IntPtr)GetCurrentProcessId();
            bool sawNamed = entries.Any(e =>
                e.UniqueProcessId == selfPid && e.HandleValue == named && e.ObjectTypeIndex == typeIndex);
            if (!sawNamed)
                return (true, true, false);

            string? name = ReadObjectName(named);
            return (true, true, NameMatches(name, eventName));
        }
        finally
        {
            CloseHandle(named);
        }
    }

    /// <summary>Name matches on a namespace boundary, case-insensitive.</summary>
    public static bool NameMatches(string? name, string suffix)
    {
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(suffix))
            return false;
        string trimmed = name.Trim();
        if (trimmed.Equals(suffix, StringComparison.OrdinalIgnoreCase))
            return true;
        return trimmed.EndsWith("\\" + suffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Close every ROBLOX_singletonEvent handle held by a Roblox client
    /// process. Returns counts and whether an Event with that name still
    /// exists afterwards (e.g. held by an unreachable/elevated process).
    /// </summary>
    public static UnlockReport CloseHandlesInRobloxClients()
    {
        uint[] pids = FindRobloxPids();
        if (pids.Length == 0)
            return new UnlockReport(0, 0, EventExists());

        var (entries, eventType) = SnapshotWithEventTypeIndex();
        if (entries is null || entries.Count == 0 || eventType is null)
            return new UnlockReport(0, 0, EventExists());

        int closed = 0;
        int unreachable = 0;
        IntPtr self = GetCurrentProcess();

        foreach (uint pid in pids)
        {
            IntPtr target = OpenProcess(ProcessDupHandle, false, pid);
            if (target == IntPtr.Zero)
            {
                unreachable++;
                continue;
            }

            try
            {
                IntPtr pidValue = (IntPtr)pid;
                foreach (var entry in entries)
                {
                    if (entry.UniqueProcessId != pidValue || entry.ObjectTypeIndex != eventType)
                        continue;

                    if (CloseIfSingletonEvent(target, entry.HandleValue, self))
                        closed++;
                }
            }
            finally
            {
                CloseHandle(target);
            }
        }

        return new UnlockReport(closed, unreachable, EventExists());
    }

    private static bool CloseIfSingletonEvent(IntPtr targetProcess, IntPtr sourceHandle, IntPtr self)
    {
        if (!DuplicateHandle(targetProcess, sourceHandle, self, out IntPtr probe,
                0, false, DuplicateSameAccess))
            return false;

        string? name = ReadObjectName(probe);
        CloseHandle(probe);
        if (!NameMatches(name, EventName))
            return false;

        if (!DuplicateHandle(targetProcess, sourceHandle, self, out IntPtr sink,
                0, false, DuplicateCloseSource))
            return false;
        CloseHandle(sink);
        return true;
    }

    private static string? ReadObjectName(IntPtr handle)
    {
        const int bufferBytes = 4096;
        IntPtr buffer = Marshal.AllocHGlobal(bufferBytes);
        try
        {
            int status = NtQueryObject(handle, ObjectNameInformation, buffer, bufferBytes, out _);
            if (status != 0)
                return null;
            int length = (ushort)Marshal.ReadInt16(buffer, 0);
            IntPtr textPtr = Marshal.ReadIntPtr(buffer, IntPtr.Size == 8 ? 8 : 4);
            if (length == 0 || textPtr == IntPtr.Zero)
                return null;
            int chars = length / 2;
            if (chars > bufferBytes / 2)
                return null;
            return Marshal.PtrToStringUni(textPtr, chars);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Create a probe event FIRST, snapshot the handle table while it is open,
    /// and read the Event object-type index off our own probe entry. The probe
    /// must exist before the snapshot is taken or it is not in the table yet.
    /// </summary>
    private static (List<SystemHandleEntryEx>? Entries, ushort? TypeIndex) SnapshotWithEventTypeIndex()
    {
        IntPtr probe = CreateEventW(IntPtr.Zero, true, false, null);
        if (probe == IntPtr.Zero)
            return (null, null);
        try
        {
            var entries = SnapshotHandles();
            if (entries is null || entries.Count == 0)
                return (entries, null);
            IntPtr selfPid = (IntPtr)GetCurrentProcessId();
            foreach (var entry in entries)
            {
                if (entry.UniqueProcessId == selfPid && entry.HandleValue == probe)
                    return (entries, entry.ObjectTypeIndex);
            }
            return (entries, null);
        }
        finally
        {
            CloseHandle(probe);
        }
    }

    private static List<SystemHandleEntryEx>? SnapshotHandles()
    {
        int size = 1 << 20;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQuerySystemInformation(
                    SystemExtendedHandleInformation, buffer, (uint)size, out uint needed);
                if (status == StatusInfoLengthMismatch)
                {
                    long grown = needed > 0 ? needed + needed / 8 : (long)size * 2;
                    if (grown > HandleSnapshotMaxBytes)
                        return null;
                    size = (int)Math.Max(grown, needed);
                    continue;
                }
                if (status != 0)
                    return null;

                int header = IntPtr.Size * 2;
                int entrySize = Marshal.SizeOf<SystemHandleEntryEx>();
                long declared = Marshal.ReadIntPtr(buffer, 0).ToInt64();
                long fits = (size - header) / entrySize;
                int count = (int)Math.Min(declared, fits);
                if (count <= 0)
                    return [];

                var list = new List<SystemHandleEntryEx>(count);
                for (int i = 0; i < count; i++)
                {
                    IntPtr at = buffer + header + i * entrySize;
                    list.Add(Marshal.PtrToStructure<SystemHandleEntryEx>(at));
                }
                return list;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return null;
    }

    private static uint[] FindRobloxPids()
    {
        var pids = new List<uint>();
        foreach (string name in new[] { "RobloxPlayerBeta", "RobloxPlayerBetaUWP" })
        {
            try
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    try { pids.Add((uint)process.Id); } catch { }
                    finally { process.Dispose(); }
                }
            }
            catch
            {
                // Process enumeration failure just means nothing to unlock this round.
            }
        }
        return pids.Distinct().ToArray();
    }

    /// <summary>
    /// Is a real ROBLOX_singletonEvent held in this session? A Mutex with the
    /// same name (our own reservation) is not an Event and does not block the
    /// next client, so ERROR_INVALID_HANDLE counts as free.
    /// </summary>
    public static bool EventExists()
    {
        IntPtr handle = OpenEventW(EventModifyState, false, EventName);
        if (handle != IntPtr.Zero)
        {
            CloseHandle(handle);
            return true;
        }
        int error = Marshal.GetLastWin32Error();
        return !(error == ErrorFileNotFound || error == ErrorInvalidHandle);
    }
}
