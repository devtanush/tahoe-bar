using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace TahoeBar;

public sealed class QuotaButton : Button
{
    private const double HoldMilliseconds = 1000;
    private readonly Stopwatch holdTime = new();
    private bool keyboardHold;
    private readonly DispatcherTimer holdTick = new(DispatcherPriority.Input)
    {
        Interval = TimeSpan.FromMilliseconds(16)
    };

    public static readonly DependencyProperty IsDoneProperty =
        DependencyProperty.Register(nameof(IsDone), typeof(bool), typeof(QuotaButton),
            new PropertyMetadata(false));

    private static readonly DependencyPropertyKey HoldProgressPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(HoldProgress), typeof(double), typeof(QuotaButton),
            new PropertyMetadata(0.0));

    public static readonly DependencyProperty HoldProgressProperty = HoldProgressPropertyKey.DependencyProperty;

    public bool IsDone
    {
        get => (bool)GetValue(IsDoneProperty);
        internal set => SetValue(IsDoneProperty, value);
    }

    public double HoldProgress => (double)GetValue(HoldProgressProperty);
    public event EventHandler? HoldCompleted;

    public QuotaButton()
    {
        holdTick.Tick += UpdateHold;
        Unloaded += (_, _) => CancelHold();
    }

    protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsPressedChanged(e);
        if ((bool)e.NewValue && !IsDone)
        {
            keyboardHold = IsKeyboardFocused && Keyboard.IsKeyDown(Key.Space);
            holdTime.Restart();
            holdTick.Start();
        }
        else
        {
            CancelHold();
        }
    }

    private void UpdateHold(object? sender, EventArgs e)
    {
        if (IsDone || !StillHeld())
        {
            CancelHold();
            return;
        }

        double progress = Math.Min(holdTime.Elapsed.TotalMilliseconds / HoldMilliseconds, 1);
        SetValue(HoldProgressPropertyKey, progress);
        if (progress >= 1)
        {
            CancelHold();
            HoldCompleted?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool StillHeld()
    {
        if (!IsPressed)
            return false;

        return keyboardHold
            ? IsKeyboardFocused && Keyboard.IsKeyDown(Key.Space)
            : Native.IsPrimaryMouseButtonDown && new Rect(RenderSize).Contains(Mouse.GetPosition(this));
    }

    private void CancelHold()
    {
        holdTick.Stop();
        holdTime.Reset();
        SetValue(HoldProgressPropertyKey, 0.0);
    }
}
