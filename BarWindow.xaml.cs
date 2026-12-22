using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Security;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
    private bool closed;
    private Native.Rect? applied;
    private bool transparencyEnabled;
    private readonly TitleBarMaterial titleMaterial;
    private MenuBackdrop.ContrastStrip? desktopContrast;
    private bool desktopMaterial;
    private DesktopMenuPointer? desktopMenuPointer;
    private readonly DispatcherTimer desktopHoverTimer = new(DispatcherPriority.Input)
    { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly Button[] desktopButtons;
    private Button? desktopHovered;
    private readonly Dictionary<FrameworkElement, bool> contrastStates = new();
    private readonly FrameworkElement[] contrastTargets;
    private Native.Monitor monitor;
    private readonly DispatcherTimer revealTimer = new(DispatcherPriority.Input)
    { Interval = TimeSpan.FromMilliseconds(50) };
    private bool revealed = true, revealInMotion, keyboardReveal, hotkeyRegistered;
    private int revealVersion;
    private long leaveDeadline;
    private nint keyboardPreviousWindow;
    private nint menuPreviousWindow;
    private nint shellFullscreenWindow;
    internal bool KeyboardRevealAvailable => hotkeyRegistered;
#if DESKTOP_SMOKE_TEST
    internal bool DesktopMenuPointerInstalled => desktopMenuPointer?.IsInstalled == true;
    internal void ProbeDesktopHover(int x, int y)
    {
        desktopHoverTimer.Stop();
        UpdateDesktopHover(x, y);
    }
#endif
    public static readonly DependencyProperty MotionEnabledProperty = DependencyProperty.Register(
        nameof(MotionEnabled), typeof(bool), typeof(BarWindow), new PropertyMetadata(true));
    public bool MotionEnabled
    {
        get => (bool)GetValue(MotionEnabledProperty);
        private set => SetValue(MotionEnabledProperty, value);
    }

    public static readonly DependencyProperty DesktopHoveredProperty = DependencyProperty.RegisterAttached(
        "DesktopHovered", typeof(bool), typeof(BarWindow), new PropertyMetadata(false));
    public static bool GetDesktopHovered(DependencyObject element) => (bool)element.GetValue(DesktopHoveredProperty);
    public static void SetDesktopHovered(DependencyObject element, bool value) => element.SetValue(DesktopHoveredProperty, value);

    internal BarWindow(App app, Native.Monitor monitor)
    {
        this.app = app;
        this.monitor = monitor;
        InitializeComponent();
        MotionEnabled = SystemParameters.ClientAreaAnimation;
        contrastTargets = new FrameworkElement[] { LeftItems, RightItems };
        desktopButtons = new Button[] { DurationButton, ToggleButton, RestartButton, VeilButton, PinButton, MathsButton, ScienceButton };
        desktopHoverTimer.Tick += OnDesktopHoverTick;
        foreach (var item in contrastTargets)
        {
            AmbientMaterial.ApplyForegroundPalette(item, light: true);
            contrastStates[item] = true;
        }
        titleMaterial = new TitleBarMaterial(ChromeSurface);
        revealTimer.Tick += OnRevealTick;
        PreviewKeyDown += OnBarKeyDown;
        Deactivated += OnBarDeactivated;
        handle = new WindowInteropHelper(this).EnsureHandle();
        source = HwndSource.FromHwnd(handle);
        source.AddHook(WindowMessage);
        Native.SetUtilityStyle(handle);
        RefreshMaterial();
        // Paint the bar before making synchronous requests to Explorer at logon.
        Position(monitor, reserve: false);
        RenderPin(app.Pinned);
        Loaded += (_, _) => Dispatcher.BeginInvoke(RefreshContrast, DispatcherPriority.ApplicationIdle);
    }

    private void RefreshMaterial()
    {
        if (source is null)
            return;
        transparencyEnabled = AmbientMaterial.TransparencyEnabled;
        AmbientMaterial.ApplyBar(this, source, BarSurface);
        SetDesktopMaterial(false);
        desktopContrast = null;
        Dispatcher.BeginInvoke(RefreshContrast, DispatcherPriority.ApplicationIdle);
    }

    internal void RefreshContrast()
    {
        if (closed || applied is not Native.Rect bounds) return;
        if (!registered) app.QueueLayout();
        RefreshFullscreen();
        if (!revealed || revealInMotion || !IsVisible) return;
        if (!desktopMaterial && !SettingsMenu.IsOpen &&
            Native.WindowAtPoint((bounds.Left + bounds.Right) / 2, (bounds.Top + bounds.Bottom) / 2) != handle)
            Native.Raise(handle);
        if (!editingDuration && !keyboardReveal && !SettingsMenu.IsOpen)
        {
            Color? caption = null;
            nint foreground = Native.GetForegroundWindow();
            bool desktop = !fullscreen && transparencyEnabled && Native.IsDesktopVisible(monitor, foreground);
            if (!desktop && !fullscreen && !SystemParameters.HighContrast &&
                Native.TryGetCaption(monitor, foreground, out var captionBounds, out var explicitColor))
                caption = explicitColor ?? MenuBackdrop.ReadCaptionColor(foreground, captionBounds);
            if (desktop && !desktopMaterial)
            {
                // Start the desktop material behind the existing opaque layer so
                // returning to the desktop can crossfade without a black flash.
                if (titleMaterial.Target is null) titleMaterial.Update(Colors.Black, animate: false);
                BarSurface.Background = Brushes.Transparent;
            }
            SetDesktopMaterial(desktop);
            titleMaterial.Update(desktop ? null : caption ?? Colors.Black);
        }

        if (desktopMaterial && !titleMaterial.CoversBackdrop)
            desktopContrast = BarBackdrop.ReadContrast(bounds) ?? desktopContrast;
        else if (!desktopMaterial && ChromeSurface.Opacity >= .999 &&
            (BarSurface.Background is not SolidColorBrush background || background.Color != Colors.Black))
        {
            BarSurface.Background = (Brush)FindResource("BarBackground");
        }

        UpdatePalette(titleMaterial.Target ?? Colors.Black, animate: true,
            strip: desktopMaterial ? desktopContrast : null);
    }

    private void SetDesktopMaterial(bool desktop)
    {
        if (desktopMaterial == desktop) return;
        desktopMaterial = desktop;
        if (desktop)
        {
            desktopMenuPointer = new DesktopMenuPointer(DesktopMenuHit, (x, y) =>
                Dispatcher.BeginInvoke(() => OpenDesktopMenu(x, y), DispatcherPriority.Input));
            desktopHoverTimer.Start();
            OnDesktopHoverTick(null, EventArgs.Empty);
        }
        else
        {
            desktopMenuPointer?.Dispose();
            desktopMenuPointer = null;
            desktopHoverTimer.Stop();
            SetDesktopHover(null);
        }
    }

    private bool DesktopMenuHit(int x, int y) => desktopMaterial && !closed && !SettingsMenu.IsOpen &&
        applied is Native.Rect bounds && Native.Contains(bounds, x, y) && Native.IsDesktopWindow(Native.WindowAtPoint(x, y));

    private void OpenDesktopMenu(int x, int y)
    {
        if (!desktopMaterial || closed || SettingsMenu.IsOpen) return;
        PrepareSettingsMenu(BarSurface.PointFromScreen(new Point(x, y)));
        SettingsMenu.PlacementTarget = BarSurface;
        SettingsMenu.Placement = PlacementMode.MousePoint;
        SettingsMenu.IsOpen = true;
    }

    private void OnDesktopHoverTick(object? sender, EventArgs e)
    {
        if (Native.TryGetPointer(out int x, out int y)) UpdateDesktopHover(x, y);
        else SetDesktopHover(null);
    }

    private void UpdateDesktopHover(int x, int y)
    {
        Button? hovered = null;
        if (desktopMaterial && IsVisible && !SettingsMenu.IsOpen && applied is Native.Rect bounds &&
            Native.Contains(bounds, x, y))
        {
            var point = BarSurface.PointFromScreen(new Point(x, y));
            foreach (var button in desktopButtons)
            {
                if (!button.IsVisible || !button.IsEnabled) continue;
                var origin = button.TranslatePoint(new Point(0, 0), BarSurface);
                if (new Rect(origin, button.RenderSize).Contains(point))
                {
                    hovered = button;
                    break;
                }
            }
        }
        SetDesktopHover(hovered);
    }

    private void SetDesktopHover(Button? button)
    {
        if (desktopHovered == button) return;
        if (desktopHovered is not null) SetDesktopHovered(desktopHovered, false);
        desktopHovered = button;
        if (button is not null) SetDesktopHovered(button, true);
    }

    private void UpdatePalette(Color color, bool animate, MenuBackdrop.ContrastStrip? strip = null)
    {
        double fallback = MenuBackdrop.Luminance(color);
        foreach (var item in contrastTargets)
        {
            double luminance = fallback;
            if (strip is not null && item.IsVisible && item.ActualWidth > 0)
            {
                var origin = item.PointToScreen(new Point(0, 0));
                var end = item.PointToScreen(new Point(item.ActualWidth, 0));
                luminance = strip.Luminance(origin.X, end.X);
            }
            bool known = contrastStates.TryGetValue(item, out bool previous);
            // Hysteresis prevents rapid switches over moving video near the midpoint.
            bool light = luminance < (known ? previous ? .205 : .18 : .192);
            if (!known || previous != light)
            {
                contrastStates[item] = light;
                AmbientMaterial.ApplyForegroundPalette(item, light, animate: animate && known);
            }
            if (item == LeftItems)
            {
                AmbientMaterial.ApplyQuotaContrast(MathsButton, light, luminance, animate: animate && known);
                AmbientMaterial.ApplyQuotaContrast(ScienceButton, light, luminance, animate: animate && known);
            }
        }
    }

    internal void Position(Native.Monitor monitor, bool reserve = true)
    {
        if (closed) return;
        this.monitor = monitor;
        bool primary = monitor.Bounds.Left == 0 && monitor.Bounds.Top == 0;
        if (primary && !hotkeyRegistered) hotkeyRegistered = Native.RegisterKeyboardReveal(handle);
        else if (!primary && hotkeyRegistered)
        {
            Native.UnregisterKeyboardReveal(handle);
            hotkeyRegistered = false;
        }
        var data = new Native.AppBarData(handle);
        if (reserve && !registered && callback != 0 && Native.ShellReady)
        {
            data.Callback = callback;
            registered = Native.SHAppBarMessage(Native.AppBarNew, ref data) != 0;
            if (registered) applied = null;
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
            Native.Place(handle, data.Bounds, !revealed);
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
        if (VeilIntegration.IsDrawing) RefreshFullscreen();
        if (revealed && IsVisible) Native.Raise(handle);
    }

    internal void RenderPin(bool pinned)
    {
        PinSelection.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed;
        PinGlyph.Visibility = pinned ? Visibility.Collapsed : Visibility.Visible;
        PinnedGlyph.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(PinButton, pinned ? "Allow Tahoe Bar to hide in fullscreen" : "Keep Tahoe Bar visible in fullscreen");
        AutomationProperties.SetItemStatus(PinButton, pinned ? "Pinned" : "Unpinned");
        UpdateReveal();
    }

    private void RefreshFullscreen()
    {
        bool drawing = VeilIntegration.IsDrawing;
        if (drawing) shellFullscreenWindow = 0;
        bool next = !drawing && Native.IsFullscreen(monitor, shellFullscreenWindow);
        if (fullscreen != next)
        {
            fullscreen = next;
            leaveDeadline = 0;
            if (fullscreen)
            {
                SetDesktopMaterial(false);
                titleMaterial.Update(Colors.Black, animate: IsVisible);
                UpdatePalette(Colors.Black, animate: IsVisible);
            }
        }
        UpdateReveal();
    }

    private void OnRevealTick(object? sender, EventArgs e) => UpdateReveal();

    private void UpdateReveal()
    {
        if (closed || applied is not Native.Rect bounds) return;
        if (!fullscreen || app.Pinned)
        {
            revealTimer.Stop();
            leaveDeadline = 0;
            SetRevealed(true);
            return;
        }

        if (!revealTimer.IsEnabled) revealTimer.Start();
        int edge = Math.Max(2, (int)Math.Round(3 * monitor.Dpi / 96.0));
        int margin = Math.Max(4, (int)Math.Round(5 * monitor.Dpi / 96.0));
        int bottom = revealed || (revealInMotion && IsVisible) ? bounds.Bottom + margin : monitor.Bounds.Top + edge;
        bool pointerInside = Native.TryGetPointer(out int x, out int y) &&
            x >= monitor.Bounds.Left && x < monitor.Bounds.Right && y >= monitor.Bounds.Top && y < bottom;
        bool interacting = SettingsMenu.IsOpen || (Native.GetForegroundWindow() == handle &&
            (editingDuration || keyboardReveal || IsKeyboardFocusWithin)) ||
            (IsMouseCaptureWithin && Native.IsPrimaryMouseButtonDown);
        if (pointerInside || interacting)
        {
            leaveDeadline = Environment.TickCount64 + 420;
            SetRevealed(true);
        }
        else if (revealed && Environment.TickCount64 >= leaveDeadline)
            SetRevealed(false);
    }

    private void SetRevealed(bool show)
    {
        if (revealed == show || closed) return;
        revealed = show;
        int version = ++revealVersion;
        revealInMotion = true;
        if (show)
        {
            if (!IsVisible) Show();
            Native.Raise(handle);
        }
        BarSurface.IsHitTestVisible = show;

        double fromY = RevealTransform.Y, fromOpacity = BarSurface.Opacity;
        double toY = show ? 0 : -LogicalHeight, toOpacity = show ? 1 : 0;
        RevealTransform.BeginAnimation(TranslateTransform.YProperty, null);
        BarSurface.BeginAnimation(UIElement.OpacityProperty, null);
        RevealTransform.Y = toY;
        BarSurface.Opacity = toOpacity;

        void Finish()
        {
            if (closed || version != revealVersion) return;
            revealInMotion = false;
            if (!show)
            {
                Hide();
                if (applied is Native.Rect rect) Native.Place(handle, rect, true);
            }
            else Dispatcher.BeginInvoke(RefreshContrast, DispatcherPriority.ApplicationIdle);
        }

        if (!SystemParameters.ClientAreaAnimation || !IsVisible)
        {
            Finish();
            return;
        }

        var slide = new DoubleAnimation(fromY, toY, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new QuadraticEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        slide.Completed += (_, _) => Finish();
        RevealTransform.BeginAnimation(TranslateTransform.YProperty, slide);
        BarSurface.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(fromOpacity, toOpacity,
            TimeSpan.FromMilliseconds(170)) { FillBehavior = FillBehavior.Stop });
    }

    internal bool ContainsPointer(int x, int y) => Native.Contains(monitor.Bounds, x, y);

    internal void RevealForKeyboard()
    {
        if (closed) return;
        if (!keyboardReveal) keyboardPreviousWindow = Native.GetForegroundWindow();
        keyboardReveal = true;
        SetRevealed(true);
        Native.SetUtilityStyle(handle, acceptsFocus: true);
        if (!Activate() && !IsActive)
        {
            ReleaseKeyboard(restore: false);
            leaveDeadline = Environment.TickCount64 + 420;
            return;
        }
        if (!editingDuration) DurationButton.Focus();
    }

    private void OnBarKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !keyboardReveal || editingDuration || SettingsMenu.IsOpen) return;
        e.Handled = true;
        ReleaseKeyboard(restore: true);
    }

    private void OnBarDeactivated(object? sender, EventArgs e)
    {
        if (!SettingsMenu.IsOpen) ReleaseKeyboard(restore: false);
    }

    private void ReleaseKeyboard(bool restore)
    {
        if (!keyboardReveal) return;
        keyboardReveal = false;
        if (!editingDuration) Native.SetUtilityStyle(handle);
        if (restore)
        {
            if (IsKeyboardFocusWithin) Keyboard.ClearFocus();
            RestoreForeground(keyboardPreviousWindow);
        }
    }

    private void RestoreForeground(nint previous)
    {
        if (previous != 0 && previous != handle && Native.SetForegroundWindow(previous)) return;
        if (!fullscreen) return;
        var area = monitor.Bounds;
        nint window = Native.WindowAtPoint((area.Left + area.Right) / 2, (area.Top + area.Bottom) / 2);
        if (window != 0 && window != handle) Native.SetForegroundWindow(window);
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
                    // Associate Explorer's fullscreen notification with the foreground
                    // window on this display. Geometry handles startup and other displays.
                    bool opening = lParam != 0;
                    Dispatcher.BeginInvoke(() =>
                    {
                        shellFullscreenWindow = opening && !VeilIntegration.IsDrawing
                            ? Native.ShellFullscreenWindow(monitor) : 0;
                        RefreshFullscreen();
                    }, DispatcherPriority.Input);
                    break;
            }
        }
        else
        {
            switch (message)
            {
                case Native.HotKey when wParam == 1:
                    app.RevealKeyboardBar();
                    handled = true;
                    break;
                case Native.DisplayChanged:
                case Native.DpiChanged:
                    applied = null;
                    app.QueueLayout();
                    break;
                case Native.SettingChanged:
                    MotionEnabled = SystemParameters.ClientAreaAnimation;
                    string? setting = wParam == 0 && lParam != 0 ? Marshal.PtrToStringUni(lParam) : null;
                    if (AmbientMaterial.TransparencyEnabled != transparencyEnabled || setting == "ImmersiveColorSet")
                        RefreshMaterial();
                    else if (wParam == 0x14 || setting is "Wallpaper" or "Desktop")
                        Dispatcher.BeginInvoke(RefreshContrast, DispatcherPriority.Background);
                    app.RefreshRegionalSettings();
                    break;
                case Native.TimeChanged:
                    app.RefreshRegionalSettings();
                    break;
                case 0x031E: // WM_DWMCOMPOSITIONCHANGED
                case 0x031A: // WM_THEMECHANGED
                case 0x0015: // WM_SYSCOLORCHANGE
                    RefreshMaterial();
                    break;
                case 0x0320: // WM_DWMCOLORIZATIONCOLORCHANGED
                    Dispatcher.BeginInvoke(RefreshContrast, DispatcherPriority.Background);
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

        closed = true;
        SetDesktopMaterial(false);
        desktopHoverTimer.Tick -= OnDesktopHoverTick;
        revealTimer.Stop();
        revealTimer.Tick -= OnRevealTick;
        PreviewKeyDown -= OnBarKeyDown;
        Deactivated -= OnBarDeactivated;
        if (hotkeyRegistered) Native.UnregisterKeyboardReveal(handle);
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
    private void OnPin(object sender, RoutedEventArgs e) => app.TogglePin(this);
    private void OnMathsDone(object? sender, EventArgs e) => app.CompleteQuota(this, Quotas.Maths);
    private void OnScienceDone(object? sender, EventArgs e) => app.CompleteQuota(this, Quotas.Science);

    private void OnDuration(object sender, RoutedEventArgs e)
    {
        if (editingDuration)
            return;

        editingDuration = true;
        priorForeground = SettingsMenu.IsOpen && menuPreviousWindow != 0
            ? menuPreviousWindow : Native.GetForegroundWindow();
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
            DurationInput.SetResourceReference(Control.BorderBrushProperty, "EditorError");
            AutomationProperties.SetHelpText(DurationInput, "Enter 1–99 minutes, or a duration from 00:01 to 99:59.");
            return;
        }

        editingDuration = false;
        DurationInput.Visibility = Visibility.Collapsed;
        DurationButton.Visibility = Visibility.Visible;
        Native.SetUtilityStyle(handle, acceptsFocus: keyboardReveal);
        if (restoreForeground)
        {
            if (keyboardReveal) DurationButton.Focus();
            else if (Native.GetForegroundWindow() == handle)
            {
                if (IsKeyboardFocusWithin) Keyboard.ClearFocus();
                RestoreForeground(priorForeground);
            }
        }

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
        => PrepareSettingsMenu(Mouse.GetPosition(BarSurface));

    private void PrepareSettingsMenu(Point origin)
    {
        menuPreviousWindow = Native.GetForegroundWindow();
        SettingsMenu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var point = BarSurface.PointToScreen(origin);
        var corner = BarSurface.PointToScreen(new Point(origin.X + SettingsMenu.DesiredSize.Width,
            origin.Y + SettingsMenu.DesiredSize.Height));
        Brush? menu = MenuBackdrop.Create(new Rect(point, corner), out bool light);
        if (menu is null)
        {
            Color fallback = AmbientMaterial.OpaqueColor;
            menu = new SolidColorBrush(fallback);
            light = MenuBackdrop.Luminance(fallback) < .192;
        }
        SettingsMenu.Background = menu;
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

    private void OnMenuClosed(object sender, RoutedEventArgs e)
    {
        // A mouse-opened WPF popup can leave focus in its owner. Release that
        // transient focus so the fullscreen grace period can start again.
        Dispatcher.BeginInvoke(() =>
        {
            if (closed || editingDuration || SettingsMenu.IsOpen) return;
            if (keyboardReveal)
            {
                if (!IsActive && !IsKeyboardFocusWithin) ReleaseKeyboard(restore: false);
                return;
            }
            if (IsKeyboardFocusWithin) Keyboard.ClearFocus();
            if (Native.GetForegroundWindow() == handle) RestoreForeground(menuPreviousWindow);
            leaveDeadline = Environment.TickCount64 + 420;
            UpdateReveal();
        }, DispatcherPriority.ApplicationIdle);
    }
}
