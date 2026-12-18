#if DESKTOP_SMOKE_TEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TahoeBar;

internal static class AmbientVisualSmoke
{
    public static async Task Run(App app, Dictionary<string, BarWindow> bars)
    {
        var report = new List<string>();
        int failures = 0;
        void Check(bool ok, string text)
        {
            report.Add($"{(ok ? "PASS" : "FAIL")} {text}");
            if (!ok) failures++;
        }

        Window? backdrop = null;
        try
        {
            await Task.Delay(500);
            var monitor = Native.GetMonitors().First(m => m.Bounds.Left == 0 && m.Bounds.Top == 0);
            var bar = bars[monitor.Device];
            var hwnd = new WindowInteropHelper(bar).Handle;
            GetWindowRect(hwnd, out var rect);
            Check(rect.Bottom - rect.Top == BarWindow.PixelHeight(monitor.Dpi), $"native height {rect.Bottom - rect.Top}px at {monitor.Dpi} DPI");
            Check(Native.GetMonitors().First(m => m.Device == monitor.Device).WorkArea.Top >= rect.Bottom,
                "AppBar reserves the new bar height");
            report.Add($"INFO desktop transparency active: {bar.TransparencyActive}");
            SaveScreen(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, "ambient-desktop-bar.png");
            Check(BarWindow.PixelHeight(96) == 26 && BarWindow.PixelHeight(120) == 33 &&
                BarWindow.PixelHeight(144) == 39, "AppBar dimensions at 100%, 125%, and 150%");

            // Present controlled alternate desktop backgrounds beneath the real bar and menu.
            // This does not change the user's wallpaper or display settings.
            backdrop = new Window { Title = "Ambient Graphite visual QA", WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Width = 960, Height = 350 };
            var testBounds = monitor.Bounds;
            testBounds.Bottom = testBounds.Top + Math.Min(520, testBounds.Bottom - testBounds.Top);
            backdrop.Background = Gradient("#1747A1", "#6E68BC", "#BD78AE");
            backdrop.Show();
            var backdropHandle = new WindowInteropHelper(backdrop).Handle;
            Native.Place(backdropHandle, testBounds, false);
            bar.KeepAboveVeil();
            await Task.Delay(450);
            bar.RefreshContrast();

            // A neutral test background makes it possible to compare the material
            // brightness independently of wallpaper colors and gradients.
            backdrop.Background = new SolidColorBrush(Color.FromRgb(160, 160, 160));
            await Task.Delay(150);
            bar.RefreshContrast();
            await OpenTray(bar);
            SaveScreen(testBounds.Left, testBounds.Top, testBounds.Right - testBounds.Left,
                testBounds.Bottom - testBounds.Top, "ambient-neutral-tray.png");
            bar.TrayPopup.IsOpen = false;
            await Task.Delay(180);
            backdrop.Background = Gradient("#1747A1", "#6E68BC", "#BD78AE");
            await Task.Delay(150);
            bar.RefreshContrast();

            bar.RenderQuotas(Quotas.Maths);
            await Task.Delay(80);
            SaveScreen(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, "ambient-blue-bar.png");
            await OpenTray(bar);
            SaveScreen(testBounds.Left, testBounds.Top, testBounds.Right - testBounds.Left,
                testBounds.Bottom - testBounds.Top, "ambient-blue-tray.png");
            Check(bar.TrayPopup.IsOpen && bar.TrayPanel.AppIcons.Items.Count + bar.TrayPanel.SystemIcons.Items.Count > 0,
                "tray displays notification entries");
            Check(UsesInterfaceFont(bar) && UsesInterfaceFont(bar.TrayPanel), "visible bar and tray text uses SF Pro Text");
            foreach (var weight in new[] { FontWeights.Normal, FontWeights.Medium, FontWeights.SemiBold })
            {
                var face = new Typeface(bar.FontFamily, FontStyles.Normal, weight, FontStretches.Normal);
                bool resolved = face.TryGetGlyphTypeface(out var glyph);
                Check(resolved && glyph!.FamilyNames.Values.Contains("SF Pro Text") &&
                    glyph.Weight == weight && glyph.StyleSimulations == StyleSimulations.None,
                    $"SF Pro Text {weight}: {glyph?.FontUri} actual weight {glyph?.Weight}; simulations {glyph?.StyleSimulations}");
            }
            foreach (var (name, formatting, rendering) in new[]
            {
                ("display-cleartype", TextFormattingMode.Display, TextRenderingMode.ClearType),
                ("display-grayscale", TextFormattingMode.Display, TextRenderingMode.Grayscale),
                ("ideal-grayscale", TextFormattingMode.Ideal, TextRenderingMode.Grayscale)
            })
            {
                foreach (var element in new DependencyObject[] { bar, bar.TrayPanel })
                {
                    TextOptions.SetTextFormattingMode(element, formatting);
                    TextOptions.SetTextRenderingMode(element, rendering);
                }
                await Task.Delay(200);
                SaveScreen(testBounds.Left, testBounds.Top, testBounds.Right - testBounds.Left,
                    Math.Min(350, testBounds.Bottom - testBounds.Top), $"typography-{name}.png");
            }
            foreach (var element in new DependencyObject[] { bar, bar.TrayPanel })
            {
                element.ClearValue(TextOptions.TextFormattingModeProperty);
                element.ClearValue(TextOptions.TextRenderingModeProperty);
            }
            bar.TrayPopup.IsOpen = false;

            // Exercise the WPF context menu and inline editor as rendered windows.
            bar.SettingsMenu.PlacementTarget = bar.BarSurface;
            bar.SettingsMenu.Placement = PlacementMode.Bottom;
            bar.SettingsMenu.HorizontalOffset = 20;
            bar.SettingsMenu.IsOpen = true;
            await Task.Delay(180);
            Check(bar.SettingsMenu.IsOpen && bar.SettingsMenu.Items.Count == 3, "settings context menu retains every command");
            Check(bar.SettingsMenu.Items.OfType<MenuItem>().All(item => item.FontFamily.Source == "SF Pro Text") &&
                UsesInterfaceFont(bar.SettingsMenu), "settings menu text uses SF Pro Text");
            SaveScreen(testBounds.Left, testBounds.Top, testBounds.Right - testBounds.Left,
                testBounds.Bottom - testBounds.Top, "ambient-settings.png");
            bar.SettingsMenu.IsOpen = false;

            Invoke(bar.DurationButton);
            await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(bar.DurationInput.IsVisible && bar.DurationInput.SelectedText.Length == 2, "inline duration editor remains usable");
            Check(bar.DurationInput.FontFamily.Source == "SF Pro Text", "duration editor uses SF Pro Text");
            SaveScreen(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, "ambient-editor.png");
            bar.DurationInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(bar.DurationInput), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

            backdrop.Background = Gradient("#E8F2F4", "#F9F6E6", "#C8D6E5");
            bar.KeepAboveVeil();
            await Task.Delay(450);
            bar.RefreshContrast();
            await OpenTray(bar);
            SaveScreen(testBounds.Left, testBounds.Top, testBounds.Right - testBounds.Left,
                testBounds.Bottom - testBounds.Top, "ambient-light-tray.png");
            bar.TrayPopup.IsOpen = false;

            backdrop.Background = Gradient("#101621", "#25223B", "#142D32");
            bar.KeepAboveVeil();
            await Task.Delay(450);
            bar.RefreshContrast();
            await OpenTray(bar);
            SaveScreen(testBounds.Left, testBounds.Top, testBounds.Right - testBounds.Left,
                testBounds.Bottom - testBounds.Top, "ambient-dark-tray.png");
            bar.TrayPopup.IsOpen = false;

            foreach (int dpi in new[] { 96, 120, 144 })
            {
                var image = new RenderTargetBitmap((int)Math.Round(bar.ActualWidth * dpi / 96.0),
                    BarWindow.PixelHeight((uint)dpi), dpi, dpi, PixelFormats.Pbgra32);
                image.Render(bar);
                Save(image, $"ambient-render-{dpi}.png");
            }
            Check(Math.Abs(bar.ActualHeight - BarWindow.LogicalHeight) <= 1 &&
                bar.ClockText.IsVisible && bar.MathsButton.IsVisible,
                $"26-DIP WPF layout retains visible controls (actual {bar.ActualHeight:F2} DIP after physical-pixel rounding)");
            var barSource = (HwndSource)PresentationSource.FromVisual(bar);
            Check(!AmbientMaterial.ApplyBar(bar, barSource, bar.BarSurface, forceOpaque: true) &&
                bar.BarSurface.Background is SolidColorBrush && bar.Opacity == 1,
                "opaque backdrop fallback remains readable");
            await Task.Delay(120);
            SaveScreen(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, "ambient-fallback.png");
        }
        catch (Exception error)
        {
            report.Add(error.ToString());
            failures++;
        }
        finally
        {
            backdrop?.Close();
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "visual-verification.txt"), report);
            app.Shutdown(failures == 0 ? 0 : 1);
        }
    }

    private static LinearGradientBrush Gradient(string first, string middle, string last)
        => new(new GradientStopCollection
        {
            new((Color)ColorConverter.ConvertFromString(first), 0),
            new((Color)ColorConverter.ConvertFromString(middle), .57),
            new((Color)ColorConverter.ConvertFromString(last), 1)
        }, new Point(0, 0), new Point(1, .7));

    private static bool UsesInterfaceFont(DependencyObject element)
    {
        if (element is TextBlock text && text.IsVisible &&
            !text.FontFamily.Source.StartsWith("Segoe Fluent Icons", StringComparison.Ordinal) &&
            text.FontFamily.Source != "SF Pro Text")
            return false;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (!UsesInterfaceFont(VisualTreeHelper.GetChild(element, i))) return false;
        return true;
    }

    private static void Invoke(System.Windows.Controls.Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private static async Task OpenTray(BarWindow bar)
    {
        Invoke(bar.TrayButton);
        for (int attempt = 0; attempt < 100 && !bar.TrayPopup.IsOpen; attempt++)
            await Task.Delay(50);
        if (!bar.TrayPopup.IsOpen)
            throw new InvalidOperationException("The tray did not open.");
        await Task.Delay(250);
    }

    private static void Save(BitmapSource image, string filename)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(AppContext.BaseDirectory, filename));
        encoder.Save(stream);
    }

    internal static void SaveScreen(int x, int y, int width, int height, string filename)
    {
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen);
        nint bitmap = CreateCompatibleBitmap(screen, width, height);
        nint old = SelectObject(memory, bitmap);
        try
        {
            if (!BitBlt(memory, 0, 0, width, height, screen, x, y, 0x40CC0020))
                throw new InvalidOperationException("Desktop capture failed.");
            Save(Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions()), filename);
        }
        finally
        {
            SelectObject(memory, old);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Native.Rect bounds);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint destination, int x, int y, int width, int height,
        nint source, int sx, int sy, uint operation);
}
#endif
