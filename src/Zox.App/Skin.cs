using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Zox.Core.Storage;

namespace Zox.App;

/// <summary>
/// The window skin: one background image, dimmed, sitting behind every window.
///
/// Windows opt in with <see cref="Bind"/>, which keeps their <c>Image</c>
/// pointed at whatever the skin currently is. <see cref="Changed"/> means a
/// background picked later applies to all open windows at once instead of only
/// the one that was open when it was picked.
///
/// Everything that can go wrong here degrades to "no picture": an unreadable
/// file, a corrupt PNG, a missing pack resource. A skin is never worth a
/// window that will not open.
/// </summary>
public static class Skin
{
    /// <summary>The loaded background, or null if only the flat colour shows.</summary>
    public static ImageSource? Background { get; private set; }

    /// <summary>How opaque the background is, per <see cref="ZoxSettings.BackgroundOpacity"/>.</summary>
    public static double Opacity { get; private set; } = BackgroundResolver.FallbackOpacity;

    /// <summary>Blur radius applied to the artwork only, per <see cref="ZoxSettings.BackgroundBlur"/>.</summary>
    public static double Blur { get; private set; } = BackgroundResolver.FallbackBlur;

    /// <summary>Overlay tint colour laid over the artwork, per <see cref="ZoxSettings.BackgroundTint"/>.</summary>
    public static string TintHex { get; private set; } = BackgroundResolver.DefaultTint;

    /// <summary>Overlay tint strength, per <see cref="ZoxSettings.BackgroundTintOpacity"/>.</summary>
    public static double TintOpacity { get; private set; } = BackgroundResolver.FallbackTintOpacity;

    /// <summary>"pure" or "image", per <see cref="ZoxSettings.AppearanceMode"/>.</summary>
    public static string Mode { get; private set; } = ZoxSettings.AppearanceModes.Pure;

    /// <summary>True when the artwork layer should be visible.</summary>
    public static bool Enabled =>
        Mode == ZoxSettings.AppearanceModes.Image && Background is not null;

    /// <summary>Raised after the appearance changes, so open windows can restyle.</summary>
    public static event Action? Changed;

    /// <summary>
    /// Load the background described by <paramref name="settings"/>. Called once
    /// at startup; safe to call again to pick up a change.
    /// </summary>
    public static void Load(ZoxSettings settings)
    {
        Mode = BackgroundResolver.ResolveMode(settings);
        Opacity = BackgroundResolver.ResolveOpacity(settings);
        Blur = BackgroundResolver.ResolveBlur(settings);
        TintHex = BackgroundResolver.ResolveTint(settings);
        TintOpacity = BackgroundResolver.ResolveTintOpacity(settings);

        if (Mode != ZoxSettings.AppearanceModes.Image)
        {
            // Pure mode must not decode the artwork at all: the whole point is
            // a flat pure black window at no image cost.
            bool had = Background is not null;
            Background = null;
            App.Log.Info("skin: pure black appearance");
            if (had)
                Changed?.Invoke();
            return;
        }

        var (sourceUri, _) = BackgroundResolver.Resolve(settings);

        var image = TryLoad(sourceUri);
        if (image is null && sourceUri != BackgroundResolver.DefaultPackUri)
        {
            // The user's own file was chosen but would not decode. Say so, then
            // fall back rather than showing them a blank window.
            App.Log.Warn($"skin: could not load {sourceUri}, using the default background");
            image = TryLoad(BackgroundResolver.DefaultPackUri);
        }

        Background = image;
        App.Log.Info($"skin: image appearance at {Opacity:P0}, blur {Blur:F0}px");
        Changed?.Invoke();
    }

    /// <summary>
    /// Use a user-picked image from disk; pass null or "" to go back to the
    /// artwork shipped with the app. Persists to settings, so the choice
    /// survives a restart. The file is referenced where it is — the picker
    /// (Phase 8) should copy into the data folder if it wants the skin to
    /// outlive the original file.
    /// </summary>
    public static void SetCustom(string? path)
    {
        App.Settings.BackgroundImagePath = path ?? "";

        try
        {
            new SettingsStore().Save(App.Settings);
        }
        catch (Exception ex)
        {
            App.Log.Error($"skin: could not save the background choice: {ex.Message}");
        }

        App.Log.Info(path is { Length: > 0 }
            ? $"skin: custom background -> {path}"
            : "skin: back to the default background");

        Load(App.Settings);
    }

    /// <summary>
    /// Drop the decoded skin from memory.
    ///
    /// <see cref="Background"/> is a static frozen bitmap, which is the right
    /// choice while windows are up — one decoded frame shared by all of them —
    /// and the wrong one once none are: in mini mode it sat in the process for
    /// nothing, and that whole-HD (or whole-4K) frame is most of why the
    /// compact window's footprint was larger than its content warranted.
    /// Handing off to mini mode calls this; opening the manager again calls
    /// <see cref="Load"/>, so the picture comes back at full strength.
    /// </summary>
    public static void Release()
    {
        if (Background is null)
            return;

        string size = Background is BitmapSource b
            ? $", {b.PixelWidth}x{b.PixelHeight}" : "";
        App.Log.Info($"skin: released ({Opacity:P0} strength{size})");
        Background = null;
        Changed?.Invoke();   // any still-open bound window collapses its Image
    }

