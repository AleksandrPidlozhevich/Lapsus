using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Layout;
using Lapsus.Core.Speech;
using Lapsus.Core.Text;
using Lapsus.Input.Dictation;
using Lapsus.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Input;

internal abstract partial class InputBackendBase<TFocus>
{

    public int DictationHotkey { get; set; }

    public int DictationTranslateHotkey { get; set; }

    public bool DictationTranslates { get; private set; }

    public bool DictationActive { get; set; }

    public event Action? DictationHotkeyPressed;

    public event Action<bool>? DictationHotkeyReleased;

    public event Action? DictationCancelPressed;

    public event Action<string>? GlossaryTermSelected;

    private const int MaxGlossaryTerm = 60;

    private void AddSelectionToGlossary(string selection)
    {
        var term = selection.Trim();
        if (term.Length > MaxGlossaryTerm || term.Contains('\n'))
        {
            RaiseDiagnostic(Localizer.Instance["Diag_GlossaryTooLong"]);
            return;
        }

        GlossaryTermSelected?.Invoke(term);
        RaiseDiagnosticFormat("Diag_GlossaryAdded", term);
    }

    protected void RaiseDictationHotkey()
    {
        DictationTranslates = false;
        DictationHotkeyPressed?.Invoke();
    }

    protected void RaiseTranslatedDictationHotkey()
    {
        DictationTranslates = true;
        DictationHotkeyPressed?.Invoke();
    }

    protected Action? DictationPressFor(int key, HotkeyModifiers held, bool plainAllowed) =>
        TriggerMatches(DictationHotkey, key, held, plainAllowed) ? RaiseDictationHotkey
        : TriggerMatches(DictationTranslateHotkey, key, held, plainAllowed) ? RaiseTranslatedDictationHotkey
        : null;

    protected bool CompletesDictationChord(HotkeyModifiers previous, HotkeyModifiers held) =>
        DictationChordDetector.Completes(DictationHotkey, previous, held)
        || DictationChordDetector.Completes(DictationTranslateHotkey, previous, held);

    protected void RaiseDictationReleased(bool interrupted = false) => DictationHotkeyReleased?.Invoke(interrupted);

    protected void RaiseDictationCancel() => DictationCancelPressed?.Invoke();

    // both detectors must see every change, so |
    protected bool NoteDictationModifiers(HotkeyModifiers held) =>
        _dictationChord.NoteModifiers(held) | _translateChord.NoteModifiers(held);

    protected void NoteDictationOtherKey()
    {
        _dictationChord.NoteOtherKey();
        _translateChord.NoteOtherKey();
    }


    // no password check: it fails closed for hundreds of ms in Chrome/Electron and refused ordinary fields
    public string? DictationBlockedReason() => InputBlockedReason(passwords: false);

    protected virtual TFocus CurrentFocus() => BufferOwner;

    public object CaptureDictationTarget() => CurrentFocus();

    public bool IsDictationTargetFocused(object target) =>
        target is TFocus focus && (focus.IsEmpty || IsStillFocused(focus));

    public string DictationTextBefore() => _buffer.Segment;

    public bool InsertDictatedText(string text)
    {
        if (text.Length == 0)
            return false;

        var line = _buffer.Segment;
        var spaced = DictationText.FitAfter(line, text);
        if (QueueTypedReplace(0, spaced) is { IsCompleted: true, Result: false })
            return false;
        var dictatedFrom = _dictated is { } earlier && earlier.Line == line ? earlier.From : line.Length;

        var undo = _dictationUndo is { } last && last.Generation == _bufferGeneration && !last.Removed
            ? last.Text + spaced
            : spaced;

        ResetTypingBuffer();
        foreach (var ch in line + spaced)
            _buffer.Append(ch);
        _committedLength = _buffer.Length;
        _dictationUndo = (undo, false, _bufferGeneration);
        _dictated = (line + spaced, dictatedFrom);
        return true;
    }

    private Task<bool> _typedQueue = Task.FromResult(true);

    // pastes finish later and must not overlap; the buffer is updated now, a late failure only reports itself
    private Task<bool> QueueTypedReplace(int backspaces, string text)
    {
        var previous = _typedQueue;
        return _typedQueue = previous.IsCompleted ? ReplaceTypedAsync(backspaces, text) : After(previous);

        async Task<bool> After(Task pending)
        {
            await pending.ConfigureAwait(true);
            return await ReplaceTypedAsync(backspaces, text).ConfigureAwait(true);
        }
    }

    private (string Line, int From)? _dictated;

    private void LearnFromCorrection()
    {
        if (_dictated is not { } dictated)
            return;

        var now = _buffer.Segment;
        if (now.Length < dictated.From || !now.AsSpan(0, dictated.From).SequenceEqual(dictated.Line.AsSpan(0, dictated.From)))
        {
            _dictated = null;
            return;
        }

        var learned = GlossaryLearner.Learn(dictated.Line[dictated.From..], now[dictated.From..]);
        if (learned.Count == 0)
            return;

        _dictated = (now, dictated.From);
        foreach (var (term, heard) in learned)
            Dispatcher.UIThread.Post(() =>
            {
                GlossaryTermSelected?.Invoke($"{term}|{heard}");
                RaiseDiagnosticFormat("Diag_GlossaryAdded", term);
            });
    }

    private (string Text, bool Removed, int Generation)? _dictationUndo;

    private bool UndoDictation()
    {
        if (_dictationUndo is not { } last || last.Generation != _bufferGeneration)
        {
            _dictationUndo = null;
            return false;
        }

        if (!last.Removed)
        {
            var line = _buffer.Segment;
            if (!line.EndsWith(last.Text, StringComparison.Ordinal)
                || QueueTypedReplace(last.Text.Length, "") is { IsCompleted: true, Result: false })
                return false;
            ResetTypingBuffer();
            foreach (var ch in line[..^last.Text.Length])
                _buffer.Append(ch);
        }
        else
        {
            if (QueueTypedReplace(0, last.Text) is { IsCompleted: true, Result: false })
                return false;
            foreach (var ch in last.Text)
                _buffer.Append(ch);
        }

        _committedLength = _buffer.Length;
        _dictationUndo = (last.Text, !last.Removed, _bufferGeneration);
        return true;
    }

    public Task<bool> CopyDictatedTextAsync(string text) => SetClipboardTextAsync(text);

    protected virtual Task<bool> SetClipboardTextAsync(string text) => Task.FromResult(false);

    public string? ActiveLanguage() => ActiveInstalledLayout()?.LanguageCode;

    public IReadOnlyList<string> InstalledLanguages()
    {
        var languages = new List<string>();
        foreach (var layout in Layouts ??= EnumerateLayouts())
            if (layout.LanguageCode is { Length: > 0 } code && !languages.Contains(code))
                languages.Add(code);
        return languages;
    }

    public string DictationAppName() => ForegroundAppName();

    public string? DictationProcessName() => ForegroundProcessName();

    public void ReportDictation(string message) => RaiseDiagnostic(message);
}
