using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace Greenshot.Styles
{
    internal static class PorcelainMotion
    {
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
