using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace TahoeBar;

public partial class App : Application
{
    private readonly Dictionary<string, BarWindow> bars = new();
    private readonly Countdown countdown = new(Preferences.LoadDuration());
    private readonly DispatcherTimer tick = new(DispatcherPriority.Background);
    private readonly DispatcherTimer appearance = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(200)
    };
    private readonly DispatcherTimer layout = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(120)
    };
    private readonly CultureInfo culture = CultureInfo.CurrentCulture;
    private Mutex? instance;
    private DateTimeOffset clockInstant;
    private bool localeChanged = true;
    private string time = "", day = "", date = "";
    private bool openingVeil;
    private DateOnly? quotaDate;
    private Quotas completedQuotas;
    private VeilIntegration.LegacyObserver? legacyVeil;
    private DispatcherOperation? legacyVeilRefresh;
    internal bool Pinned { get; private set; } = Preferences.LoadPinned();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(false, @"Local\TahoeBar-07932755-D823-43A1-8EF9-DC344F6C6030", out bool first);
        if (!first)
        {
            Shutdown();
            return;
        }

        var font = (FontFamily)FindResource("InterfaceFont");
        if (!new[] { FontWeights.Normal, FontWeights.Medium, FontWeights.SemiBold }.All(weight =>
            new Typeface(font, FontStyles.Normal, weight, FontStretches.Normal).TryGetGlyphTypeface(out var face) &&
            face.FamilyNames.Values.Contains(font.Source) && face.Weight == weight &&
            face.StyleSimulations == StyleSimulations.None))
        {
            MessageBox.Show("Tahoe Bar requires SF Pro Text Regular, Medium and Semibold. Install the separately licensed font files in Windows Settings > Personalization > Fonts, then restart Tahoe Bar.",
                "Tahoe Bar", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(1);
            return;
        }

        tick.Tick += (_, _) => Refresh();
        appearance.Tick += (_, _) =>
        {
            foreach (var bar in bars.Values) bar.RefreshContrast();
        };
        legacyVeil = new VeilIntegration.LegacyObserver(QueueLegacyVeilRefresh);
        layout.Tick += (_, _) =>
        {
            layout.Stop();
            SyncMonitors();
        };
        SyncMonitors();
        Refresh();
        tick.Start();
        appearance.Start();
#if !DESKTOP_SMOKE_TEST
        // Register the quicker logon path after the first frame, without delaying launch.
        _ = Task.Run(() =>
        {
            try { StartupRegistration.Migrate(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        });
#endif
#if DESKTOP_SMOKE_TEST
        _ = e.Args.Contains("--veil-only", StringComparer.Ordinal)
            ? DesktopSmoke.RunVeilOnly(this, bars)
            : e.Args.Contains("--desktop-clear-only", StringComparer.Ordinal)
            ? AmbientVisualSmoke.RunDesktopClear(this, bars)
            : e.Args.Contains("--visual-only", StringComparer.Ordinal)
            ? AmbientVisualSmoke.Run(this, bars)
            : DesktopSmoke.Run(this, bars, countdown);
#endif
    }

    internal void QueueLayout()
    {
        layout.Stop();
        layout.Start();
    }

    internal void RefreshRegionalSettings()
    {
        localeChanged = true;
        culture.ClearCachedData();
        TimeZoneInfo.ClearCachedData();
        Refresh();
    }

    internal void ToggleTimer()
    {
        if (countdown.IsRunning)
            countdown.Pause();
        else
            countdown.Start();
        Refresh();
    }

    internal void RestartTimer() { countdown.Restart(); Refresh(); }

    internal TimeSpan TimerDuration => countdown.Duration;

    internal void TogglePin(BarWindow caller)
    {
        Pinned = !Pinned;
        foreach (var bar in bars.Values) bar.RenderPin(Pinned);
        try { Preferences.SavePinned(Pinned); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(caller, "The pin setting is active. Windows blocked saving it for next time.",
                "Tahoe Bar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal void RevealKeyboardBar()
    {
        BarWindow? bar = null;
        if (Native.TryGetPointer(out int x, out int y))
            bar = bars.Values.FirstOrDefault(candidate => candidate.ContainsPointer(x, y));
        (bar ?? bars.Values.FirstOrDefault())?.RevealForKeyboard();
    }

    internal void CompleteQuota(BarWindow bar, Quotas subject)
    {
        var today = QuotaDateFor(DateTimeOffset.Now);
        try
        {
            var existing = Preferences.LoadQuotas(today);
            var next = existing | subject;
            if (next != existing)
                Preferences.SaveQuotas(today, next);
            completedQuotas = next;
            quotaDate = today;
            Refresh();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(bar, "The completion wasn’t saved. Check that Tahoe Bar can write to its local settings and try again.",
                "Daily quota", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal async Task ToggleVeilAsync(BarWindow caller)
    {
        if (openingVeil)
            return;

        openingVeil = true;
        RefreshVeil();
        try
        {
            var error = await VeilIntegration.ToggleAsync();
            if (error is not null && caller.IsVisible)
                MessageBox.Show(caller, error, "Veil", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            openingVeil = false;
            RefreshVeil();
        }
    }

    private void RefreshVeil()
    {
        legacyVeil?.Connect();
        bool drawing = VeilIntegration.IsDrawing;
        foreach (var bar in bars.Values)
        {
            bar.RenderVeil(drawing, openingVeil);
            if (drawing) bar.KeepAboveVeil();
        }
    }

    private void QueueLegacyVeilRefresh()
    {
        if (legacyVeilRefresh?.Status == DispatcherOperationStatus.Pending)
            return;

        legacyVeilRefresh = Dispatcher.InvokeAsync(() =>
        {
            RefreshVeil();
            foreach (var bar in bars.Values)
                bar.KeepAboveVeil();
        }, DispatcherPriority.Background);
    }

    internal void SetTimerDuration(BarWindow bar, TimeSpan duration)
    {
        countdown.SetDuration(duration);
        Refresh();
        try
        {
            Preferences.SaveDuration(duration);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(bar, "The new duration is active. Windows blocked saving it for next time.",
                "Tahoe Bar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal void UpdateStartup(BarWindow bar, bool enabled)
    {
        try
        {
            Preferences.StartsWithWindows = enabled;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            MessageBox.Show(bar, "Windows blocked changes to the startup setting.",
                "Tahoe Bar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SyncMonitors()
    {
        var monitors = Native.GetMonitors();
        if (monitors.Count == 0)
        {
            QueueLayout();
            return;
        }
        var active = monitors.Select(monitor => monitor.Device).ToHashSet();
        foreach (var device in bars.Keys.Where(device => !active.Contains(device)).ToArray())
        {
            bars[device].Close();
            bars.Remove(device);
        }
        foreach (var monitor in monitors)
        {
            if (!bars.TryGetValue(monitor.Device, out var bar))
            {
                bar = new BarWindow(this, monitor);
                bars.Add(monitor.Device, bar);
                bar.Show();
            }
            else bar.Position(monitor);
        }
        RefreshVeil();
        Refresh();
    }

    private void Refresh()
    {
        var now = DateTimeOffset.Now;
        var today = QuotaDateFor(now);
        if (quotaDate != today)
        {
            quotaDate = today;
            try
            {
                completedQuotas = Preferences.LoadQuotas(today);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                completedQuotas = Quotas.None;
            }
        }

        if (localeChanged || now.Offset != clockInstant.Offset ||
            now.Ticks / TimeSpan.TicksPerMinute != clockInstant.Ticks / TimeSpan.TicksPerMinute)
        {
            var format = new CultureInfo(culture.Name, useUserOverride: true);
            time = FormatClock(now, format);
            day = now.ToString("dddd", format);
            date = FormatDate(now, format);
            clockInstant = now;
            localeChanged = false;
        }

        int seconds = countdown.SecondsRemaining;
        string remaining = FormattableString.Invariant($"{seconds / 60:00}:{seconds % 60:00}");
        foreach (var bar in bars.Values)
        {
            bar.Render(remaining, countdown.IsRunning, seconds > 0, time, day, date);
            bar.RenderQuotas(completedQuotas);
        }

        var untilNextMinute = TimeSpan.FromTicks(TimeSpan.TicksPerMinute - now.Ticks % TimeSpan.TicksPerMinute);
        tick.Interval = countdown.IsRunning ? TimeSpan.FromMilliseconds(125) :
            untilNextMinute + TimeSpan.FromMilliseconds(20);
    }

    internal static string FormatClock(DateTimeOffset time, CultureInfo culture)
    {
        bool morning = time.Hour < 12;
        string period = morning ? culture.DateTimeFormat.AMDesignator : culture.DateTimeFormat.PMDesignator;
        if (string.IsNullOrWhiteSpace(period))
            period = morning ? "AM" : "PM";
        return $"{time.ToString("h:mm", culture)} {period}";
    }

    internal static string FormatDate(DateTimeOffset time, CultureInfo culture) =>
        time.ToString(culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM"), culture);

    internal static DateOnly QuotaDateFor(DateTimeOffset localTime)
    {
        var date = DateOnly.FromDateTime(localTime.Date);
        return localTime.Hour < 5 ? date.AddDays(-1) : date;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tick.Stop();
        appearance.Stop();
        layout.Stop();
        legacyVeilRefresh?.Abort();
        legacyVeil?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
