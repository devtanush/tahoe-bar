using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace TahoeBar;

internal static class VeilIntegration
{
    private const string CommandWindow = "Veil.ScreenDrawing.Command.v1";
    private const string DrawingMode = "Veil.ScreenDrawing.Mode.v1";
    private const string LegacyWindow = "Veil · Messages";
    private const string CanvasWindow = "Veil · Canvas";
    private const uint HotkeyMessage = 0x0312;
    private const int VeilToggleHotkey = 1;
    private static readonly uint toggleMessage = Native.RegisterWindowMessage("Veil.ScreenDrawing.Toggle.v1");
    internal static readonly uint ChangedMessage = Native.RegisterWindowMessage("Veil.ScreenDrawing.Changed.v1");

    internal static nint LegacyHandle => FindWindow(null, LegacyWindow);

    internal static bool IsDrawing
    {
        get
        {
            nint command = FindWindow(null, CommandWindow);
            if (command != 0 && GetProp(command, DrawingMode) == 2)
                return true;
            return HasVisibleCanvas(command != 0 ? command : LegacyHandle);
        }
    }

    private static bool HasVisibleCanvas(nint command)
    {
        if (command == 0) return false;
        GetWindowThreadProcessId(command, out uint process);
        if (process == 0) return false;
        for (nint canvas = FindWindowEx(0, 0, null, CanvasWindow); canvas != 0;
             canvas = FindWindowEx(0, canvas, null, CanvasWindow))
        {
            GetWindowThreadProcessId(canvas, out uint canvasProcess);
            if (canvasProcess == process && IsWindowVisible(canvas))
                return true;
        }
        return false;
    }

    internal static async Task<string?> ToggleAsync()
    {
        if (TryToggle())
            return null;

        nint legacy = LegacyHandle;
        if (legacy != 0)
        {
            // The existing WPF release uses this command ID for its own registered toggle.
            return PostMessage(legacy, HotkeyMessage, VeilToggleHotkey, 0)
                ? null : "The current Veil session couldn’t receive the drawing command.";
        }

        var executable = Path.Combine(AppContext.BaseDirectory, "Veil.exe");
        if (!File.Exists(executable))
            return "Place the companion Veil.exe beside TahoeBar.exe and try again.";

        try
        {
            using var companion = Process.Start(new ProcessStartInfo(executable, "--tahoe-bar")
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory
            });
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(15))
            {
                if (TryToggle())
                    return null;
                if (companion?.HasExited == true && companion.ExitCode != 0)
                    break;
                await Task.Delay(100);
            }
        }
        catch (Win32Exception)
        {
            return "Windows couldn’t open the companion Veil.exe.";
        }

        return "Veil hasn’t responded. Check whether a Veil window is waiting for your input, then try again.";
    }

    private static bool TryToggle()
    {
        nint window = FindWindow(null, CommandWindow);
        return window != 0 && GetProp(window, DrawingMode) != 0 && toggleMessage != 0 &&
            PostMessage(window, toggleMessage, 0, 0);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? className, string title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string? className, string title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetProp(nint window, string key);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    internal sealed class LegacyObserver : IDisposable
    {
        private readonly WinEventCallback callback;
        private nint watchedWindow;
        private nint hook;

        public LegacyObserver(Action onChanged)
        {
            callback = (_, _, window, objectId, childId, _, _) =>
            {
                if (window != 0 && objectId == 0 && childId == 0)
                    onChanged();
            };
        }

        public void Connect()
        {
            var window = LegacyHandle;
            if (window == watchedWindow)
                return;

            Dispose();
            if (window == 0)
                return;

            GetWindowThreadProcessId(window, out uint process);
            if (process == 0)
                return;

            // Out-of-context events stay on Tahoe's dispatcher and observe only Veil's process.
            const uint objectDestroy = 0x8001, objectHide = 0x8003;
            hook = SetWinEventHook(objectDestroy, objectHide, 0, callback, process, 0, 0);
            watchedWindow = window;
        }

        public void Dispose()
        {
            if (hook != 0)
                UnhookWinEvent(hook);
            hook = 0;
            watchedWindow = 0;
        }

        private delegate void WinEventCallback(nint hook, uint eventId, nint window,
            int objectId, int childId, uint eventThread, uint eventTime);

        [DllImport("user32.dll")]
        private static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module,
            WinEventCallback callback, uint process, uint thread, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(nint hook);
    }
}
