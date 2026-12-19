#if DESKTOP_SMOKE_TEST
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TahoeBar;

internal static class DesktopSmoke
{
    public static async Task Run(App app, Dictionary<string, BarWindow> bars, Countdown countdown)
    {
        var results = new List<string>();
        int failed = 0;
        void Check(bool pass, string name)
        {
            results.Add($"{(pass ? "PASS" : "FAIL")} {name}");
            if (!pass)
                failed++;
        }

        try
        {
            await Task.Delay(850);
            var monitors = Native.GetMonitors();
            Check(monitors.Count > 0 && bars.Count == monitors.Count, $"{bars.Count} bar(s) on {monitors.Count} monitor(s)");
            var monitor = monitors.First(m => m.Bounds.Left == 0 && m.Bounds.Top == 0);
            var bar = bars[monitor.Device];
            var handle = new WindowInteropHelper(bar).Handle;
            GetWindowRect(handle, out var rect);
            Check(rect.Left == monitor.Bounds.Left && rect.Right == monitor.Bounds.Right &&
                rect.Top == monitor.Bounds.Top && Math.Abs(rect.Bottom - rect.Top - BarWindow.PixelHeight(monitor.Dpi)) <= 1,
                $"full-width top bar ({rect.Right - rect.Left} × {rect.Bottom - rect.Top} physical px, {monitor.Dpi} DPI)");
            Check(monitor.WorkArea.Top >= rect.Bottom, $"Windows work area begins at y={monitor.WorkArea.Top}");
            int style = GetWindowLong(handle, -20);
            Check((style & 0x08040088) == 0x08000088, "native topmost, no-activate, tool-window styles without an app-window entry");

            var now = DateTimeOffset.Now;
            var format = CultureInfo.CurrentCulture;
            Check(bar.ClockText.Text == App.FormatClock(now, format) && bar.DayText.Text == now.ToString("dddd", format) &&
                  bar.DateText.Text == now.ToString("M", format),
                $"clock matches Windows regional time ({bar.ClockText.Text} | {bar.DayText.Text} | {bar.DateText.Text})");
            var format24 = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            format24.DateTimeFormat.ShortTimePattern = "HH:mm";
            var midnight = new DateTimeOffset(2026, 12, 18, 0, 5, 0, TimeSpan.Zero);
            Check(App.FormatClock(midnight, format24) == "12:05 AM" &&
                App.FormatClock(midnight.AddHours(12), format24) == "12:05 PM" &&
                App.FormatClock(midnight.AddHours(20), format24) == "8:05 PM",
                "clock stays on a 12-hour display with a 24-hour Windows time pattern");

            var window = new Window
            {
                Title = "Tahoe Bar verification",
                Width = 480,
                Height = 240,
                Left = 20,
                Top = 0,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false
            };
            try
            {
                window.Show();
                var otherHandle = new WindowInteropHelper(window).Handle;
                // Intentionally overlap the bar with a non-topmost window.
                SetWindowPos(otherHandle, 0, 0, 0, 480, 240, 0);
                Check(GetAncestor(WindowFromPoint(new ScreenPoint { X = 24, Y = rect.Top + 10 }), 2) == handle,
                    "bar stays over an overlapping foreground window");
                window.WindowState = WindowState.Maximized;
                await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                int hr = DwmGetWindowAttribute(otherHandle, 9, out var visibleBounds, Marshal.SizeOf<Native.Rect>());
                Check(hr == 0 && visibleBounds.Top >= rect.Bottom,
                    $"maximized window starts below the bar (y={visibleBounds.Top})");
            }
            finally
            {
                window.Close();
            }

            countdown.SetDuration(TimeSpan.FromMinutes(25));
            app.RestartTimer();
            SavePreview(bar, "verification.png");
            Invoke(bar.DurationButton);
            await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(bar.DurationInput.IsVisible && bar.DurationInput.IsKeyboardFocused &&
                bar.DurationInput.SelectedText == "25", "clicking the countdown focuses the inline editor and selects the minutes");
            SavePreview(bar, "verification-editing.png");
            bar.DurationInput.Text = "00:00";
            Press(bar.DurationInput, Key.Enter);
            Check(bar.DurationInput.IsVisible, "an invalid duration keeps the inline editor open");
            bar.DurationInput.Text = "12";
            Press(bar.DurationInput, Key.Enter);
            Check(!bar.DurationInput.IsVisible && bar.TimerText.Text == "12:00" &&
                Preferences.LoadDuration() == TimeSpan.FromMinutes(12), "typing minutes saves the duration and stops the timer");
            Check((GetWindowLong(handle, -20) & 0x08000000) != 0, "editing restores the bar's no-activate style when finished");
            Invoke(bar.DurationButton);
            await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            bar.DurationInput.Text = "01:00";
            Press(bar.DurationInput, Key.Escape);
            Check(bar.TimerText.Text == "12:00", "Escape cancels an inline edit");
            Invoke(bar.DurationButton);
            await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            bar.DurationInput.Text = "00:04";
            Press(bar.DurationInput, Key.Enter);

            Invoke(bar.ToggleButton);
            await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(AutomationProperties.GetName(bar.ToggleButton) == "Pause" &&
                await WaitUntil(() => bar.TimerText.Text == "00:03", 1800),
                "Play starts the countdown and changes to Pause");
            Invoke(bar.ToggleButton);
            await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            string paused = bar.TimerText.Text;
            await Task.Delay(1120);
            Check(bar.TimerText.Text == paused && AutomationProperties.GetName(bar.ToggleButton) == "Start or resume",
                "the same button pauses and returns to Play");
            Invoke(bar.ToggleButton);
            Check(await WaitUntil(() => bar.TimerText.Text == "00:02", 1800),
                "Play resumes from the paused value");
            Invoke(bar.RestartButton);
            await Task.Delay(1200);
            Check(bar.TimerText.Text == "00:04" && !countdown.IsRunning,
                "Restart restores the configured duration and leaves it paused");
            Invoke(bar.ToggleButton);
            await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            bool stopped = await WaitUntil(() => !bar.ToggleButton.IsEnabled, 6000);
            Check(stopped && bar.TimerText.Text == "00:00" && !countdown.IsRunning,
                $"timer stops at zero (display {bar.TimerText.Text}, running {countdown.IsRunning})");

            var today = App.QuotaDateFor(DateTimeOffset.Now);
            var localMidnight = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.FromMinutes(330));
            var calendarDate = new DateOnly(2026, 12, 18);
            Check(App.QuotaDateFor(localMidnight.AddHours(1)) == calendarDate.AddDays(-1) &&
                App.QuotaDateFor(localMidnight.AddMinutes(299)) == calendarDate.AddDays(-1) &&
                App.QuotaDateFor(localMidnight.AddHours(5)) == calendarDate,
                "quota day changes at 5:00 AM, with 1:00 AM still attributed to the previous day");
            Check(!bar.MathsButton.IsDone && !bar.ScienceButton.IsDone, "both subjects start muted for a fresh day");
            await PressQuota(bar.MathsButton, handle, 0);
            Check(!bar.MathsButton.IsDone && Preferences.LoadQuotas(today) == Quotas.None,
                "a quick tap leaves the quota and the saved record unchanged");
            await PressQuota(bar.MathsButton, handle, 1450);
            Check(bar.MathsButton.IsDone && !bar.ScienceButton.IsDone && Preferences.LoadQuotas(today) == Quotas.Maths,
                "holding Maths marks only Maths done and saves today’s record");
            SavePreview(bar, "verification-quotas.png");
            await PressQuota(bar.ScienceButton, handle, 1450);
            Check(bar.MathsButton.IsDone && bar.ScienceButton.IsDone &&
                Preferences.LoadQuotas(today) == (Quotas.Maths | Quotas.Science),
                "holding Science adds it without replacing the Maths completion");
            Check(Preferences.LoadQuotas(today.AddDays(1)) == Quotas.None,
                "the next date begins fresh without removing the current day’s record");

            await VerifyTray(app, bar, Check);

            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "Veil.exe")))
            {
                var legacy = VeilIntegration.LegacyHandle;
                var existing = FindWindow(null, "Veil.ScreenDrawing.Command.v1");
                if (VeilIntegration.IsDrawing)
                    throw new InvalidOperationException("Leave drawing mode before running the Veil toggle test.");

                Invoke(bar.VeilButton);
                Check(await WaitUntil(() => bar.VeilSelection.IsVisible, 15000),
                    existing != 0 || legacy != 0
                        ? "the bar enters drawing mode in the open Veil session"
                        : "the bar launches Veil and enters drawing mode");
                var companion = legacy != 0 ? VeilIntegration.LegacyHandle :
                    FindWindow(null, "Veil.ScreenDrawing.Command.v1");
                Check(companion != 0 && VeilIntegration.IsDrawing, "Veil acknowledges drawing mode");
                var pen = bar.VeilButton.PointToScreen(new Point(14, 13));
                var penPoint = new ScreenPoint { X = (int)pen.X, Y = (int)pen.Y };
                bool clickable = await WaitUntil(() => GetAncestor(WindowFromPoint(penPoint), 2) == handle, 1600);
                var hitTitle = new StringBuilder(128);
                GetWindowText(GetAncestor(WindowFromPoint(penPoint), 2), hitTitle, hitTitle.Capacity);
                Check(clickable, $"the bar stays clickable above Veil’s drawing canvas (hit {hitTitle})");
                SavePreview(bar, "verification-veil.png");
                Invoke(bar.VeilButton);
                Check(await WaitUntil(() => !bar.VeilSelection.IsVisible && !VeilIntegration.IsDrawing, 2500),
                    "clicking the pen again leaves drawing mode");
                Invoke(bar.VeilButton);
                Check(await WaitUntil(() => bar.VeilSelection.IsVisible, 2500) && companion != 0 &&
                    (legacy != 0 ? VeilIntegration.LegacyHandle :
                        FindWindow(null, "Veil.ScreenDrawing.Command.v1")) == companion,
                    "clicking the pen again reuses the same Veil session");
                Invoke(bar.VeilButton);
                await WaitUntil(() => !bar.VeilSelection.IsVisible, 2500);
            }

            foreach (var entry in bars.Values)
                entry.Close();
            await Task.Delay(300);
            Check(Native.GetMonitors().First(m => m.Device == monitor.Device).WorkArea.Top < rect.Bottom,
                "closing releases the reserved work area");
        }
        catch (Exception error)
        {
            results.Add(error.ToString());
            failed++;
        }
        finally
        {
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "verification.txt"), results);
            app.Shutdown(failed == 0 ? 0 : 1);
        }
    }

    private static void Invoke(System.Windows.Controls.Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    public static async Task RunVeilOnly(App app, Dictionary<string, BarWindow> bars)
    {
        var results = new List<string>();
        int failed = 0;
        void Check(bool pass, string message)
        {
            results.Add($"{(pass ? "PASS" : "FAIL")} {message}");
            if (!pass) failed++;
        }
        Window? backdrop = null;
        try
        {
            var bar = bars.Values.First();
            var handle = new WindowInteropHelper(bar).Handle;
            var monitor = Native.GetMonitors().First();
            backdrop = new Window { Title = "Veil visual verification", WindowStyle = WindowStyle.None,
                ShowInTaskbar = false, ShowActivated = false, Background = new SolidColorBrush(Color.FromRgb(160, 160, 160)) };
            backdrop.Show();
            Native.Place(new WindowInteropHelper(backdrop).Handle, monitor.Bounds, false);
            bar.KeepAboveVeil();
            await Task.Delay(400);
            Invoke(bar.VeilButton);
            Check(await WaitUntil(() => VeilIntegration.IsDrawing && FindWindow(null, "Veil · Tools") is var w && w != 0 && IsWindowVisible(w), 15000),
                "Tahoe launches the integrated Veil toolbar");

            bool BarClickable() => Native.WindowAtPoint(monitor.Bounds.Left + 40, monitor.Bounds.Top + 12) == handle;
            nint toolbar = FindWindow(null, "Veil · Tools");
            nint canvas = FindWindow(null, "Veil · Canvas");
            GetWindowRect(canvas, out var canvasBounds);
            Check(canvas != 0 && canvasBounds.Top >= monitor.Bounds.Top + BarWindow.PixelHeight(monitor.Dpi), "Veil drawing canvas excludes Tahoe's reserved region");
            Check(BarClickable(), "Tahoe remains visible and clickable in drawing mode");
            GetWindowRect(toolbar, out var bounds);
            await Task.Delay(300);
            AmbientVisualSmoke.SaveScreen(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, "veil-toolbar.png");

            AutomationElement Tool(string label) => AutomationElement.FromHandle(toolbar).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, label));
            async Task<bool> Choose(string label)
            {
                var button = Tool(label);
                if (button is null) return false;
                var rect = button.Current.BoundingRectangle;
                int x = (int)(rect.Left + rect.Width / 2), y = (int)(rect.Top + rect.Height / 2);
                if (Native.WindowAtPoint(x, y) != toolbar || !Native.ClickScreenPoint(x, y, false)) return false;
                return await WaitUntil(() => Tool(label)?.Current.ItemStatus == "Selected", 1500);
            }

            for (int i = 0; i < 4; i++)
            {
                Check(await Choose("Cursor") && (GetWindowLong(canvas, -20) & 0x20) != 0 && BarClickable(),
                    $"cursor switch {i + 1} makes the canvas click-through without hiding Tahoe");
                Check(await Choose("Pen · Click again for color and width") && (GetWindowLong(canvas, -20) & 0x20) == 0,
                    $"pen switch {i + 1} restores drawing input");
            }
            var penBounds = Tool("Pen · Click again for color and width").Current.BoundingRectangle;
            SetCursorPos((int)(penBounds.Left + penBounds.Width / 2), (int)(penBounds.Top + penBounds.Height / 2));
            await Task.Delay(120);
            nint lastCursor = 0;
            bool stable = true;
            for (int i = 0; i < 12; i++)
            {
                var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
                if (GetCursorInfo(ref info))
                {
                    if (lastCursor != 0 && lastCursor != info.Cursor) stable = false;
                    lastCursor = info.Cursor;
                }
                await Task.Delay(25);
            }
            Check(stable && lastCursor != 0, "toolbar hover cursor stays stable across repeated samples");

            for (int n = 0; n < 3; n++)
            {
                Invoke(bar.VeilButton);
                Check(await WaitUntil(() => !VeilIntegration.IsDrawing, 3000) && BarClickable(), $"Tahoe toggle {n + 1} exits drawing mode");
                var pill = FindWindow(null, "Veil · Handle");
                GetWindowRect(pill, out var pillBounds);
                Native.ClickScreenPoint((pillBounds.Left + pillBounds.Right) / 2, (pillBounds.Top + pillBounds.Bottom) / 2, false);
                Check(await WaitUntil(() => VeilIntegration.IsDrawing, 3000) && BarClickable(), $"desktop Veil handle {n + 1} opens drawing without hiding Tahoe");
                await Task.Delay(250);
                GetWindowRect(toolbar, out bounds);
                AmbientVisualSmoke.SaveScreen(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, $"veil-toolbar-reopen-{n + 1}.png");
            }
            Invoke(bar.VeilButton);
            Check(await WaitUntil(() => !VeilIntegration.IsDrawing, 3000), "Veil returns to its inactive handle");
        }
        catch (Exception exception) { results.Add(exception.ToString()); failed++; }
        finally
        {
            backdrop?.Close();
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "verification-veil-polish.txt"), results);
            app.Shutdown(failed == 0 ? 0 : 1);
        }
    }

    public static async Task RunTrayOnly(App app, Dictionary<string, BarWindow> bars)
    {
        var results = new List<string>();
        int failed = 0;
        void Check(bool pass, string message)
        {
            results.Add($"{(pass ? "PASS" : "FAIL")} {message}");
            if (!pass)
                failed++;
        }
        try
        {
            await Task.Delay(500);
            var bar = bars.Values.First();
            await VerifyTray(app, bar, Check);
            await VerifyTrayContextMenu(bar, Check);
        }
        catch (Exception error)
        {
            results.Add(error.ToString());
            failed++;
        }
        finally
        {
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "verification-tray.txt"), results);
            app.Shutdown(failed == 0 ? 0 : 1);
        }
    }

    private static async Task VerifyTray(App app, BarWindow bar, Action<bool, string> check)
    {
        bar.KeepAboveVeil();
        await Task.Run(TrayCatalog.CloseWindowsOverflow);
        await Task.Delay(200);
        bool nativeFlyoutOpened = false;
        await ClickScreen(bar.TrayButton);
        check(await WaitUntil(() =>
        {
            var native = FindWindow("TopLevelWindowForOverflowXamlIsland", null!);
            nativeFlyoutOpened |= native != 0 && IsWindowVisible(native);
            return bar.TrayPopup.IsOpen;
        }, 7000), "the system tray button opens the dropdown");
        check(!nativeFlyoutOpened, "the Windows overflow stays closed while the custom dropdown loads");
        await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var apps = bar.TrayPanel.AppIcons.Items.Cast<TrayEntry>().ToArray();
        var controls = bar.TrayPanel.SystemIcons.Items.Cast<TrayEntry>().ToArray();
        check(apps.Length + controls.Length > 0,
            $"dropdown contains Windows tray entries ({apps.Length} apps, {controls.Length} controls)");
        check(apps.Concat(controls).All(item => !string.IsNullOrEmpty(item.Name)), "tray entries have their accessible names");
        check(apps.Count(item => item.HasIcon) > 0 || apps.Length == 0, "notification icons have images");
        if (bar.TrayPopup.IsOpen)
        {
            SavePreview(bar.TrayPanel, "verification-tray.png");
            var source = (HwndSource)PresentationSource.FromVisual(bar.TrayPanel);
            var point = bar.TrayPanel.PointToScreen(new Point(30, 25));
            var target = new ScreenPoint { X = (int)point.X, Y = (int)point.Y };
            bool clickable = await WaitUntil(() => GetAncestor(WindowFromPoint(target), 2) == source.Handle, 1000);
            var hit = GetAncestor(WindowFromPoint(target), 2);
            var title = new StringBuilder(128);
            GetWindowText(hit, title, title.Capacity);
            check(clickable, $"the dropdown's native window is visible and clickable (hit {title}, point {target.X},{target.Y})");
            await ClickScreen(bar.TrayButton);
            await Task.Delay(700);
            check(!bar.TrayPopup.IsOpen, "a second physical click dismisses the dropdown without reopening it");
            await ClickScreen(bar.TrayButton);
            check(await WaitUntil(() => bar.TrayPopup.IsOpen, 4000), "a third physical click opens the dropdown again");
        }
        bar.TrayPopup.IsOpen = false;
    }

    private static async Task VerifyTrayContextMenu(BarWindow bar, Action<bool, string> check)
    {
        await ClickScreen(bar.TrayButton);
        if (!await WaitUntil(() => bar.TrayPopup.IsOpen, 4000))
        {
            check(false, "tray opens for app context menu test");
            return;
        }
        var entry = bar.TrayPanel.AppIcons.Items.Cast<TrayEntry>().FirstOrDefault(e => e.DisplayName == "ChatGPT");
        if (entry is null) return;
        await bar.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var tile = bar.TrayPanel.AppIcons.ItemContainerGenerator.ContainerFromItem(entry) as FrameworkElement;
        if (tile is null) { check(false, "ChatGPT tray tile is realized"); return; }
        await bar.OpenTrayContextMenu(entry);
        bool menu = await WaitUntil(() => bar.TrayPopup.IsOpen && bar.TrayPanel.AppMenuView.IsVisible, 10000);
        var commands = bar.TrayPanel.AppCommands.Items.Cast<TrayCommand>().ToArray();
        check(menu && commands.Length > 0, $"right-clicking ChatGPT opens its actual controls inside Tahoe ({string.Join(", ", commands.Select(c => c.Name))})");
        var native = FindWindow("TopLevelWindowForOverflowXamlIsland", null!);
        check(native == 0 || !IsWindowVisible(native), "Windows overflow is closed when the Tahoe app menu appears");
        await Task.Delay(250);
        var monitor = Native.GetMonitors().First();
        AmbientVisualSmoke.SaveScreen(monitor.Bounds.Left, monitor.Bounds.Top,
            monitor.Bounds.Right-monitor.Bounds.Left, 500, "verification-context-menu.png");
        bar.TrayPopup.IsOpen = false;
        var more = commands.FirstOrDefault(c => c.HasSubmenu && c.Name == "More");
        if (more is not null)
            check((await Task.Run(() => TrayAppMenu.Read(entry, new[] { more }))).Count > 0,
                "Tahoe reads real commands from the app submenu");
        await Task.Delay(200);
        var activeChat = commands.FirstOrDefault(c => c.Enabled && c.Name.StartsWith("Build native Windows menu bar", StringComparison.Ordinal));
        if (activeChat is not null)
            check(await Task.Run(() => TrayAppMenu.Run(entry, Array.Empty<TrayCommand>(), activeChat)),
                "a Tahoe menu command activates the corresponding live app command");
    }

    private static async Task ClickScreen(FrameworkElement element, bool right = false)
    {
        var point = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        if (!Native.ClickScreenPoint((int)point.X, (int)point.Y, right))
            throw new InvalidOperationException("Windows did not accept the test input.");
        await Task.Delay(160);
    }

    private static async Task<bool> WaitUntil(Func<bool> predicate, int timeout)
    {
        long start = Environment.TickCount64;
        while (!predicate() && Environment.TickCount64 - start < timeout)
            await Task.Delay(45);
        return predicate();
    }

    private static void Press(UIElement element, Key key) =>
        element.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element), 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        });

    private static async Task PressQuota(QuotaButton button, nint bar, int holdMs)
    {
        var point = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
        var target = new ScreenPoint { X = (int)point.X, Y = (int)point.Y };
        if (GetAncestor(WindowFromPoint(target), 2) != bar)
            throw new InvalidOperationException("The quota button is covered by another window.");

        GetCursorPos(out var original);
        SetCursorPos(target.X, target.Y);
        try
        {
            SendMouse(0x0002);
            if (!await WaitUntil(() => button.IsPressed, 500))
                throw new InvalidOperationException("The quota button did not receive the press.");
            await Task.Delay(holdMs);
        }
        finally
        {
            SendMouse(0x0004);
            await WaitUntil(() => !button.IsPressed, 500);
            if (GetCursorPos(out var current) && current.X == target.X && current.Y == target.Y)
                SetCursorPos(original.X, original.Y);
        }
        await button.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void SendMouse(uint flags)
    {
        var input = new Input { Mouse = new MouseInput { Flags = flags } };
        if (SendInput(1, ref input, Marshal.SizeOf<Input>()) != 1)
            throw new InvalidOperationException("Windows did not accept the test mouse input.");
    }

    private static void SavePreview(FrameworkElement bar, string name)
    {
        var dpi = VisualTreeHelper.GetDpi(bar);
        var bitmap = new RenderTargetBitmap((int)Math.Round(bar.ActualWidth * dpi.DpiScaleX),
            (int)Math.Round(bar.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY,
            PixelFormats.Pbgra32);
        bitmap.Render(bar);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(AppContext.BaseDirectory, name));
        encoder.Save(file);
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out Native.Rect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? className, string title);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder title, int capacity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out ScreenPoint point);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo { public int Size, Flags; public nint Cursor; public ScreenPoint Position; }
    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CursorInfo info);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, ref Input input, int size);
    [DllImport("user32.dll", EntryPoint = "keybd_event")]
    private static extern void KeybdEvent(byte key, byte scan, uint flags, nuint extra);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(ScreenPoint point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Native.Rect data, int size);
}
#endif
