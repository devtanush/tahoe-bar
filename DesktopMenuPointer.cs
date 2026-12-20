using System;
using System.Runtime.InteropServices;

namespace TahoeBar;

// A zero-alpha layered pixel passes mouse input through to the desktop. Handle
// only the right-click gesture in the reserved bar area to preserve its menu.
internal sealed class DesktopMenuPointer : IDisposable
{
    private readonly Func<int, int, bool> hitTest;
    private readonly Action<int, int> openMenu;
    private readonly HookProcedure procedure;
    private nint hook;
    private bool pressed;
    internal bool IsInstalled => hook != 0;

    internal DesktopMenuPointer(Func<int, int, bool> hitTest, Action<int, int> openMenu)
    {
        this.hitTest = hitTest;
        this.openMenu = openMenu;
        procedure = OnMouse;
        hook = SetWindowsHookEx(14, procedure, GetModuleHandle(null), 0);
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code >= 0 && (message == 0x0204 || message == 0x0205))
        {
            // The first member of MSLLHOOKSTRUCT is the physical screen point.
            int x = Marshal.ReadInt32(data), y = Marshal.ReadInt32(data, 4);
            if (message == 0x0204 && hitTest(x, y))
            {
                pressed = true;
                return 1;
            }
            if (message == 0x0205 && pressed)
            {
                pressed = false;
                if (hitTest(x, y)) openMenu(x, y);
                return 1;
            }
        }
        return CallNextHookEx(hook, code, message, data);
    }

    public void Dispose()
    {
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
    }

    private delegate nint HookProcedure(int code, nint message, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SetWindowsHookEx(int type, HookProcedure callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
