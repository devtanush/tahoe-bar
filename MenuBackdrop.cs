using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TahoeBar;

// WPF popups use layered windows. Sample a small blurred patch before displaying them
// so their material matches the desktop without capturing their own contents.
internal static class MenuBackdrop
{
    internal static Brush? Create(Rect physicalBounds, out bool lightText)
    {
        lightText = false;
        if (!AmbientMaterial.TransparencyEnabled || physicalBounds.Width < 1 || physicalBounds.Height < 1)
            return null;

        var monitor = Native.GetMonitors().Find(m => physicalBounds.Left < m.Bounds.Right &&
            physicalBounds.Right > m.Bounds.Left && physicalBounds.Top < m.Bounds.Bottom &&
            physicalBounds.Bottom > m.Bounds.Top);
        if (monitor is null)
            return null;

        int width = (int)Math.Min(physicalBounds.Width, monitor.Bounds.Right - monitor.Bounds.Left);
        int height = (int)Math.Min(physicalBounds.Height, monitor.Bounds.Bottom - monitor.Bounds.Top);
        int x = Math.Clamp((int)physicalBounds.Left, monitor.Bounds.Left, monitor.Bounds.Right - width);
        int y = Math.Clamp((int)physicalBounds.Top, monitor.Bounds.Top, monitor.Bounds.Bottom - height);
        int columns = Math.Clamp(width / 8, 2, 80);
        int rows = Math.Clamp(height / 8, 2, 80);
        var pixels = Capture(x, y, width, height, columns, rows);
        if (pixels is null)
            return null;

        var tint = (SolidColorBrush)Application.Current.FindResource("AmbientMenuTint");
        double transmission = 1 - tint.Color.A / 255.0;
        const int blurRadius = 6;
        var blurred = new byte[pixels.Length];
        for (int row = 0; row < rows; row++)
        for (int col = 0; col < columns; col++)
        {
            int blue = 0, green = 0, red = 0, samples = 0;
            for (int sy = Math.Max(0, row - blurRadius); sy <= Math.Min(rows - 1, row + blurRadius); sy++)
            for (int sx = Math.Max(0, col - blurRadius); sx <= Math.Min(columns - 1, col + blurRadius); sx++)
            {
                int i = (sy * columns + sx) * 4;
                blue += pixels[i];
                green += pixels[i + 1];
                red += pixels[i + 2];
                samples++;
            }
            int position = (row * columns + col) * 4;
            // Apply the approved neutral menu tint to the blurred backdrop.
            blurred[position] = (byte)Math.Round(blue * transmission / samples);
            blurred[position + 1] = (byte)Math.Round(green * transmission / samples);
            blurred[position + 2] = (byte)Math.Round(red * transmission / samples);
            blurred[position + 3] = 255;
        }
        lightText = NeedsLightText(blurred);

        var image = BitmapSource.Create(columns, rows, 96, 96, PixelFormats.Bgr32, null, blurred, columns * 4);
        image.Freeze();
        var brush = new ImageBrush(image) { Stretch = Stretch.Fill };
        brush.Freeze();
        return brush;
    }

    internal static Color[]? ReadBarColors(Native.Rect bounds)
    {
        int width = bounds.Right - bounds.Left;
        int height = bounds.Bottom - bounds.Top;
        if (width < 1 || height < 2) return null;
        int count = Math.Clamp(width / 32, 2, 128);
        // The outer pixel rows have the bar's tint but no text or button graphics.
        // Sampling them prevents the foreground itself from influencing contrast.
        var top = Capture(bounds.Left, bounds.Top, width, 1, count, 1);
        var bottom = Capture(bounds.Left, bounds.Bottom - 1, width, 1, count, 1);
        if (top is null || bottom is null) return null;
        var samples = new Color[count];
        for (int i = 0; i < count; i++)
        {
            int p = i * 4;
            samples[i] = Color.FromRgb((byte)((top[p + 2] + bottom[p + 2]) / 2),
                (byte)((top[p + 1] + bottom[p + 1]) / 2), (byte)((top[p] + bottom[p]) / 2));
        }
        return samples;
    }

