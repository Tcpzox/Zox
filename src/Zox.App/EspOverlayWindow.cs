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
    private static readonly Pen SkeletonPen = Freeze(new Pen(
        new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)), 1));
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

    // Radar palette: one quiet plate, a hairline edge, a faint inner ring.
    private static readonly Brush RadarPlate = Freeze(new SolidColorBrush(
        Color.FromArgb(0xB8, 0x0A, 0x0A, 0x0C)));
    private static readonly Pen RadarBorder = Freeze(new Pen(
        new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), 1));
    private static readonly Pen RadarRing = Freeze(new Pen(
        new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)), 1));

    // One cached brush/pen set per RGB colour the colour rules can produce.
    private sealed record PlayerStyle(Brush Fill, Pen Pen, Pen Tracer, Brush Dot);
    private static readonly Dictionary<int, PlayerStyle> StyleCache = new();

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
    /// window's DPI scale here - otherwise at 125 % every box draws a quarter
    /// of its size in the wrong place.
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
        // reposition when the geometry is stable.
        Left = rect.X / sx;
        Top = rect.Y / sy;
        Width = rect.Width / sx;
        Height = rect.Height / sy;

        LogPlacement(rect, sx, sy);

        Render(frame, cursor, sx, sy, rect.Width / sx, rect.Height / sy, dpi.PixelsPerDip);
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
        double dipWidth, double dipHeight, double pixelsPerDip)
    {
        using DrawingContext dc = _visual.RenderOpen();

        // The Unfair page's switches decide what is painted.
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
            // or a camera-plane glitch - either way, not something to paint.
            if (w < 4) { x -= (4 - w) / 2; w = 4; }
            if (h < 4) { y -= (4 - h) / 2; h = 4; }
            if (!double.IsFinite(x) || !double.IsFinite(y) ||
                !double.IsFinite(w) || !double.IsFinite(h) ||
                w > 5000 || h > 5000)
                continue;

            float healthFraction = player.MaxHealth > 0f
                ? Math.Clamp(player.Health / player.MaxHealth, 0f, 1f)
                : 1f;
            var (r, g, b) = EspColorRules.Resolve(style.ColorRule, healthFraction, (float)alpha);
            PlayerStyle colors = GetStyle(r, g, b);

            if (style.Chams && player.PartHulls.Count > 0)
            {
                foreach (var hull in player.PartHulls)
                {
                    if (hull.Count < 3)
                        continue;

                    var geometry = BuildPolygon(hull, sx, sy);
                    dc.DrawGeometry(colors.Fill, null, geometry);
                    dc.DrawGeometry(null, colors.Pen, geometry);
                }
            }

            if (style.Tracers)
            {
                // From the bottom of the client (or its centre) to the target's
                // head: the overlay is client-sized, so its own edges are the
                // screen edges. A head off-screen falls back to the box.
                var fromPoint = style.TracersFromCenter
                    ? new Point(dipWidth / 2, dipHeight / 2)
                    : new Point(frame.Viewport.X / 2 / sx, dipHeight);
                var toPoint = player.Head.IsFinite
                    ? new Point(player.Head.X / sx, player.Head.Y / sy)
                    : new Point(x + w / 2, y);
                dc.DrawLine(colors.Tracer, fromPoint, toPoint);
            }

            if (style.Skeleton)
            {
                foreach (var (from, to) in player.Skeleton)
                {
                    dc.DrawLine(SkeletonPen,
                        new Point(from.X / sx, from.Y / sy),
                        new Point(to.X / sx, to.Y / sy));
                }
            }

            if (style.Box)
            {
                var box = new Rect(x, y, w, h);
                dc.DrawRectangle(null, BoxOutlinePen, box);
                dc.DrawRectangle(null, colors.Pen, box);
            }

            if (style.Health && player.Health > 0)
            {
                double barHeight = Math.Max(h * healthFraction, 1);
                var barRect = new Rect(x - 5, y + (h - barHeight), 3, barHeight);

                dc.DrawRectangle(HealthBack, null, new Rect(x - 5, y, 3, h));
                dc.DrawRectangle(
                    healthFraction > 0.5f ? HealthHigh : healthFraction > 0.25f ? HealthMid : HealthLow,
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

        // Optional object labels: a dot and "Name 12m" at the projected part.
        if (style.Objects && frame.Objects.Count > 0)
        {
            var objectText = new Typeface("Segoe UI");
            foreach (var item in frame.Objects)
            {
                double ox = item.Screen.X / sx;
                double oy = item.Screen.Y / sy;
                if (!double.IsFinite(ox) || !double.IsFinite(oy))
                    continue;
                if (ox < -20 || oy < -20 || ox > dipWidth + 20 || oy > dipHeight + 20)
                    continue;

                dc.DrawRectangle(AccentBrush, null, new Rect(ox - 2, oy - 2, 4, 4));

                string text = $"{item.Name} {Math.Round(item.Distance)}m";
                var label = new FormattedText(text, CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, objectText, 10, TextBrush, pixelsPerDip);
                dc.DrawRectangle(ShadowBrush, null,
                    new Rect(ox + 5, oy - label.Height / 2, label.Width, label.Height));
                dc.DrawText(label, new Point(ox + 5, oy - label.Height / 2));
            }
        }

        if (style.Radar && frame.CameraPosition.IsFinite)
            DrawRadar(dc, frame, style, sx, sy, pixelsPerDip);

        if (style.ShowAimFov && frame.AimFovRadius > 0 && cursor.IsFinite && cursor.X >= 0)
        {
            var center = new Point(cursor.X / sx, cursor.Y / sy);
            double radius = frame.AimFovRadius / sx;
            dc.DrawEllipse(null, AccentPen, center, radius, radius);
        }
    }

    private static void DrawRadar(DrawingContext dc, EspFrame frame, EspOptions style,
        double sx, double sy, double pixelsPerDip)
    {
        const double size = 116;
        const double margin = 14;
        double left = Math.Max(margin, frame.Viewport.X / sx - size - margin);
        double top = margin;
        var plate = new Rect(left, top, size, size);
        dc.DrawRoundedRectangle(RadarPlate, RadarBorder, plate, 8, 8);

        double cx = left + size / 2;
        double cy = top + size / 2;
        double radius = size / 2 - 8;
        dc.DrawEllipse(null, RadarRing, new Point(cx, cy), radius, radius);

        float range = EspRadar.ClampRange(style.RadarRange);
        foreach (var player in frame.Players)
        {
            if (player.World.IsZero || !player.World.IsFinite)
                continue;
            var (ox, oy) = EspRadar.Offset(player.World, frame.CameraPosition, frame.CameraYaw, range);
            if (ox == 0f && oy == 0f)
                continue;

            float healthFraction = player.MaxHealth > 0f
                ? Math.Clamp(player.Health / player.MaxHealth, 0f, 1f)
                : 1f;
            var (r, g, b) = EspColorRules.Resolve(style.ColorRule, healthFraction, player.Alpha);
            PlayerStyle colors = GetStyle(r, g, b);
            dc.DrawEllipse(colors.Dot, null,
                new Point(cx + ox * radius, cy + oy * radius), 2.6, 2.6);
        }

        // Self at the centre.
        dc.DrawEllipse(AccentBrush, null, new Point(cx, cy), 2.2, 2.2);

        var rangeText = new FormattedText($"{Math.Round(range)}m",
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"),
            9, TextBrush, pixelsPerDip);
        dc.DrawText(rangeText, new Point(left + 7, top + size - rangeText.Height - 4));
    }

    private static PlayerStyle GetStyle(byte r, byte g, byte b)
    {
        int key = (r << 16) | (g << 8) | b;
        if (StyleCache.TryGetValue(key, out PlayerStyle? cached))
            return cached;

        var color = Color.FromRgb(r, g, b);
        var solid = Freeze(new SolidColorBrush(color));
        var style = new PlayerStyle(
            Fill: Freeze(new SolidColorBrush(Color.FromArgb(40, r, g, b))),
            Pen: Freeze(new Pen(solid, 1.4)),
            Tracer: Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(120, r, g, b))), 1)),
            Dot: solid);
        StyleCache[key] = style;
        return style;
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
