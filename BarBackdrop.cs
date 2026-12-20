namespace TahoeBar;

internal static class BarBackdrop
{
    internal static MenuBackdrop.ContrastStrip? ReadContrast(Native.Rect bounds)
    {
        var colors = MenuBackdrop.ReadBarColors(bounds);
        if (colors is null) return null;

        // The desktop surface is fully transparent. Read its actual composed
        // colors directly; no tint, brightness correction or blur is applied.
        var luminance = new double[colors.Length];
        for (int i = 0; i < colors.Length; i++)
            luminance[i] = MenuBackdrop.Luminance(colors[i]);

        return new MenuBackdrop.ContrastStrip(bounds.Left, bounds.Right - bounds.Left, luminance);
    }
}
