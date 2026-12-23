using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Layout;
using Lapsus.Core.Text;
using Lapsus.Input.Dictation;
using Lapsus.Localization;
using System;
using System.Collections.Generic;
using System.Globalization;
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
            try
            {
                AutoCorrect(next, await AskAheadAsync(next).ConfigureAwait(true));
                UpdateWordHint();
            }
            catch (Exception ex)
            {
                // a faulted task would fail every fix queued behind it
                _pendingAutoFixes.Remove(next);
                CrashLog.Log(ex, "fix after Space");
            }
        }
    }

    private async Task<(PhraseCorrection Phrase, InstalledLayout? Source)?> AskAheadAsync(PendingAutoFix fix)
    {
        if (!_pendingAutoFixes.Contains(fix) || !Corrector.IsReady || AutoFixHints(fix.Word, fix.Tail) is not { } hints)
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

    private CorrectionHints? AutoFixHints(string word, string tail)
    {
        var letterDigits = AutoMode ? LetterDigits() : null;
        var before = LineBefore(word + " " + tail);
        var onlyByLine = !AutoCorrectPolicy.IsEligible(word, _lineDirection is not null, letterDigits: letterDigits);
        if (onlyByLine && (!AutoMode || string.IsNullOrEmpty(before) || !Corrector.ReadsShortWordsByLine ||
                           !AutoCorrectPolicy.IsEligible(word, true, letterDigits: letterDigits)))
            return null;

        return AutoMode
            ? new CorrectionHints(
                _lineDirection, KeysOnly: AutoCorrectPolicy.KeysOnlyFor(word, !AutoFixTypos), Before: before, Pairs: Pairs, OnlyByLine: onlyByLine)
            : new CorrectionHints(TypoOnly: true, Before: before);
    }

    private const int MaxWordsBefore = 12;

    private string? LineBefore(string typed)
    {
        var line = _buffer.Segment;
        if (!line.EndsWith(typed, StringComparison.Ordinal))
            return null;

        var words = line[..^typed.Length].Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !_restored.Contains(w)).TakeLast(MaxWordsBefore);
        return string.Concat(words.Select(w => w + " "));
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

        // The fixed word erased and this one typed in its place as it was: the fix was not wanted, nor is it now.
        var erased = _erasedFix;
        _erasedFix = null;
        if (erased is { } wasFixed && wasFixed.Word == word && IsStillFocused(wasFixed.Owner))
        {
            RejectFix(word);
            return;
        }

        var letterDigits = AutoMode ? LetterDigits() : null;
        if (AutoFixHints(word, tail) is not { } hints)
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
                phrase = TryCorrectInstalled(word, hints, out source);
        }
        catch (Exception ex)
        {
            RaiseDiagnosticFormat("Diag_CorrectionFailed", ex.Message);
            return;
        }

        if (hints.OnlyByLine && !phrase.Changed)
        {
            _skippedRun.AddRange([.. run, word]);
            return;
        }

        if (!AutoMode && (phrase.TargetLayout is not null || !string.IsNullOrEmpty(phrase.TargetLayoutId)))
            return;

        phrase = PreferUsersWord(word, tail, phrase, source);
        phrase = UsersChoice(word, phrase, source);

        if (phrase.Changed && !AutoCorrectPolicy.ReadsThrough(word, phrase.Corrected))
            return;

        if (phrase.Changed && (phrase.Doubtful || Memory?.Doubts(word) == true || IsUnvouched(word, phrase.Corrected)))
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
        _lastMade = (word, KindOf(phrase));
        CountFix("made", _lastMade.Kind);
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
            Odds = null,
            TargetLayout = switches ? layout!.Target : null,
            TargetLayoutId = switches ? layout!.LayoutId : null
        };
    }

    private PhraseCorrection PreferUsersWord(string word, string tail, PhraseCorrection phrase, InstalledLayout? source)
    {
        if (Pairs is not { } pairs || !phrase.Changed || !word.All(char.IsLetter) ||
            Scripts.Dominant(phrase.Corrected) is not { } script)
            return phrase;

        var asKeys = word;
        if (script != Scripts.Dominant(word))
        {
            if (source is null || Layouts?.FirstOrDefault(l => l.LayoutId == phrase.TargetLayoutId) is not { } target)
                return phrase;

            asKeys = LayoutTranscoder.Transcode(word, source.Map, target.Map);
        }

        // Keys that spell the word without a slip leave nothing to choose.
        if (!phrase.Doubtful && asKeys == phrase.Corrected)
            return phrase;

        var before = _buffer.Segment[..^(word.Length + 1 + tail.Length)];
        if (!before.EndsWith(' ') || LastWord(before) is not { } previous || !pairs.HasFollowers(previous))
            return phrase;

        var spellings = Corrector.SpellSuggestions(asKeys, script).Select(s => s.Word);
        var chosen = pairs.Prefer(previous, word, phrase.Corrected, spellings) ?? phrase.Corrected;
        var count = pairs.CountOf(previous, chosen);
        if (phrase.Doubtful && pairs.CountOf(previous, word) is var kept && kept >= WordPairs.MinEvidence && kept >= count)
            return new PhraseCorrection(word, word, false, null);

        return phrase with { Corrected = chosen, Doubtful = phrase.Doubtful && count < WordPairs.MinEvidence };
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

    public ICorrectionMemory? Memory { get; set; }

    public event EventHandler<string>? FixCounted;

    private (string? Word, string Kind) _lastMade;

    private void CountFix(string outcome, string kind) => FixCounted?.Invoke(this, outcome + " " + kind);

    private static string KindOf(in PhraseCorrection phrase)
    {
        var odds = phrase.Odds is { } known
            ? (Math.Floor(Math.Clamp(known, -2, 4) * 2) / 2).ToString("0.0", CultureInfo.InvariantCulture)
            : "rules";
        return (phrase.SwitchesLayout ? "layout " : "typo ") + odds;
    }

    private void RejectFix(string word)
    {
        if (_lastMade.Word == word)
            CountFix("undone", _lastMade.Kind);
        _lastMade = default;
        _restored.Add(word);
        Memory?.Rejected(word);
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

    // A fix offered, not made: Tab takes it while the next word is being typed; that word's end drops it.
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
        DropOffer();
        _offer = offer;
        CountFix("offered", KindOf(offer.Phrase));
        UpdateWordHint();
    }

    // passed over is not a no: the hint may simply go unseen
    private void DropOffer()
    {
        if (_offer is null)
            return;

        _offer = null;
        UpdateWordHint();
    }

    // A key typed while a fix is offered: a space that ends a further word, or Enter, drops it.
    private void NoteKeyForOffer(char ch)
    {
        if (_offer is not { } offer)
            return;

        if (char.IsControl(ch) || (ch == ' ' && offer.Tail.Trim().Length > 0))
            DropOffer();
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
            DropOffer();
    }

    private void AcceptOffer(OfferedFix offer)
    {
        DropOffer();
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
        CountFix("taken", KindOf(offer.Phrase));
        RaiseCorrected(offer.Word, offer.Phrase.Corrected, offer.Source?.Target, offer.Phrase.TargetLayout);
        SwitchLayoutIfRequested(offer.Phrase.TargetLayout, offer.Phrase.TargetLayoutId);
        RaiseFixed(offer.Phrase.TargetLayout, offer.Phrase.TargetLayoutId);
    }

    // Where the hotkey's circle came to rest says what the user wanted: back to the typed word is a no to the fix
    // after Space; any other reading of one word is a choice.
    private void SettleCycle()
    {
        if (_cycle is not { Index: > 0 } cycle)
            return;

        var text = cycle.Current.Text.TrimEnd(' ');
        var typed = cycle.Typed.Trim();
        if (typed.Length == 0 || typed.Any(char.IsWhiteSpace))
            return;

        if (cycle.AutoFixed && text == typed)
            RejectFix(typed);
        else if (text == typed)
            _restored.Add(typed);
        else if (text != typed)
            Memory?.Chose(typed, new ChosenReading(text, cycle.Current.TargetLayoutId));
    }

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
