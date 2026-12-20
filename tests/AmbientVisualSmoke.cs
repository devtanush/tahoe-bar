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
    public static async Task RunDesktopClear(App app, Dictionary<string, BarWindow> bars)
    {
        var report = new List<string>();
        int failures = 0;
        void Check(bool passed, string message)
        {
            report.Add($"{(passed ? "PASS" : "FAIL")} {message}");
            if (!passed) failures++;
        }
        Native.TryGetPointer(out int oldX, out int oldY);
        var monitor = Native.GetMonitors().First(m => m.Bounds.Left == 0 && m.Bounds.Top == 0);
        var bar = bars[monitor.Device];
        int centerX = (monitor.Bounds.Left + monitor.Bounds.Right) / 2;
        int centerY = (monitor.Bounds.Top + monitor.Bounds.Bottom) / 2;
        bool wasDesktop = Native.IsDesktopWindow(Native.WindowAtPoint(centerX, centerY));
        void ToggleDesktop()
        {
            keybd_event(0x5b, 0, 0, 0); keybd_event(0x44, 0, 0, 0);
            keybd_event(0x44, 0, 2, 0); keybd_event(0x5b, 0, 2, 0);
        }
        try
        {
            await Task.Delay(600);
            if (!wasDesktop) ToggleDesktop();
            await Task.Delay(1500);
            Check(bar.BarSurface.Background is SolidColorBrush { Color.A: 0 } && bar.ChromeSurface.Opacity < .01,
                "desktop background and chrome are fully transparent");
            Check(bar.DesktopMenuPointerInstalled, "desktop context-menu input is registered");
            foreach (Button button in new Button[] { bar.DurationButton, bar.ToggleButton, bar.RestartButton,
                bar.VeilButton, bar.PinButton, bar.MathsButton, bar.ScienceButton })
            {
                var p = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                bar.ProbeDesktopHover((int)p.X, (int)p.Y);
                await Task.Delay(100);
                Check(BarWindow.GetDesktopHovered(button) && Native.WindowAtPoint((int)p.X, (int)p.Y) == new WindowInteropHelper(bar).Handle,
                    $"{button.Name} has a usable hover hit region on the transparent bar");
            }
            bar.ProbeDesktopHover(centerX, centerY);
        }
        finally
        {
            SetCursorPos(oldX, oldY);
            if (!wasDesktop && Native.IsDesktopWindow(Native.WindowAtPoint(centerX, centerY))) ToggleDesktop();
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "desktop-clear-input.txt"), report);
            app.Shutdown(failures == 0 ? 0 : 1);
        }
    }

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
        Window? captionWindow = null;
        Native.TryGetPointer(out int originalX, out int originalY);
        try
        {
            await Task.Delay(500);
            var monitor = Native.GetMonitors().First(m => m.Bounds.Left == 0 && m.Bounds.Top == 0);
            var bar = bars[monitor.Device];
            var hwnd = new WindowInteropHelper(bar).Handle;
            GetWindowRect(hwnd, out var rect);
            Check(rect.Bottom - rect.Top == BarWindow.PixelHeight(monitor.Dpi), $"native height {rect.Bottom - rect.Top}px at {monitor.Dpi} DPI");
            Check(Native.GetMonitors().First(m => m.Device == monitor.Device).WorkArea.Top >= rect.Bottom,
                "AppBar reserves the bar height");
            Check(bar.FindName("TrayButton") is null && bar.FindName("TrayPopup") is null, "custom system tray and dropdown are removed");
            Check(UsesInterfaceFont(bar), "visible text uses SF Pro Text");
            SaveScreen(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, "ambient-desktop-bar.png");
            foreach (var weight in new[] { FontWeights.Normal, FontWeights.Medium, FontWeights.SemiBold })
            {
                var face = new Typeface(bar.FontFamily, FontStyles.Normal, weight, FontStretches.Normal);
                bool resolved = face.TryGetGlyphTypeface(out var glyph);
                Check(resolved && glyph!.FamilyNames.Values.Contains("SF Pro Text") &&
                    glyph.Weight == weight && glyph.StyleSimulations == StyleSimulations.None,
                    $"SF Pro Text {weight} resolved to its actual face");
            }

            backdrop = new Window { Title = "Tahoe Bar visual QA", WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = true, ShowActivated = true,
                WindowStartupLocation = WindowStartupLocation.Manual, Width = 960, Height = 350 };
            var testBounds = monitor.Bounds;
            testBounds.Bottom = testBounds.Top + (testBounds.Bottom - testBounds.Top) * 2 / 3;
            backdrop.Background = new SolidColorBrush(Color.FromRgb(235, 235, 235));
            backdrop.Show();
            var backdropHandle = new WindowInteropHelper(backdrop).Handle;
            Native.Place(backdropHandle, testBounds, false);
            backdrop.Activate();
            Native.ClickScreenPoint(testBounds.Left + (testBounds.Right - testBounds.Left) / 3,
                testBounds.Top + (testBounds.Bottom - testBounds.Top) / 3, false);
            bar.KeepAboveVeil();
            app.CompleteQuota(bar, Quotas.Maths);
            app.CompleteQuota(bar, Quotas.Science);

            static bool Bright(Brush brush) => brush is SolidColorBrush solid && solid.Color.R > 180;
            static bool Green(Brush brush, bool light) => brush is SolidColorBrush solid &&
                solid.Color.G > solid.Color.R && solid.Color.G > solid.Color.B &&
                (light ? solid.Color.G > 160 : solid.Color.G < 130);
            async Task<bool> WaitFor(Func<bool> check)
            {
                for (int i = 0; i < 45 && !check(); i++) await Task.Delay(50);
                return check();
            }
            void CaptureBar(string name) => SaveScreen(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, name);

            Check(await WaitFor(() => Native.GetForegroundWindow() == backdropHandle && bar.IsVisible &&
                bar.BarSurface.Opacity > .99), "normal test surface is active and its bar visible");
            bool BlackFallback() => bar.ChromeSurface.Opacity > .99 &&
                bar.ChromeSurface.Background is SolidColorBrush { Color: var color } && color == Colors.Black &&
                Bright(bar.TimerText.Foreground) && Bright(bar.ClockText.Foreground);
            Check(await WaitFor(() => BlackFallback() && Green(bar.MathsButton.Foreground, true) &&
                Green(bar.ScienceButton.Foreground, true)), "unavailable title color uses black with a legible light palette");
            Check(Bright(bar.PlayGlyph.Fill) && Bright(bar.PinGlyph.Fill) && Bright(bar.PinnedGlyph.Fill)
                && Bright(bar.ToggleButton.Foreground) && Bright(bar.VeilButton.Foreground) && Bright(bar.RestartButton.Foreground),
                "all timer and utility icons use the same light palette on dark surfaces");
            await Task.Delay(100);
            CaptureBar("fallback-black.png");
            backdrop.Background = new SolidColorBrush(Color.FromRgb(50, 83, 124));
            Check(await WaitFor(() =>
            {
                var colors = MenuBackdrop.ReadBarColors(rect);
                if (colors is null) return false;
                var sample = colors[colors.Length / 2];
                return sample.R <= 2 && sample.G <= 2 && sample.B <= 2;
            }), "the rendered fallback stays black over colored content");

            // Exercise a real native caption and change its DWM color while the window is active.
            captionWindow = new Window { Title = "Tahoe Bar caption QA", Width = 720, Height = 280,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 100, Top = 80,
                Background = Brushes.White, ShowInTaskbar = true };
            captionWindow.Show();
            var captionHandle = new WindowInteropHelper(captionWindow).Handle;
            Native.Raise(captionHandle);
            captionWindow.Activate();
            Native.ClickScreenPoint(400, 95, false);
            uint blue = 0x00994B22, pale = 0x00D3E7F5;
            Check(DwmSetWindowAttribute(captionHandle, 35, ref blue, sizeof(uint)) == 0, "DWM caption color applied to QA window");
            bool CaptionMatches(Color expected) => bar.ChromeSurface.Opacity > .99 &&
                bar.ChromeSurface.Background is SolidColorBrush solid &&
                Math.Abs(solid.Color.R - expected.R) <= 3 && Math.Abs(solid.Color.G - expected.G) <= 3 &&
                Math.Abs(solid.Color.B - expected.B) <= 3;
            Check(await WaitFor(() => CaptionMatches(Color.FromRgb(0x22, 0x4B, 0x99)) && Bright(bar.TimerText.Foreground)
                && Bright(bar.ClockText.Foreground)), "bar follows the active window's dark blue caption");
            await Task.Delay(200);
            CaptureBar("caption-dark.png");
            DwmSetWindowAttribute(captionHandle, 35, ref pale, sizeof(uint));
            bool captionAnimation = false;
            bool textAnimation = false;
            for (int i = 0; i < 60 && !(captionAnimation && textAnimation); i++)
            {
                await Task.Delay(12);
                if (bar.ChromeSurface.Background is SolidColorBrush ink && ink.HasAnimatedProperties &&
                    ink.Color.R is > 45 and < 230) captionAnimation = true;
                if (bar.TimerText.Foreground is SolidColorBrush textInk && textInk.HasAnimatedProperties &&
                    textInk.Color.R is > 40 and < 225) textAnimation = true;
            }
            Check(!SystemParameters.ClientAreaAnimation || captionAnimation, "caption color changes are animated");
            Check(!SystemParameters.ClientAreaAnimation || textAnimation, "foreground contrast changes are animated");
            Check(await WaitFor(() => CaptionMatches(Color.FromRgb(0xF5, 0xE7, 0xD3)) && !Bright(bar.TimerText.Foreground)
                && !Bright(bar.ClockText.Foreground)), "caption color and all foreground palettes update together");
            await Task.Delay(200);
            CaptureBar("caption-light.png");
            uint systemDefault = 0xffffffff;
            DwmSetWindowAttribute(captionHandle, 35, ref systemDefault, sizeof(uint));
            Check(await WaitFor(() => Native.TryGetCaption(monitor, captionHandle, out var caption, out var explicitColor) &&
                (explicitColor ?? MenuBackdrop.ReadCaptionColor(captionHandle, caption)) is Color sampled &&
                CaptionMatches(sampled)), "system-default caption is sampled from its visible chrome");
            captionWindow.Close();
            captionWindow = null;
            backdrop.Activate();
            Native.ClickScreenPoint(testBounds.Left + (testBounds.Right - testBounds.Left) / 3,
                testBounds.Top + (testBounds.Bottom - testBounds.Top) / 3, false);
            Check(await WaitFor(BlackFallback), "caption material fades back to solid black when the color disappears");

            // Cover the actual display and exercise the pointer against the native HWND.
            bool BarIsTop() => Native.WindowAtPoint((rect.Left + rect.Right) / 2, rect.Top + 12) == hwnd;
            if (app.Pinned) { Invoke(bar.PinButton); await Task.Delay(100); }
            SetCursorPos(rect.Left + 100, rect.Bottom + 200);
            var nearFull = Native.GetMonitors().First(m => m.Device == monitor.Device).WorkArea;
            Native.Place(backdropHandle, nearFull, false);
            uint appbarMessage = Native.RegisterWindowMessage("TahoeBar.AppBar.07932755");
            SendMessage(hwnd, appbarMessage, Native.FullScreenChanged, 1);
            Check(await WaitFor(() => !bar.IsVisible), "shell-confirmed fullscreen also hides with work-area-sized geometry");
            SendMessage(hwnd, appbarMessage, Native.FullScreenChanged, 0);
            Native.Place(backdropHandle, testBounds, false);
            Check(await WaitFor(() => bar.IsVisible), "shell fullscreen exit restores the normal bar");

            Native.Place(backdropHandle, monitor.Bounds, false);
            int normalStyle = GetWindowLong(backdropHandle, -16);
            SetWindowLong(backdropHandle, -16, normalStyle | 0x01C00000);
            Check(await WaitFor(() => !bar.IsVisible && !BarIsTop()), "unpinned bar collapses in real fullscreen");
            Check((GetWindowLong(backdropHandle, -16) & 0x01C00000) == 0x01C00000,
                "fullscreen detection tolerates retained maximize and caption style flags");
            SetCursorPos(rect.Left + 100, monitor.Bounds.Top + 1);
            if (SystemParameters.ClientAreaAnimation)
            {
                bool sliding = false;
                for (int i = 0; i < 60 && !sliding; i++)
                {
                    await Task.Delay(12);
                    sliding = bar.IsVisible && bar.RevealTransform.Y is < -1 and > -25 &&
                        bar.BarSurface.Opacity is > .01 and < .99;
                }
                Check(sliding, "fullscreen reveal renders intermediate slide and opacity values");
            }
            Check(await WaitFor(() => bar.IsVisible && BarIsTop() && bar.BarSurface.Opacity > .99), "top-edge hover reveals fullscreen bar");
            Check(await WaitFor(BlackFallback), "fullscreen hover reveal uses the black fallback with light controls");
            await Task.Delay(200);
            CaptureBar("fullscreen-hover.png");
            SetCursorPos(rect.Left + 150, rect.Top + 12);
            await Task.Delay(550);
            Check(bar.IsVisible && BarIsTop(), "moving between bar controls keeps the revealed bar visible");
            SetCursorPos(rect.Left + 100, rect.Bottom + 200);
            await Task.Delay(170);
            Check(bar.IsVisible, "pointer leave starts a short grace period");
            Check(await WaitFor(() => !bar.IsVisible), "bar hides after pointer leave grace period");
            Check(Native.GetMonitors().First(m => m.Device == monitor.Device).WorkArea.Top >= rect.Bottom,
                "auto-hide retains the AppBar reservation for normal maximized windows");

            SetCursorPos(rect.Left + 100, monitor.Bounds.Top + 1);
            Check(await WaitFor(() => bar.IsVisible && BarIsTop() && bar.BarSurface.Opacity > .99), "bar reappears for context-menu access");
            Native.ClickScreenPoint((rect.Left + rect.Right) / 2, rect.Top + 12, true);
            Check(await WaitFor(() => bar.SettingsMenu.IsOpen), "right-click opens the menu in fullscreen");
            SetCursorPos(rect.Left + 120, rect.Bottom + 200);
            await Task.Delay(550);
            Check(bar.SettingsMenu.IsOpen && bar.IsVisible, "open settings menu holds the bar visible off-hover");
            bar.SettingsMenu.IsOpen = false;
            Check(await WaitFor(() => !bar.IsVisible), "closing the settings menu allows auto-hide again");

            // Keyboard focus and editing must hold the revealed bar above fullscreen.
            Check(bar.KeyboardRevealAvailable, "Ctrl+Alt+T is registered for keyboard reveal");
            if (bar.KeyboardRevealAvailable)
            {
                keybd_event(0x11, 0, 0, 0);
                keybd_event(0x12, 0, 0, 0);
                keybd_event(0x54, 0, 0, 0);
                keybd_event(0x54, 0, 2, 0);
                keybd_event(0x12, 0, 2, 0);
                keybd_event(0x11, 0, 2, 0);
            }
            else app.RevealKeyboardBar();
            Check(await WaitFor(() => bar.IsVisible && bar.IsKeyboardFocusWithin), "keyboard reveal focuses the bar while fullscreen");
            await Task.Delay(550);
            Check(bar.IsVisible, "keyboard focus keeps fullscreen bar visible off-hover");
            Invoke(bar.DurationButton);
            Check(await WaitFor(() => bar.DurationInput.IsVisible && bar.DurationInput.IsKeyboardFocused), "fullscreen duration editor retains keyboard focus");
            Check(bar.DurationInput.Foreground is SolidColorBrush && bar.DurationInput.CaretBrush is SolidColorBrush &&
                ((SolidColorBrush)bar.DurationInput.Foreground).Color == ((SolidColorBrush)bar.DurationInput.CaretBrush).Color,
                "duration editor text and caret share a theme token");
            bar.DurationInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(bar.DurationInput), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            bar.DurationButton.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(bar.DurationButton), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Check(await WaitFor(() => !bar.IsVisible), "Escape releases keyboard reveal and restores auto-hide");

            SetCursorPos(rect.Left + 100, monitor.Bounds.Top + 1);
            Check(await WaitFor(() => bar.IsVisible && BarIsTop()), "bar reveals again after keyboard dismissal");
            Invoke(bar.PinButton);
            Check(await WaitFor(() => app.Pinned && Preferences.LoadPinned()), "pin preference is saved");
            SetCursorPos(rect.Left + 100, rect.Bottom + 200);
            Native.Raise(backdropHandle);
            Check(await WaitFor(BarIsTop), "pinned bar remains above a fullscreen topmost window off-hover");
            await Task.Delay(550);
            Check(bar.IsVisible && BarIsTop(), "pinned bar remains visible after the hover grace period");
            CaptureBar("fullscreen-pinned.png");
            Invoke(bar.PinButton);
            Check(await WaitFor(() => !app.Pinned && !Preferences.LoadPinned() && !bar.IsVisible),
                "unpinning restores fullscreen hiding and saves the preference");
            SetWindowLong(backdropHandle, -16, normalStyle);
            Native.Place(backdropHandle, testBounds, false);
            Check(await WaitFor(BarIsTop), "bar returns normally when fullscreen ends");

            bar.SettingsMenu.PlacementTarget = bar.BarSurface;
            bar.SettingsMenu.Placement = PlacementMode.Bottom;
            bar.SettingsMenu.HorizontalOffset = 20;
            bar.SettingsMenu.IsOpen = true;
            await Task.Delay(180);
            Check(bar.SettingsMenu.IsOpen && bar.SettingsMenu.Items.Count == 3, "settings context menu retains every command");
            bar.SettingsMenu.IsOpen = false;
            Invoke(bar.DurationButton);
            await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(bar.DurationInput.IsVisible && bar.DurationInput.SelectedText.Length == 2, "inline duration editor remains usable");
            bar.DurationInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(bar.DurationInput), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

            Check(BarWindow.PixelHeight(96) == 26 && BarWindow.PixelHeight(120) == 33 &&
                BarWindow.PixelHeight(144) == 39, "AppBar dimensions scale at 100%, 125%, and 150%");
        }
        catch (Exception error)
        {
            report.Add(error.ToString());
            failures++;
        }
        finally
        {
            captionWindow?.Close();
            backdrop?.Close();
            SetCursorPos(originalX, originalY);
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "visual-verification.txt"), report);
            app.Shutdown(failures == 0 ? 0 : 1);
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref uint value, int size);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nuint extraInfo);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int value);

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
