using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Zox.Core.Launch;

/// <summary>
/// Suspend and resume every thread of a process.
///
/// This is the reference macro client's "Freeze": the client stops running but
/// its memory stays exactly as it was, which is what a lag high jump or an
/// extended clip needs. Windows has no public SuspendProcess, so the call is
/// ntdll's NtSuspendProcess / NtResumeProcess — the same pair Task Manager's
/// own "Suspend" uses.
///
/// THE DANGER IS A PROCESS LEFT FROZEN. A frozen client cannot time out, cannot
/// save and cannot answer the server, so the host that owns this call always
/// unfreezes on: the switch going off, the auto-unfreeze deadline, the client
/// exiting, and app exit.
/// </summary>
public static class ProcessFreezer
{
    /// <summary>PROCESS_SUSPEND_RESUME. The smallest right that can do this.</summary>
    private const uint SuspendResume = 0x0800;

    private const string RobloxProcess = "RobloxPlayerBeta";

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr process);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>The newest running Roblox client, or 0.</summary>
    public static uint NewestClientPid()
    {
        uint best = 0;
        DateTime bestStart = DateTime.MinValue;

        foreach (var process in Process.GetProcessesByName(RobloxProcess))
        {
            try
            {
                var started = process.StartTime;
                if (best == 0 || started > bestStart)
                {
                    best = (uint)process.Id;
                    bestStart = started;
                }
            }
            catch
            {
                // A process that exited mid-enumeration has no StartTime.
            }
            finally
            {
                process.Dispose();
            }
        }

        return best;
    }

    /// <summary>Freeze or resume one client. False and a reason when it fails.</summary>
    public static bool TrySetFrozen(uint pid, bool frozen, out string message)
    {
        if (pid == 0)
        {
            message = "Roblox is not running.";
            return false;
        }

        IntPtr handle = OpenProcess(SuspendResume, false, (int)pid);
        bool owned = handle != IntPtr.Zero;

        // Fall back to the full handle Process already has. Zox runs elevated,
        // so this succeeds where a normal app would be denied.
        Process? process = null;
        if (!owned)
        {
            try
            {
                process = Process.GetProcessById((int)pid);
                handle = process.Handle;
            }
            catch (Exception ex)
            {
                message = $"Could not open Roblox: {ex.Message}";
                return false;
            }
        }

        try
        {
            int status = frozen ? NtSuspendProcess(handle) : NtResumeProcess(handle);
            if (status != 0)
            {
                message = frozen
                    ? $"Freeze refused (ntstatus 0x{status:X8})."
                    : $"Unfreeze refused (ntstatus 0x{status:X8}).";
                return false;
            }

            message = frozen ? "Roblox frozen." : "Roblox resumed.";
            return true;
        }
        finally
        {
            process?.Dispose();
            if (owned)
                CloseHandle(handle);
        }
    }
}
