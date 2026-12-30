using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Zox.App;

/// <summary>
/// The one background state of the process: no window in the user's way, the
/// game must win every CPU and memory contest.
///
/// It used to live inside <see cref="Windows.CompactWindow"/>, which is why
/// hiding to the TRAY never got it: the manager hid its windows and trimmed
/// once, then sat at Normal priority, no Efficiency mode and normal memory
/// priority, and its working set climbed straight back to ~90 MB. Mini mode
/// looked thrifty and the tray did not, for nothing but a code-location reason.
///
/// Everything here is process-wide and idempotent:
/// - Idle process priority: the scheduler puts every thread last.
/// - Windows Efficiency mode (EcoQoS): efficient cores and lower clocks.
/// - Very low memory priority: this process's pages are evicted first.
/// - A working-set cap plus a cheap trim every <see cref="TrimMs"/> ms, which
///   is what the number in Task Manager actually follows. The trim is
///   EmptyWorkingSet only — no full GC in the loop. A full collect walks the
///   whole managed heap and is exactly the thing that faults those pages back
///   in; it runs once on entry and not again.
/// </summary>
internal static class BackgroundMode
{
    /// <summary>How often the trimmed working set is pushed back down. Ten
    /// seconds is frequent enough to keep task-manager numbers down without
    /// forcing a page-fault loop every three seconds.</summary>
    private const int TrimMs = 10_000;

    private static bool _on;
    private static Timer? _trim;
    private static int _passes;

    /// <summary>True while the process is in background mode.</summary>
    public static bool IsOn => _on;

    /// <summary>Enter background mode. Call while no window is in the user's
    /// way: hidden to the tray, minimized, or the mini window alone.</summary>
    public static void Enter(string why)
    {
        if (_on)
            return;

        _on = true;

        SetProcessPriority(ProcessPriorityClass.Idle);
        SetEfficiencyMode(true);
        WorkingSet.SetMemoryPriorityLow(true);

        // One full collect + trim on the way in: this is where the managed
        // heap and the WPF caches give their pages back for real, and it
        // happens exactly when the user stopped looking at a window.
        WorkingSet.Trim();

        _trim ??= new Timer(_ => TrimPass(), null, TrimMs, TrimMs);
        App.Log.Info($"background: {why} — idle priority, efficiency mode, "
                     + $"{WorkingSet.CurrentMb()} MB");
    }

    /// <summary>Leave background mode: any window that takes the screen back
    /// calls this, so a stale Idle priority can never slow a click down.</summary>
    public static void Leave()
    {
        if (!_on)
            return;

        _on = false;

        _trim?.Dispose();
        _trim = null;
        _passes = 0;

        SetEfficiencyMode(false);
        WorkingSet.SetMemoryPriorityLow(false);
        SetProcessPriority(ProcessPriorityClass.Normal);

        App.Log.Info($"background: off — {WorkingSet.CurrentMb()} MB");
    }

    /// <summary>
    /// The cheap half of the trim: hand the pages back, no GC. Also reports
    /// the numbers once a minute, so "it sits at N MB" is checkable in the log
    /// instead of being remembered.
    /// </summary>
    private static void TrimPass()
    {
        if (!_on)
            return;

        Try(WorkingSet.TrimFast);

        if (++_passes % 6 != 0)          // one log line a minute at 10 s
            return;

        Try(() => App.Log.Info(
            $"background: working set {WorkingSet.CurrentMb()} MB, "
            + $"private {WorkingSet.PrivateMb()} MB, "
            + $"managed {GC.GetTotalMemory(false) / 1048576} MB"));
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            // A trim must never take the process down.
            App.Log.Warn($"background: {ex.Message}");
        }
    }

    // ---- priority, EcoQoS and memory priority ---------------------------

    private static void SetProcessPriority(ProcessPriorityClass priority)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = priority;
        }
        catch (Exception ex)
        {
            App.Log.Warn($"background: could not set process priority: {ex.Message}");
        }
    }

    // PROCESS_POWER_THROTTLING_EXECUTION_SPEED asks Windows to schedule the
    // process on its efficient cores / lower clocks. Task Manager shows it as
    // "Efficiency mode". Process-wide, needs Windows 10 1709 or newer, and is
    // a hint: a refusal is logged, never thrown.
    private const uint ProcessPowerThrottlingClass = 4;
    private const uint PowerThrottlingExecutionSpeed = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        IntPtr process, uint informationClass, ref PowerThrottlingState state, int size);

    private static void SetEfficiencyMode(bool enabled)
    {
        try
        {
            var state = new PowerThrottlingState
            {
                Version = 1,
                ControlMask = PowerThrottlingExecutionSpeed,
                StateMask = enabled ? PowerThrottlingExecutionSpeed : 0u
            };

            using var self = Process.GetCurrentProcess();
            if (SetProcessInformation(self.Handle, ProcessPowerThrottlingClass,
                                      ref state, Marshal.SizeOf<PowerThrottlingState>()))
            {
                App.Log.Info($"background: efficiency mode {(enabled ? "on" : "off")}");
            }
            else
            {
                App.Log.Warn($"background: efficiency mode refused "
                             + $"(win32 {Marshal.GetLastWin32Error()})");
            }
        }
        catch (Exception ex)
        {
            App.Log.Warn($"background: could not set efficiency mode: {ex.Message}");
        }
    }
}
