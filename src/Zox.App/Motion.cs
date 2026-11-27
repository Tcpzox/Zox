using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Zox.App;

/// <summary>
/// The one entrance animation, shared by every window and page.
///
/// An element arrives blurred and slightly low, then resolves into focus: the
/// blur radius collapses to zero while it fades up and rises into place. It is
/// the "unblur" the design is going for, and doing it with a real
/// <see cref="BlurEffect"/> rather than a cross-fade is what makes it read as
/// depth instead of as a fade.
///
/// <see cref="Exit"/> is the mirror of it, so a page change is one continuous
/// gesture — the old page blurs away and the new one resolves out of the same
/// blur — instead of a hard cut followed by a fade.
///
/// Shared rather than duplicated because the manager shell, the launcher hub
/// and every page all want the same language, and three hand-rolled copies of a
/// stagger table is how they drift apart.
///
/// Both directions honour <see cref="Zox.Core.Storage.ZoxSettings.AnimationsEnabled"/>
/// and <see cref="Zox.Core.Storage.ZoxSettings.AnimationDurationMs"/>, so the
/// whole app has one motion preference behind it.
/// </summary>
public static class Motion
{
    /// <summary>
    /// Whether anything should move at all.
    ///
    /// Read per call rather than cached: the user can turn animations off
    /// mid-session from Settings, and a cached flag would keep animating until
    /// the next launch.
    /// </summary>
    /// Zox's own switch is the authority, NOT
    /// <see cref="SystemParameters.ClientAreaAnimation"/>.
    ///
    /// This used to AND the two, which made the Animations toggle a no-op on
    /// any machine with Windows' "Animation effects" switched off - a very
    /// common setting on gaming PCs, and false on the owner's machine
    /// (measured: ClientAreaAnimation=False). Nothing moved anywhere in the
    /// app and the switch in Settings looked broken. The OS flag is a
    /// window-chrome preference; the app has its own explicit control, and
    /// that control has to be the thing that decides. "Reduce motion" is
    /// still available - it is the toggle.
    public static bool Enabled => App.Settings.AnimationsEnabled;

    /// <summary>How long one element takes to resolve, from settings.</summary>
    public static TimeSpan Duration =>
        TimeSpan.FromMilliseconds(App.Settings.AnimationDurationMs);

    /// <summary>
    /// Play the entrance on <paramref name="element"/>.
    /// </summary>
    /// <param name="element">Target. Its Opacity and RenderTransform are taken over.</param>
    /// <param name="delayMs">Stagger offset; absolute, not chained, so one
    /// animation going wrong cannot stall the rest of a cascade.</param>
    /// <param name="blurRadius">Starting blur. 0 disables the blur and leaves a
    /// plain fade-and-rise — cheaper on large surfaces like a whole window.</param>
    /// <param name="rise">Starting vertical offset in pixels.</param>
    public static void Enter(FrameworkElement element, int delayMs,
                             double blurRadius = 12, double rise = 14)
    {
        ArgumentNullException.ThrowIfNull(element);

        // The visibility guard runs BEFORE any state is touched, exactly as it
        // always has: NavProbe lays windows out off-screen, and an element
        // that is not visible must be left at its natural full size and full
        // opacity, not collapsed to nothing.
        if (!element.IsVisible)
            return;

        // Animations off: make sure the element is in its RESOLVED state and
        // stop. This is the one branch that must never fall through — an
        // element left at Opacity 0 by a previous run, or carrying a
        // zero-radius BlurEffect from an interrupted one, would simply vanish.
        if (!Enabled)
        {
            Settle(element);
            return;
        }

        var duration = Duration;
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        BlurEffect? blur = null;
        if (blurRadius > 0)
        {
            blur = new BlurEffect { Radius = blurRadius };
            element.Effect = blur;
        }

        element.Opacity = 0;

        if (rise != 0)
        {
            var shift = new TranslateTransform();
            element.RenderTransform = shift;

            shift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(rise, 0, duration) { BeginTime = begin, EasingFunction = ease });
        }

        if (blur is not null)
        {
            blur.BeginAnimation(BlurEffect.RadiusProperty,
                new DoubleAnimation(0, duration) { BeginTime = begin, EasingFunction = ease });
        }

        var fade = new DoubleAnimation(0, 1, duration) { BeginTime = begin, EasingFunction = ease };

        if (blur is not null)
        {
            // Detach the blur the moment it has resolved. Leaving a zero-radius
            // BlurEffect attached keeps the whole subtree on the software
            // rendering path forever — crisp text for free, at no cost.
            fade.Completed += (_, _) => element.Effect = null;
        }

