using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Zox.Core.Multi;

/// <summary>
/// Keeps launched alt clients near a working-set target by periodically
/// asking Windows to page out the resident set. This is a soft limit: the
/// pages are written to standby/pagefile and fault back in if the game needs
/// them, so it cannot make a Chromium client fit in 20 MB of commit — it only
/// keeps idle clients small on the RAM counter.
///
/// One static watchdog thread scans the registered PIDs every few seconds and
/// trims any whose working set is above its target. Dead PIDs are dropped.
/// </summary>
public static class MultiRamTrimmer
{
    private const int TrimIntervalMs = 2500;
    private const int MinTargetMb = 16;
    private const int MaxTargetMb = 4096;

    /// <summary>Trim ceiling for the UI's RAM target box.</summary>
    public const int MinTargetForUiMb = 16;
    public const int MaxTargetForUiMb = 4096;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(
        IntPtr process, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);

    private static readonly object Gate = new();
    private static readonly Dictionary<int, int> TargetsMb = new();
    private static Thread? _thread;
    private static bool _stopRequested;

    /// <summary>
    /// Register a process to be kept near <paramref name="targetMb"/> MiB of
    /// working set. Passing 0 or less removes the registration.
    /// </summary>
    public static void Track(int processId, int targetMb)
    {
        if (processId <= 0)
            return;
        targetMb = Math.Clamp(targetMb, 0, MaxTargetMb);
        lock (Gate)
        {
            if (targetMb <= 0)
            {
                TargetsMb.Remove(processId);
                return;
            }
            TargetsMb[processId] = Math.Clamp(targetMb, MinTargetMb, MaxTargetMb);
            EnsureThreadLocked();
        }
    }

    public static void Untrack(int processId)
    {
        if (processId <= 0)
            return;
        lock (Gate)
            TargetsMb.Remove(processId);
    }

    /// <summary>Apply a new target to every tracked process, or stop all if 0.</summary>
    public static void RetargetAll(int targetMb)
    {
        lock (Gate)
        {
            if (targetMb <= 0)
            {
                TargetsMb.Clear();
                return;
            }
            int clamped = Math.Clamp(targetMb, MinTargetMb, MaxTargetMb);
            var pids = TargetsMb.Keys.ToList();
            TargetsMb.Clear();
            foreach (int pid in pids)
                TargetsMb[pid] = clamped;
        }
    }

    public static void TrimNow(int processId)
    {
        if (processId <= 0)
            return;
        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited)
                return;
            TrimProcess(process);
        }
        catch (ArgumentException)
        {
            // process is gone
        }
        catch (Win32Exception)
        {
            // access denied or already exiting
        }
        catch (InvalidOperationException)
        {
            // exited between lookup and trim
        }
    }

    private static void TrimProcess(Process process)
    {
        try
        {
            process.Refresh();
            if (process.HasExited)
                return;
            using Process handle = process;
            SetProcessWorkingSetSize(handle.Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch (Win32Exception)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void EnsureThreadLocked()
    {
        if (_thread is { IsAlive: true })
            return;
        _stopRequested = false;
        _thread = new Thread(WatchLoop)
        {
            IsBackground = true,
            Name = "Zox.Multi.RamTrimmer",
        };
        _thread.Start();
    }

    private static void WatchLoop()
    {
        while (true)
        {
            List<(int Pid, int TargetMb)> snapshot;
            lock (Gate)
            {
                if (_stopRequested)
                    return;
                snapshot = TargetsMb.Select(kv => (kv.Key, kv.Value)).ToList();
            }

            foreach (var (pid, targetMb) in snapshot)
            {
                bool alive = true;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    process.Refresh();
                    alive = !process.HasExited;
                    if (alive && process.WorkingSet64 > (long)targetMb * 1024 * 1024)
                        SetProcessWorkingSetSize(process.Handle, (IntPtr)(-1), (IntPtr)(-1));
                }
                catch (ArgumentException)
                {
                    alive = false;
                }
                catch (Win32Exception)
                {
                    // access denied: leave registered, retry next tick
                }
                catch (InvalidOperationException)
                {
                    alive = false;
                }

                if (!alive)
                {
                    lock (Gate)
                        TargetsMb.Remove(pid);
                }
            }

            Thread.Sleep(TrimIntervalMs);
        }
    }
}
