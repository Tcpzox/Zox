using System.Runtime.InteropServices;

namespace Zox.App;

/// <summary>
/// Round all four of a window's corners via DWM (Windows 11).
///
/// Windows rounds the TOP corners of a chromeless window itself and leaves the
/// bottom two square, so a mica-backed window sits on the desktop on two square
/// feet — exactly the "only two nice corners" problem the content panel inside
/// the shell was fixed for. DWMWA_WINDOW_CORNER_PREFERENCE = ROUND asks DWM to
/// round all four, which is what makes the hub and the manager read as seamless
/// objects instead of rectangles wearing a skin.
///
/// Cosmetic by definition: where the attribute is unsupported (Windows 10 and
/// older) DwmSetWindowAttribute returns an error that is deliberately ignored,
/// and the window keeps its square corners. The app must never refuse to start
/// over a rounding preference.
/// </summary>
internal static class DwmCorner
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    /// <summary>Ask DWM to round the window. Safe to call before the handle is
    /// live (a zero handle is a no-op) and on any Windows version.</summary>
    public static void SetRound(nint hwnd)
    {
        if (hwnd == 0)
            return;

        try
        {
            int preference = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE,
                ref preference, sizeof(int));
        }
        catch (DllNotFoundException)
        {
            // dwmapi.dll is always present on Windows, but a stripped or
            // wine-like environment would throw at pinvoke time. Square
            // corners are an acceptable degradation; a crash is not.
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        nint hwnd, int attribute, ref int value, int sizeOfValue);
}
