using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TahoeBar;

internal static class TrayIconCapture
{
    public static BitmapSource? Read(Rect bounds)
    {
        if (bounds.IsEmpty || bounds.Width < 12 || bounds.Height < 12)
            return null;
        int x = (int)Math.Round(bounds.Left + bounds.Width / 2);
        int y = (int)Math.Round(bounds.Top + bounds.Height / 2);
        nint window = GetAncestor(WindowFromPoint(new PixelPoint { X = x, Y = y }), 2);
        var name = new StringBuilder(100);
        GetClassName(window, name, name.Capacity);
        if (name.ToString() is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow"))
            return null;

        uint dpi = GetDpiForWindow(window);
        int size = Math.Min((int)Math.Round(20 * Math.Max(dpi, 96) / 96.0),
            (int)Math.Floor(Math.Min(bounds.Width, bounds.Height)));
        return Capture(x - size / 2, y - size / 2, size);
    }

    private static BitmapSource? Capture(int x, int y, int size)
    {
        nint screen = GetDC(0);
        if (screen == 0)
            return null;
        nint memory = CreateCompatibleDC(screen);
        nint bitmap = CreateCompatibleBitmap(screen, size, size);
        nint old = 0;
        try
        {
            if (memory == 0 || bitmap == 0)
                return null;
            old = SelectObject(memory, bitmap);
            if (old == 0 || old == -1 || !BitBlt(memory, 0, 0, size, size, screen, x, y, 0x00CC0020))
                return null;

            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            var format = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[size * size * 4];
            format.CopyPixels(pixels, size * 4, 0);
            RemoveDarkBackground(pixels);
            var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
            image.Freeze();
            return image;
        }
        finally
        {
            if (old != 0 && old != -1)
                SelectObject(memory, old);
            if (bitmap != 0)
                DeleteObject(bitmap);
            if (memory != 0)
                DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    private static void RemoveDarkBackground(byte[] pixels)
    {
        int blue = pixels[0], green = pixels[1], red = pixels[2];
        // Keep the light-theme background so dark notification icons remain legible.
        if (Math.Max(red, Math.Max(green, blue)) > 110)
            return;

        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (Math.Abs(pixels[i] - blue) <= 7 &&
                Math.Abs(pixels[i + 1] - green) <= 7 &&
                Math.Abs(pixels[i + 2] - red) <= 7)
                pixels[i + 3] = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelPoint { public int X, Y; }

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(PixelPoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(nint destination, int x, int y, int width, int height,
        nint source, int sourceX, int sourceY, uint operation);
}
