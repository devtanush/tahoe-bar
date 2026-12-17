using System;
using System.ComponentModel;
using System.Globalization;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace TahoeBar;

public partial class BarWindow : Window
{
    private static readonly uint callback = Native.RegisterWindowMessage("TahoeBar.AppBar.07932755");
    private static readonly uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
    private const int LogicalHeight = 40;
    private readonly App app;
    private HwndSource? source;
    private nint handle;
    private nint priorForeground;
    private bool registered, fullscreen, placing;
    private bool editingDuration;
    private Native.Rect? applied;

    internal BarWindow(App app, Native.Monitor monitor)
    {
        this.app = app;
        InitializeComponent();
        handle = new WindowInteropHelper(this).EnsureHandle();
        source = HwndSource.FromHwnd(handle);
        source.AddHook(WindowMessage);
        Native.SetUtilityStyle(handle);
        Position(monitor);
    }

    internal void Position(Native.Monitor monitor)
    {
        var data = new Native.AppBarData(handle);
        if (!registered && callback != 0)
        {
            data.Callback = callback;
            registered = Native.SHAppBarMessage(Native.AppBarNew, ref data) != 0;
        }

        int height = (int)Math.Round(LogicalHeight * monitor.Dpi / 96.0);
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
            ToggleButton.ToolTip = action;
            AutomationProperties.SetName(ToggleButton, action);
        }
        if (ClockText.Text != time)
            ClockText.Text = time;
        if (DayText.Text != day)
            DayText.Text = day;
        if (DateText.Text != date)
            DateText.Text = date;
    }

    internal void RenderVeil(bool drawing, bool opening)
    {
        VeilButton.IsEnabled = !opening;
        VeilSelection.Visibility = drawing ? Visibility.Visible : Visibility.Collapsed;
        string action = drawing ? "Stop drawing with Veil" : "Start drawing with Veil";
        AutomationProperties.SetName(VeilButton, action);
        VeilButton.ToolTip = opening ? "Opening Veil…" : action;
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
        button.ToolTip = done ? $"{subject} done · Resets at 5:00 AM" : $"Hold for one second to mark {subject} done";
        AutomationProperties.SetName(button, done ? $"{subject} done" : $"{subject} quota, hold to mark done");
    }

    internal void KeepAboveVeil()
    {
        if (!fullscreen)
            Native.Raise(handle);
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
                    fullscreen = lParam != 0;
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
                case Native.TimeChanged:
                    app.RefreshRegionalSettings();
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
        DurationInput.ToolTip = null;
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
            DurationInput.ToolTip = "Enter 1–99 minutes, or a duration from 00:01 to 99:59.";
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
