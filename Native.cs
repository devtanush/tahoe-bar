using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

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
        // Reinsert the bar at the front of the topmost band without activating it.
        SetWindowPos(hwnd, -2, 0, 0, 0, 0, flags);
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
