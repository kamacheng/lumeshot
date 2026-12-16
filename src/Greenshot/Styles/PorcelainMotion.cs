using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Greenshot.Styles
{
    internal static class PorcelainMotion
    {
        // Translate artwork without a layout pass. Keep click targets on their stationary parent.
        public static void Slide(UIElement target, double x, double y = 0, int milliseconds = 165, int delay = 0)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            var offset = new TranslateTransform();
            target.RenderTransform = offset;
            if (x != 0) SlideAxis(offset, TranslateTransform.XProperty, x, milliseconds, delay);
            if (y != 0) SlideAxis(offset, TranslateTransform.YProperty, y, milliseconds, delay);
        }

        private static void SlideAxis(TranslateTransform target, DependencyProperty property, double start, int milliseconds, int delay)
        {
            if (delay == 0) { target.BeginAnimation(property, Ease(start, 0, milliseconds)); return; }
            var frames = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(start, TimeSpan.Zero));
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(start, TimeSpan.FromMilliseconds(delay)));
            frames.KeyFrames.Add(new EasingDoubleKeyFrame(0, TimeSpan.FromMilliseconds(delay + milliseconds),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
            target.BeginAnimation(property, frames);
        }

        public static DoubleAnimation Ease(double from, double to, int milliseconds) =>
            new(from, to, TimeSpan.FromMilliseconds(milliseconds))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };

        public static void Aim(RotateTransform rotation, double angle, bool animate = true)
        {
            double start = rotation.Angle;
            rotation.BeginAnimation(RotateTransform.AngleProperty, null);
            rotation.Angle = angle;
            if (animate && SystemParameters.ClientAreaAnimation && Math.Abs(start - angle) > .01)
                rotation.BeginAnimation(RotateTransform.AngleProperty, Ease(start, angle, 150));
        }

        // Use the final layout immediately. A new transition replaces the previous clock.
        public static void Reveal(UIElement target, int milliseconds = 100, double from = 0.45)
        {
            target.BeginAnimation(UIElement.OpacityProperty, null);
            target.Opacity = 1;
            if (!SystemParameters.ClientAreaAnimation) return;
            target.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(milliseconds))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }
    }
}
