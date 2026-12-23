using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Lapsus.Input;

internal abstract partial class InputBackendBase<TFocus>
{
    public WordPairs? Pairs { get; set; }

    // a line's last word is never learned, Enter resets the buffer first
    private void LearnPair(WordPairs pairs)
    {
        var words = _buffer.Segment.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 3 && !_buffer.Segment.EndsWith(' '))
            pairs.Note(words[^3], words[^2]);
    }

    // A line ended: what stands in it is what the user meant, after every fix and hotkey press. A word the brain
    // would still change is no evidence; one whose fix the user keeps taking back goes on the leave-alone list.
    private void LearnKeptWords(WordPairs pairs, string line)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(TrimToLetters)
            .Where(word => word.Length > 0)
            .ToArray();
        if (words.Length == 0 || (PasswordMayGoUnseen && !line.Trim().Contains(' ')))
            return;

        // Off the UI thread, as the fix after Space asks ahead: a line's words must not hold up the next keys.
        var (active, all) = ReadLayouts();
        LearningKeptWords = Task.Run(() =>
        {
            try
            {
                // The model is left out: a dictionary's word on whether the word stands is enough.
                for (var i = 0; i < words.Length; i++)
                {
                    var before = string.Concat(words[Math.Max(0, i - MaxWordsBefore)..i].Select(w => w + " "));
                    var hints = new CorrectionHints(Budget: TimeSpan.Zero, Before: before);
                    if (CorrectWith(words[i], active, all, hints) is { Changed: false } or { Doubtful: true })
                        pairs.NoteKept(words[i]);
                }
            }
            catch (Exception ex)
            {
                RaiseDiagnosticFormat("Diag_CorrectionFailed", ex.Message);
            }
        });
    }

    // the field in focus cannot be asked whether it is a password; a line of one word there may be one
    protected virtual bool PasswordMayGoUnseen => false;

    internal Task LearningKeptWords { get; private set; } = Task.CompletedTask;

    // "goat," and "(goat" are the word goat.
    private static string TrimToLetters(string word)
    {
        var start = 0;
        var end = word.Length;
        while (start < end && !char.IsLetter(word[start]))
            start++;
        while (end > start && !char.IsLetter(word[end - 1]))
            end--;
        return word[start..end];
    }

    // Shows in the badge in place of a word hint, and Tab takes it.
    private const string OfferMark = "→ ";

    public bool WordHints { get; set; }

    public event EventHandler<string?>? WordHintChanged;

    private string? _wordHint;

    private volatile string? _wordHintRest;

    protected bool WordHintShowing => _wordHintRest is not null || _offer is not null;

    private void UpdateWordHint()
    {
        var typed = 0;
        // An offered fix holds the badge and Tab; no hint competes with it.
        var hint = _offer is { } offer ? OfferMark + offer.Phrase.Corrected
            : WordHints ? NextWordHint(out typed)
            : null;
        _wordHintRest = _offer is null ? hint?[typed..] : null;
        if (hint == _wordHint)
            return;

        _wordHint = hint;
        WordHintChanged?.Invoke(this, hint);
    }

    private string? NextWordHint(out int typed)
    {
        typed = 0;
        if (!Corrector.IsReady || _pendingAutoFixes.Count > 0)
            return null;

        var segment = _buffer.Segment;
        var space = segment.LastIndexOf(' ');
        var partial = segment[(space + 1)..];
        var previous = space < 0 ? null : LastWord(segment[..space]);
        if ((partial.Length > 0 && !char.IsLetter(partial[0])) ||
            !partial.All(c => char.IsLetter(c) || c is '\'' or '’' or 'ʼ') || (partial.Length == 0 && previous is null) ||
            Scripts.Dominant(partial.Length > 0 ? partial : previous!) is not { } script)
            return null;

        var completions = partial.Length < WordHint.MinPrefix ? []
            : Corrector.Completions(partial, script,
                ActiveInstalledLayout() is { } active && active.Script == script ? active.LanguageCode : null);
        var hint = WordHint.For(previous, partial, completions, Pairs);
        if (hint is null || AutoFixOffHere())
            return null;

        typed = partial.Length;
        return hint;
    }

    private static string? LastWord(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();

    protected void AcceptWordHint()
    {
        if (_offer is { } offer)
        {
            AcceptOffer(offer);
            return;
        }

        var rest = _wordHintRest;
        if (rest is null || TypingBlockedReason() is not null)
        {
            TryInject(0, "\t");
            ResetTypingBuffer();
            return;
        }

        var text = rest + " ";
        EndCorrectionCycle();
        if (TryInject(0, text))
            AppendCapturedText(text);
    }
}
