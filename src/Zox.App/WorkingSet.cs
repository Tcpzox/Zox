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
/// honestly sit at, and it is what the owner is actually looking at.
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
    /// </summary>
    public static void Trim()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
            App.Log.Info("mini: working set trimmed for the background window");
        }
        catch (Exception ex)
        {
            // Trimming is an optimisation; never let it take the window down.
            App.Log.Warn($"mini: trim skipped — {ex.Message}");
        }
    }
}
