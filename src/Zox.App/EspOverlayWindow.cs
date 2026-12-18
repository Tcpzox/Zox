using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Zox.Core.Cheats;

namespace Zox.App;

/// <summary>
/// The ESP canvas: a transparent, click-through window laid exactly over the
/// Roblox client, painted with a <see cref="DrawingVisual"/>.
///
/// WHY A SEPARATE WINDOW. Drawing into another process's window is not
/// possible without injecting into it, and the ESP is deliberately external.
/// A topmost layered window with <c>WS_EX_TRANSPARENT</c> receives no mouse
/// input at all, so the game underneath behaves as if it is not there.
///
/// The whole frame is drawn in one <c>DrawingContext</c> pass; brushes and pens
/// are frozen at construction because a frozen freezable is cheaper to
/// composite and safe to share across threads.
/// </summary>
public sealed class EspOverlayWindow : Window
{
    private static readonly Color AccentColor = Color.FromRgb(0x6A, 0xA6, 0xFF);
    private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(AccentColor));
    private static readonly Pen AccentPen = Freeze(new Pen(AccentBrush, 1.2));

    // A thin accent line disappears against a bright sky or a white wall. The
    // box is drawn as a dark stroke under the accent one, the same trick the
    // unreadable-text fix uses: contrast without changing the colour.
    private static readonly Pen BoxOutlinePen = Freeze(new Pen(
        new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), 2.8));
    private static readonly Pen BoxPen = Freeze(new Pen(AccentBrush, 1.4));
    private static readonly Brush ChamsFill = Freeze(new SolidColorBrush(
        Color.FromArgb(40, AccentColor.R, AccentColor.G, AccentColor.B)));
    private static readonly Pen SkeletonPen = Freeze(new Pen(
        new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)), 1));
    private static readonly Pen TracerPen = Freeze(new Pen(
        new SolidColorBrush(Color.FromArgb(120, 0x6A, 0xA6, 0xFF)), 1));
    private static readonly Brush ShadowBrush = Freeze(new SolidColorBrush(
        Color.FromArgb(120, 0, 0, 0)));
    private static readonly Brush HealthBack = Freeze(new SolidColorBrush(
        Color.FromArgb(140, 0, 0, 0)));
    private static readonly Brush HealthHigh = Freeze(new SolidColorBrush(
        Color.FromRgb(0x34, 0xD3, 0x99)));
    private static readonly Brush HealthMid = Freeze(new SolidColorBrush(
        Color.FromRgb(0xF5, 0xC5, 0x42)));
    private static readonly Brush HealthLow = Freeze(new SolidColorBrush(
        Color.FromRgb(0xF2, 0x5F, 0x5F)));
    private static readonly Brush TextBrush = Freeze(new SolidColorBrush(
        Color.FromRgb(0xF4, 0xF4, 0xF5)));

    private readonly DrawingVisual _visual = new();
    private bool _allowClose;

    public EspOverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -9999;
        Top = -9999;
        Width = 1;
        Height = 1;

        AddVisualChild(_visual);
        AddLogicalChild(_visual);

        SourceInitialized += (_, _) =>
            RobloxWindow.MakeClickThrough(new WindowInteropHelper(this).Handle);
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _visual;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Hiding is the normal "off" state; a close is only allowed when the
        // owner is shutting the feature down for good. A cancelled close must
        // never outlive shutdown either, or the process stays alive with no UI.
        bool shuttingDown = Application.Current is null ||
                            Application.Current.Dispatcher.HasShutdownStarted;

        if (!_allowClose && !shuttingDown)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    public void CloseForGood()
    {
        _allowClose = true;
        Close();
    }

    /// <summary>
    /// Move onto the client and repaint. Must be called on the UI thread.
    ///
    /// <paramref name="rect"/> is in physical pixels; WPF positions windows and
    /// draws in device-independent units, so every coordinate is divided by the
    /// window's DPI scale here — otherwise a 125 % display draws every box a
    /// quarter of its size in the wrong place.
    /// </summary>
    public void UpdateFrame(EspFrame frame, Vec2 cursor, Rect rect)
    {
        if (rect.Width < 2 || rect.Height < 2)
        {
            if (IsVisible)
                Hide();
            return;
        }

        // SHOW FIRST, THEN ASK FOR THE DPI. Before the first Show the window
        // has no monitor yet, so GetDpi reports the primary display's scale no
        // matter where the game is; on a second screen with different scaling
        // that put every box in the wrong place and the wrong size.
        if (!IsVisible)
            Show();

        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
        double sy = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;

        // Plain assignments: a dependency property whose value did not change
        // does not raise its changed callback, so WPF already skips the
        // reposition when the geometry is stable. A hand-written equality guard
        // here was duplicating that and earned nothing.
        Left = rect.X / sx;
        Top = rect.Y / sy;
        Width = rect.Width / sx;
        Height = rect.Height / sy;

        LogPlacement(rect, sx, sy);

        Render(frame, cursor, sx, sy, dpi.PixelsPerDip);
    }

    // The overlay is placed in device-independent units over a client rectangle
    // measured in physical pixels; when those two disagree the boxes end up
    // offset or a fraction of their size. One line per geometry change records
    // both numbers, which is what tells a scaling bug from a projection bug.
    private (double X, double Y, double W, double H, double Sx, double Sy) _logged;

    private void LogPlacement(Rect rect, double sx, double sy)
    {
        var now = (_logged.X, _logged.Y, _logged.W, _logged.H, _logged.Sx, _logged.Sy);
        if (now == (Left, Top, Width, Height, sx, sy))
            return;

        _logged = (Left, Top, Width, Height, sx, sy);
        App.Log.Info($"esp: overlay at {Left:0},{Top:0} {Width:0}x{Height:0} " +
                     $"(client {rect.X:0},{rect.Y:0} {rect.Width:0}x{rect.Height:0} " +
                     $"px, scale {sx:0.##})");
    }

    private void Render(EspFrame frame, Vec2 cursor, double sx, double sy,
        double pixelsPerDip)
    {
        using DrawingContext dc = _visual.RenderOpen();

        // The Unfair page's switches decide what is painted. Without this the
        // frame's options were built and then ignored, so every element drew
        // whether it was switched on or not — the "saved and did nothing" bug.
        var style = frame.Options;

        foreach (var player in frame.Players)
        {
            if (!player.OnScreen)
                continue;

            double alpha = Math.Clamp(player.Alpha, 0f, 1f);
            if (alpha < 0.02)
                continue;

            double x = player.BoxX / sx;
            double y = player.BoxY / sy;
            double w = player.BoxW / sx;
            double h = player.BoxH / sy;

            // Guards: a 1-pixel box is noise, and an explosion means a teleport
            // or a camera-plane glitch — either way, not something to paint.
            if (w < 4) { x -= (4 - w) / 2; w = 4; }
            if (h < 4) { y -= (4 - h) / 2; h = 4; }
            if (!double.IsFinite(x) || !double.IsFinite(y) ||
                !double.IsFinite(w) || !double.IsFinite(h) ||
                w > 5000 || h > 5000)
                continue;

            var pen = BoxPen;

            if (style.Chams && player.PartHulls.Count > 0)
            {
                foreach (var hull in player.PartHulls)
                {
                    if (hull.Count < 3)
                        continue;

                    var geometry = BuildPolygon(hull, sx, sy);
                    dc.DrawGeometry(ChamsFill, null, geometry);
                    dc.DrawGeometry(null, pen, geometry);
                }
            }

            if (style.Tracers)
            {
                // From the bottom of the client to the target's head: the
                // overlay is client-sized, so its own bottom edge is the screen
                // edge. A head that is off-screen falls back to the box.
                var fromPoint = new Point(frame.Viewport.X / 2 / sx,
                    frame.Viewport.Y / sy);
                var toPoint = player.Head.IsFinite
                    ? new Point(player.Head.X / sx, player.Head.Y / sy)
                    : new Point(x + w / 2, y);
                dc.DrawLine(TracerPen, fromPoint, toPoint);
            }

            if (style.Skeleton)
            {
                foreach (var (from, to) in player.Skeleton)
                {
                    dc.DrawLine(pen: SkeletonPen,
                        new Point(from.X / sx, from.Y / sy),
                        new Point(to.X / sx, to.Y / sy));
                }
            }

            if (style.Box)
            {
                var box = new Rect(x, y, w, h);
                dc.DrawRectangle(null, BoxOutlinePen, box);
                dc.DrawRectangle(null, BoxPen, box);
            }

            if (style.Health && player.Health > 0)
            {
                double ratio = Math.Clamp(player.Health / Math.Max(1f, player.MaxHealth), 0f, 1f);
                double barHeight = Math.Max(h * ratio, 1);
                var barRect = new Rect(x - 5, y + (h - barHeight), 3, barHeight);

                dc.DrawRectangle(HealthBack, null, new Rect(x - 5, y, 3, h));
                dc.DrawRectangle(
                    ratio > 0.5 ? HealthHigh : ratio > 0.25 ? HealthMid : HealthLow,
                    null, barRect);
            }

            if (style.Name)
            {
                string label = string.IsNullOrWhiteSpace(player.Name) ? "?" : player.Name;
                var name = new FormattedText(label, CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11,
                    TextBrush, pixelsPerDip);

                dc.DrawText(name, new Point(x, Math.Max(0, y - name.Height - 3)));
            }

            if (style.Distance && player.Distance > 0)
            {
                var distance = new FormattedText($"{Math.Round(player.Distance)}m",
                    CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 10, TextBrush, pixelsPerDip);

                dc.DrawRectangle(ShadowBrush, null,
                    new Rect(x + (w - distance.Width) / 2,
                             y + h + 2, distance.Width, distance.Height));
                dc.DrawText(distance, new Point(x + (w - distance.Width) / 2, y + h + 2));
            }
        }

        if (style.ShowAimFov && frame.AimFovRadius > 0 && cursor.IsFinite && cursor.X >= 0)
        {
            var center = new Point(cursor.X / sx, cursor.Y / sy);
            double radius = frame.AimFovRadius / sx;
            dc.DrawEllipse(null, AccentPen, center, radius, radius);
        }
    }

    private static StreamGeometry BuildPolygon(IReadOnlyList<Vec2> points,
        double scaleX, double scaleY)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(points[0].X / scaleX, points[0].Y / scaleY), true, true);
            for (int i = 1; i < points.Count; i++)
                ctx.LineTo(new Point(points[i].X / scaleX, points[i].Y / scaleY), true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
