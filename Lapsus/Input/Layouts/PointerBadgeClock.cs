using System;

namespace Lapsus.Input;

internal struct PointerBadgeClock
{
    public const int ShowMilliseconds = 1200;

    private string? _layout;
    private long _until;

    public void Note(string? layout, long now)
    {
        if (layout is not null && _layout is not null && layout != _layout)
            _until = now + ShowMilliseconds;

        _layout = layout ?? _layout;
    }

    public void ShowFor(int milliseconds, long now)
    {
        _until = Math.Max(_until, now + milliseconds);
    }

    public readonly bool IsShowing(long now)
    {
        return now < _until;
    }
}
