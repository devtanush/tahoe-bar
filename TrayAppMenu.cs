using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;

namespace TahoeBar;

internal sealed record TrayCommand(string Name, int Occurrence, bool Enabled, bool HasSubmenu, bool Checked);

// Notification icons are owned by Explorer and the application supplying each icon.
// Read their real menu through UI Automation and replay only a command the user selects.
internal static class TrayAppMenu
{
    private static readonly PropertyCondition MenuItems = new(AutomationElement.ControlTypeProperty, ControlType.MenuItem);

    internal static IReadOnlyList<TrayCommand> Read(TrayEntry entry, IReadOnlyList<TrayCommand> path)
    {
        var items = Array.Empty<TrayCommand>();
        Open(entry, path, menu =>
        {
            items = Describe(menu).Select(item => item.Command).ToArray();
            return false;
        });
        return items;
    }

    internal static bool Run(TrayEntry entry, IReadOnlyList<TrayCommand> path, TrayCommand command) =>
        Open(entry, path, menu =>
        {
            var item = Find(menu, command);
            return item is not null && item.Current.IsEnabled && TrayCatalog.ActivateMenuItem(item);
        });

    private static bool Open(TrayEntry entry, IReadOnlyList<TrayCommand> path, Func<AutomationElement, bool> action)
    {
        AutomationElement? menu = null;
        bool invoked = false;
        bool activated = false;
        int openMenuDepth = 0;
        try
        {
            activated = TrayCatalog.Activate(entry, contextMenu: true, out Point anchor);
            if (!activated && path.Count > 0)
            {
                TrayCatalog.CloseWindowsOverflow();
                Thread.Sleep(200);
                activated = TrayCatalog.Activate(entry, contextMenu: true, out anchor);
            }
            if (!activated) return false;
            menu = WaitForMenu(anchor);
#if DESKTOP_SMOKE_TEST
            File.AppendAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "tray-activation.txt"),
                $"Menu anchor={anchor}; matched type={menu?.Current.ControlType.ProgrammaticName ?? "none"}\n");
#endif
            if (menu is null) return false;
            openMenuDepth = 1;

            foreach (var command in path)
            {
                var item = Find(menu, command);
                if (item is null || !item.Current.IsEnabled ||
                    !item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand)) return false;
                var bounds = item.Current.BoundingRectangle;
                ((ExpandCollapsePattern)expand).Expand();
                var child = WaitForMenu(new Point(bounds.Right, bounds.Top + bounds.Height / 2), menu);
                if (child is null)
                    child = WaitForMenu(new Point(bounds.Left, bounds.Top + bounds.Height / 2), menu);
                if (child is null) return false;
                menu = child;
                openMenuDepth++;
            }
            invoked = action(menu);
            return invoked;
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException or UnauthorizedAccessException or TimeoutException)
        {
            return false;
        }
        finally
        {
            if (activated && !invoked)
            {
                // Close the discovered native menu before showing the corresponding Tahoe menu.
                for (int i = 0; i < Math.Max(1, openMenuDepth); i++)
                {
                    Native.DismissMenu();
                    Thread.Sleep(35);
                }
            }
            Thread.Sleep(80);
            TrayCatalog.CloseWindowsOverflow();
        }
    }

    private static AutomationElement? WaitForMenu(Point anchor, AutomationElement? exclude = null)
    {
        for (int attempt = 0; attempt < 12; attempt++)
        {
            var menu = FindMenu(anchor, exclude);
            if (menu is not null) return menu;
            Thread.Sleep(65);
        }
        return null;
    }

    private static AutomationElement? FindMenu(Point anchor, AutomationElement? exclude)
    {
        // Most tray menus open immediately above or to either side of the notification icon.
        var points = new[] { new Point(-55, -25), new Point(55, -25), new Point(-25, 25),
            new Point(25, 25), new Point(-100, -70), new Point(100, -70), new Point(-55, 70), new Point(55, 70) };
        foreach (var offset in points)
        {
            try
            {
                var item = AutomationElement.FromPoint(new Point(anchor.X + offset.X, anchor.Y + offset.Y));
                bool foundMenuItem = false;
                for (int depth = 0; item is not null && depth < 9; depth++)
                {
                    var current = item.Current;
                    var bounds = current.BoundingRectangle;
#if DESKTOP_SMOKE_TEST
                    if (depth < 4 && foundMenuItem)
                        File.AppendAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "tray-activation.txt"),
                            $"Candidate type={current.ControlType.ProgrammaticName}, bounds={bounds}, children={Describe(item).Count()}\n");
#endif
                    if (exclude is not null && Automation.Compare(item, exclude)) break;
                    if (current.ControlType == ControlType.Menu && !current.IsOffscreen && Describe(item).Any())
                        return item;
                    foundMenuItem |= current.ControlType == ControlType.MenuItem;
                    if (foundMenuItem && current.ControlType == ControlType.Pane && bounds.Width is > 0 and < 700 && bounds.Height is > 0 and < 850 &&
                        Describe(item).Count() >= 2)
                        return item;
                    if (current.ControlType == ControlType.Window || current.ControlType == ControlType.MenuBar)
                        break;
                    item = TreeWalker.RawViewWalker.GetParent(item);
                }
            }
            catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException) { }
        }
        return null;
    }

    private static AutomationElement? Find(AutomationElement menu, TrayCommand command) =>
        Describe(menu).FirstOrDefault(item => item.Command.Name == command.Name && item.Command.Occurrence == command.Occurrence).Element;

    private static IEnumerable<(TrayCommand Command, AutomationElement Element)> Describe(AutomationElement menu)
    {
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (AutomationElement item in menu.FindAll(TreeScope.Descendants, MenuItems))
        {
            var state = item.Current;
            if (state.IsOffscreen || string.IsNullOrWhiteSpace(state.Name)) continue;
            string name = state.Name.Trim();
            int occurrence = occurrences.GetValueOrDefault(name);
            occurrences[name] = occurrence + 1;
            bool submenu = item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand) &&
                ((ExpandCollapsePattern)expand).Current.ExpandCollapseState != ExpandCollapseState.LeafNode;
            bool check = item.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle) &&
                ((TogglePattern)toggle).Current.ToggleState == ToggleState.On;
            yield return (new TrayCommand(name, occurrence, state.IsEnabled, submenu, check), item);
        }
    }
}
