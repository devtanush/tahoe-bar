using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Condition = System.Windows.Automation.Condition;

namespace TahoeBar;

internal sealed record TrayEntry(string Name, string DisplayName, string Id, string ClassName,
    int Occurrence, bool Hidden, bool IsSystem, string Glyph, ImageSource? Icon)
{
    public bool HasIcon => Icon is not null;
    public bool HasSystemSymbol => SystemIconKey is not null;
    public string? SystemIconKey => !IsSystem ? null : DisplayName switch
    {
        "Network" => "WifiSymbol",
        "Volume" => "VolumeSymbol",
        "Pen" => "PenSymbol",
        "Keyboard" => "KeyboardSymbol",
        "Battery" => Name.Contains("charging", StringComparison.OrdinalIgnoreCase) &&
            !Name.Contains("not charging", StringComparison.OrdinalIgnoreCase) ? "ChargingSymbol" : "BatterySymbol",
        "Bluetooth" => "BluetoothSymbol",
        "Microphone" => "MicrophoneSymbol",
        "Alerts" => "BellSymbol",
        "Brightness" => "SunSymbol",
        "Display" => "DisplaySymbol",
        _ => null
    };
}

internal sealed record TraySnapshot(IReadOnlyList<TrayEntry> Entries, bool HasOverflow);

internal static class TrayCatalog
{
    private static readonly Condition ModernIcons = new OrCondition(
        new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon"),
        new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon"));
    private static readonly Condition LegacyIcons =
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
    private static TrayEntry[]? lastHiddenEntries;

    public static TraySnapshot Read()
    {
        var entries = new List<TrayEntry>();
        try
        {
            var visible = TaskbarIcons();
            var overflow = visible.FirstOrDefault(IsOverflow);
            AddEntries(entries, visible, hidden: false);

            if (overflow is not null)
            {
                var window = OverflowWindow();
                if (window != 0)
                {
                    var hidden = ReadLiveHidden(window);
                    entries.AddRange(hidden);
                }
                else
                {
                    var hiddenWindow = FindOverflowWindow();
                    if (hiddenWindow != 0)
                    {
                        var actual = FindIcons(AutomationElement.FromHandle(hiddenWindow));
                        if (actual.Count > 0)
                            RememberHidden(actual, captureIcons: false);
                    }
                    var cached = Volatile.Read(ref lastHiddenEntries);
                    if (cached is null)
                        AddSavedIcons(entries);
                    else
                        entries.AddRange(cached);
                }
            }
            return new TraySnapshot(entries, overflow is not null);
        }
        catch (Exception error) when (IsShellError(error))
        {
            return new TraySnapshot(entries, false);
        }
    }

    public static bool Activate(TrayEntry entry, bool contextMenu) => Activate(entry, contextMenu, out _);

    internal static bool Activate(TrayEntry entry, bool contextMenu, out Point anchor)
    {
        anchor = new Point();
        AutomationElement? openedOverflow = null;
        bool activated = false;
        try
        {
            var visible = TaskbarIcons();
            var items = visible;
            nint targetWindow = FindWindow("Shell_TrayWnd", null);
            if (entry.Hidden && FindTarget(visible, entry) is null)
            {
                var window = OverflowWindow();
                if (window == 0)
                {
                    var overflow = visible.FirstOrDefault(IsOverflow);
                    if (overflow is null || !Invoke(overflow))
                        return false;
                    openedOverflow = overflow;
                    window = WaitForOverflow();
                }
                if (window == 0)
                    return false;
                targetWindow = window;
                // The overflow window can become visible before its XAML automation children exist.
                for (int attempt = 0; attempt < 16; attempt++)
                {
                    items = FindIcons(AutomationElement.FromHandle(window));
                    if (FindTarget(items, entry) is not null)
                        break;
                    Thread.Sleep(75);
                }
                if (items.Count > 0)
                    RememberHidden(items, captureIcons: true);
            }

            var target = FindTarget(items, entry);
#if DESKTOP_SMOKE_TEST
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "tray-activation.txt"),
                $"{entry.Name} / {entry.Id}, context={contextMenu}: target={target?.Current.Name ?? "none"}; visible={string.Join(" | ", visible.Select(e => e.Current.Name))}; items={string.Join(" | ", items.Select(e => $"{e.Current.Name} ({e.Current.AutomationId})"))}\n");
#endif
            if (target is null)
                return false;

            var bounds = target.Current.BoundingRectangle;
            anchor = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);

