using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Security;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TahoeBar;

public partial class BarWindow : Window
{
    private static readonly uint callback = Native.RegisterWindowMessage("TahoeBar.AppBar.07932755");
    private static readonly uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
    internal const int LogicalHeight = 26;
    private readonly App app;
    private HwndSource? source;
    private nint handle;
    private nint priorForeground;
    private bool registered, fullscreen, placing;
    private bool editingDuration;
    private bool trayBusy;
    private bool trayClosed;
    private Native.Rect? applied;
    private bool transparencyEnabled;
    private bool trayDismissedByAnchor;
    private int trayDismissedMessageTime;
    private TrayDismissal? trayDismissal;
    private TrayEntry? trayContextEntry;
    private readonly List<TrayCommand> trayContextPath = new();
    private TraySnapshot? traySnapshot;
    internal bool TransparencyActive { get; private set; }

    internal BarWindow(App app, Native.Monitor monitor)
    {
        this.app = app;
        InitializeComponent();
        TrayPopup.CustomPopupPlacementCallback = PlaceTray;
        TrayPanel.EntrySelected += OnTrayEntrySelected;
        TrayPanel.WindowsTrayRequested += OnWindowsTrayRequested;
        TrayPanel.AppMenuBackRequested += OnTrayAppMenuBack;
        TrayPanel.AppCommandSelected += OnTrayAppCommand;
        handle = new WindowInteropHelper(this).EnsureHandle();
        source = HwndSource.FromHwnd(handle);
        source.AddHook(WindowMessage);
        Native.SetUtilityStyle(handle);
        RefreshMaterial();
        Position(monitor);
        Loaded += (_, _) => Dispatcher.BeginInvoke(RefreshContrast, DispatcherPriority.ApplicationIdle);
    }

    private void RefreshMaterial()
    {
        if (source is null)
            return;
        transparencyEnabled = AmbientMaterial.TransparencyEnabled;
        TransparencyActive = AmbientMaterial.ApplyBar(this, source, BarSurface);
        Dispatcher.BeginInvoke(RefreshContrast, DispatcherPriority.ApplicationIdle);
    }

    internal void RefreshContrast()
    {
        if (trayClosed || !IsVisible) return;
        foreach (var items in new[] { LeftItems, RightItems })
        {
            var origin = items.PointToScreen(new Point(0, 0));
            var end = items.PointToScreen(new Point(items.ActualWidth, items.ActualHeight));
            bool light = TransparencyActive && MenuBackdrop.NeedsLightText(new Rect(origin, end));
            AmbientMaterial.ApplyForegroundPalette(items, light);
        }
    }

    internal void Position(Native.Monitor monitor)
    {
        var data = new Native.AppBarData(handle);
        if (!registered && callback != 0)
        {
            data.Callback = callback;
            registered = Native.SHAppBarMessage(Native.AppBarNew, ref data) != 0;
        }

        int height = PixelHeight(monitor.Dpi);
        data.Bounds = monitor.Bounds;
        data.Bounds.Bottom = data.Bounds.Top + height;
        Native.Rect fallback = data.Bounds;
        if (registered)
        {
            Native.SHAppBarMessage(Native.AppBarQueryPosition, ref data);
            data.Bounds.Bottom = data.Bounds.Top + height;
        }

        if (applied is Native.Rect previous && previous.Equals(data.Bounds))
            return;

        placing = true;
        try
        {
            if (registered && Native.SHAppBarMessage(Native.AppBarSetPosition, ref data) == 0)
            {
                Native.SHAppBarMessage(Native.AppBarRemove, ref data);
                registered = false;
                data.Bounds = fallback;
            }
            Native.Place(handle, data.Bounds, fullscreen);
            applied = data.Bounds;
            Dispatcher.BeginInvoke(RefreshContrast, DispatcherPriority.ApplicationIdle);
        }
        finally
        {
            placing = false;
        }
    }

    internal void Render(string remaining, bool running, bool hasTime, string time, string day, string date)
    {
        if (TimerText.Text != remaining)
            TimerText.Text = remaining;
        ToggleButton.IsEnabled = hasTime;
        Visibility playVisibility = running ? Visibility.Collapsed : Visibility.Visible;
        if (PlayGlyph.Visibility != playVisibility)
        {
            PlayGlyph.Visibility = playVisibility;
            PauseGlyph.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            string action = running ? "Pause" : "Start or resume";
            AutomationProperties.SetName(ToggleButton, action);
        }
        if (ClockText.Text != time)
            ClockText.Text = time;
        if (DayText.Text != day)
            DayText.Text = day;
        if (DateText.Text != date)
            DateText.Text = date;
    }

    internal static int PixelHeight(uint dpi) =>
        (int)Math.Round(LogicalHeight * dpi / 96.0, MidpointRounding.AwayFromZero);

