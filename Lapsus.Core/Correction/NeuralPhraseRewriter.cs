using Lapsus.Core.Layout;

namespace Lapsus.Core.Correction;

public sealed class NeuralPhraseRewriter : IPhraseCorrector
{
    private readonly ILocalLlm _llm;
    private readonly IPhraseCorrector? _adviser;
    private readonly ReadingRanker _ranker;
    private readonly TimeSpan _baseBudget;

    private static readonly TimeSpan DefaultBudget = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan BudgetPerWord = TimeSpan.FromMilliseconds(100);

    public NeuralPhraseRewriter(
        ILocalLlm llm,
        IPhraseCorrector? adviser = null,
        WordExceptions? exceptions = null,
        TimeSpan? budget = null,
        IReadOnlySet<string>? spellingLanguages = null)
    {
        _llm = llm ?? throw new ArgumentNullException(nameof(llm));
        _adviser = adviser;
        _ranker = new ReadingRanker(llm, adviser, exceptions, spellingLanguages);
        _baseBudget = budget ?? DefaultBudget;
    }

    public bool IsReady => _llm.IsLoaded || AdviserStandsIn;

    public bool SupportsLayoutCycle => _llm.IsLoaded || _adviser is { SupportsLayoutCycle: true };

    public bool PreferAsync => true;

    public bool SupportsAutoMode => _llm.IsLoaded || _adviser is { SupportsAutoMode: true };

    public bool ReadsShortWordsByLine => _adviser is { ReadsShortWordsByLine: true };

    public bool Knows(Script script)
    {
        return _adviser?.Knows(script) ?? false;
    }

    public bool KnowsWord(string word, Script script)
    {
        return _adviser?.KnowsWord(word, script) ?? false;
    }

    public IReadOnlyList<(string Word, int Edits)> SpellSuggestions(string word, Script script)
    {
        return _adviser?.SpellSuggestions(word, script) ?? [];
    }

    public IReadOnlyList<string> Completions(string prefix, Script script, string? languageCode)
    {
        return _adviser?.Completions(prefix, script, languageCode) ?? [];
    }

    private bool AdviserStandsIn => !_llm.IsLoaded && _adviser is { IsReady: true };

    public PhraseCorrection CorrectPhrase(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred = null)
    {
        return CorrectPhrase(text, active, installed, candidates, preferred, default);
    }

    public PhraseCorrection CorrectPhrase(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred,
        CorrectionHints hints)
    {
        if (string.IsNullOrEmpty(text))
            return new PhraseCorrection(text, text, false, null);

        _llm.KeepAwake();

        if (AdviserStandsIn)
            return _adviser!.CorrectPhrase(text, active, installed, candidates, preferred, hints);

        if (!_llm.IsLoaded)
            return new PhraseCorrection(text, text, false, null);

        var advice = Advice(text, active, installed, candidates, preferred, hints);
        var fallback = advice?.Correction ?? new PhraseCorrection(text, text, false, null);

        if (fallback.Changed && !string.IsNullOrWhiteSpace(hints.Before) && hints.Budget != TimeSpan.Zero && IsOneWord(text) &&
            (fallback.Doubtful || (!hints.KeysOnly && !IsKeysAlone(fallback, active, candidates))))
            return SettleInLine(fallback, active, installed, candidates, preferred, hints);

        // With typo fixes off only the dictionary may answer: the model respells too.
        if (hints.KeysOnly || hints.OnlyByLine || hints.Budget == TimeSpan.Zero)
            return fallback;

        var judgesEverything = JudgesEveryReading(active, candidates);

        var trusted = advice is { } candidate &&
                      (judgesEverything || candidate.Correction.TargetLayout is not null)
            ? advice
            : null;

        if (trusted is { } certain && IsOneWord(text) && judgesEverything)
            return certain.Correction;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(hints.Cancellation);
        budget.CancelAfter(hints.Budget ?? _baseBudget + BudgetPerWord * PhraseChunks.Of(text).Count);
        try
        {
            var answer = AskTheModel(text, active, installed, candidates, preferred, advice, trusted, budget.Token);
            return hints.TypoOnly && answer.SwitchesLayout ? fallback : answer;
        }
        catch (OperationCanceledException) when (!hints.Cancellation.IsCancellationRequested)
        {
            return fallback;
        }
    }

    // In nats, measured on natural sentences and on terms no list has: below the first, html turned into a common word.
    private const double LeadOverATerm = 9.0;

    private const double LeadOverAnotherGuess = 2.0;

    private const int MaxLettersOfABareAcronym = 3;

