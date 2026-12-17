using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Lapsus.Input.Dictation;

internal interface IDictationHost
{
    int DictationHotkey { get; set; }

    int DictationTranslateHotkey { get; set; }

    bool DictationTranslates { get; }

    bool DictationActive { get; set; }

    event Action? DictationHotkeyPressed;

    event Action<bool>? DictationHotkeyReleased;

    event Action? DictationCancelPressed;

    event Action<string>? GlossaryTermSelected;

    string? DictationBlockedReason();

    object CaptureDictationTarget();

    bool IsDictationTargetFocused(object target);

    string DictationTextBefore();

    bool InsertDictatedText(string text);

    Task<bool> CopyDictatedTextAsync(string text);

    string? ActiveLanguage();

    IReadOnlyList<string> InstalledLanguages();

    string DictationAppName();

    string? DictationProcessName();

    void ReportDictation(string message);
}
