using System.Runtime.InteropServices;

namespace Zox.App;

/// <summary>
/// Win32 questions about the Roblox client window: where it is, what the cursor
/// is over it, and whether a key is down.
///
/// No hook is installed for the aimbot's hotkey — <c>GetAsyncKeyState</c> is
/// enough to read a key the game also receives, and a hook would be a second
/// thing that can be killed by LowLevelHooksTimeout.
/// </summary>
internal static class RobloxWindow
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_LAYERED = 0x80000;
    private const int WS_EX_TOOLWINDOW = 0x80;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? className, string windowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>
    /// True while the Roblox client is the window with input focus.
    ///
    /// The mouse aim injects real relative movement, and Windows delivers that
    /// to whatever is in front. Without this check, holding the aim key with
    /// Zox (or anything else) focused would move the user's cursor across our
    /// own UI instead of turning the game's camera.
    /// </summary>
    public static bool IsForeground
    {
        get
        {
            IntPtr handle = Handle;
            return handle != IntPtr.Zero && GetForegroundWindow() == handle;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    /// <summary>The Roblox client window, or <see cref="IntPtr.Zero"/>.</summary>
    public static IntPtr Handle => FindWindow(null, "Roblox");

    /// <summary>
    /// The client area's origin in screen pixels plus its size. The client
    /// area, not the window: a titlebar and border would offset every ESP box.
    /// </summary>
    public static bool TryGetClientRect(out int x, out int y, out int width, out int height)
    {
        x = y = width = height = 0;

        IntPtr hwnd = Handle;
        if (hwnd == IntPtr.Zero)
            return false;

        if (!GetClientRect(hwnd, out RECT client) || client.Width <= 0 || client.Height <= 0)
            return false;

        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin))
            return false;

        x = origin.X;
        y = origin.Y;
        width = client.Width;
        height = client.Height;
        return true;
    }

    /// <summary>The whole window rectangle — used only to park the overlay.</summary>
    public static bool TryGetWindowRect(out RECT rect)
    {
        IntPtr hwnd = Handle;
        rect = default;
        return hwnd != IntPtr.Zero && GetWindowRect(hwnd, out rect);
    }

    /// <summary>Cursor position in client pixels, or (-1, -1) outside the client.</summary>
    public static (float X, float Y) CursorInClient()
    {
        if (!GetCursorPos(out POINT screen) ||
            !TryGetClientRect(out int x, out int y, out int width, out int height))
            return (-1f, -1f);

        float cx = screen.X - x;
        float cy = screen.Y - y;

        // Outside the client: no target. The reference clamps the FOV circle
        // instead, which makes an aimbot fire at a point on the desktop.
        if (cx < 0 || cy < 0 || cx > width || cy > height)
            return (-1f, -1f);

        return (cx, cy);
    }

    public static bool IsKeyDown(int virtualKey) =>
        virtualKey > 0 && (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    /// <summary>Make a window click-through, out of Alt-Tab, and always on top
    /// of the game without stealing focus.</summary>
    public static void MakeClickThrough(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return;

        int style = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE,
            style | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW);
    }
}
