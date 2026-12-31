using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Zox.Core.Multi;

/// <summary>One live Roblox client, with the account/server read from its own log.</summary>
public sealed record RunningClient
{
    public int ProcessId { get; init; }
    public DateTimeOffset? StartedUtc { get; init; }
    public string WindowTitle { get; init; } = "";
    public long? WorkingSetBytes { get; init; }
    public string LogPath { get; init; } = "";
    public long? UserId { get; init; }
    public long? PlaceId { get; init; }
    public string JobId { get; init; } = "";
    public bool IsDisconnected { get; init; }

    /// <summary>Connected to a server we can point another launch at.</summary>
    public bool CanJoin => PlaceId is > 0 && JobId.Length > 0 && !IsDisconnected;
}

/// <summary>A running Roblox process as the log matcher sees it.</summary>
public readonly record struct ProcessCandidate(int ProcessId, long? CreatedUnixMs);

/// <summary>
/// Finds running Roblox clients and what game/server each one is in by matching
/// each <c>*_Player_*_last.log</c> to its process (header thread id → PID via
/// Toolhelp32, with a unique process-start-time fallback). Read-only: it never
/// touches or focuses a client.
/// </summary>
public sealed class RobloxClientScanner
{
    private const int LogHeadBytes = 16 * 1024;
    private const int LogReadCharCap = 64 * 1024 * 1024;
    private const long ThreadMatchBeforeMs = 5_000;
    private const long ThreadMatchAfterMs = 60_000;
    private const long TimeMatchBeforeMs = 2_000;
    private const long TimeMatchAfterMs = 10_000;
    private const long NameLeadAllowanceMs = 60_000;
    private const uint SnapshotThreads = 0x00000004;
    private static readonly IntPtr InvalidHandleValue = new(-1);
    private static readonly string[] ProcessNames = ["RobloxPlayerBeta", "RobloxPlayerBetaUWP"];

    private readonly string _logsDirectory;

    public RobloxClientScanner(string? logsDirectory = null)
    {
        _logsDirectory = string.IsNullOrWhiteSpace(logsDirectory)
            ? RobloxLogParsing.DefaultLogsDirectory
            : logsDirectory;
    }

    public string LogsDirectory => _logsDirectory;

    public IReadOnlyList<RunningClient> Scan()
    {
        List<ProcessInfo> processes = EnumerateRobloxProcesses();
        if (processes.Count == 0)
            return [];

        var candidates = processes
            .Select(p => new ProcessCandidate(p.ProcessId, p.CreatedUnixMs))
            .ToList();

        long? oldestCreated = null;
        foreach (var candidate in candidates)
        {
            if (candidate.CreatedUnixMs is not { } created)
                continue;
            if (oldestCreated is null || created < oldestCreated.Value)
                oldestCreated = created;
        }

        var headers = new List<RobloxLogHeader>();
        var headerPaths = new List<string>();
        long nowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var file in ListPlayerLogs(nowUnixMs))
        {
            if (oldestCreated is { } oldest &&
                RobloxLogParsing.PlayerLogNameStartedUnixMs(file.Name) is { } started &&
                started < oldest - NameLeadAllowanceMs)
            {
                continue;
            }
            if (ReadHeader(file.Path) is not { } header)
                continue;
            headers.Add(header);
            headerPaths.Add(file.Path);
        }

        var matchedPidToLog = new Dictionary<int, string>();
        if (headers.Count > 0)
        {
            var pidSet = candidates.Select(c => c.ProcessId).ToHashSet();
            var owners = EnumerateThreadOwners(pidSet);
            foreach (var (pid, logIndex) in MatchLogsToProcesses(candidates, headers, owners))
            {
                if (logIndex >= 0 && logIndex < headerPaths.Count)
                    matchedPidToLog[pid] = headerPaths[logIndex];
            }
        }

