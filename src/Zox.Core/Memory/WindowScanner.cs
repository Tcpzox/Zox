using System.Runtime.InteropServices;
using System.Text;

namespace Zox.Core.Memory;

/// <summary>One top-level window belonging to a process.</summary>
/// <param name="Handle">Native window handle.</param>
/// <param name="ProcessId">Process that owns it.</param>
/// <param name="Title">Window text; empty for an untitled window.</param>
/// <param name="Visible">Whether it is currently shown.</param>
public sealed record WindowInfo(nint Handle, int ProcessId, string Title, bool Visible);

/// <summary>
/// Enumerates a process's top-level windows.
///
/// This exists for one job: telling Roblox's real game window apart from the
/// untitled one it opens at start-up. Both are top-level windows owned by the
/// same process, so there is nothing in the process itself that distinguishes
/// them — the window list is the only place the answer lives.
///
/// EnumWindows is the documented way to do this. It is a plain callback over
/// the desktop's window list, which is why the delegate is kept on a static
/// field: a local delegate would be collectable while Win32 still holds the
/// pointer.
/// </summary>
public static class WindowScanner
{
    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    private const int SwHide = 0;

    /// <summary>
    /// Hide a window, leaving its process alone.
    ///
    /// Returns false when the handle went away between being listed and being
    /// shown — a window that closes during start-up is normal, not an error.
    /// </summary>
    public static bool Hide(nint handle)
    {
        try
        {
            return handle != nint.Zero && ShowWindow(handle, SwHide);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Reused so the delegate is never collected mid-enumeration.</summary>
    private static EnumWindowsProc? _keepAlive;

    /// <summary>
    /// Every top-level window owned by <paramref name="processId"/>.
    ///
    /// Never throws: a process that exited between the caller deciding to ask
    /// and this running simply has no windows, which is an empty list rather
    /// than an error.
    /// </summary>
    public static IReadOnlyList<WindowInfo> FindByProcess(int processId)
    {
        var found = new List<WindowInfo>();

        try
        {
            _keepAlive = (hWnd, _) =>
            {
                try
                {
                    if (!IsWindow(hWnd))
                        return true;

                    GetWindowThreadProcessId(hWnd, out uint pid);
                    if (pid != processId)
                        return true;

                    found.Add(new WindowInfo(
                        hWnd,
                        (int)pid,
                        ReadTitle(hWnd),
                        IsWindowVisible(hWnd)));
                }
                catch (Exception)
                {
                    // one unreadable window must not abort the sweep
                }

                return true;
            };

            EnumWindows(_keepAlive, nint.Zero);
        }
        catch (Exception)
        {
            return found;
        }
        finally
        {
            _keepAlive = null;
        }

        return found;
    }

    private static string ReadTitle(nint hWnd)
    {
        var buffer = new StringBuilder(256);
        int length = GetWindowTextW(hWnd, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString() : "";
    }
}