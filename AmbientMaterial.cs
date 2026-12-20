using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace TahoeBar;

internal static class AmbientMaterial
{
    internal static bool TransparencyEnabled
    {
        get
        {
            if (SystemParameters.HighContrast)
                return false;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("EnableTransparency") is not 0;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
            {
                return false;
            }
        }
    }

    internal static void ApplyBar(Window window, HwndSource source, Border surface)
    {
        source.CompositionTarget.BackgroundColor = Colors.Transparent;
        window.Background = Brushes.Transparent;
        surface.Background = (Brush)window.FindResource("BarBackground");
    }

    internal static Color OpaqueColor
    {
        get
        {
            if (SystemParameters.HighContrast) return SystemColors.WindowColor;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is 0 ? Color.FromRgb(38, 38, 38) : Color.FromRgb(229, 229, 229);
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
            {
                return SystemColors.WindowColor;
            }
        }
    }

    internal static void ApplyForegroundPalette(FrameworkElement element, bool light, bool animate = false)
    {
        void Set(string key, string color) => SetColor(element, key,
            (Color)ColorConverter.ConvertFromString(color), animate);
        Set("PrimaryText", light ? "#F5F5F5" : "#181818");
        Set("SecondaryText", light ? "#E5E5E5" : "#292929");
        Set("QuietText", light ? "#C8C8C8" : "#434343");
        Set("CompletedText", light ? "#A0E2BA" : "#14602E");
        Set("CompletionDot", light ? "#8BE3A9" : "#22783C");
        Set("PendingDot", light ? "#99FFFFFF" : "#66000000");
        Set("HoverSurface", light ? "#20FFFFFF" : "#12000000");
        Set("SelectedSurface", light ? "#30FFFFFF" : "#1A000000");
        Set("PressedSurface", light ? "#35FFFFFF" : "#22000000");
        Set("HoverInk", light ? "#FFFFFF" : "#000000");
        Set("MenuEdge", light ? "#30FFFFFF" : "#30000000");
        Set("FocusEdge", light ? "#90FFFFFF" : "#70000000");
        Set("EditorSurface", light ? "#33000000" : "#35FFFFFF");
        Set("EditorEdge", light ? "#90FFFFFF" : "#70000000");
        Set("EditorSelection", light ? "#80FFFFFF" : "#55000000");
        Set("EditorError", light ? "#FFB2A5" : "#A62E25");
    }

    internal static void ApplyQuotaContrast(FrameworkElement element, bool light, double background, bool animate)
    {
        SetGreen("CompletedText", light ? Color.FromRgb(160, 226, 186) : Color.FromRgb(20, 96, 46), 4.5);
        SetGreen("CompletionDot", light ? Color.FromRgb(139, 227, 169) : Color.FromRgb(34, 120, 60), 3);

        void SetGreen(string resource, Color green, double desiredRatio)
        {
            Color candidate = green;
            // Preserve the green hue while increasing contrast on a mid-tone backdrop.
            Color target = light ? Color.FromRgb(205, 255, 220) : Color.FromRgb(0, 42, 12);
            for (int step = 0; step <= 9; step++)
            {
                double amount = step / 10.0;
                candidate = Color.FromRgb((byte)Math.Round(green.R + (target.R - green.R) * amount),
                    (byte)Math.Round(green.G + (target.G - green.G) * amount),
                    (byte)Math.Round(green.B + (target.B - green.B) * amount));
                double foreground = MenuBackdrop.Luminance(candidate);
                double ratio = (Math.Max(foreground, background) + .05) / (Math.Min(foreground, background) + .05);
                if (ratio >= desiredRatio) break;
            }
            SetColor(element, resource, candidate, animate);
        }
    }

    private static void SetColor(FrameworkElement element, string key, Color color, bool animate)
    {
        if (element.Resources[key] is not SolidColorBrush brush)
        {
            element.Resources[key] = new SolidColorBrush(color);
            return;
        }
        if ((Color)brush.GetAnimationBaseValue(SolidColorBrush.ColorProperty) == color) return;

        bool replace = brush.IsFrozen;
        if (replace) brush = new SolidColorBrush(brush.Color);
        TransitionColor(brush, SolidColorBrush.ColorProperty, color, animate);
        if (replace) element.Resources[key] = brush;
    }

    internal static void TransitionColor(Animatable target, DependencyProperty property, Color color, bool animate)
    {
        if ((Color)target.GetAnimationBaseValue(property) == color) return;
        Color current = (Color)target.GetValue(property);
        target.BeginAnimation(property, null);
        target.SetValue(property, color);
        if (animate && SystemParameters.ClientAreaAnimation && current != color)
        {
            target.BeginAnimation(property, new ColorAnimation(current, color,
                TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            });
        }
    }

}
