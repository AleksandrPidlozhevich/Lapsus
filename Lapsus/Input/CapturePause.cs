using System;

namespace Lapsus.Input;

internal sealed class CapturePause(Func<DateTime> now)
{
    private DateTime? _until;

    public void For(TimeSpan? duration)
    {
        _until = duration is { } time ? now() + time : DateTime.MaxValue;
    }

    public void Resume()
    {
        _until = null;
    }

    public bool GameRunning { get; set; }

    public bool ByHand => _until is { } until && now() < until;

    public bool IsPaused => ByHand || GameRunning;
}