    internal static Color? ReadCaptionColor(nint window, Native.Rect caption)
    {
        int width = caption.Right - caption.Left;
        int height = caption.Bottom - caption.Top;
        // Keep away from the icon, window title and caption buttons. The median
        // tolerates a few tab labels and other custom chrome details.
        int x = caption.Left + width / 4;
        int sampleWidth = width / 2;
        int y = caption.Top + height / 2;
        if (Native.WindowAtPoint(x, y) != window ||
            Native.WindowAtPoint(x + sampleWidth - 1, y) != window ||
            Native.WindowAtPoint(x + sampleWidth / 2, y) != window) return null;

        const int count = 15;
        var pixels = Capture(x, y, sampleWidth, Math.Max(1, height / 4), count, 1);
        if (pixels is null) return null;
        var red = new byte[count]; var green = new byte[count]; var blue = new byte[count];
        for (int i = 0; i < count; i++)
        {
            red[i] = pixels[i * 4 + 2]; green[i] = pixels[i * 4 + 1]; blue[i] = pixels[i * 4];
        }
        Array.Sort(red); Array.Sort(green); Array.Sort(blue);
        var color = Color.FromRgb(red[count / 2], green[count / 2], blue[count / 2]);
        int similar = 0;
        for (int i = 0; i < count; i++)
            if (Math.Abs(pixels[i * 4 + 2] - color.R) <= 24 &&
                Math.Abs(pixels[i * 4 + 1] - color.G) <= 24 && Math.Abs(pixels[i * 4] - color.B) <= 24)
                similar++;
        return similar >= 9 ? color : null;
    }

    internal sealed record ContrastStrip(int Left, int Width, double[] Samples)
    {
        internal double Luminance(double start, double end)
        {
            int first = Math.Clamp((int)Math.Floor((start - Left) * Samples.Length / Width), 0, Samples.Length - 1);
            int last = Math.Clamp((int)Math.Ceiling((end - Left) * Samples.Length / Width), first + 1, Samples.Length);
            double sum = 0;
            for (int i = first; i < last; i++) sum += Samples[i];
            return sum / (last - first);
        }
    }

    private static bool NeedsLightText(byte[] pixels)
    {
        double luminance = 0;
        for (int i = 0; i < pixels.Length; i += 4)
            luminance += PixelLuminance(pixels, i);
        return luminance / (pixels.Length / 4) < .192;
    }

    private static double PixelLuminance(byte[] pixels, int i) =>
        Luminance(Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]));

    internal static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    private static byte[]? Capture(int x, int y, int width, int height, int columns, int rows)
    {
        nint screen = GetDC(0), memory = 0, bitmap = 0, previous = 0;
        if (screen == 0)
            return null;
        try
        {
            memory = CreateCompatibleDC(screen);
            if (memory == 0)
                return null;
            var header = new BitmapHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapHeader>(),
                Width = columns, Height = -rows, Planes = 1, BitsPerPixel = 32
            };
            bitmap = CreateDIBSection(memory, in header, 0, out var bits, 0, 0);
            if (bitmap == 0)
                return null;
            previous = SelectObject(memory, bitmap);
            if (previous == 0 || previous == -1)
                return null;
            SetStretchBltMode(memory, 4);
            if (!StretchBlt(memory, 0, 0, columns, rows, screen, x, y, width, height, 0x40CC0020))
                return null;
            var pixels = new byte[columns * rows * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return pixels;
        }
        finally
        {
            if (previous != 0 && previous != -1) SelectObject(memory, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitsPerPixel;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, in BitmapHeader header,
        uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(nint destination, int x, int y, int width,
        int height, nint source, int sx, int sy, int sourceWidth, int sourceHeight, uint operation);
}