    /// <summary>
    /// Point a window's background <see cref="Image"/> at the skin, now and for
    /// any later change. Call from the window constructor.
    /// </summary>
    /// <param name="image">The window's full-bleed background image.</param>
    /// <param name="scale">
    /// Per-window multiplier on the user's chosen strength. The hub runs the
    /// image at the setting's own strength; the manager shell, which is dense
    /// with small text, pushes it further back.
    /// </param>
    public static void Bind(Image image, double scale = 1.0)
    {
        ArgumentNullException.ThrowIfNull(image);

        void Apply()
        {
            double effective = Math.Clamp(Opacity * scale, 0.0, 1.0);
            bool show = Enabled && effective > 0.001;

            image.Source = show ? Background : null;
            image.Opacity = effective;
            // A skin the user deliberately switched off should cost nothing to
            // draw — Visibility beats Opacity here because it skips rendering
            // the bitmap entirely.
            image.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

            // Blur the artwork, never the UI on top of it. Gaussian + Quality
            // bias: WPF's default Performance bias and Box kernel made the
            // blurred picture look cheap and blocky ("blur is lowering image
            // quality a lot"). A zero-radius effect is detached rather than
            // left attached: an attached BlurEffect keeps the subtree on the
            // software render path forever.
            image.Effect = show && Blur >= 0.5
                ? new BlurEffect
                {
                    Radius = Blur,
                    KernelType = KernelType.Gaussian,
                    RenderingBias = RenderingBias.Quality,
                }
                : null;
        }

        Apply();
        Changed += Apply;

        // Windows can outlive a skin change; do not keep them (or their dead
        // controls) reachable from a static event.
        if (image is FrameworkElement owner)
        {
            owner.Unloaded += (_, _) => Changed -= Apply;
        }
    }

