using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TahoeBar;

// An independent surface keeps the sampled caption out of the desktop-material
// feedback loop. Its color and opacity can change without re-laying out the bar.
internal sealed class TitleBarMaterial
{
    private readonly Border surface;
    private readonly SolidColorBrush brush = new(Colors.Transparent);
    internal Color? Target { get; private set; }
    internal bool CoversBackdrop => surface.Opacity > .001;

    internal TitleBarMaterial(Border surface)
    {
        this.surface = surface;
        surface.Background = brush;
    }

    internal void Update(Color? color, bool animate = true)
    {
        if (Target == color || Target is Color old && color is Color next &&
            Math.Abs(old.R - next.R) <= 2 && Math.Abs(old.G - next.G) <= 2 && Math.Abs(old.B - next.B) <= 2)
            return;

        bool wasVisible = CoversBackdrop;
        Target = color;
        if (color is Color caption)
            AmbientMaterial.TransitionColor(brush, SolidColorBrush.ColorProperty, caption,
                animate: animate && wasVisible);

        double current = surface.Opacity;
        double destination = color.HasValue ? 1 : 0;
        if (current == destination) return;
        surface.BeginAnimation(UIElement.OpacityProperty, null);
        surface.Opacity = destination;
        if (animate && SystemParameters.ClientAreaAnimation)
            surface.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(current, destination,
                TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            });
    }
}
