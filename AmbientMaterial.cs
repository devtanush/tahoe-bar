using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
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

    internal static bool ApplyBar(Window window, HwndSource source, Border surface, bool forceOpaque = false)
    {
        bool transparent = !forceOpaque && TransparencyEnabled;
        source.CompositionTarget.BackgroundColor = Colors.Transparent;
        window.Background = Brushes.Transparent;
        surface.Background = (Brush)window.FindResource(transparent ? "AmbientBarTint" : "BarBackground");
        return transparent;
    }

    internal static Brush MenuBrush(FrameworkElement element)
        => (Brush)element.FindResource("MenuBackground");

    internal static void ApplyForegroundPalette(FrameworkElement element, bool light)
    {
        void Set(string key, string color) => element.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        Set("PrimaryText", light ? "#F5F5F5" : "#181818");
        Set("SecondaryText", light ? "#E5E5E5" : "#292929");
        Set("QuietText", light ? "#C8C8C8" : "#434343");
        Set("CompletedText", light ? "#A0E2BA" : "#14602E");
        Set("CompletionDot", light ? "#8BE3A9" : "#22783C");
        Set("PendingDot", light ? "#99FFFFFF" : "#66000000");
        Set("HoverSurface", light ? "#20FFFFFF" : "#12000000");
        Set("SelectedSurface", light ? "#30FFFFFF" : "#1A000000");
        Set("PressedSurface", light ? "#35FFFFFF" : "#22000000");
        Set("IconWell", light ? "#16FFFFFF" : "#0E000000");
        Set("HoverInk", light ? "#FFFFFF" : "#000000");
        Set("MenuEdge", light ? "#30FFFFFF" : "#30000000");
        Set("FocusEdge", light ? "#90FFFFFF" : "#70000000");
    }

}