    // The words before choose among the readings of the one just typed.
    private PhraseCorrection SettleInLine(
        in PhraseCorrection advice, LayoutSource active, IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates, KeyboardLayout? preferred, CorrectionHints hints)
    {
        var typed = advice.Original;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(hints.Cancellation);
        budget.CancelAfter(hints.Budget ?? _baseBudget);
        IReadOnlyList<Reading>? weighed;
        try
        {
            weighed = _ranker.Weigh(
                typed, hints.Before!, advice.Corrected, respell: !hints.KeysOnly, active, installed,
                hints.TypoOnly ? [] : candidates, budget.Token);
        }
        catch (OperationCanceledException) when (!hints.Cancellation.IsCancellationRequested)
        {
            return advice;
        }

        if (weighed is null)
            return advice;

        double WeightOf(string reading) =>
            weighed.Where(r => r.Text == reading).Select(r => r.Prior).DefaultIfEmpty(double.NegativeInfinity).Max();

        var ranked = weighed.OrderByDescending(r => r.Prior).ToList();
        var best = ranked[0];
        if (!advice.Doubtful)
            return best.Text == typed || best.Text == advice.Corrected ||
                   best.Prior - WeightOf(advice.Corrected) < LeadOverAnotherGuess || !MovesOnlyIntoKnownWords(typed, best.Text)
                ? advice
                : Answer(best.Text, false);

        if (best.Text == typed)
            return new PhraseCorrection(typed, typed, false, null);

        var known = Scripts.Dominant(typed) is { } script && KnowsWord(typed, script);
        var sure = best.Prior - WeightOf(typed) >= (known ? WordReadingsBuilder.KnownBias : LeadOverATerm) &&
                   ranked.Skip(1).All(r => best.Prior - r.Prior >= LeadOverAnotherGuess) &&
                   (known || !IsBareAcronym(typed)) && MovesOnlyIntoKnownWords(typed, best.Text);
        return Answer(best.Text, !sure);

        PhraseCorrection Answer(string reading, bool doubtful)
        {
            var (target, targetId) = ModelAnswers.ResolveTarget(typed, reading, active, candidates, preferred);
            return new PhraseCorrection(typed, reading, true, target, targetId, Doubtful: doubtful);
        }
    }

    private static bool IsBareAcronym(string word)
    {
        return word.Length <= MaxLettersOfABareAcronym && word.All(char.IsAsciiLetter) &&
               word.AsSpan().IndexOfAny("aeiouyAEIOUY") < 0;
    }

    private static bool IsKeysAlone(
        in PhraseCorrection phrase, LayoutSource active, IReadOnlyList<LayoutCandidate> candidates)
    {
        foreach (var candidate in candidates)
            if (LayoutTranscoder.Transcode(phrase.Original, active.Map, candidate.Map) == phrase.Corrected)
                return true;

        return false;
    }

    private PhraseCorrection AskTheModel(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred,
        (PhraseCorrection Correction, string Text)? advice,
        (PhraseCorrection Correction, string Text)? trusted,
        CancellationToken cancellationToken)
    {
        var ranked = _ranker.Rank(text, active, installed, candidates, advice?.Correction.Corrected, cancellationToken);
        if (ranked is { } answered)
            return FromRanking(text, answered.Text, active, candidates, preferred, advice, trusted);

        return advice?.Correction ?? new PhraseCorrection(text, text, false, null);
    }

    private PhraseCorrection FromRanking(
        string text,
        string ranked,
        LayoutSource active,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred,
        (PhraseCorrection Correction, string Text)? advice,
        (PhraseCorrection Correction, string Text)? trusted)
    {
        if (advice is { } dictionary && ranked == dictionary.Correction.Corrected)
            return dictionary.Correction;

        if (ranked == text)
            return new PhraseCorrection(text, text, false, null);

        if (!ModelAnswers.WritesOnlyTypableScripts(text, ranked, active, candidates) || !MovesOnlyIntoKnownWords(text, ranked))
            return trusted?.Correction ?? new PhraseCorrection(text, text, false, null);

        var (target, targetId) = ModelAnswers.ResolveTarget(text, ranked, active, candidates, preferred);
        return new PhraseCorrection(text, ranked, true, target, targetId);
    }


    // On a phonetic layout the remap of correct English is a transliteration the model happily picks.
    private bool MovesOnlyIntoKnownWords(string text, string rewritten)
    {
        if (_adviser is not { IsReady: true } adviser)
            return true;

        var typed = PhraseChunks.Of(text);
        var answered = PhraseChunks.Of(rewritten);
        var whole = Scripts.Dominant(text);
        for (var i = 0; i < answered.Count; i++)
        {
            var word = rewritten.Substring(answered[i].Start, answered[i].Length);
            var from = typed.Count == answered.Count
                ? Scripts.Dominant(text.Substring(typed[i].Start, typed[i].Length))
                : whole;

            if (Scripts.Dominant(word) is not { } into || into == from || !adviser.Knows(into))
                continue;

            if (!adviser.KnowsWord(word, into))
                return false;
        }

        return true;
    }

    private (PhraseCorrection Correction, string Text)? Advice(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred,
        CorrectionHints hints)
    {
        if (_adviser is null || !_adviser.IsReady)
            return null;

        var correction = _adviser.CorrectPhrase(text, active, installed, candidates, preferred, hints);
        if (!correction.Changed)
            return null;

        var trimmed = correction.Corrected.Trim();
        return trimmed.Length == 0 || string.Equals(trimmed, text.Trim(), StringComparison.Ordinal)
            ? null
            : (correction, trimmed);
    }

    private bool JudgesEveryReading(LayoutSource active, IReadOnlyList<LayoutCandidate> candidates)
    {
        if (_adviser is not { IsReady: true } adviser)
            return false;

        if (active.Script is { } typed && !adviser.Knows(typed))
            return false;

        foreach (var candidate in candidates)
            if (!adviser.Knows(candidate.ScoringScript))
                return false;

        return true;
    }

    private static bool IsOneWord(string text)
    {
        var trimmed = text.AsSpan().Trim();
        foreach (var ch in trimmed)
            if (char.IsWhiteSpace(ch))
                return false;

        return trimmed.Length > 0;
    }

    public static (KeyboardLayout? Target, string? LayoutId) ResolveTarget(
        string original, string corrected, LayoutSource active, IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred) =>
        ModelAnswers.ResolveTarget(original, corrected, active, candidates, preferred);
}