    internal void RenderVeil(bool drawing, bool opening)
    {
        VeilButton.IsEnabled = !opening;
        VeilSelection.Visibility = drawing ? Visibility.Visible : Visibility.Collapsed;
        string action = drawing ? "Stop drawing with Veil" : "Start drawing with Veil";
        AutomationProperties.SetName(VeilButton, action);
    }

    internal void RenderQuotas(Quotas completed)
    {
        SetQuotaStatus(MathsButton, (completed & Quotas.Maths) != 0);
        SetQuotaStatus(ScienceButton, (completed & Quotas.Science) != 0);
    }

    private static void SetQuotaStatus(QuotaButton button, bool done)
    {
        if (button.IsDone == done)
            return;

        button.IsDone = done;
        string subject = (string)button.Content;
        AutomationProperties.SetName(button, done ? $"{subject} done" : $"{subject} quota, hold to mark done");
    }

    internal void KeepAboveVeil()
    {
        // Veil's annotation canvas can trigger Explorer's full-screen AppBar notification.
        // It is an annotation layer and should never make the bar yield.
        if (VeilIntegration.IsDrawing)
            fullscreen = false;
        if (!fullscreen)
        {
            Native.Raise(handle);
            RaiseTrayPopup();
        }
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == VeilIntegration.ChangedMessage)
        {
            KeepAboveVeil();
            RenderVeil(VeilIntegration.IsDrawing, opening: !VeilButton.IsEnabled);
        }
        else if (message == taskbarCreated)
        {
            registered = false;
            applied = null;
            app.QueueLayout();
        }
        else if (message == callback)
        {
            switch (wParam.ToInt32())
            {
                case Native.PositionChanged:
                    app.QueueLayout();
                    break;
                case Native.FullScreenChanged:
                    fullscreen = lParam != 0 && !VeilIntegration.IsDrawing;
                    if (applied is Native.Rect bounds)
                        Native.Place(handle, bounds, fullscreen);
                    break;
            }
        }
        else
        {
            switch (message)
            {
                case Native.DisplayChanged:
                case Native.DpiChanged:
                    applied = null;
                    app.QueueLayout();
                    break;
                case Native.SettingChanged:
                    if (AmbientMaterial.TransparencyEnabled != transparencyEnabled)
                        RefreshMaterial();
                    else if (wParam == 0x14 || (wParam == 0 && lParam != 0 &&
                        Marshal.PtrToStringUni(lParam) is "Wallpaper" or "Desktop"))
                        Dispatcher.BeginInvoke(RefreshContrast, DispatcherPriority.Background);
                    app.RefreshRegionalSettings();
                    break;
                case Native.TimeChanged:
                    app.RefreshRegionalSettings();
                    break;
                case 0x031E: // WM_DWMCOMPOSITIONCHANGED
                    RefreshMaterial();
                    break;
                case Native.WindowPositionChanged when registered && !placing:
                    var data = new Native.AppBarData(hwnd);
                    Native.SHAppBarMessage(Native.AppBarWindowPositionChanged, ref data);
                    break;
            }
        }
        return 0;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
            return;

