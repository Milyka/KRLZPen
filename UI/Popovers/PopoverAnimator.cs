using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KRLZPen.Core.Models;

namespace KRLZPen.UI.Popovers;

/// <summary>
/// Hardware-composited Motion-style entrance, staggered child cascade, and smooth cancellable exit
/// animator for PopoverWindow content (never animates Window.Opacity so DWM Fluent Acrylic never flickers).
/// Respects both Windows "Animation effects" (SystemParameters.ClientAreaAnimation) and AppState.SmoothAnimationsEnabled.
/// </summary>
public static class PopoverAnimator
{
    public static bool GlobalSmoothAnimations { get; set; } = true;

    public static bool CanAnimateNow() =>
        GlobalSmoothAnimations && SystemParameters.ClientAreaAnimation;

    public static bool ShouldAnimate(AppState state)
    {
        GlobalSmoothAnimations = state.SmoothAnimationsEnabled;
        return state.SmoothAnimationsEnabled && SystemParameters.ClientAreaAnimation;
    }

    public static void CancelAll(FrameworkElement host, ScaleTransform scale, TranslateTransform translate)
    {
        host.BeginAnimation(UIElement.OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        translate.BeginAnimation(TranslateTransform.XProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);
    }

    public static void PlayOpen(
        FrameworkElement host,
        ScaleTransform scale,
        TranslateTransform translate,
        UIElement? content,
        bool dockIsVertical,
        bool openedRightOrBelow,
        bool animate)
    {
        CancelAll(host, scale, translate);

        // Anchor scale origin toward the clicked dock edge so the popover breathes naturally out from the dock
        host.RenderTransformOrigin = dockIsVertical
            ? new Point(openedRightOrBelow ? 0.0 : 1.0, 0.25)
            : new Point(0.5, openedRightOrBelow ? 0.0 : 1.0);

        if (!animate)
        {
            host.Opacity = 1.0;
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            translate.X = 0.0;
            translate.Y = 0.0;
            return;
        }

        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var motionEase = new QuinticEase { EasingMode = EasingMode.EaseOut };

        var fadeDuration = new Duration(TimeSpan.FromMilliseconds(160));
        var motionDuration = new Duration(TimeSpan.FromMilliseconds(220));

        host.Opacity = 0.0;
        host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, fadeDuration)
        {
            EasingFunction = fadeEase
        });

