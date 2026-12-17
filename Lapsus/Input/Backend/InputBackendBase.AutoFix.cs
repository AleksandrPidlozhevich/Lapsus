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

    internal static readonly TimeSpan AutoFixModelBudget = TimeSpan.FromMilliseconds(300);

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

        return AutoMode
            ? new CorrectionHints(_lineDirection, KeysOnly: AutoCorrectPolicy.KeysOnlyFor(word, !AutoFixTypos))
            : new CorrectionHints(TypoOnly: true);
    }

    private void AutoCorrect(PendingAutoFix fix, (PhraseCorrection Phrase, InstalledLayout? Source)? askedAhead)
    {
        if (!_pendingAutoFixes.Remove(fix))
            return;

        var word = fix.Word;
        var tail = fix.Tail;

        if (!IsStillFocused(fix.Owner))
            return;

        // letters typed while a password check is pending must not be injected into that field
        if (InputBlockedReason() is not null)
            return;

        if (!Corrector.IsReady || !_buffer.Segment.EndsWith(word + " " + tail, StringComparison.Ordinal))
            return;

        var letterDigits = AutoMode ? LetterDigits() : null;
        if (!AutoCorrectPolicy.IsEligible(word, _lineDirection is not null, letterDigits: letterDigits))
        {
            if (AutoMode && _lineDirection is null && AutoCorrectPolicy.IsEligible(word, true, letterDigits: letterDigits))
                _skippedRun.Add(word);
            else
                _skippedRun.Clear();
            return;
        }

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

    private void RaiseFixed(KeyboardLayout? target, string? layoutId)
    {
        Fixed?.Invoke(this, target is not null || !string.IsNullOrEmpty(layoutId));
    }

    private AppliedAutoFix? _lastAutoFix;

    private sealed record AppliedAutoFix(
        string Word, string Typed, string Applied, InstalledLayout? Source, TFocus Owner, bool SwitchedLayout);

    public event EventHandler<string>? AutoFixRejected;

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
