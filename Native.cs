using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;

namespace TahoeBar;

internal static class Native
{
    public const uint AppBarNew = 0;
    public const uint AppBarRemove = 1;
    public const uint AppBarQueryPosition = 2;
    public const uint AppBarSetPosition = 3;
    public const uint AppBarWindowPositionChanged = 9;
    public const int PositionChanged = 1;
    public const int FullScreenChanged = 2;
    public const int WindowPositionChanged = 0x0047;
    public const int SettingChanged = 0x001A;
    public const int TimeChanged = 0x001E;
    public const int DisplayChanged = 0x007E;
    public const int DpiChanged = 0x02E0;
    public const int HotKey = 0x0312;
    private const int ExtendedStyle = -20;
    private const int ToolWindow = 0x00000080;
    private const int AppWindow = 0x00040000;
    private const int NoActivate = 0x08000000;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AppBarData
    {
        public uint Size;
        public nint Window;
        public uint Callback, Edge;
        public Rect Bounds;
        public nint Parameter;

        public AppBarData(nint window)
        {
            Size = (uint)Marshal.SizeOf<AppBarData>();
            Window = window;
            Edge = 1; // ABE_TOP
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Bounds, WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    internal record Monitor(string Device, Rect Bounds, Rect WorkArea, uint Dpi);

    internal static bool ShellReady => FindWindow("Shell_TrayWnd", null) != 0;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? title);

    internal static bool Contains(Rect bounds, int x, int y) => x >= bounds.Left && x < bounds.Right &&
        y >= bounds.Top && y < bounds.Bottom;

    internal static bool IsFullscreen(Monitor monitor, nint shellWindow = 0)
    {
        var bounds = monitor.Bounds;
        nint foreground = GetForegroundWindow();
        bool FullscreenWindow(nint window) => IsApplicationWindow(window, includeToolWindows: true) &&
            (CoversDisplay(window, monitor) || (window == shellWindow && IsNearFullscreen(window, monitor)));
        if (FullscreenWindow(foreground)) return true;
        // Chromium and some video players retain their maximized/caption flags
        // while displaying fullscreen content. The shell can also recognize a
        // fullscreen window before its DWM frame reaches the display edges.
        if (IsNearFullscreen(foreground, monitor) && SHQueryUserNotificationState(out int state) == 0 &&
            state is 2 or 3 && ShellFullscreenWindow(monitor) == foreground) return true;
        // A normal foreground application on this display takes precedence over
        // fullscreen windows that may still be visible behind it.
        if (IsApplicationWindow(foreground) && IsOnMonitor(foreground, monitor) && TryGetFrame(foreground, out var foregroundFrame) &&
            WindowAtPoint((foregroundFrame.Left + foregroundFrame.Right) / 2,
                (foregroundFrame.Top + foregroundFrame.Bottom) / 2) == foreground) return false;
        // On other displays or while focus belongs to our utility or a popup,
        // inspect the visible surface without relying on the global AppBar event.
        nint window = WindowAtPoint((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2);
        return FullscreenWindow(window);
    }

    internal static nint ShellFullscreenWindow(Monitor monitor)
    {
        nint foreground = GetForegroundWindow();
        if (!IsNearFullscreen(foreground, monitor)) return 0;
        // An AppBar notification is global. If the fullscreen surface is on a
        // different display, leave the ordinary foreground monitor alone.
        if (!CoversDisplay(foreground, monitor))
        {
            foreach (var other in GetMonitors())
            {
                if (other.Device == monitor.Device) continue;
                var area = other.Bounds;
                nint visible = WindowAtPoint((area.Left + area.Right) / 2, (area.Top + area.Bottom) / 2);
                if (IsApplicationWindow(visible, includeToolWindows: true) && CoversDisplay(visible, other)) return 0;
            }
        }
        return foreground;
    }

    private static bool CoversDisplay(nint window, Monitor monitor)
    {
        int tolerance = Math.Max(2, (int)Math.Ceiling(3 * monitor.Dpi / 96.0));
        return (TryGetFrame(window, out var frame) && CoversMonitor(frame, monitor.Bounds, tolerance)) ||
            (GetWindowRect(window, out var outer) && CoversMonitor(outer, monitor.Bounds, tolerance));
    }

    private static bool IsNearFullscreen(nint window, Monitor monitor)
    {
        if (!IsApplicationWindow(window, includeToolWindows: true) || !IsOnMonitor(window, monitor) ||
            !TryGetFrame(window, out var frame)) return false;
        int edge = Math.Max(4, (int)Math.Ceiling(6 * monitor.Dpi / 96.0));
        int chrome = Math.Max(48, (int)Math.Ceiling(72 * monitor.Dpi / 96.0));
        var bounds = monitor.Bounds;
        return frame.Left <= bounds.Left + edge && frame.Right >= bounds.Right - edge &&
            frame.Top <= bounds.Top + chrome && frame.Bottom >= bounds.Bottom - chrome;
    }

    private static bool CoversMonitor(Rect frame, Rect bounds, int tolerance = 2) => frame.Left <= bounds.Left + tolerance &&
        frame.Top <= bounds.Top + tolerance && frame.Right >= bounds.Right - tolerance && frame.Bottom >= bounds.Bottom - tolerance;

    internal static bool TryGetCaption(Monitor monitor, nint window, out Rect caption, out Color? color)
    {
        caption = default;
        color = null;
        if (!IsApplicationWindow(window) || !TryGetFrame(window, out var frame) ||
            CoversMonitor(frame, monitor.Bounds)) return false;
        var bounds = monitor.Bounds;
        if (!IsOnMonitor(window, monitor)) return false;

        // Standard captions and resizable custom chrome (including browser tabs).
        const int thickFrame = 0x00040000;
        if (!HasCaption(window) && (GetWindowLong(window, -16) & thickFrame) == 0) return false;
        int dpi = (int)monitor.Dpi;
        int inset = Math.Max(2, 4 * dpi / 96);
        int height = Math.Max(12, GetSystemMetricsForDpi(4, (uint)dpi));
        caption = new Rect
        {
            Left = Math.Max(bounds.Left, frame.Left + inset),
            Right = Math.Min(bounds.Right, frame.Right - inset),
            Top = Math.Max(bounds.Top, frame.Top + inset),
            Bottom = Math.Min(bounds.Bottom, frame.Top + height)
        };
        if (caption.Right - caption.Left < 80 || caption.Bottom - caption.Top < 3) return false;

        // Colorref values outside 24 bits are the DWM default/none sentinels.
        if (DwmGetWindowAttribute(window, 35, out uint nativeColor, sizeof(uint)) == 0 && nativeColor <= 0xffffff)
            color = Color.FromRgb((byte)nativeColor, (byte)(nativeColor >> 8), (byte)(nativeColor >> 16));
        return true;
    }

    private static bool HasCaption(nint window) => (GetWindowLong(window, -16) & 0x00C00000) == 0x00C00000;

    internal static bool IsDesktopVisible(Monitor monitor, nint foreground)
    {
        if (IsDesktopWindow(foreground)) return true;
        // On displays other than the foreground application's monitor, use the
        // actual desktop surface instead of treating a missing caption as desktop.
        if (IsApplicationWindow(foreground) && IsOnMonitor(foreground, monitor)) return false;
        var bounds = monitor.Bounds;
        return IsDesktopWindow(WindowAtPoint((bounds.Left + bounds.Right) / 2,
            (bounds.Top + bounds.Bottom) / 2));
    }

    internal static bool IsDesktopWindow(nint window)
    {
        if (window == 0) return false;
        if (window == GetShellWindow()) return true;
        var name = new StringBuilder(128);
        GetClassName(window, name, name.Capacity);
        return name.ToString() is "Progman" or "WorkerW" or "SHELLDLL_DefView";
    }

    private static bool IsOnMonitor(nint window, Monitor monitor) => MonitorFromWindow(window, 0) ==
        MonitorFromPoint(new ScreenPoint
        { X = (monitor.Bounds.Left + monitor.Bounds.Right) / 2, Y = (monitor.Bounds.Top + monitor.Bounds.Bottom) / 2 }, 0);

    private static bool IsApplicationWindow(nint window, bool includeToolWindows = false)
    {
        if (window == 0 || !IsWindowVisible(window) || IsIconic(window) ||
            (!includeToolWindows && (GetWindowLong(window, ExtendedStyle) & ToolWindow) != 0)) return false;
        if (DwmGetWindowAttribute(window, 14, out uint cloaked, sizeof(uint)) == 0 && cloaked != 0) return false;
        var name = new StringBuilder(128);
        GetClassName(window, name, name.Capacity);
        return name.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32768");
    }

    private static bool TryGetFrame(nint window, out Rect frame) =>
        DwmGetWindowAttribute(window, 9, out frame, Marshal.SizeOf<Rect>()) == 0 || GetWindowRect(window, out frame);

    internal static bool TryGetPointer(out int x, out int y)
    {
        bool found = GetCursorPos(out var point);
        x = point.X;
        y = point.Y;
        return found;
    }

    internal static bool RegisterKeyboardReveal(nint window) => RegisterHotKey(window, 1, 0x4003, 0x54); // Ctrl+Alt+T
    internal static void UnregisterKeyboardReveal(nint window) => UnregisterHotKey(window, 1);

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(ScreenPoint point, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out uint value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out Rect value, int size);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);

    public static List<Monitor> GetMonitors()
    {
        var monitors = new List<Monitor>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(handle, ref info))
            {
                const int effectiveDpi = 0;
                var dpi = GetDpiForMonitor(handle, effectiveDpi, out uint x, out _) == 0 ? x : 96;
                monitors.Add(new Monitor(info.Device, info.Bounds, info.WorkArea, dpi));
            }
            return true;
        }, 0);
        return monitors;
    }

    public static void SetUtilityStyle(nint hwnd, bool acceptsFocus = false)
    {
        int style = GetWindowLong(hwnd, ExtendedStyle);
        style = (style | ToolWindow) & ~AppWindow;
        SetWindowLong(hwnd, ExtendedStyle, acceptsFocus ? style & ~NoActivate : style | NoActivate);
    }

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint hwnd);

    public static bool IsPrimaryMouseButtonDown
    {
        get
        {
            const int swappedButtons = 23;
            int key = GetSystemMetrics(swappedButtons) == 0 ? 0x01 : 0x02;
            return (GetAsyncKeyState(key) & 0x8000) != 0;
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

#if DESKTOP_SMOKE_TEST
    internal static bool ClickScreenPoint(int x, int y, bool rightButton)
    {
        int width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        if (width < 2 || height < 2) return false;
        int normalizedX = (int)Math.Round((x - GetSystemMetrics(76)) * 65535.0 / (width - 1));
        int normalizedY = (int)Math.Round((y - GetSystemMetrics(77)) * 65535.0 / (height - 1));
        var inputs = new[]
        {
            new Input { Mouse = new MouseInput { X = normalizedX, Y = normalizedY, Flags = 0xC001 } },
            new Input { Mouse = new MouseInput { Flags = rightButton ? 0x0008u : 0x0002u } },
            new Input { Mouse = new MouseInput { Flags = rightButton ? 0x0010u : 0x0004u } }
        };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public MouseInput Mouse; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
#endif

    internal static nint WindowAtPoint(int x, int y) => GetAncestor(WindowFromPoint(new ScreenPoint { X = x, Y = y }), 2);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(ScreenPoint point);
    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    public static void Place(nint hwnd, Rect rect, bool fullscreen)
    {
        const uint noActivate = 0x0010;
        const uint noOwnerZOrder = 0x0200;
        nint zOrder = fullscreen ? 1 : -1; // HWND_BOTTOM or HWND_TOPMOST
        SetWindowPos(hwnd, zOrder, rect.Left, rect.Top, rect.Right - rect.Left,
            rect.Bottom - rect.Top, noActivate | noOwnerZOrder);
    }

    public static void Raise(nint hwnd)
    {
        const uint noSize = 0x0001, noMove = 0x0002, noActivate = 0x0010, noOwnerZOrder = 0x0200;
        const uint flags = noSize | noMove | noActivate | noOwnerZOrder;
        // Raise within the topmost band without briefly demoting the window.
        SetWindowPos(hwnd, -1, 0, 0, 0, 0, flags);
    }

    [DllImport("shell32.dll")]
    public static extern nuint SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint hwnd, int index, int newLong);

    private delegate bool MonitorCallback(nint monitor, nint dc, nint bounds, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
}