        scale.ScaleX = 0.94;
        scale.ScaleY = 0.94;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1.0, motionDuration)
        {
            EasingFunction = motionEase
        });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1.0, motionDuration)
        {
            EasingFunction = motionEase
        });

        if (dockIsVertical)
        {
            double startX = openedRightOrBelow ? -10.0 : 10.0;
            translate.Y = 0.0;
            translate.X = startX;
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startX, 0.0, motionDuration)
            {
                EasingFunction = motionEase
            });
        }
        else
        {
            double startY = openedRightOrBelow ? -10.0 : 10.0;
            translate.X = 0.0;
            translate.Y = startY;
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0.0, motionDuration)
            {
                EasingFunction = motionEase
            });
        }

        ApplyStaggeredChildren(content);
    }

    public static void PlayClose(
        FrameworkElement host,
        ScaleTransform scale,
        TranslateTransform translate,
        bool animate,
        Action onCompleted)
    {
        // Snapshot live animated values BEFORE CancelAll strips HoldEnd animation clocks
        double startOpacity = double.IsFinite(host.Opacity) ? Math.Clamp(host.Opacity, 0.0, 1.0) : 1.0;
        double startScaleX = double.IsFinite(scale.ScaleX) && scale.ScaleX > 0.1 ? scale.ScaleX : 1.0;
        double startScaleY = double.IsFinite(scale.ScaleY) && scale.ScaleY > 0.1 ? scale.ScaleY : 1.0;
        double startTx = double.IsFinite(translate.X) ? translate.X : 0.0;
        double startTy = double.IsFinite(translate.Y) ? translate.Y : 0.0;

        CancelAll(host, scale, translate);

        if (!animate || startOpacity <= 0.02)
        {
            host.Opacity = 1.0;
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            translate.X = 0.0;
            translate.Y = 0.0;
            onCompleted();
            return;
        }

        host.Opacity = startOpacity;
        scale.ScaleX = startScaleX;
        scale.ScaleY = startScaleY;
        translate.X = startTx;
        translate.Y = startTy;

        var closeEase = new CubicEase { EasingMode = EasingMode.EaseIn };
        var closeDuration = new Duration(TimeSpan.FromMilliseconds(110));

        var fadeOut = new DoubleAnimation(startOpacity, 0.0, closeDuration) { EasingFunction = closeEase };
        fadeOut.Completed += (_, _) => onCompleted();

        host.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(startScaleX, 0.97, closeDuration) { EasingFunction = closeEase });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(startScaleY, 0.97, closeDuration) { EasingFunction = closeEase });
    }

    private static void ApplyStaggeredChildren(UIElement? content)
    {
        Panel? rootPanel = ResolveStaggerPanel(content);
        if (rootPanel is null || rootPanel.Children.Count == 0)
            return;

        // Collect visible top-level children (skip 1px dividers so sections/rows cascade crisply)
        var targets = new List<FrameworkElement>(rootPanel.Children.Count);
        foreach (UIElement child in rootPanel.Children)
        {
            if (child is FrameworkElement fe && fe.Visibility == Visibility.Visible)
            {
                if (fe is Border b && b.Height <= 2 && b.Child is null)
                    continue;
                targets.Add(fe);
            }
        }

        if (targets.Count <= 1)
            return;

        // 24ms per step, capped so total cascade delay stays <= 140ms (total animation <= 320ms)
        const double maxTotalDelayMs = 140.0;
        double stepMs = Math.Min(24.0, maxTotalDelayMs / Math.Max(1, targets.Count - 1));

        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var slideEase = new QuinticEase { EasingMode = EasingMode.EaseOut };
        var itemDuration = new Duration(TimeSpan.FromMilliseconds(180));

        for (int i = 0; i < targets.Count; i++)
        {
            var fe = targets[i];
            var delay = TimeSpan.FromMilliseconds(Math.Round(i * stepMs));

            // Keep existing RenderTransform intact if it's already a ScaleTransform (e.g. swatches)
            TranslateTransform? itemTranslate = null;
            if (fe.RenderTransform is TranslateTransform existingT)
            {
                itemTranslate = existingT;
            }
            else if (fe.RenderTransform is null || fe.RenderTransform == Transform.Identity)
            {
                itemTranslate = new TranslateTransform(0, 8);
                fe.RenderTransform = itemTranslate;
            }

            fe.Opacity = 0.0;
            var opAnim = new DoubleAnimation(0.0, 1.0, itemDuration)
            {
                BeginTime = delay,
                EasingFunction = fadeEase
            };
            fe.BeginAnimation(UIElement.OpacityProperty, opAnim);

            if (itemTranslate is not null)
            {
                itemTranslate.Y = 8.0;
                var yAnim = new DoubleAnimation(8.0, 0.0, itemDuration)
                {
                    BeginTime = delay,
                    EasingFunction = slideEase
                };
                itemTranslate.BeginAnimation(TranslateTransform.YProperty, yAnim);
            }
        }
    }

    private static Panel? ResolveStaggerPanel(UIElement? content)
    {
        if (content is Panel p)
        {
            // If the panel simply wraps a single ScrollViewer whose content is a Panel (e.g. TextStylePopoverView), cascade its inner sections
            if (p.Children.Count == 1 && p.Children[0] is ScrollViewer sv && sv.Content is Panel innerPanel)
                return innerPanel;
            return p;
        }
        if (content is ScrollViewer scroll && scroll.Content is Panel sp)
            return sp;
        return null;
    }
}
