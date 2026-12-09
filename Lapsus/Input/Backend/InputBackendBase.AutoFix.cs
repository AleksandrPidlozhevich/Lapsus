using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Layout;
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
    // A backspace into a queued word's space removes that word: its correction no longer has the space it was queued for.
    private void TrimPendingAutoFixes()
    {
        for (var i = _pendingAutoFixes.Count - 1; i >= 0; i--)
        {
            var pending = _pendingAutoFixes[i];
            if (pending.Tail.Length > 0)
                pending.Tail = pending.Tail[..^1];
            else
                _pendingAutoFixes.RemoveAt(i);
        }
    }

    private (List<InstalledLayout>? Layouts, IReadOnlySet<char> Digits) _letterDigits;

    private IReadOnlySet<char> LetterDigits()
    {
        if (_letterDigits.Digits is null || !ReferenceEquals(_letterDigits.Layouts, Layouts))
            _letterDigits = (Layouts, AutoCorrectPolicy.LetterDigits((Layouts ?? []).Select(layout => layout.Map)));

        return _letterDigits.Digits;
    }

    // A model runs off the UI thread and gets this long after Space before the dictionary answers.
    internal static readonly TimeSpan AutoFixModelBudget = TimeSpan.FromMilliseconds(300);

    // Fixes run in the order their spaces were typed: an earlier word's tail holds the later word.
    internal Task AutoFixQueue { get; private set; } = Task.CompletedTask;

    private void QueueAutoCorrect(PendingAutoFix fix)
    {
        if (!Corrector.PreferAsync)
        {
            AutoCorrect(fix, null);
            UpdateWordHint();
            return;
        }

        AutoFixQueue = AfterPrevious(AutoFixQueue, fix);

        async Task AfterPrevious(Task previous, PendingAutoFix next)
        {
            await previous.ConfigureAwait(true);
            AutoCorrect(next, await AskAheadAsync(next).ConfigureAwait(true));
            UpdateWordHint();
        }
    }

    // Asked while the fix stays queued, so keys typed meanwhile still join its tail.
    private async Task<(PhraseCorrection Phrase, InstalledLayout? Source)?> AskAheadAsync(PendingAutoFix fix)
    {
        if (!_pendingAutoFixes.Contains(fix) || !Corrector.IsReady || AutoFixHints(fix.Word) is not { } hints)
            return null;

        var layouts = ReadLayouts();
        hints = hints with { Budget = AutoFixModelBudget };
        try
        {
            return await Task.Run(() => (CorrectWith(fix.Word, layouts.Active, layouts.All, hints), layouts.Active))
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            RaiseDiagnosticFormat("Diag_CorrectionFailed", ex.Message);
            _pendingAutoFixes.Remove(fix);
            return null;
        }
    }

    private CorrectionHints? AutoFixHints(string word)
    {
        var letterDigits = AutoMode ? LetterDigits() : null;
        if (!AutoCorrectPolicy.IsEligible(word, _lineDirection is not null, letterDigits: letterDigits))
            return null;

        // A brain that ignores the typo-only hint can still name another layout, so the result is checked below.
        return AutoMode
            ? new CorrectionHints(_lineDirection, KeysOnly: AutoCorrectPolicy.KeysOnlyFor(word, !AutoFixTypos))
            : new CorrectionHints(TypoOnly: true);
    }

    private void AutoCorrect(PendingAutoFix fix, (PhraseCorrection Phrase, InstalledLayout? Source)? askedAhead)
    {
        // Gone when a reset, a backspace into it, or a focus change ran after its space.
        if (!_pendingAutoFixes.Remove(fix))
            return;

        var word = fix.Word;
        var tail = fix.Tail;

        if (!IsStillFocused(fix.Owner))
            return;

        // The hook keeps letters typed while a field's password check is still pending; nothing may be
        // injected into that field until the check has cleared it.
        if (InputBlockedReason() is not null)
            return;

        // The line must still read "word<space>tail"; a hotkey or a neural rewrite since the space changes it.
        if (!Corrector.IsReady || !_buffer.Segment.EndsWith(word + " " + tail, StringComparison.Ordinal))
            return;

        // Without layout switching a digit stays a digit.
        var letterDigits = AutoMode ? LetterDigits() : null;
        if (!AutoCorrectPolicy.IsEligible(word, _lineDirection is not null, letterDigits: letterDigits))
        {
            if (AutoMode && _lineDirection is null && AutoCorrectPolicy.IsEligible(word, true, letterDigits: letterDigits))
                _skippedRun.Add(word);
            else
                _skippedRun.Clear();
            return;
        }

        // The run is read again only if this word settles the direction, and only while the line still holds it.
        var run = _skippedRun.Count > 0 && AutoMode && _lineDirection is null &&
                  _buffer.Segment.EndsWith(string.Concat(_skippedRun.Select(w => w + " ")) + word + " " + tail,
                      StringComparison.Ordinal)
            ? _skippedRun.ToArray()
            : [];
        _skippedRun.Clear();

        PhraseCorrection phrase;
        InstalledLayout? source;
        try
        {
            if (askedAhead is { } ready)
                (phrase, source) = ready;
            else
                phrase = TryCorrectInstalled(word, AutoFixHints(word)!.Value, out source);
        }
        catch (Exception ex)
        {
            RaiseDiagnosticFormat("Diag_CorrectionFailed", ex.Message);
            return;
        }

        if (!AutoMode && (phrase.TargetLayout is not null || !string.IsNullOrEmpty(phrase.TargetLayoutId)))
            return;

        phrase = PreferUsersWord(word, tail, phrase);

        if (phrase.Changed && !AutoCorrectPolicy.ReadsThrough(word, phrase.Corrected))
            return;

        var crossedInto = _lineDirection is null && phrase.Changed &&
                          Scripts.Dominant(phrase.Corrected) is { } into && into != Scripts.Dominant(word)
            ? into
            : (Script?)null;
        NoteLineDirection(word, phrase);
        if (!phrase.Changed)
            return;

        var lead = crossedInto is { } direction ? ReadRunAgain(run, direction) : string.Empty;
        var original = string.Concat(run.Select(w => w + " ")) + word + " " + tail;
        if (lead.Length == 0)
            original = word + " " + tail;

        // The tail was typed into the field already; it is retyped after the corrected word so the caret ends where it was.
        var replacement = lead + phrase.Corrected + " " + tail;
        if (!TryInject(original.Length, replacement))
            return;

        _bufferGeneration++;
        if (_buffer.TryReplaceTrailing(original, replacement))
        {
            _committedLength = _buffer.Length - replacement.Length;
            if (tail.Length == 0)
                _lastAutoFix = new AppliedAutoFix(
                    word, original, replacement, source, BufferOwner,
                    phrase.TargetLayout is not null || !string.IsNullOrEmpty(phrase.TargetLayoutId));

            // A cycle walks the corrected word alone, which is only the whole segment while nothing followed it.
            if (tail.Length == 0 && source is not null && Layouts is not null)
                _cycle = LayoutCorrectionCycle.StartAuto(word, phrase, source, Layouts, Corrector);
        }
        else
        {
            ResetTypingBuffer();
        }

        RaiseCorrected(word, phrase.Corrected, source?.Target, phrase.TargetLayout);
        SwitchLayoutIfRequested(phrase.TargetLayout, phrase.TargetLayoutId);
        AutoFixApplied?.Invoke(this, EventArgs.Empty);
        RaiseFixed(phrase.TargetLayout, phrase.TargetLayoutId);
    }

    private PhraseCorrection PreferUsersWord(string word, string tail, PhraseCorrection phrase)
    {
        if (Pairs is not { } pairs || !phrase.Changed || phrase.SwitchesLayout || !word.All(char.IsLetter) ||
            Scripts.Dominant(word) is not { } script || Scripts.Dominant(phrase.Corrected) != script)
            return phrase;

        var before = _buffer.Segment[..^(word.Length + 1 + tail.Length)];
        if (!before.EndsWith(' ') || LastWord(before) is not { } previous || !pairs.HasFollowers(previous))
            return phrase;

        var spellings = Corrector.SpellSuggestions(word, script).Select(s => s.Word);
        return pairs.Prefer(previous, word, phrase.Corrected, spellings) is { } preferred
            ? phrase with { Corrected = preferred }
            : phrase;
    }

    public event EventHandler? AutoFixApplied;

    public event EventHandler<bool>? Fixed;

    // Once per correction, where Corrected also fires for every step of the hotkey's circle.
    private void RaiseFixed(KeyboardLayout? target, string? layoutId)
    {
        Fixed?.Invoke(this, target is not null || !string.IsNullOrEmpty(layoutId));
    }

    // The auto fix the caret still stands right after: the next key, if it is Backspace, takes it back.
    private AppliedAutoFix? _lastAutoFix;

    private sealed record AppliedAutoFix(
        string Word, string Typed, string Applied, InstalledLayout? Source, TFocus Owner, bool SwitchedLayout);

    public event EventHandler<string>? AutoFixRejected;

    // Runs after the Backspace itself: the field and the buffer have both lost the trailing space by now.
    private void UndoAutoFix(AppliedAutoFix fix)
    {
        var left = fix.Applied[..^1];
        if (!IsStillFocused(fix.Owner) || InputBlockedReason() is not null ||
            !_buffer.Segment.EndsWith(left, StringComparison.Ordinal))
            return;

        if (!TryInject(left.Length, fix.Typed))
            return;

        _bufferGeneration++;
        if (!_buffer.TryReplaceTrailing(left, fix.Typed))
        {
            ResetTypingBuffer();
            return;
        }

        _cycle = null;
        _committedLength = _buffer.Length - fix.Typed.Length;
        _lineDirection = null;
        _skippedRun.Clear();
        _atWordStart = true;
        _layoutChangedMidWord = false;

        if (fix.SwitchedLayout && fix.Source is { } source)
            SwitchLayoutIfRequested(source.Target, source.LayoutId);

        AutoFixRejected?.Invoke(this, fix.Word);
    }

    private string ReadRunAgain(string[] run, Script direction)
    {
        var read = new StringBuilder();
        var changed = false;
        foreach (var skipped in run)
        {
            var again = skipped;
            try
            {
                // Runs on the UI thread: a model gets no time here, only the dictionary reads the run again.
                var hints = new CorrectionHints(direction, KeysOnly: AutoCorrectPolicy.KeysOnlyFor(skipped, !AutoFixTypos),
                    Budget: TimeSpan.Zero);
                var phrase = TryCorrectInstalled(skipped, hints, out _);
                if (phrase.Changed && Scripts.Dominant(phrase.Corrected) == direction &&
                    AutoCorrectPolicy.ReadsThrough(skipped, phrase.Corrected))
                {
                    again = phrase.Corrected;
                    changed = true;
                }
            }
            catch (Exception ex)
            {
                RaiseDiagnosticFormat("Diag_CorrectionFailed", ex.Message);
            }

            read.Append(again).Append(' ');
        }

        return changed ? read.ToString() : string.Empty;
    }

    private sealed class PendingAutoFix(string word, TFocus owner)
    {
        public string Word { get; } = word;

        public TFocus Owner { get; } = owner;

        // What was typed after the word's space while its correction waited for the UI thread.
        public string Tail { get; set; } = string.Empty;
    }

    private void NoteLineDirection(string word, in PhraseCorrection phrase)
    {
        var typed = Scripts.Dominant(word);
        if (phrase.Changed)
        {
            if (Scripts.Dominant(phrase.Corrected) is { } into && into != typed)
                _lineDirection = into;
            return;
        }

        if (phrase.Settled is { Count: > 0 } settled && TextSpans.CoversEveryLetter(word, settled))
            _lineDirection = null;
    }
}
