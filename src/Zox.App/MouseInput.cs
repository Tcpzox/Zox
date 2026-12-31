using System.Runtime.InteropServices;

namespace Zox.App;

/// <summary>
/// Relative mouse movement through <c>SendInput</c>.
///
/// This is the input a person produces: the game receives it exactly like a
/// real mouse, so no memory write is involved and the aim still works on a
/// build whose camera object is rebuilt every frame. <c>MOUSEEVENTF_MOVE</c>
/// without <c>ABSOLUTE</c> is a delta in mouse counts, which is the unit the
/// aim planner calibrates against.
/// </summary>
internal static class MouseInput
{
    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    /// <summary>Move the mouse by <paramref name="dx"/>, <paramref name="dy"/>
    /// counts. A zero move is not sent: an empty injection is still a system
    /// call 250 times a second.</summary>
    public static void MoveRelative(int dx, int dy)
    {
        if (dx == 0 && dy == 0)
            return;

        var input = new INPUT
        {
            type = INPUT_MOUSE,
            mi = new MOUSEINPUT
            {
                dx = dx,
                dy = dy,
                dwFlags = MOUSEEVENTF_MOVE,
            },
        };

        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;

    /// <summary>One batched left click (down then up) at the cursor's current position.</summary>
    public static bool LeftClick()
    {
        var inputs = new INPUT[2];
        inputs[0] = new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTDOWN } };
        inputs[1] = new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTUP } };
        return SendInput(2, inputs, Marshal.SizeOf<INPUT>()) == 2;
    }
}
