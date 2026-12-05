using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Lapsus.Input.Dictation;

// Every member is called on the UI thread, and both events are raised there.
internal interface IDictationHost
{
    // 0 turns the hotkey off. Same encoding as every other hotkey (plain key, combo, modifier double tap), plus
    // modifiers alone (Ctrl+Win, ⌃⌥: a combo whose key is 0), which are meant to be held.
    int DictationHotkey { get; set; }

    // The same dictation, translated into the translation target before it is typed. 0 turns it off.
    int DictationTranslateHotkey { get; set; }

    // Which of the two hotkeys the last press came from; read when a dictation starts.
    bool DictationTranslates { get; }

    // While true the hook takes Esc for itself (it cancels the dictation, recording or recognition) instead of passing it on.
    bool DictationActive { get; set; }

    // A double tap raises both this and the release at once.
    event Action? DictationHotkeyPressed;

    // True: another key went down while the hotkey was held, so the press was some other shortcut.
    event Action<bool>? DictationHotkeyReleased;

    event Action? DictationCancelPressed;

    // The text selected when the "add to glossary" hotkey was pressed, trimmed, one line.
    event Action<string>? GlossaryTermSelected;

    string? DictationBlockedReason();

    // An opaque token for the field that has focus now.
    object CaptureDictationTarget();

    bool IsDictationTargetFocused(object target);

    // What was typed before the caret in this field, as far as the host knows; "" when it does not.
    string DictationTextBefore();

    // Types the text at the caret, fitted to the line before it (a space, the first letter's case).
    bool InsertDictatedText(string text);

    // Where the text goes when its field lost focus before it was ready, so nothing said is lost.
    // Async: opening the clipboard can wait on another app.
    Task<bool> CopyDictatedTextAsync(string text);

    string? ActiveLanguage();

    IReadOnlyList<string> InstalledLanguages();

    string DictationAppName();

    // The foreground app's process name, for its own translation language; null where unknown.
    string? DictationProcessName();

    void ReportDictation(string message);
}