        trayClosed = true;
        TrayPopup.IsOpen = false;
        source?.RemoveHook(WindowMessage);
        if (registered)
        {
            var data = new Native.AppBarData(handle);
            Native.SHAppBarMessage(Native.AppBarRemove, ref data);
            registered = false;
        }
    }

    private void OnToggle(object sender, RoutedEventArgs e) => app.ToggleTimer();
    private void OnRestart(object sender, RoutedEventArgs e) => app.RestartTimer();
    private async void OnVeil(object sender, RoutedEventArgs e) => await app.ToggleVeilAsync(this);
    private void OnMathsDone(object? sender, EventArgs e) => app.CompleteQuota(this, Quotas.Maths);
    private void OnScienceDone(object? sender, EventArgs e) => app.CompleteQuota(this, Quotas.Science);

    private static CustomPopupPlacement[] PlaceTray(Size popup, Size target, Point offset) =>
        new[]
        {
            new CustomPopupPlacement(new Point(target.Width - popup.Width + 7, target.Height + 3),
                PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(0, target.Height + 3), PopupPrimaryAxis.Horizontal)
        };

    private async void OnTrayClick(object sender, RoutedEventArgs e)
    {
        if (trayDismissedByAnchor)
        {
            trayDismissedByAnchor = false;
            return;
        }
        if (TrayPopup.IsOpen)
        {
            TrayPopup.IsOpen = false;
            return;
        }
        if (trayBusy)
            return;

        trayBusy = true;
        TraySelection.Visibility = Visibility.Visible;
        try
        {
            var snapshot = await Task.Run(TrayCatalog.Read);
            if (trayClosed)
                return;
            traySnapshot = snapshot;
            TrayPanel.SetSnapshot(snapshot);
            TrayPanel.PrepareMaterial(TrayButton);
            TrayPopup.IsOpen = true;
        }
        finally
        {
            trayBusy = false;
            if (!TrayPopup.IsOpen)
                TraySelection.Visibility = Visibility.Collapsed;
        }
    }

    private void OnTrayClosed(object sender, EventArgs e)
    {
        trayDismissal?.Dispose();
        trayDismissal = null;
        // WPF releases the popup's mouse capture before delivering the same click to its anchor.
        // Consume that click, but let a subsequent independent press open the popup normally.
        if (!TrayPopup.StaysOpen && (Mouse.LeftButton == MouseButtonState.Pressed || Native.IsPrimaryMouseButtonDown) &&
            new Rect(TrayButton.RenderSize).Contains(Mouse.GetPosition(TrayButton)))
        {
            trayDismissedByAnchor = true;
            trayDismissedMessageTime = Native.GetMessageTime();
        }
        TraySelection.Visibility = Visibility.Collapsed;
    }

    private void OnTrayPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Timestamp != trayDismissedMessageTime)
            trayDismissedByAnchor = false;
    }

    private void OnTrayOpened(object sender, EventArgs e)
    {
        RaiseTrayPopup();
        Rect Bounds(FrameworkElement element) => new(element.PointToScreen(new Point()),
            element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight)));
        trayDismissal?.Dispose();
        trayDismissal = new TrayDismissal(Bounds(TrayButton), Bounds(TrayPanel),
            () => Dispatcher.BeginInvoke(new Action(() => TrayPopup.IsOpen = false), DispatcherPriority.Input));
        TrayPopup.StaysOpen = trayDismissal.Active;
    }

    private void RaiseTrayPopup()
    {
        if (TrayPopup.IsOpen && PresentationSource.FromVisual(TrayPanel) is HwndSource popup)
            Native.Raise(popup.Handle);
    }

    private void OnTrayKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            TrayPopup.IsOpen = false;
        }
    }

    private async void OnTrayEntrySelected(TrayEntry entry, bool contextMenu)
    {
        if (trayBusy) return;
        if (contextMenu && !entry.IsSystem)
        {
            await OpenTrayContextMenu(entry);
            return;
        }
        TrayPopup.IsOpen = false;
        trayBusy = true;
        try
        {
            if (!await Task.Run(() => TrayCatalog.Activate(entry, contextMenu)) && !trayClosed)
            {
                var snapshot = await Task.Run(TrayCatalog.Read);
                if (trayClosed) return;
                traySnapshot = snapshot;
                TrayPanel.SetSnapshot(snapshot);
                TrayPanel.ShowStatus("This app's notification icon is no longer available.");
                TrayPanel.PrepareMaterial(TrayButton);
                TraySelection.Visibility = Visibility.Visible;
                TrayPopup.IsOpen = true;
            }
        }
        finally
        {
            trayBusy = false;
        }
    }

    internal async Task OpenTrayContextMenu(TrayEntry entry)
    {
        trayContextEntry = entry;
        trayContextPath.Clear();
        await ShowTrayAppMenu();
    }

    private async Task ShowTrayAppMenu()
    {
        if (trayContextEntry is not TrayEntry entry || trayBusy) return;
        TrayPopup.IsOpen = false;
        trayBusy = true;
        try
        {
            var path = trayContextPath.ToArray();
            var commands = await Task.Run(() => TrayAppMenu.Read(entry, path));
            if (trayClosed) return;
            string title = path.Length == 0 ? entry.DisplayName : path[^1].Name;
            TrayPanel.ShowAppMenu(title, commands);
            TrayPanel.PrepareMaterial(TrayButton);
            TraySelection.Visibility = Visibility.Visible;
            TrayPopup.IsOpen = true;
        }
        finally { trayBusy = false; }
    }

    private async void OnTrayAppMenuBack()
    {
        if (trayBusy) return;
        if (trayContextPath.Count > 0)
        {
            trayContextPath.RemoveAt(trayContextPath.Count - 1);
            await ShowTrayAppMenu();
            return;
        }
        TrayPopup.IsOpen = false;
        if (traySnapshot is not null) TrayPanel.SetSnapshot(traySnapshot);
        TrayPanel.PrepareMaterial(TrayButton);
        TraySelection.Visibility = Visibility.Visible;
        TrayPopup.IsOpen = true;
    }

    private async void OnTrayAppCommand(TrayCommand command)
    {
        if (trayContextEntry is not TrayEntry entry || trayBusy || !command.Enabled) return;
        if (command.HasSubmenu)
        {
            trayContextPath.Add(command);
            await ShowTrayAppMenu();
            return;
        }
        TrayPopup.IsOpen = false;
        trayBusy = true;
        try
        {
            var path = trayContextPath.ToArray();
            if (!await Task.Run(() => TrayAppMenu.Run(entry, path, command)) && !trayClosed)
            {
                TrayPanel.ShowAppMenu(entry.DisplayName, Array.Empty<TrayCommand>(), "This command is no longer available.");
                TrayPanel.PrepareMaterial(TrayButton);
                TraySelection.Visibility = Visibility.Visible;
                TrayPopup.IsOpen = true;
            }
        }
        finally { trayBusy = false; }
    }

    private async void OnWindowsTrayRequested()
    {
        TrayPopup.IsOpen = false;
        trayBusy = true;
        try
        {
            if (!await Task.Run(TrayCatalog.OpenWindowsOverflow) && !trayClosed)
            {
                TrayPanel.ShowStatus("The Windows overflow is currently unavailable.");
                TrayPanel.PrepareMaterial(TrayButton);
                TraySelection.Visibility = Visibility.Visible;
                TrayPopup.IsOpen = true;
            }
        }
        finally
        {
            trayBusy = false;
        }
    }

    private void OnDuration(object sender, RoutedEventArgs e)
    {
        if (editingDuration)
            return;

        editingDuration = true;
        priorForeground = Native.GetForegroundWindow();
        var duration = app.TimerDuration;
        DurationInput.Text = FormattableString.Invariant($"{(int)duration.TotalMinutes:00}:{duration.Seconds:00}");
        DurationInput.Visibility = Visibility.Visible;
        DurationButton.Visibility = Visibility.Hidden;
        Native.SetUtilityStyle(handle, acceptsFocus: true);
        Activate();
        DurationInput.Focus();
        DurationInput.Select(0, 2);
    }

    private void OnDurationKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape)
        {
            e.Handled = true;
            FinishDurationEdit(save: e.Key == Key.Enter, restoreForeground: true);
        }
    }

    private void OnDurationLostFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        FinishDurationEdit(save: true, restoreForeground: false);

    private void OnDurationTextChanged(object sender, RoutedEventArgs e)
    {
        DurationInput.SetResourceReference(Control.BorderBrushProperty, "EditorEdge");
        AutomationProperties.SetHelpText(DurationInput, "");
    }

    private void FinishDurationEdit(bool save, bool restoreForeground)
    {
        if (!editingDuration)
            return;

        TimeSpan duration = default;
        bool valid = save && TryReadDuration(DurationInput.Text, out duration);
        if (save && !valid && restoreForeground)
        {
            DurationInput.BorderBrush = Brushes.LightSalmon;
            AutomationProperties.SetHelpText(DurationInput, "Enter 1–99 minutes, or a duration from 00:01 to 99:59.");
            return;
        }

        editingDuration = false;
        DurationInput.Visibility = Visibility.Collapsed;
        DurationButton.Visibility = Visibility.Visible;
        Native.SetUtilityStyle(handle);
        if (restoreForeground && priorForeground != 0 && priorForeground != handle &&
            Native.GetForegroundWindow() == handle)
            Native.SetForegroundWindow(priorForeground);

        if (valid && duration != app.TimerDuration)
            app.SetTimerDuration(this, duration);
    }

    private static bool TryReadDuration(string value, out TimeSpan duration)
    {
        var parts = value.Trim().Split(':');
        duration = default;
        if (parts.Length > 2 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) ||
            minutes > 99)
            return false;

        int seconds = 0;
        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out seconds) ||
                                 seconds > 59))
            return false;

        duration = TimeSpan.FromSeconds(minutes * 60 + seconds);
        return duration > TimeSpan.Zero;
    }

    private void OnStartupToggle(object sender, RoutedEventArgs e) => app.UpdateStartup(this, StartupItem.IsChecked);
    private void OnExit(object sender, RoutedEventArgs e) => app.Shutdown();

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        SettingsMenu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var origin = Mouse.GetPosition(BarSurface);
        var point = BarSurface.PointToScreen(origin);
        var corner = BarSurface.PointToScreen(new Point(origin.X + SettingsMenu.DesiredSize.Width,
            origin.Y + SettingsMenu.DesiredSize.Height));
        SettingsMenu.Background = MenuBackdrop.Create(new Rect(point, corner), out bool light) ?? AmbientMaterial.MenuBrush(SettingsMenu);
        AmbientMaterial.ApplyForegroundPalette(SettingsMenu, light);
    }

    private void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        try
        {
            StartupItem.IsChecked = Preferences.StartsWithWindows;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or SecurityException)
        {
            StartupItem.IsEnabled = false;
        }
    }
}