            activated = contextMenu ? PointerClick(target, rightButton: true, targetWindow) : Invoke(target);
            return activated;
        }
        catch (Exception error) when (IsShellError(error))
        {
            return false;
        }
        finally
        {
            if (!activated && openedOverflow is not null && OverflowWindow() != 0)
            {
                try { Invoke(openedOverflow); }
                catch (Exception error) when (IsShellError(error)) { }
            }
        }
    }

    private static TrayEntry[] ReadLiveHidden(nint window) =>
        RememberHidden(FindIcons(AutomationElement.FromHandle(window)), captureIcons: true);

    private static TrayEntry[] RememberHidden(IEnumerable<AutomationElement> elements, bool captureIcons)
    {
        var saved = new List<TrayEntry>();
        AddSavedIcons(saved);
        var actual = new List<TrayEntry>();
        AddEntries(actual, elements, hidden: true, captureIcons);
        var prior = Volatile.Read(ref lastHiddenEntries) ?? Array.Empty<TrayEntry>();
        var result = actual.Select(entry =>
        {
            var matching = saved.Concat(prior).FirstOrDefault(candidate =>
            {
                string first = Normalize(candidate.Name), second = Normalize(entry.Name);
                return first.Length > 0 && second.Length > 0 &&
                    (first.Contains(second) || second.Contains(first)) && candidate.HasIcon;
            });
            return matching is null ? entry : entry with { Icon = matching.Icon };
        }).ToArray();
        if (result.Length > 0)
            Volatile.Write(ref lastHiddenEntries, result);
        return result;
    }

    private static AutomationElement? FindTarget(List<AutomationElement> items, TrayEntry entry)
    {
        var exact = items.Where(e => Matches(e, entry)).Skip(entry.Occurrence).FirstOrDefault();
        if (exact is not null || entry.Id != "SavedTrayIcon")
            return exact;

        string name = Normalize(entry.Name);
        var candidates = items.Where(e => Normalize(e.Current.Name) == name).ToArray();
        if (candidates.Length == 1)
            return candidates[0];

        // Saved tooltip text can be shorter or longer than the live notification tooltip.
        candidates = items.Where(e =>
        {
            string current = Normalize(e.Current.Name);
            return current.Length > 0 && (current.Contains(name) || name.Contains(current));
        }).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    public static bool OpenWindowsOverflow()
    {
        try
        {
            if (OverflowWindow() != 0)
                return true;
            var overflow = TaskbarIcons().FirstOrDefault(IsOverflow);
            return overflow is not null && Invoke(overflow);
        }
        catch (Exception error) when (IsShellError(error))
        {
            return false;
        }
    }

    internal static void CloseWindowsOverflow()
    {
        try
        {
            if (OverflowWindow() == 0) return;
            var overflow = TaskbarIcons().FirstOrDefault(IsOverflow);
            if (overflow is null || !Invoke(overflow)) return;
            // Explorer hides its overflow asynchronously after processing the invoke.
            for (int attempt = 0; attempt < 20 && OverflowWindow() != 0; attempt++)
                Thread.Sleep(35);
        }
        catch (Exception error) when (IsShellError(error)) { }
    }

    internal static bool ActivateMenuItem(AutomationElement item) => Invoke(item);

    private static List<AutomationElement> TaskbarIcons()
    {
        nint taskbar = FindWindow("Shell_TrayWnd", null);
        if (taskbar == 0)
            return new List<AutomationElement>();

        // Recent Windows builds expose the XAML automation tree from the child input site.
        nint bridge = FindWindowEx(taskbar, 0, "Windows.UI.Composition.DesktopWindowContentBridge", null);
        nint site = bridge == 0 ? 0 : FindWindowEx(bridge, 0, "Windows.UI.Input.InputSite.WindowClass", null);
        if (site != 0)
        {
            var modern = FindIcons(AutomationElement.FromHandle(site), allowLegacy: false);
            if (modern.Count > 0)
                return modern;
        }
        var icons = FindIcons(AutomationElement.FromHandle(taskbar), allowLegacy: false);
        if (icons.Count > 0)
            return icons;

        nint classic = FindWindowEx(taskbar, 0, "TrayNotifyWnd", null);
        return classic == 0 ? icons : FindIcons(AutomationElement.FromHandle(classic));
    }

    private static List<AutomationElement> FindIcons(AutomationElement root, bool allowLegacy = true)
    {
        var icons = root.FindAll(TreeScope.Descendants, ModernIcons).Cast<AutomationElement>().ToList();
        return icons.Count > 0 || !allowLegacy ? icons :
            root.FindAll(TreeScope.Descendants, LegacyIcons).Cast<AutomationElement>().ToList();
    }

    private static void AddSavedIcons(List<TrayEntry> entries)
    {
        using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        if (root is null)
            return;

        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var current = Process.GetCurrentProcess();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == current.SessionId)
                        running.Add(process.ProcessName);
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            }
        }

        var images = new HashSet<string>();
        foreach (var keyName in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(keyName);
            if (key?.GetValue("ExecutablePath") is not string executable ||
                key.GetValue("IconSnapshot") is not byte[] png || png.Length == 0)
                continue;

            var processName = Path.GetFileNameWithoutExtension(executable);
            if (!running.Contains(processName) || processName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                continue;

            string label = (key.GetValue("InitialTooltip") as string)?.Trim() ?? "";
            if (label.Length == 0)
                label = processName.Equals("SecurityHealthSystray", StringComparison.OrdinalIgnoreCase)
                    ? "Windows Security" : processName;
            if (entries.Any(entry => !entry.IsSystem && Normalize(entry.Name).Contains(Normalize(label))) ||
                !images.Add(Convert.ToBase64String(png)))
                continue;

            try
            {
                using var stream = new MemoryStream(png);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                entries.Add(new TrayEntry(label, TileLabel(label), "SavedTrayIcon", "", 0, true, false,
                    label[..1].ToUpperInvariant(), image));
            }
            catch (Exception error) when (error is NotSupportedException or IOException or ArgumentException) { }
        }
    }

    private static string Normalize(string name) =>
        new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static void AddEntries(List<TrayEntry> entries, IEnumerable<AutomationElement> elements, bool hidden, bool captureIcons = true)
    {
        foreach (var element in elements)
        {
            try
            {
                var properties = element.Current;
                string name = properties.Name.Trim();
                if (name.Length == 0 || IsOverflow(element) || IsClockOrDesktop(element))
                    continue;

                string id = properties.AutomationId;
                bool system = id == "SystemTrayIcon";
                int occurrence = entries.Count(e => e.Hidden == hidden && e.Name == name &&
                    e.Id == id && e.ClassName == properties.ClassName);
                string label = name.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                string glyph = system ? ReadGlyph(element) : "";
                if (system)
                    label = SystemLabel(label);
                if (glyph.Length == 0)
                    glyph = system ? SystemGlyph(label) : label[..1].ToUpperInvariant();
                entries.Add(new TrayEntry(name, TileLabel(label), id, properties.ClassName, occurrence, hidden, system,
                    glyph, captureIcons ? TrayIconCapture.Read(properties.BoundingRectangle) : null));
            }
            catch (Exception error) when (IsShellError(error)) { }
        }
    }

    private static bool IsOverflow(AutomationElement element)
    {
        var p = element.Current;
        if (p.Name.Contains("hidden icons", StringComparison.OrdinalIgnoreCase))
            return true;

        // The shell exposes the chevron as a private-use icon glyph on modern taskbars.
        return p.AutomationId == "SystemTrayIcon" &&
            ReadGlyph(element) is "\uE971" or "\uE972" or "\uE70D" or "\uE70E";
    }

    private static bool IsClockOrDesktop(AutomationElement element)
    {
        var p = element.Current;
        if (p.ClassName == "SystemTray.ShowDesktopButton" ||
            p.Name.Equals("Show Desktop", StringComparison.OrdinalIgnoreCase) ||
            p.Name.StartsWith("Clock", StringComparison.OrdinalIgnoreCase))
            return true;

        return element.FindFirst(TreeScope.Children, new OrCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, "TimeInnerTextBlock"),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "DateInnerTextBlock"))) is not null;
    }

    private static string ReadGlyph(AutomationElement element)
    {
        foreach (AutomationElement child in element.FindAll(TreeScope.Children, Condition.TrueCondition))
        {
            string name = child.Current.Name;
            if (name.Length > 0 && name.All(ch => ch is >= '\uE000' and <= '\uF8FF'))
                return name;
        }
        return "";
    }

    private static string SystemGlyph(string label)
    {
        label = label.ToLowerInvariant();
        if (label.Contains("volume") || label.Contains("sound")) return "\uE767";
        if (label.Contains("network") || label.Contains("wi-fi") || label.Contains("internet")) return "\uE701";
        if (label.Contains("battery") || label.Contains("power")) return "\uE850";
        if (label.Contains("bluetooth")) return "\uE702";
        if (label.Contains("keyboard") || label.Contains("input") || label.Contains("language")) return "\uE765";
        if (label.Contains("notification")) return "\uEA8F";
        if (label.Contains("microphone")) return "\uE720";
        if (label.Contains("pen")) return "\uE70F";
        return "\uE713";
    }

    private static string SystemLabel(string label)
    {
        string lower = label.ToLowerInvariant();
        if (lower.Contains("volume") || lower.Contains("sound")) return "Volume";
        if (lower.Contains("network") || lower.Contains("wi-fi") || lower.Contains("internet")) return "Network";
        if (lower.Contains("battery") || lower.Contains("power")) return "Battery";
        if (lower.Contains("bluetooth")) return "Bluetooth";
        if (lower.Contains("keyboard") || lower.Contains("input") || lower.Contains("language")) return "Keyboard";
        if (lower.Contains("notification")) return "Notifications";
        if (lower.Contains("microphone")) return "Microphone";
        if (lower.Contains("brightness")) return "Brightness";
        if (lower.Contains("display") || lower.Contains("monitor")) return "Display";
        if (lower.Contains("pen")) return "Pen";
        return label;
    }

    private static string TileLabel(string label)
    {
        if (label.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase)) return "NVIDIA";
        if (label.StartsWith("Gaomon", StringComparison.OrdinalIgnoreCase)) return "Gaomon";
        if (label.Equals("Flow Launcher", StringComparison.OrdinalIgnoreCase)) return "Flow";
        if (label.StartsWith("Windows Security", StringComparison.OrdinalIgnoreCase)) return "Security";
        if (label.Equals("Notifications", StringComparison.OrdinalIgnoreCase)) return "Alerts";
        return label;
    }

    private static bool Matches(AutomationElement element, TrayEntry entry)
    {
        var p = element.Current;
        return p.Name.Trim() == entry.Name && p.AutomationId == entry.Id && p.ClassName == entry.ClassName;
    }

    private static nint OverflowWindow()
    {
        nint window = FindOverflowWindow();
        return window != 0 && IsWindowVisible(window) ? window : 0;
    }

    private static nint FindOverflowWindow()
    {
        nint window = FindWindow("TopLevelWindowForOverflowXamlIsland", null);
        return window != 0 ? window : FindWindow("NotifyIconOverflowWindow", null);
    }

    private static nint WaitForOverflow()
    {
        for (int i = 0; i < 22; i++)
        {
            nint window = OverflowWindow();
            if (window != 0)
            {
                // Give the shell a moment to finish laying out the notification icons.
                Thread.Sleep(180);
                return window;
            }
            Thread.Sleep(35);
        }
        return 0;
    }

    private static bool Invoke(AutomationElement element)
    {
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
        {
            ((InvokePattern)invoke).Invoke();
            return true;
        }
        return PointerClick(element, rightButton: false);
    }

    private static bool PointerClick(AutomationElement element, bool rightButton, nint expectedWindow = 0)
    {
        var bounds = element.Current.BoundingRectangle;
        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1)
            return false;
        var point = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        if (expectedWindow != 0 && Native.WindowAtPoint((int)point.X, (int)point.Y) == expectedWindow)
        {
            bool sent = Native.ClickScreenPoint((int)point.X, (int)point.Y, rightButton);
#if DESKTOP_SMOKE_TEST
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "tray-activation.txt"),
                $"Native tray point {point}, right={rightButton}, sent={sent}\n");
