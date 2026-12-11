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

        // The fixed word erased and this one typed in its place as it was: the fix was not wanted, nor is it now.
        var erased = _erasedFix;
        _erasedFix = null;
        if (erased is { } wasFixed && wasFixed.Word == word && IsStillFocused(wasFixed.Owner))
        {
            RejectFix(word);
            return;
        }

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
        phrase = UsersChoice(word, phrase, source);

        if (phrase.Changed && !AutoCorrectPolicy.ReadsThrough(word, phrase.Corrected))
            return;

        if (phrase.Changed && (Memory?.Doubts(word) == true || IsUnvouched(word, phrase.Corrected)))
        {
            Offer(new OfferedFix(word, phrase, source, BufferOwner) { Tail = tail });
            return;
        }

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
            _recentFix = new RecentFix(word, (phrase.Corrected + " ").Length, BufferOwner) { Tail = tail };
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

    // A word moved into another script that no list there has: only the letter models chose it, and they are wrong
    // often enough to ask first. A script with no list at all says nothing either way.
    private bool IsUnvouched(string typed, string corrected)
    {
        return Scripts.Dominant(corrected) is { } into && into != Scripts.Dominant(typed) &&
               Corrector.Knows(into) && !Corrector.KnowsWord(corrected, into);
    }

    // A reading the user picked in the hotkey's circle for this word, often enough to be a habit, comes first.
    private PhraseCorrection UsersChoice(string word, PhraseCorrection phrase, InstalledLayout? source)
    {
        if (Memory?.ChoiceFor(word) is not { } choice || choice.Text == word)
            return phrase;

        var layout = choice.LayoutId is null ? null : Layouts?.FirstOrDefault(l => l.LayoutId == choice.LayoutId);
        var switches = layout is not null && layout.LayoutId != source?.LayoutId;
        if (switches && !AutoMode)
            return phrase;

        return phrase with
        {
            Corrected = choice.Text,
            Changed = true,
            TargetLayout = switches ? layout!.Target : null,
            TargetLayoutId = switches ? layout!.LayoutId : null
        };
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

    public ICorrectionMemory? Memory { get; set; }

    // undone: a fix that was made, taken back; an offer declined was never made, and the stats count only the former.
    private void RejectFix(string word, bool undone = true)
    {
        Memory?.Rejected(word);
        if (undone)
            AutoFixRejected?.Invoke(this, word);
    }

    // The last fix made after Space, until it is erased: then the word typed again in its place is compared.
    private RecentFix? _recentFix;

    private (string Word, TFocus Owner)? _erasedFix;

    private sealed class RecentFix(string word, int fixedLength, TFocus owner)
    {
        public string Word { get; } = word;

        public TFocus Owner { get; } = owner;

        // Keys of the fixed word and its space not yet erased.
        public int FixedLeft { get; set; } = fixedLength;

        public string Tail { get; set; } = string.Empty;
    }

    // Keys erased: from the tail first, then from the fixed word; with the whole word gone, it was erased.
    private void EraseFromRecentFix(bool wholeWord)
    {
        if (_recentFix is not { } recent)
            return;

        if (wholeWord ? recent.Tail.Trim().Length == 0 : recent.Tail.Length == 0 && recent.FixedLeft <= 1)
        {
            _erasedFix = (recent.Word, recent.Owner);
            _recentFix = null;
            return;
        }

        if (wholeWord)
            _recentFix = null;
        else if (recent.Tail.Length > 0)
            recent.Tail = recent.Tail[..^1];
        else
            recent.FixedLeft--;
    }

    // A fix offered, not made: Tab takes it while the next word is being typed; that word's end declines it.
    private OfferedFix? _offer;

    private sealed class OfferedFix(string word, PhraseCorrection phrase, InstalledLayout? source, TFocus owner)
    {
        public string Word { get; } = word;

        public PhraseCorrection Phrase { get; } = phrase;

        public InstalledLayout? Source { get; } = source;

        public TFocus Owner { get; } = owner;

        public string Tail { get; set; } = string.Empty;
    }

    private void Offer(OfferedFix offer)
    {
        DropOffer(declined: _offer is not null);
        _offer = offer;
        UpdateWordHint();
    }

    private void DropOffer(bool declined)
    {
        if (_offer is not { } offer)
            return;

        _offer = null;
        UpdateWordHint();
        if (declined)
            RejectFix(offer.Word, undone: false);
    }

    // A key typed while a fix is offered: a space that ends a further word, or Enter, declines it.
    private void NoteKeyForOffer(char ch)
    {
        if (_offer is not { } offer)
            return;

        if (char.IsControl(ch) || (ch == ' ' && offer.Tail.Trim().Length > 0))
            DropOffer(declined: true);
        else
            offer.Tail += ch;
    }

    private void BackspaceIntoOffer()
    {
        if (_offer is not { } offer)
            return;

        if (offer.Tail.Length > 0)
            offer.Tail = offer.Tail[..^1];
        else
            DropOffer(declined: false);
    }

    private void AcceptOffer(OfferedFix offer)
    {
        DropOffer(declined: false);
        var typed = offer.Word + " " + offer.Tail;
        if (!IsStillFocused(offer.Owner) || InputBlockedReason() is not null ||
            !_buffer.Segment.EndsWith(typed, StringComparison.Ordinal))
            return;

        var replacement = offer.Phrase.Corrected + " " + offer.Tail;
        if (!TryInject(typed.Length, replacement))
            return;

        _bufferGeneration++;
        if (!_buffer.TryReplaceTrailing(typed, replacement))
            ResetTypingBuffer();

        Memory?.Accepted(offer.Word);
        RaiseCorrected(offer.Word, offer.Phrase.Corrected, offer.Source?.Target, offer.Phrase.TargetLayout);
        SwitchLayoutIfRequested(offer.Phrase.TargetLayout, offer.Phrase.TargetLayoutId);
        RaiseFixed(offer.Phrase.TargetLayout, offer.Phrase.TargetLayoutId);
    }

    // Where the hotkey's circle came to rest says what the user wanted: back to the typed word is a no to the fix
    // after Space; any other reading of one word is a choice.
    private void SettleCycle()
    {
        if (_cycle is not { Index: > 0 } cycle || Memory is not { } memory)
            return;

        var text = cycle.Current.Text.TrimEnd(' ');
        var typed = cycle.Typed.Trim();
        if (typed.Length == 0 || typed.Any(char.IsWhiteSpace))
            return;

        if (cycle.AutoFixed && text == typed)
            RejectFix(typed);
        else if (text != typed)
            memory.Chose(typed, new ChosenReading(text, cycle.Current.TargetLayoutId));
    }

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
        _recentFix = null;
        _committedLength = _buffer.Length - fix.Typed.Length;
        _lineDirection = null;
        _skippedRun.Clear();
        _atWordStart = true;
        _layoutChangedMidWord = false;

        if (fix.SwitchedLayout && fix.Source is { } source)
            SwitchLayoutIfRequested(source.Target, source.LayoutId);

        RejectFix(fix.Word);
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
