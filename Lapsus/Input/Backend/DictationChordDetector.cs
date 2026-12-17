using Avalonia.Threading;
using Lapsus.Core.Input;
using System;

namespace Lapsus.Input;

internal sealed class DictationChordDetector(Func<int> hotkey, Action pressed, Action<bool> released)
{
    private static readonly TimeSpan ChordDelay = TimeSpan.FromMilliseconds(150);

    private HotkeyModifiers _lastHeld;
    private bool _chordHeld;
    private bool _chordSpoiled;
    private bool _chordPressed;
    private int _chordGeneration;

    private static HotkeyModifiers ChordOf(int hotkey) =>
        HotkeyCombo.IsCombo(hotkey) && HotkeyCombo.KeyOf(hotkey) == 0
            ? HotkeyCombo.ModifiersOf(hotkey)
            : HotkeyModifiers.None;

    public static bool Completes(int hotkey, HotkeyModifiers previous, HotkeyModifiers held)
    {
        var chord = ChordOf(hotkey);

        return chord != HotkeyModifiers.None && held != previous && held == chord && (previous & ~chord) == 0;
    }

    public bool NoteModifiers(HotkeyModifiers held)
    {
        var previous = _lastHeld;
        _lastHeld = held;
        var chord = ChordOf(hotkey());
        if (chord == HotkeyModifiers.None || held == previous)
            return false;

        if (held == chord)
        {
            if (!Completes(hotkey(), previous, held))
                return false;

            _chordHeld = true;
            _chordSpoiled = false;
            _chordPressed = false;
            var generation = ++_chordGeneration;
            DispatcherTimer.RunOnce(() =>
            {
                if (generation != _chordGeneration || !_chordHeld || _chordSpoiled)
                    return;
                _chordPressed = true;
                pressed();
            }, ChordDelay);
            return true;
        }

        if (!_chordHeld)
            return false;

        _chordHeld = false;
        _chordGeneration++;
        var letGo = (held & ~chord) == 0;
        if (_chordPressed)
        {
            released(!letGo);
        }
        else if (letGo && !_chordSpoiled)
        {
            pressed();
            released(false);
        }

        _chordPressed = false;
        return false;
    }

    public void NoteOtherKey()
    {
        if (!_chordHeld || _chordSpoiled)
            return;

        _chordSpoiled = true;
        if (!_chordPressed)
            return;

        _chordPressed = false;
        released(true);
    }
}
