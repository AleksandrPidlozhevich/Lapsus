using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;
using System.Text.RegularExpressions;
using static Lapsus.Core.Correction.WordSources;

namespace Lapsus.Core.Correction;

public sealed partial class LayoutCorrector : IPhraseCorrector
{
    // ln of list count.
    public const double DefaultPunctuationHeadStart = 1.7;

    private const int MaxSpellSuggestions = 12;

    private readonly WordScorer _scorer;
    private readonly WordExceptions _exceptions;
    private readonly WordReader _reader;
    private readonly bool _phraseContext;
    private readonly SpellChecker? _spell;

    // Null leaves the word after Space to the rules alone.
    internal LineWeights? Weights { get; init; } = LineWeights.Fitted;

    internal TimeSpan FormTime { get; init; } = TimeSpan.FromMilliseconds(300);

    public LayoutCorrector(
        SpellChecker? spellChecker, double switchThreshold = 0.15, WordExceptions? exceptions = null,
        bool phraseContext = true, double punctuationHeadStart = DefaultPunctuationHeadStart)
    {
        _scorer = new WordScorer(spellChecker);
        _exceptions = exceptions ?? new WordExceptions();
        _reader = new WordReader(_scorer, _exceptions, switchThreshold, punctuationHeadStart);
        _phraseContext = phraseContext;
        _spell = spellChecker;
    }

    public bool IsReady => _scorer.HasDictionaries;

    public bool SupportsLayoutCycle => true;

    public bool PreferAsync => false;

    public bool SupportsAutoMode => true;

    public bool ReadsShortWordsByLine => true;

    public bool Knows(Script script)
    {
        return _scorer.HasDictionaryFor(script);
    }

    public bool KnowsWord(string word, Script script)
    {
        return _scorer.IsListedWord(word, script);
    }

    public bool AcceptsSpelling(string word, Script script)
    {
        return _scorer.IsListedWord(word, script) || _scorer.IsLexiconForm(word, script);
    }

    public IReadOnlyList<(string Word, int Edits)> SpellSuggestions(string word, Script script)
    {
        return _scorer.SpellSuggestions(word, script, MaxSpellSuggestions);
    }

    public IReadOnlyList<string> Completions(string prefix, Script script, string? languageCode)
    {
        return _scorer.Completions(prefix, script, WordHint.MaxCompletions, languageCode);
    }

