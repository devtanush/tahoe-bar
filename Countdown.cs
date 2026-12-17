using System;
using System.Diagnostics;

namespace TahoeBar;

internal sealed class Countdown(TimeSpan duration)
{
    private readonly Stopwatch elapsed = new();

    public TimeSpan Duration { get; private set; } = duration;
    public bool IsRunning => elapsed.IsRunning;

    public int SecondsRemaining
    {
        get
        {
            var remaining = Duration - elapsed.Elapsed;
            if (remaining > TimeSpan.Zero)
                return (int)Math.Ceiling(remaining.TotalSeconds);

            elapsed.Stop();
            return 0;
        }
    }

    public void Start()
    {
        if (SecondsRemaining > 0)
            elapsed.Start();
    }

    public void Pause() => elapsed.Stop();

    public void Restart() => elapsed.Reset();

    public void SetDuration(TimeSpan duration)
    {
        Duration = duration;
        elapsed.Reset();
    }
}