        // Same for the rise transform: after the animation it sits at 0, which
        // is invisible but still costs a transform layer on every future
        // render. Only cleared when it is still OUR transform, so a second
        // Enter that replaced it is not undone by a stale callback.
        if (element.RenderTransform is TranslateTransform moving)
        {
            fade.Completed += (_, _) =>
            {
                if (ReferenceEquals(element.RenderTransform, moving))
                    element.RenderTransform = null;
            };
        }

        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>
    /// Play the exit on <paramref name="element"/> and then call
    /// <paramref name="onCompleted"/> — used to swap a page for the next one
    /// once the old one has blurred away.
    ///
    /// Deliberately shorter than the entrance (<see cref="ExitDurationRatio"/>):
    /// the eye is waiting for the new content, so the departure is a quick
    /// blur-out and the arrival is the part worth watching.
    ///
    /// <paramref name="onCompleted"/> runs SYNCHRONOUSLY when nothing is going
    /// to animate — animations disabled, or an element that is not visible. A
    /// callback that only ever fires from a storyboard's Completed event would
    /// hang forever in those cases, which is precisely how a page swap silently
    /// stops happening.
    /// </summary>
    public static void Exit(FrameworkElement element, Action onCompleted,
                            double blurRadius = 8, double drift = -8)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(onCompleted);

        if (!Enabled || !element.IsVisible)
        {
            Settle(element);
            onCompleted();
            return;
        }

        var duration = TimeSpan.FromMilliseconds(
            App.Settings.AnimationDurationMs * ExitDurationRatio);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

        // Re-entrant safety: a second Exit on the same element (rapid clicking
        // through the sidebar) replaces the running animation, and the newest
        // callback is the one that matters.
        element.BeginAnimation(UIElement.OpacityProperty, null);

        // A caller that asks for blurRadius 0 (a toast, say) gets a plain fade:
        // attaching a zero-radius BlurEffect still puts the subtree on the
        // software render path for the length of the animation.
        if (blurRadius > 0)
        {
            var blur = new BlurEffect { Radius = 0 };
            element.Effect = blur;
            blur.BeginAnimation(BlurEffect.RadiusProperty,
                new DoubleAnimation(blurRadius, duration) { EasingFunction = ease });
        }

        var shift = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = shift;
        shift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, drift, duration) { EasingFunction = ease });

        var fade = new DoubleAnimation(1, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            Settle(element);
            onCompleted();
        };

        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>
    /// The departure runs at this fraction of the user's chosen duration.
    /// </summary>
    private const double ExitDurationRatio = 0.55;

    /// <summary>
    /// Put an element into its final, resolved state: visible, unblurred, not
    /// translated, and with any animation clock detached.
    ///
    /// Shared by both directions because the failure mode is asymmetric and
    /// nasty: an element left at Opacity 0 (or holding a BlurEffect) is
    /// invisible, so any code path that skips this makes content vanish rather
    /// than merely look wrong.
    /// </summary>
    private static void Settle(FrameworkElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 1;
        element.Effect = null;
        element.RenderTransform = null;
    }

    /// <summary>
    /// Reveal a thin rule by growing it out of its own centre.
    ///
    /// Used for the short accent rule under the version line: it draws itself in
    /// as the wordmark settles, which is the one piece of pure brand motion on
    /// the hub. ScaleX rather than animating Width, because animating Width
    /// re-runs layout every frame for something the compositor can do for free.
    ///
    /// Note the guard runs BEFORE the transform is installed, exactly as in
    /// <see cref="Enter"/>: an element that is not visible (the hub as NavProbe
    /// lays it out off-screen) must be left at its natural full size, not
    /// collapsed to zero, or every off-screen capture would show the rule gone.
    /// </summary>
    public static void RevealAcross(FrameworkElement element, int delayMs,
                                    double from = 0, double durationMs = 420)
    {
        ArgumentNullException.ThrowIfNull(element);

        if (!element.IsVisible)
            return;

        // Nothing to reveal: the element is already at its final size, and the
        // ScaleTransform below would be the only thing standing between it and
        // that. Leave it completely untouched.
        if (!Enabled)
            return;

        var scale = new ScaleTransform(from, 1);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = scale;

        scale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(durationMs))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
    }

    /// <summary>
    /// Play a staggered cascade down a list, in order. Each element is delayed
    /// by <paramref name="stepMs"/> more than the one before it.
    /// </summary>
    public static void EnterStaggered(IEnumerable<FrameworkElement?> elements,
                                      int firstDelayMs = 0, int stepMs = 55,
                                      double blurRadius = 12, double rise = 14)
    {
        int delay = firstDelayMs;

        foreach (var element in elements)
        {
            if (element is not null)
                Enter(element, delay, blurRadius, rise);

            delay += stepMs;
        }
    }
}