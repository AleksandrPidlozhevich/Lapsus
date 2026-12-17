using Avalonia.Threading;
using Lapsus.Core.Input;
using System;

namespace Lapsus.Input;

internal sealed class HotkeyRecorder
{
    private Action<HotkeyCaptureEvent>? _sink;

    public bool IsActive => _sink is not null;

    public void Begin(Action<HotkeyCaptureEvent> sink)
    {
        _sink = sink;
    }

    public void Cancel()
    {
        _sink = null;
    }

    public bool Feed(int key, bool isDown, HotkeyKeyKind kind, HotkeyModifiers held)
    {
        var sink = _sink;
        if (sink is null)
            return false;

        if (kind == HotkeyKeyKind.Modifier)
        {
            Post(sink, HotkeyCaptureKind.Held, held, 0);
            return false;
        }

        if (!isDown)
            return false;

        if (kind == HotkeyKeyKind.Escape)
        {
            _sink = null;
            Post(sink, HotkeyCaptureKind.Cancelled, held, 0);
            return true;
        }

        var needsShortcut = kind == HotkeyKeyKind.Typing && (held & ~HotkeyModifiers.Shift) == 0;
        if (needsShortcut)
        {
            Post(sink, HotkeyCaptureKind.Rejected, held, 0);
            return true;
        }

        _sink = null;
        Post(sink, HotkeyCaptureKind.Captured, held, HotkeyCombo.Encode(key, held));
        return true;
    }

    private static void Post(Action<HotkeyCaptureEvent> sink, HotkeyCaptureKind kind, HotkeyModifiers held, int trigger)
    {
        var evt = new HotkeyCaptureEvent(kind, held, trigger);
        Dispatcher.UIThread.Post(() => sink(evt));
    }
}