#endif
            return sent;
        }
        if (element.TryGetClickablePoint(out var clickablePoint)) point = clickablePoint;

        // Only click a point that still belongs to the selected shell element.
        var hit = AutomationElement.FromPoint(point);
#if DESKTOP_SMOKE_TEST
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "tray-activation.txt"),
            $"Clickable point {point}; bounds={element.Current.BoundingRectangle}; hit={hit?.Current.Name} ({hit?.Current.AutomationId}); native={Native.WindowAtPoint((int)point.X, (int)point.Y)} expected={expectedWindow}\n");
#endif
        for (int depth = 0; hit is not null && depth < 8; depth++)
        {
            if (Automation.Compare(hit, element))
            {
                bool sent = Native.ClickScreenPoint((int)point.X, (int)point.Y, rightButton);
#if DESKTOP_SMOKE_TEST
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "tray-activation.txt"),
                    $"Pointer {point.X},{point.Y}, right={rightButton}, sent={sent}\n");
#endif
                return sent;
            }
            hit = TreeWalker.RawViewWalker.GetParent(hit);
        }
        // Modern Explorer exposes notification icons through a XAML bridge. UIA's point
        // lookup sometimes returns only that bridge even though the native window is correct.
        if (expectedWindow != 0 && Native.WindowAtPoint((int)point.X, (int)point.Y) == expectedWindow &&
            element.Current.BoundingRectangle.Contains(point))
            return Native.ClickScreenPoint((int)point.X, (int)point.Y, rightButton);
        return false;
    }

    private static bool IsShellError(Exception error) =>
        error is ElementNotAvailableException or InvalidOperationException or COMException
            or UnauthorizedAccessException or ArgumentException or TimeoutException;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? className, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string? className, string? title);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

}