    /// <summary>
    /// Point a window's overlay tint rectangle at the current tint. The tint
    /// sits over the artwork and under every control, so with the surfaces
    /// transparent it is the one layer that keeps text readable over any image.
    /// Hidden in pure mode and when the strength is 0.
    /// </summary>
    public static void BindTint(Rectangle tint)
    {
        ArgumentNullException.ThrowIfNull(tint);

        void Apply()
        {
            bool show = Enabled && TintOpacity > 0.001 && TintHex.Length == 7;
            if (show)
            {
                var brush = new SolidColorBrush(ParseTint(TintHex));
                brush.Freeze();
                tint.Fill = brush;
            }
            tint.Opacity = show ? TintOpacity : 0;
            tint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        Apply();
        Changed += Apply;

        if (tint is FrameworkElement owner)
        {
            owner.Unloaded += (_, _) => Changed -= Apply;
        }
    }

    private static Color ParseTint(string hex)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color color)
                return color;
        }
        catch
        {
            // fall through to the default tint
        }
        return Color.FromRgb(0x0B, 0x0B, 0x0D);
    }

    private static ImageSource? TryLoad(string sourceUri)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();

            // UriSource handles BOTH pack:// (the artwork embedded in this
            // assembly) and file:// (a user-picked skin) with one code path.
            // Reading the resource into a StreamSource instead made Freeze()
            // throw "This Freezable cannot be frozen", which silently cost us the
            // background on every single launch.
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(sourceUri);
            bitmap.EndInit();

            // Nice to have (lets several windows share one decoded bitmap), not
            // required — so never let it fail the load.
            try { bitmap.Freeze(); } catch (InvalidOperationException) { }

            return Desaturate(bitmap);
        }
        catch (Exception ex)
        {
            App.Log.Warn($"skin: background {sourceUri} failed to load — {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// How much colour the skin artwork is allowed to keep, 0..1.
    ///
    /// This was 0.12 for a long time, and the reason written next to it was that
    /// the app was monochrome overall and the artwork was the one thing a user
    /// could import arbitrarily — drop in a sunset and the whole language was
    /// gone. Two things have since changed: the monochrome rule itself was
    /// replaced by an accent budget, and the launcher hub went artwork-forward,
    /// where the skin IS the screen. At 12% chroma the violet artwork came out
    /// as grey haze, which is exactly the thing the redesign exists to stop.
    ///
    /// 0.45 keeps a strong violet while an arbitrary user skin still reads as
    /// tinted rather than at full saturation. This is a fraction of the original
    /// chroma, not of brightness — the blend is luminance-preserving.
    ///
    /// The manager shell is not disturbed in practice: it draws these same
    /// pixels under the one 40% image scrim, and its cards carry the text, so a
    /// more saturated skin stays a background rather than a wash.
    /// </summary>
    private const double Saturation = 0.45;

    /// <summary>
    /// Brightness ceiling for the skin's pixels, 0..255, checked at the 98th
    /// percentile so a small highlight does not drag the whole image down.
    ///
    /// A light image (a white photo, a light grey wallpaper) turned the manager
    /// gutters into a pale grey wash behind white headings, which made every
    /// page unreadable. Dark artwork sits below this line and is unchanged; a
    /// bright skin is scaled down until its bright areas are no longer brighter
    /// than a dark skin's, so white text stays readable on any image.
    /// </summary>
    private const int PeakLuma = 128;

    /// <summary>
    /// Pull a loaded skin down to <see cref="Saturation"/> of its colour, once,
    /// to the decoded pixels.
    ///
    /// WPF has no way to do this. There is no <c>ColorMatrixEffect</c>
    /// (WinRT only, and naming it in XAML is a build error, MC3074), no
    /// <c>ColorMatrix</c> type, and no <c>BitmapSource.Apply</c> (Silverlight
    /// only) — verified against the .NET 10 WPF reference assembly, all three
    /// are absent. <c>Effect</c> on an <c>Image</c> is a GPU pixel shader and
    /// cannot be authored without shipping a compiled shader.
    ///
    /// So the pixels are walked once here. A full HD frame is two million
    /// pixels and takes single-digit milliseconds; doing it at load instead of
    /// per frame is the whole point.
    ///
    /// The blend is luminance-preserving: each channel keeps
    /// <see cref="Saturation"/> of its own value and borrows the rest from
    /// Rec.709 grey. Averaging the three channels instead would wash the
    /// artwork unevenly and leave its hue behind as a coloured cast, which is
    /// the exact artefact this exists to remove.
    /// </summary>
    private static ImageSource Desaturate(BitmapImage source)
    {
        if (source.PixelWidth <= 0 || source.PixelHeight <= 0) return source;

        try
        {
            // Straight (unpremultiplied) 32-bit BGR. A skin that arrives as
            // Pbgra32 would otherwise be read as if the colour channels were
            // already scaled by alpha, and every soft edge would go dark.
            var straight = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            int width = straight.PixelWidth, height = straight.PixelHeight;
            var target = new WriteableBitmap(
                width, height, straight.DpiX, straight.DpiY, PixelFormats.Bgra32, null);

            var buffer = new byte[target.BackBufferStride * height];
            straight.CopyPixels(buffer, target.BackBufferStride, 0);

            // Rec.709 luma in 8-bit fixed point, and the saturation retention.
            const int Yr = 54, Yg = 183, Yb = 19;   // 0.2126, 0.7152, 0.0722

            // Derived from Saturation rather than hand-copied. The previous form
            // was a bare `const int Keep = 31;  // 0.12 of 256` sitting 60 lines
            // from the value it describes — two constants that mean the same
            // thing are two constants that will eventually disagree, and a
            // comment cannot fail either.
            int keep = (int)Math.Round(Saturation * 256);

            for (int i = 0; i < buffer.Length; i += 4)
            {
                int b = buffer[i], g = buffer[i + 1], r = buffer[i + 2];
                int luma = (r * Yr + g * Yg + b * Yb) >> 8;
                buffer[i]     = Clamp8(b + (((luma - b) * keep) >> 8));
                buffer[i + 1] = Clamp8(g + (((luma - g) * keep) >> 8));
                buffer[i + 2] = Clamp8(r + (((luma - r) * keep) >> 8));
            }

            // Cap the bright end (see PeakLuma). The desaturation keeps luma
            // the same, so the same luminance formula reads the result.
            var histogram = new int[256];
            for (int i = 0; i < buffer.Length; i += 4)
            {
                int luma = (buffer[i + 2] * Yr + buffer[i + 1] * Yg + buffer[i] * Yb) >> 8;
                histogram[luma]++;
            }

            long cutoff = (long)(buffer.Length / 4 * 0.98);
            int accumulated = 0, peak = 0;
            for (; peak < 255; peak++)
            {
                accumulated += histogram[peak];
                if (accumulated >= cutoff)
                    break;
            }

            if (peak > PeakLuma)
            {
                double factor = (double)PeakLuma / peak;
                for (int i = 0; i < buffer.Length; i += 4)
                {
                    buffer[i]     = (byte)(buffer[i] * factor);
                    buffer[i + 1] = (byte)(buffer[i + 1] * factor);
                    buffer[i + 2] = (byte)(buffer[i + 2] * factor);
                }
            }

            target.WritePixels(new Int32Rect(0, 0, width, height), buffer, target.BackBufferStride, 0);
            target.Freeze();

            // Say it happened. This pass can silently no-op, and a background
            // that quietly stopped being the thing you designed is exactly
            // what cost us the artwork for a whole session once already.
            string cap = peak > PeakLuma ? $", brightness capped from {peak} to {PeakLuma}" : "";
            App.Log.Info($"skin: {width}x{height} desaturated to {Saturation:P0}{cap}");
            return target;
        }
        catch (Exception ex)
        {
            // A skin at full colour is still a working skin. Losing the
            // monochrome treatment beats not showing a window at all.
            App.Log.Warn($"skin: could not desaturate the background — {ex.Message}");
            return source;
        }
    }

    private static byte Clamp8(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}