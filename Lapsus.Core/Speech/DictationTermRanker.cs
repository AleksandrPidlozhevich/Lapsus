using Lapsus.Core.Correction;

namespace Lapsus.Core.Speech;

public sealed class DictationTermRanker(ILocalLlm llm)
{
    public const double Margin = 3.0;

    private const string Context = "\n";

    public async Task<string> RankAsync(string text, IReadOnlyList<TermGuess> guesses, CancellationToken cancellationToken)
    {
        // Right to left, so the spans still to judge keep their offsets.
        foreach (var guess in guesses.OrderByDescending(g => g.Start))
        {
            var with = string.Concat(text.AsSpan(0, guess.Start), guess.Term, text.AsSpan(guess.Start + guess.Length));
            var scores = await llm.ScoreAsync(Context, [text, with], ends: true, cancellationToken).ConfigureAwait(false);
            if (scores is { Count: 2 } && scores[1] - scores[0] >= Margin)
                text = with;
        }
        return text;
    }
}
