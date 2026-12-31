using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Zox.App;

/// <summary>
/// The one entrance animation, shared by every window and page.
///
/// An element arrives slightly low and translucent, then fades up and rises
/// into place. Opacity and a translate transform only: both are composited by
/// the GPU.
///
/// NO EFFECTS HERE, DELIBERATELY. This used to animate a real
/// <see cref="BlurEffect"/> from 12px to 0 on every block, card and whole page.
/// A WPF effect is a software pixel shader over the element's entire subtree,
/// re-run on every frame of the animation — so the hub, the manager's
/// navigation and a page full of rows each cost tens of milliseconds per frame
/// for the length of the entrance. That is the launch lag the owner reported
/// (hub -> manager -> mini), and on the frames where the effect stayed attached
/// it also took the subtree off ClearType, which is why some text looked soft.
/// Fade-and-rise reads almost the same and costs almost nothing.
///
/// <see cref="Exit"/> is the mirror of it, so a page change is one continuous
/// gesture — the old page fades down and the new one rises in — instead of a
/// hard cut followed by a fade.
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
    /// common setting on gaming PCs, and false on the user's machine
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
    /// <param name="rise">Starting vertical offset in pixels.</param>
    public static void Enter(FrameworkElement element, int delayMs, double rise = 14)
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
        // element left at Opacity 0 by a previous run would simply vanish.
        if (!Enabled)
        {
            Settle(element);
            return;
        }

        var duration = Duration;
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        element.Opacity = 0;

        if (rise != 0)
        {
            var shift = new TranslateTransform();
            element.RenderTransform = shift;

            shift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(rise, 0, duration) { BeginTime = begin, EasingFunction = ease });
        }

        var fade = new DoubleAnimation(0, 1, duration) { BeginTime = begin, EasingFunction = ease };

        // The rise transform: after the animation it sits at 0, which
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
    /// once the old one has faded away.
    ///
    /// Deliberately shorter than the entrance (<see cref="ExitDurationRatio"/>):
    /// the eye is waiting for the new content, so the departure is a quick
    /// fade-out and the arrival is the part worth watching.
    ///
    /// <paramref name="onCompleted"/> runs SYNCHRONOUSLY when nothing is going
    /// to animate — animations disabled, or an element that is not visible. A
    /// callback that only ever fires from a storyboard's Completed event would
    /// hang forever in those cases, which is precisely how a page swap silently
    /// stops happening.
    /// </summary>
    public static void Exit(FrameworkElement element, Action onCompleted, double drift = -8)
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
    /// 0.3 of the default 560ms is ~170ms: long enough to read as a departure,
    /// short enough that clicking through pages does not feel like waiting.
    /// </summary>
    private const double ExitDurationRatio = 0.3;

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
    /// Open or close a sidebar category panel with a height + fade slide.
    ///
    /// Animates MaxHeight between zero and the panel's measured content height
    /// rather than Height, so the list keeps its natural size after the motion
    /// and never clips its last item at fractional DPI. The animation clock is
    /// detached and MaxHeight returned to infinity on completion: leaving
    /// MaxHeight on a value would freeze the group at that height when its
    /// content changes.
    ///
    /// Rapid clicks replace the clock; a generation token makes the stale
    /// Completed callback a no-op instead of collapsing the panel the newest
    /// click just opened. Off-screen or with animations disabled, the state is
    /// applied synchronously.
    /// </summary>
    public static void Accordion(FrameworkElement element, bool open)
    {
        ArgumentNullException.ThrowIfNull(element);

        var token = new object();
        AccordionTokens.AddOrUpdate(element, token);

        element.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.MaxHeight = double.PositiveInfinity;
        element.Opacity = 1;

        bool animate = Enabled && Window.GetWindow(element) is { IsVisible: true };
        if (!animate)
        {
            element.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            element.ClipToBounds = false;
            return;
        }

        if (open)
            element.Visibility = Visibility.Visible;

        double width = element.ActualWidth > 0 ? element.ActualWidth : 218;
        double target;
        if (open)
        {
            element.Measure(new Size(width, double.PositiveInfinity));
            target = element.DesiredSize.Height;
        }
        else
        {
            target = element.ActualHeight > 0 ? element.ActualHeight : element.DesiredSize.Height;
        }

        if (double.IsNaN(target) || target <= 0)
        {
            element.MaxHeight = double.PositiveInfinity;
            element.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            element.ClipToBounds = false;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(
            Math.Clamp(App.Settings.AnimationDurationMs * 0.34, 90, 240));
        var ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };

        element.ClipToBounds = true;
        element.MaxHeight = open ? 0 : target;
        element.Opacity = open ? 0 : 1;

        var height = new DoubleAnimation(
            open ? 0 : target, open ? target : 0, duration) { EasingFunction = ease };
        var fade = new DoubleAnimation(open ? 0 : 1, open ? 1 : 0, duration) { EasingFunction = ease };

        height.Completed += (_, _) =>
        {
            if (!AccordionTokens.TryGetValue(element, out object? current) ||
                !ReferenceEquals(current, token))
                return;

            element.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.MaxHeight = double.PositiveInfinity;
            element.Opacity = 1;
            element.ClipToBounds = false;
            if (!open)
                element.Visibility = Visibility.Collapsed;
        };

        element.BeginAnimation(FrameworkElement.MaxHeightProperty, height);
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private static readonly ConditionalWeakTable<FrameworkElement, object> AccordionTokens = new();

    /// <summary>
    /// Play a staggered cascade down a list, in order. Each element is delayed
    /// by <paramref name="stepMs"/> more than the one before it.
    /// </summary>
    public static void EnterStaggered(IEnumerable<FrameworkElement?> elements,
                                      int firstDelayMs = 0, int stepMs = 55,
                                      double rise = 14)
    {
        int delay = firstDelayMs;

        foreach (var element in elements)
        {
            if (element is not null)
                Enter(element, delay, rise);

            delay += stepMs;
        }
    }
}