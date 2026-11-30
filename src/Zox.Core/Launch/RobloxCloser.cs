using System.Diagnostics;
using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Launch;

/// <summary>
/// Ends every running Roblox client.
///
/// The reason this exists: Roblox refuses to start a second RobloxPlayerBeta,
/// so a client left in the background — crashed, minimised, or launched before
/// Zox — makes "Launch Roblox" do nothing visible. The hub says "Roblox is
/// already running" and offers this button, rather than sending the user into
/// Task Manager.
///
/// Kill, not close: a client with no window, or one that is stuck, ignores a
/// polite close request — which is precisely the state this is for.
///
/// The process lookup and the kill are injectable so the behaviour is unit
/// tested; nothing here can be tested against a real game without playing one.
/// </summary>
public sealed class RobloxCloser
{
    private readonly Func<int[]> _findPids;
    private readonly Func<int, bool> _kill;
    private readonly EventSink? _log;

    public RobloxCloser(
        Func<int[]>? findPids = null,
        Func<int, bool>? kill = null,
        EventSink? log = null)
    {
        _findPids = findPids ?? FindRunning;
        _kill = kill ?? KillPid;
        _log = log;
    }

    /// <summary>How many clients are running right now.</summary>
    public int Running
    {
        get
        {
            try
            {
                return _findPids().Length;
            }
            catch (Exception ex)
            {
                _log?.Warn($"roblox: could not list clients: {ex.Message}");
                return 0;
            }
        }
    }

    /// <summary>Kill every client; returns how many actually exited.</summary>
    public int CloseAll()
    {
        int[] pids;
        try
        {
            pids = _findPids();
        }
        catch (Exception ex)
        {
            _log?.Warn($"roblox: could not list clients: {ex.Message}");
            return 0;
        }

        int closed = 0;
        foreach (int pid in pids)
        {
            bool killed;
            try
            {
                killed = _kill(pid);
            }
            catch (Exception ex)
            {
                _log?.Warn($"roblox: closing pid {pid} threw: {ex.Message}");
                killed = false;
            }

            if (killed)
            {
                closed++;
                _log?.Info($"roblox: force-closed pid {pid}");
            }
            else
            {
                // One stubborn client must not stop the next one being tried.
                _log?.Warn($"roblox: pid {pid} did not exit");
            }
        }

        return closed;
    }

    private static int[] FindRunning()
    {
        string name = Path.GetFileNameWithoutExtension(ProcessLocator.RobloxProcessName);
        var pids = new List<int>();

        foreach (Process process in Process.GetProcessesByName(name))
        {
            using (process)
                pids.Add(process.Id);
        }

        return pids.ToArray();
    }

    private static bool KillPid(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill(entireProcessTree: false);

            // Kill() only requests it. Waiting for the exit is what lets the
            // caller honestly say the client is gone before launching again.
            return process.WaitForExit(2000);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
