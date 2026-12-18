using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace TahoeBar;

// While the popup is open, close on an outside press without capturing the mouse.
// The anchor remains an ordinary button and outside clicks continue to their targets.
internal sealed class TrayDismissal : IDisposable
{
    private readonly Rect anchor;
    private readonly Rect popup;
    private readonly Action dismiss;
    private readonly HookProc callback;
    private nint hook;

    internal TrayDismissal(Rect anchor, Rect popup, Action dismiss)
    {
        this.anchor = anchor;
        this.popup = popup;
        this.dismiss = dismiss;
        callback = OnMouse;
        hook = SetWindowsHookEx(14, callback, GetModuleHandle(null), 0);
    }

    internal bool Active => hook != 0;

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code >= 0 && message.ToInt32() is 0x0201 or 0x0204 or 0x0207 or 0x020B)
        {
            var point = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
            if (!anchor.Contains(point) && !popup.Contains(point)) dismiss();
        }
        return CallNextHookEx(hook, code, message, data);
    }

    public void Dispose()
    {
        if (hook == 0) return;
        UnhookWindowsHookEx(hook);
        hook = 0;
    }

    private delegate nint HookProc(int code, nint message, nint data);
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int type, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);
}