    public PhraseCorrection CorrectPhrase(string text)
    {
        if (string.IsNullOrEmpty(text))
            return new PhraseCorrection(text, text, false, null);

        return CorrectTokens(text, null, null, ch =>
        {
            var script = Scripts.Of(ch) ?? Script.Latin;
            return new WordSource(script, BundledMapFor(script), ScriptLayouts.CandidatesFor(script), null);
        });
    }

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
        return hints.Before is null
            ? Read(text, active, installed, candidates, preferred, hints)
            : WithinFormTime(() => Read(text, active, installed, candidates, preferred, hints),
                new PhraseCorrection(text, text, false, null));
    }

    private PhraseCorrection WithinFormTime(Func<PhraseCorrection> read, PhraseCorrection otherwise)
    {
        SpellChecker.FormTimeLeft = FormTime;
        try
        {
            return read();
        }
        catch (TimeoutException)
        {
            return otherwise;
        }
        finally
        {
            SpellChecker.FormTimeLeft = null;
        }
    }

    private PhraseCorrection Read(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred,
        CorrectionHints hints)
    {
        if (string.IsNullOrEmpty(text) || candidates.Count == 0)
            return new PhraseCorrection(text, text, false, null);

        if (_spell is not null && Weights is { } weights && !_exceptions.Contains(text) &&
            new LineDecoder(_spell, weights).Decode(text, active, installed, candidates, hints, ByRules) is { } decoded)
            return AskAboutATerm(decoded, hints);

        if (hints.Pressed && _spell is not null && Weights is { } fitted)
        {
            var ruled = ByRules();
            return WithinFormTime(() => new LineDecoder(_spell, fitted)
                .DecodeLine(text, active, installed, candidates, ruled, _exceptions.Contains), ruled);
        }

        return hints.OnlyByLine ? new PhraseCorrection(text, text, false, null) : AskAboutATerm(ByRules(), hints);

        // The hotkey may read a layout that is not installed; a fix nobody asked for may not.
        PhraseCorrection ByRules() => Rules() is var ruled && ruled.Changed && hints.Before is not null &&
                                      !installed.Any(l => l.Script is null || l.Script == Scripts.Dominant(ruled.Corrected))
            ? new PhraseCorrection(text, text, false, null)
            : ruled;

        PhraseCorrection Rules() => CorrectTokens(text, preferred, null, ch =>
        {
            var script = Scripts.Of(ch) ?? active.Script ?? Script.Latin;
            var (map, languageCode) = ResolveSource(script, active, installed, preferred);
            return new WordSource(script, map, candidates, languageCode);
        }, installed, hints);
    }

    // "csv" typed on purpose has the very keys of "сім".
    private static PhraseCorrection AskAboutATerm(PhraseCorrection read, in CorrectionHints hints)
    {
        return read.Changed && hints.Before is not null && hints.LineDirection is null &&
               Scripts.Dominant(read.Corrected) != Script.Latin &&
               EnglishTerms.All.Contains(WordScanner.TrimToLetters(read.Original, Script.Latin).ToLowerInvariant())
            ? read with { Doubtful = true }
            : read;
    }

    public PhraseCorrection CorrectPhrase(
        string text, Script sourceScript, KeyboardMap sourceMap,
        IReadOnlyList<LayoutCandidate> candidates, KeyboardLayout? preferred = null,
        string? sourceLanguageCode = null)
    {
        if (string.IsNullOrEmpty(text) || candidates.Count == 0)
            return new PhraseCorrection(text, text, false, null);

        var source = new WordSource(sourceScript, sourceMap, candidates, sourceLanguageCode);
        return CorrectTokens(text, preferred, sourceLanguageCode, _ => source);
    }

    private PhraseCorrection CorrectTokens(
        string text, KeyboardLayout? preferred, string? phraseSourceLanguageCode,
        Func<char, WordSource> sourceFor,
        IReadOnlyList<LayoutSource>? installed = null,
        CorrectionHints hints = default)
    {
        if (hints.KeysOnly)
            return CorrectTokensAsTyped(text, preferred, phraseSourceLanguageCode, sourceFor, installed, hints);

        // Caps Lock first: a capital inside a word reads as a name.
        var read = CorrectTokensAsTyped(
            CapsSlip.UndoCapsLock(text, _exceptions.Contains), preferred, phraseSourceLanguageCode, sourceFor,
            installed, hints);
        var corrected = CapsSlip.UndoDoubleCapitals(read.Corrected, word =>
            !_exceptions.Contains(word) && Scripts.Dominant(word) is { } script &&
            (_scorer.IsListedWord(word, script) || _scorer.IsLexiconForm(word, script)));

        return read with
        {
            Original = text,
            Corrected = corrected,
            Changed = read.Changed || !string.Equals(corrected, text, StringComparison.Ordinal)
        };
    }

    private PhraseCorrection CorrectTokensAsTyped(
        string text, KeyboardLayout? preferred, string? phraseSourceLanguageCode,
        Func<char, WordSource> sourceFor,
        IReadOnlyList<LayoutSource>? installed,
        CorrectionHints hints)
    {
        // A known direction already says more than the words before.
        var before = _phraseContext && hints.LineDirection is null ? hints.Before : null;
        var context = new PhraseContext(
            _scorer,
            (token, source, script) => _reader.ReadAsOneWord(token, source, preferred, script),
            _reader.FixInOwnScript,
            hints.LineDirection,
            hints.KeysOnly);

        // Before WordScanner, which would split a listed chunk at a non-letter key.
        List<TextSpan> excluded = [.. _exceptions.ChunkSpans(text) ?? [], .. Addresses(text)];

        IReadOnlyList<TokenReading> readings = ReadTokens(
            text, preferred, phraseSourceLanguageCode, sourceFor, installed, excluded.Count > 0 ? excluded : null, hints.KeysOnly, hints.TypoOnly);
        var lead = 0;
        var doubtful = false;
        if (_phraseContext)
        {
            if (!string.IsNullOrWhiteSpace(before))
                foreach (var reading in ReadTokens(before, preferred, phraseSourceLanguageCode, sourceFor, installed,
                             [new TextSpan(0, before.Length)], hints.KeysOnly, hints.TypoOnly))
                {
                    context.Add(reading);
                    lead++;
                }

            foreach (var reading in readings)
                context.Add(reading);

            context.TypedAfter = lead > 0 ? lead : null;
            readings = context.Revise();
            if (lead > 0)
            {
                doubtful = context.WeighTwin(lead);
                readings = readings.Skip(lead).ToList();
            }
        }

        var phrase = PhraseEmitter.Emit(_scorer, text, readings, preferred, excluded.Count > 0 ? excluded : null) with { Doubtful = doubtful };
        if (lead == 0 || phrase.Changed)
            return phrase;

        // The line overruled what the word alone reads as: a term, or a slip worth asking about.
        var alone = CorrectTokensAsTyped(
            text, preferred, phraseSourceLanguageCode, sourceFor, installed, hints with { Before = null });
        return alone.Changed ? alone with { Doubtful = true } : phrase;
    }

    private List<TokenReading> ReadTokens(
        string text, KeyboardLayout? preferred, string? phraseSourceLanguageCode,
        Func<char, WordSource> sourceFor,
        IReadOnlyList<LayoutSource>? installed,
        IReadOnlyList<TextSpan>? excluded,
        bool keysOnly,
        bool typoOnly)
    {
        var readings = new List<TokenReading>();
        var excludedMask = excluded is null ? null : TextSpans.BuildMask(text.Length, excluded);
        var verbatimStart = -1;
        var i = 0;

        void OpenVerbatim(int at)
        {
            if (verbatimStart < 0)
                verbatimStart = at;
        }

        void CloseVerbatim(int end)
        {
            if (verbatimStart < 0)
                return;

            readings.Add(TokenReading.Verbatim(text[verbatimStart..end]));
            verbatimStart = -1;
        }

        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                OpenVerbatim(i++);
                continue;
            }

            var atChunkStart = i == 0 || char.IsWhiteSpace(text[i - 1]);
            if (!typoOnly && atChunkStart &&
                LetterlessChunkEnd(text, i, sourceFor, installed, excludedMask) is { } chunkEnd)
            {
                CloseVerbatim(i);
                var chunk = text[i..chunkEnd];
                var chunkSource = KeysSource(chunk, sourceFor, installed) with { LanguageCode = phraseSourceLanguageCode };
                chunkSource = chunkSource with
                {
                    Candidates = EnsureOppositeScriptCandidates(chunkSource.Script, chunkSource.Candidates, installed)
                };
                readings.Add(new TokenReading(
                    chunk, chunkSource, 0.0, 0.0, ScoredWord.AsTyped(chunk, 0.0), chunkSource.Script, true));
                i = chunkEnd;
                continue;
            }

            var firstLetter = WordScanner.IndexOfFirstLetter(text, i);
            if (firstLetter < 0)
            {
                OpenVerbatim(i++);
                continue;
            }

            var raw = sourceFor(text[firstLetter]);
            var source = raw with
            {
                Candidates = typoOnly
                    ? Array.Empty<LayoutCandidate>()
                    : EnsureOppositeScriptCandidates(raw.Script, raw.Candidates, installed),
                LanguageCode = raw.LanguageCode ?? phraseSourceLanguageCode
            };

            var wordStart = i;
            var scan = i;
            while (scan < firstLetter &&
                   (WordScanner.CarriesLetterElsewhere(text[scan], source.Map, source.Candidates) ||
                    WordScanner.AccentsTheNextLetter(text, scan, source.Map, source.Candidates)))
                scan++;

            if (scan < firstLetter)
            {
                OpenVerbatim(wordStart);
                i = scan + 1;
                continue;
            }

            i = WordScanner.EndOfLayoutWord(text, firstLetter, source.Script, source.Map, source.Candidates);
            i = _reader.EndOfContraction(text, wordStart, i, source);

            var inExcludedChunk = excludedMask is not null && excludedMask[firstLetter];
            ScoredWord best;
            if (inExcludedChunk)
            {
                var asTyped = text[wordStart..i];
                best = ScoredWord.AsTyped(asTyped, _scorer.Score(asTyped, source.Script, source.LanguageCode));
            }
            else if (ScoreOfKnownCompound(text, firstLetter, source) is { } known)
            {
                best = ScoredWord.AsTyped(text[wordStart..i], known);
            }
            else
            {
                best = _reader.CorrectWord(text[wordStart..i], source, preferred, keysOnly);

                // Without other layouts to read, a guessed or split spelling only turns a word into noise.
                if (typoOnly && best.Changed &&
                    !WordScorer.IsDictionaryHit(_scorer.Score(best.Text, source.Script, source.LanguageCode)))
                {
                    var typedAsIs = text[wordStart..i];
                    best = ScoredWord.AsTyped(typedAsIs, _scorer.Score(typedAsIs, source.Script, source.LanguageCode));
                }

                if (best.Edits > 0 && IsPartOfAName(text, wordStart, i))
                    best = ScoredWord.AsTyped(text[wordStart..i], _scorer.Score(text[wordStart..i], source.Script, source.LanguageCode));

                (best, i) = _reader.ExtendOverTrailingRun(text, wordStart, i, best, source, preferred);
            }

            CloseVerbatim(wordStart);

            var typed = text[wordStart..i];
            var baseline = best.Changed
                ? _scorer.Score(typed, source.Script, source.LanguageCode)
                : best.Score;

            readings.Add(new TokenReading(
                typed, source, baseline, _scorer.FrequencyOf(typed, source.Script), best,
                Scripts.Dominant(best.Text) ?? source.Script, true,
                inExcludedChunk || _exceptions.Contains(typed)));
        }

        CloseVerbatim(text.Length);
        return readings;
    }

    private static IEnumerable<TextSpan> Addresses(string text)
    {
        return Address().Matches(text).Select(m => new TextSpan(m.Index, m.Length, true));
    }

    [GeneratedRegex(@"(?<!\S)(?:[a-z][a-z0-9+.-]*://\S+|www\.\S+|[a-z0-9._%+-]+@[a-z0-9-]+(?:\.[a-z0-9-]+)+\S*)", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    // "file.txt", "docs/readme": a part of a name is no slip of a word.
    private static bool IsPartOfAName(string text, int start, int end)
    {
        return (start > 1 && Joins(text[start - 1]) && char.IsLetterOrDigit(text[start - 2])) ||
               (end + 1 < text.Length && Joins(text[end]) && char.IsLetterOrDigit(text[end + 1]));

        static bool Joins(char ch) => ch is '.' or '/' or '\\' or '_' or '@';
    }

    // Half of a listed "по-українськи" is no word of its own and must not be respelled.
    private double? ScoreOfKnownCompound(string text, int at, WordSource source)
    {
        var (start, end) = (at, at);
        while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;

        var compound = WordScanner.TrimToLetters(text[start..end], source.Script);
        if (!compound.Contains('-'))
            return null;

        var score = _scorer.Score(compound, source.Script, source.LanguageCode);
        return WordScorer.IsDictionaryHit(score) ? score : null;
    }

    private (KeyboardMap Map, string? LanguageCode) ResolveSource(
        Script wordScript, LayoutSource active, IReadOnlyList<LayoutSource> installed, KeyboardLayout? preferred)
    {
        if (active.Script == wordScript)
            return (active.Map, active.LanguageCode);

        foreach (var layout in installed)
            if (layout.Script == wordScript)
                return (layout.Map, layout.LanguageCode);

        return (BundledMapFor(wordScript, preferred), null);
    }

    private KeyboardMap BundledMapFor(Script script, KeyboardLayout? preferred = null)
    {
        if (preferred is { } p && ScriptLayouts.ScriptOf(p) == script)
            return ScriptLayouts.MapFor(p);

        foreach (var code in _scorer.LanguagesFor(script))
            if (LayoutLanguage.ToKeyboardLayout(code) is { } fromDict)
                return ScriptLayouts.MapFor(fromDict);

        return ScriptLayouts.FallbackMapFor(script);
    }
}
