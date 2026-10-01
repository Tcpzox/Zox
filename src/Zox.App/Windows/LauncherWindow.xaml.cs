using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Controls;

namespace Zox.App.Windows;

public partial class LauncherWindow : FluentWindow
{
    public LauncherWindow()
    {
        InitializeComponent();
        Icon = CreateAppIcon();
    }

    /// <summary>
    /// Window/taskbar icon rendered from the canonical favicon geometry
    /// (branding/favicon.svg via ZoxBrand.xaml) — accent-agnostic, no
    /// raster derivative needed. Falls back to the packaged .ico.
    /// </summary>
    private static ImageSource CreateAppIcon()
    {
        try
        {
            if (Application.Current.TryFindResource("ZoxFaviconGeometry") is StreamGeometry geo)
            {
                var drawing = new GeometryDrawing
                {
                    Geometry = geo,
                    // brand-violet glyph on transparent background
                    Brush = new SolidColorBrush(Color.FromRgb(0x6C, 0x5C, 0xE7)),
                };
                drawing.Freeze();
                return new DrawingImage(drawing);
            }
        }
        catch
        {
            // fall through to .ico
        }

        string icoPath = Path.Combine(AppContext.BaseDirectory,
            "Assets", "Branding", "zox.ico");
        return File.Exists(icoPath)
            ? new BitmapImage(new Uri(icoPath))
            : null!;
    }
}
