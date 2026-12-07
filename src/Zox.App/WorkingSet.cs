using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Zox.App;

/// <summary>
/// Working-set trimming — the one honest memory win for mini mode.
///
/// A .NET 8 WPF process carries a runtime + WPF baseline of tens of
/// megabytes that cannot be "removed" by the app; what CAN be done is
/// compact the managed heap and tell Windows the process is not using most
/// of what it touched, so the pages count against nothing until needed.
/// Task Manager's reported number then falls from the "everything decoded
/// at least once" peak to the trimmed floor. That floor is NOT a megabyte —
/// a WPF process cannot be one — but it is the lowest a managed window can
/// honestly sit at, and it is what the user is actually looking at.
/// </summary>
internal static class WorkingSet
{
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <remarks>-1/-1 means "give me the minimum Windows allows".</remarks>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(
        IntPtr process, IntPtr minimum, IntPtr maximum);

    /// <summary>
    /// Compact the heap and hand the spare pages back. Cheap to call; call
    /// once after the last heavy window closes, on an idle dispatcher pass,
    /// so allocations triggered by layout are inside the collect too.
    ///
    /// Both numbers are logged on purpose. "It uses 30 MB" is only arguable if
    /// the trim's own result is visible in the log; guessing at the floor is
    /// how a memory claim becomes a myth.
    /// </summary>
    public static void Trim()
    {
        try
        {
            long before = CurrentWorkingSetMb();

            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
            App.Log.Info($"mini: working set trimmed {before} MB -> {CurrentWorkingSetMb()} MB");
        }
        catch (Exception ex)
        {
            // Trimming is an optimisation; never let it take the window down.
            App.Log.Warn($"mini: trim skipped — {ex.Message}");
        }
    }

    private static long CurrentWorkingSetMb()
    {
        using var self = Process.GetCurrentProcess();
        return self.WorkingSet64 / (1024 * 1024);
    }

    // ---- memory priority -------------------------------------------------
    // A background window has no business keeping pages in RAM that Windows
    // could reuse. MEMORY_PRIORITY_VERY_LOW tells the memory manager to evict
    // this process's pages first, which is what keeps the trimmed number DOWN
    // instead of climbing as the app touches things. Process-wide, like the
    // priority class and EcoQoS; restored when the manager takes over.
    // PROCESS_INFORMATION_CLASS: ProcessMemoryPriority is 0. Passing 5 (which
    // is ProcessReservedValue1) is why this call always failed with win32 87,
    // "invalid parameter", and the log said so once per mini-mode entry.
    private const uint ProcessMemoryPriorityClass = 0;
    private const uint MemoryPriorityVeryLow = 1;
    private const uint MemoryPriorityNormal = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryPriorityInformation
    {
        public uint MemoryPriority;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        IntPtr process, uint informationClass, ref MemoryPriorityInformation info, int size);

    public static void SetMemoryPriorityLow(bool low)
    {
        try
        {
            var info = new MemoryPriorityInformation
            {
                MemoryPriority = low ? MemoryPriorityVeryLow : MemoryPriorityNormal,
            };

            if (SetProcessInformation(GetCurrentProcess(), ProcessMemoryPriorityClass,
                                      ref info, Marshal.SizeOf<MemoryPriorityInformation>()))
            {
                App.Log.Info($"mini: memory priority {(low ? "very low" : "normal")}");
            }
            else
            {
                App.Log.Warn($"mini: memory priority refused (win32 {Marshal.GetLastWin32Error()})");
            }
        }
        catch (Exception ex)
        {
            App.Log.Warn($"mini: could not set memory priority: {ex.Message}");
        }
    }
}
