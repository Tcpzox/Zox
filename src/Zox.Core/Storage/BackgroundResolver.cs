namespace Zox.Core.Storage;

/// <summary>
/// Decides which background image the windows show, and how strongly.
///
/// Kept in <c>Zox.Core</c> (UI-free) so the rules are unit-testable: a skin
/// picked from disk, a path that no longer exists, a relative path, an absurd
/// opacity — all decided here rather than in a window. The window layer only
/// turns the result into an <c>ImageSource</c>.
///
/// The rule everywhere is the same: <b>never fail.</b> A bad skin path falls
/// back to the packaged artwork rather than leaving a window blank, because a
/// blank window is indistinguishable from a hung app.
/// </summary>
public static class BackgroundResolver
{
    /// <summary>
    /// Pack URI of the artwork shipped in the app assembly. Returned (rather
    /// than a filesystem path) so callers know to read it as a resource.
    /// </summary>
    public const string DefaultPackUri =
        "pack://application:,,,/Assets/Backgrounds/default.png";

    /// <summary>Opacity used when the settings object has nothing sane to say.</summary>
    public const double FallbackOpacity = 0.35;

    /// <summary>Blur radius (px) used when the settings object has nothing sane.</summary>
    public const double FallbackBlur = 8.0;

    /// <summary>Largest supported blur radius, in pixels.</summary>
    public const double MaxBlur = 40.0;

    /// <summary>Overlay tint used when the setting is missing or malformed.</summary>
    public const string DefaultTint = "#0B0B0D";

    /// <summary>Tint strength used when the setting is missing or not a number.</summary>
    public const double FallbackTintOpacity = 0.55;

    /// <summary>
    /// Normalize a tint colour to <c>#RRGGBB</c>. Accepts <c>#RGB</c>,
    /// <c>#RRGGBB</c> with or without the hash. Returns null for anything else,
    /// so a half-typed hex value in the settings box never reaches a brush.
    /// </summary>
    public static string? NormalizeTint(string? raw, bool allowShorthand = true)
    {
        string text = (raw ?? "").Trim();
        if (text.StartsWith('#'))
            text = text[1..];
        if (allowShorthand && text.Length == 3)
        {
            text = $"{text[0]}{text[0]}{text[1]}{text[1]}{text[2]}{text[2]}";
        }
        if (text.Length != 6)
            return null;
        foreach (char c in text)
        {
            if (!Uri.IsHexDigit(c))
                return null;
        }
        return "#" + text.ToUpperInvariant();
    }

    /// <summary>The overlay tint colour as <c>#RRGGBB</c>.</summary>
    public static string ResolveTint(ZoxSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return NormalizeTint(settings.BackgroundTint) ?? DefaultTint;
    }

    /// <summary>Overlay tint strength, clamped to 0..1. NaN and infinities fall back.</summary>
    public static double ResolveTintOpacity(ZoxSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        double value = settings.BackgroundTintOpacity;
        if (double.IsNaN(value) || double.IsInfinity(value))
            return FallbackTintOpacity;

        return Math.Clamp(value, 0.0, 1.0);
    }

    /// <summary>
    /// Which appearance the windows should use. Unknown/missing values mean
    /// <c>"pure"</c>: pure black is the default and the safe fallback, because
    /// a window with no artwork can never look broken.
    /// </summary>
    public static string ResolveMode(ZoxSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ZoxSettings.AppearanceModes.IsKnown(settings.AppearanceMode)
            ? settings.AppearanceMode
            : ZoxSettings.AppearanceModes.Pure;
    }

    /// <summary>
    /// Blur radius for the background image only, clamped to 0..<see cref="MaxBlur"/>.
    /// NaN and infinities fall back rather than reaching a <c>BlurEffect</c>,
    /// which rejects them the same way Opacity does.
    /// </summary>
    public static double ResolveBlur(ZoxSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        double value = settings.BackgroundBlur;
        if (double.IsNaN(value) || double.IsInfinity(value))
            return FallbackBlur;

        return Math.Clamp(value, 0.0, MaxBlur);
    }

    /// <summary>
    /// The user's chosen image, as an absolute path — or <c>null</c> to use
    /// <see cref="DefaultPackUri"/>.
    ///
    /// <c>null</c> comes back for three different situations, all of which mean
    /// the same thing to the caller: nothing was ever chosen, the chosen file
    /// has since been deleted or moved, or the setting is blank whitespace.
    /// </summary>
    /// <param name="root">
    /// Data folder that relative paths resolve against. Defaults to
    /// <see cref="AppPaths.Instance"/>'s root at runtime; the parameter exists so
    /// tests can redirect it — <c>SetRootForTests</c> only works on an instance,
    /// and the resolver deliberately uses the singleton.
    /// </param>
    public static string? ResolveUserImage(ZoxSettings settings, string? root = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string configured = settings.BackgroundImagePath ?? "";
        if (configured.Trim().Length == 0)
            return null;

        // A relative path is anchored to the data folder, not the working
        // directory — the working directory of a shortcut-launched exe is
        // whatever the user last browsed, which is never what you want.
        string baseRoot = root ?? AppPaths.Instance.Root;
        string absolute = Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(baseRoot, configured);

        try
        {
            return File.Exists(absolute) ? Path.GetFullPath(absolute) : null;
        }
        catch
        {
            // Malformed path (illegal characters, a device path, a path with a
            // wildcard). Fall back rather than take startup down with it.
            return null;
        }
    }

    /// <summary>
    /// How opaque the background should be, clamped to 0..1. Guards NaN and
    /// infinities, which <see cref="Math.Clamp(System.Double, double, double)"/>
    /// passes straight through and which <c>UIElement.Opacity</c> then rejects.
    /// </summary>
    public static double ResolveOpacity(ZoxSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        double value = settings.BackgroundOpacity;
        if (double.IsNaN(value) || double.IsInfinity(value))
            return FallbackOpacity;

        return Math.Clamp(value, 0.0, 1.0);
    }

    /// <summary>
    /// The one call a window actually needs: a source URI plus an opacity.
    /// The URI is <see cref="DefaultPackUri"/> for the shipped skin and an
    /// absolute file URI for a user-picked one, so both can be assigned to
    /// <c>Image.Source</c> unchanged.
    /// </summary>
    public static (string SourceUri, double Opacity) Resolve(ZoxSettings settings,
                                                             string? root = null)
    {
        string? user = ResolveUserImage(settings, root);
        return user is null
            ? (DefaultPackUri, ResolveOpacity(settings))
            : (new Uri(user).AbsoluteUri, ResolveOpacity(settings));
    }
}