        var result = new List<RunningClient>(processes.Count);
        foreach (var process in processes)
        {
            var client = new RunningClient
            {
                ProcessId = process.ProcessId,
                StartedUtc = process.CreatedUnixMs is { } ms
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
                    : null,
                WindowTitle = process.WindowTitle,
                WorkingSetBytes = process.WorkingSetBytes,
            };

            if (matchedPidToLog.TryGetValue(process.ProcessId, out string? logPath))
            {
                var identity = ReadIdentity(logPath);
                client = client with
                {
                    LogPath = logPath,
                    UserId = identity.UserId,
                    PlaceId = identity.PlaceId,
                    JobId = identity.JobId,
                    IsDisconnected = identity.IsDisconnected,
                };
            }
            result.Add(client);
        }
        return result;
    }

    /// <summary>
    /// Match log headers to running processes: thread-id ownership first
    /// (guarded by the origin/creation window), then a unique start-time pair.
    /// Mirrors the reference matching rules, kept pure for tests.
    /// </summary>
    public static Dictionary<int, int> MatchLogsToProcesses(
        IReadOnlyList<ProcessCandidate> processes,
        IReadOnlyList<RobloxLogHeader> logs,
        IReadOnlyDictionary<uint, int> threadOwners)
    {
        var matched = new Dictionary<int, int>();
        var usedLogs = new HashSet<int>();

        for (int index = 0; index < logs.Count; index++)
        {
            RobloxLogHeader header = logs[index];
            if (!threadOwners.TryGetValue(header.ThreadId, out int ownerPid))
                continue;
            ProcessCandidate? owner = null;
            foreach (var candidate in processes)
            {
                if (candidate.ProcessId == ownerPid)
                {
                    owner = candidate;
                    break;
                }
            }
            if (owner is not { } process)
                continue;
            if (matched.ContainsKey(process.ProcessId))
                continue;
            if (process.CreatedUnixMs is { } created &&
                !Within(header.OriginUnixMs, created, ThreadMatchBeforeMs, ThreadMatchAfterMs))
            {
                continue;
            }
            matched[process.ProcessId] = index;
            usedLogs.Add(index);
        }

        var openProcesses = new List<ProcessCandidate>();
        foreach (var process in processes)
        {
            if (!matched.ContainsKey(process.ProcessId))
                openProcesses.Add(process);
        }
        var openLogs = new List<int>();
        for (int i = 0; i < logs.Count; i++)
        {
            if (!usedLogs.Contains(i))
                openLogs.Add(i);
        }

        var byTime = new List<(int ProcessId, int LogIndex)>();
        foreach (var process in openProcesses)
        {
            int fittingCount = 0;
            int fittingIndex = -1;
            foreach (int logIndex in openLogs)
            {
                if (!FitsByTime(logs[logIndex], process))
                    continue;
                fittingCount++;
                fittingIndex = logIndex;
                if (fittingCount > 1)
                    break;
            }
            if (fittingCount != 1)
                continue;

            int rivals = 0;
            foreach (var rival in openProcesses)
            {
                if (FitsByTime(logs[fittingIndex], rival))
                    rivals++;
            }
            if (rivals == 1)
                byTime.Add((process.ProcessId, fittingIndex));
        }

        foreach (var (processId, logIndex) in byTime)
            matched[processId] = logIndex;
        return matched;
    }

    private static bool FitsByTime(RobloxLogHeader header, ProcessCandidate process) =>
        process.CreatedUnixMs is { } created &&
        Within(header.OriginUnixMs, created, TimeMatchBeforeMs, TimeMatchAfterMs);

    private static bool Within(long originMs, long createdMs, long beforeMs, long afterMs) =>
        originMs >= createdMs - beforeMs && originMs <= createdMs + afterMs;

    private List<LogFileInfo> ListPlayerLogs(long nowUnixMs)
    {
        var files = new List<LogFileInfo>();
        try
        {
            if (!Directory.Exists(_logsDirectory))
                return files;
            foreach (string path in Directory.EnumerateFiles(_logsDirectory, "*.log"))
            {
                string name = Path.GetFileName(path);
                if (!RobloxLogParsing.IsPlayerLogName(name))
                    continue;
                long modifiedMs;
                try
                {
                    modifiedMs = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero)
                        .ToUnixTimeMilliseconds();
                }
                catch
                {
                    continue;
                }
                if (nowUnixMs - modifiedMs > RobloxLogParsing.MaxLogAgeMs)
                    continue;
                files.Add(new LogFileInfo(path, name, modifiedMs));
            }
        }
        catch
        {
            // A missing or unreadable logs folder means "no clients matched".
        }

        files.Sort((a, b) =>
        {
            long ka = RobloxLogParsing.PlayerLogNameStartedUnixMs(a.Name) ?? a.ModifiedUnixMs;
            long kb = RobloxLogParsing.PlayerLogNameStartedUnixMs(b.Name) ?? b.ModifiedUnixMs;
            int order = kb.CompareTo(ka);
            return order != 0 ? order : string.CompareOrdinal(a.Name, b.Name);
        });
        return files;
    }

    private static RobloxLogHeader? ReadHeader(string path)
    {
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int take = (int)Math.Min(stream.Length, LogHeadBytes);
            if (take <= 0)
                return null;
            byte[] buffer = new byte[take];
            int read = stream.ReadAtLeast(buffer, take, throwOnEndOfStream: false);
            return RobloxLogParsing.ParseLogHeader(Encoding.UTF8.GetString(buffer, 0, read));
        }
        catch
        {
            return null;
        }
    }

    private static RobloxLogIdentity ReadIdentity(string path)
    {
        var identity = new RobloxLogIdentity();
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            long charsRead = 0;
            while (reader.ReadLine() is { } line)
            {
                identity.AbsorbLine(line);
                charsRead += line.Length + 1;
                if (charsRead >= LogReadCharCap)
                    break;
            }
        }
        catch
        {
            // Keep whatever was parsed before a sharing/IO failure.
        }
        return identity;
    }

    private static List<ProcessInfo> EnumerateRobloxProcesses()
    {
        var list = new List<ProcessInfo>();
        var seen = new HashSet<int>();
        foreach (string name in ProcessNames)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(name);
            }
            catch
            {
                continue;
            }

            foreach (Process process in processes)
            {
                try
                {
                    int pid = process.Id;
                    if (!seen.Add(pid))
                        continue;
                    long? createdMs = null;
                    try
                    {
                        createdMs = new DateTimeOffset(process.StartTime.ToUniversalTime()).ToUnixTimeMilliseconds();
                    }
                    catch
                    {
                        // Access denied or process already exited.
                    }
                    long? workingSet = null;
                    try { workingSet = process.WorkingSet64; }
                    catch { }
                    string title = "";
                    try { title = process.MainWindowTitle ?? ""; }
                    catch { }
                    list.Add(new ProcessInfo(pid, createdMs, title, workingSet));
                }
                catch
                {
                    // Process vanished mid-enumeration.
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        list.Sort((a, b) => (b.CreatedUnixMs ?? 0).CompareTo(a.CreatedUnixMs ?? 0));
        return list;
    }

    private static Dictionary<uint, int> EnumerateThreadOwners(HashSet<int> processIds)
    {
        var owners = new Dictionary<uint, int>();
        if (processIds.Count == 0)
            return owners;

        IntPtr snapshot = CreateToolhelp32Snapshot(SnapshotThreads, 0);
        if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
            return owners;
        try
        {
            var entry = new ThreadEntry32 { Size = (uint)Marshal.SizeOf<ThreadEntry32>() };
            if (!Thread32First(snapshot, ref entry))
                return owners;
            int guard = 0;
            do
            {
                if (++guard > 1_000_000)
                    break;
                int ownerPid = unchecked((int)entry.OwnerProcessId);
                if (processIds.Contains(ownerPid) && entry.ThreadId != 0)
                    owners[entry.ThreadId] = ownerPid;
                entry.Size = (uint)Marshal.SizeOf<ThreadEntry32>();
            } while (Thread32Next(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return owners;
    }

    private sealed record ProcessInfo(int ProcessId, long? CreatedUnixMs, string WindowTitle, long? WorkingSetBytes);

    private sealed record LogFileInfo(string Path, string Name, long ModifiedUnixMs);

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadEntry32
    {
        public uint Size;
        public uint UsageCount;
        public uint ThreadId;
        public uint OwnerProcessId;
        public int BasePriority;
        public int DeltaPriority;
        public uint Flags;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Thread32First(IntPtr snapshot, ref ThreadEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Thread32Next(IntPtr snapshot, ref ThreadEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
