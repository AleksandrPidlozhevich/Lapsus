using Lapsus.Core.Layout;
using WeCantSpell.Hunspell;
using SymSpellEngine = SymSpell;

namespace Lapsus.Core.Spelling;

// LookupOnly: a list too short to respell from; its words are known, but a word it lacks is no typo of one it has.
public readonly record struct DictionarySource(
    string Code, string Path, Script Script, string? WordFormsPath = null, bool LookupOnly = false);

public sealed partial class SpellChecker
{
    // Don't cut to 1 for short words: false crossings come from keys, not two-edit fixes.
    public const int MaxEditDistance = 2;

    public const int DefaultSuggestionIndexSize = 100_000;

    private readonly Dictionary<string, WordList> _lexiconByLanguage = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Script, List<WordList>> _lexiconsByScript = new();

    private readonly Dictionary<string, LoadedDictionary> _byLanguage = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Script, List<LoadedDictionary>> _byScript = new();
    private readonly Dictionary<Script, List<string>> _codesByScript = new();
    private readonly bool _ngrams;
    private readonly bool _clitics;

    public SpellChecker() : this([])
    {
    }

    public SpellChecker(IEnumerable<DictionarySource> sources, bool ngrams = true, bool clitics = true,
        int suggestionIndexSize = DefaultSuggestionIndexSize, bool lexicon = true,
        int? minLexiconLetters = null)
    {
        _ngrams = ngrams;
        _clitics = clitics;
        _minLexiconLetters = minLexiconLetters;
        var read = sources.ToArray().AsParallel().AsOrdered().Select(source =>
        (
            Source: source,
            Ok: DictionaryFiles.TryLoad(source.Path, source.Script, source.Code, suggestionIndexSize, out var loaded),
            Loaded: loaded,
            Words: lexicon && source.WordFormsPath is { } wordForms ? DictionaryFiles.TryLoadLexicon(wordForms) : null,
            // How a word of it looks is judged by the model of its full list, not of these few words: n-grams of
            // 3,000 English words flipped "repo" to куда.
            BuiltIn: source.LookupOnly ? CharNgramModel.BuiltInFor(source.Code) : null
        )).ToList();

        // Typo indexes after the lists: built during the load they fight it for CPU and GC.
        var indexes = read.Where(r => r.Ok && !r.Source.LookupOnly && !r.Loaded.Index.IsValueCreated)
            .Select(r => r.Loaded.Index).ToArray();
        if (indexes.Length > 0)
            ThreadPool.QueueUserWorkItem(_ => Parallel.ForEach(indexes, index => _ = index.Value));

        var marked = read.Where(r => r.Ok && !r.Source.LookupOnly).Select(r => r.Loaded.Marked).OfType<Lazy<Dictionary<string, string>>>().ToArray();
        ThreadPool.QueueUserWorkItem(_ => Array.ForEach(marked, words => _ = words.Value));

        foreach (var (source, ok, loaded, words, builtIn) in read)
        {
            if (!ok)
                continue;

            if (words is not null)
            {
                _lexiconByLanguage[source.Code] = words;
                if (!_lexiconsByScript.TryGetValue(source.Script, out var lexicons))
                    _lexiconsByScript[source.Script] = lexicons = [];
                lexicons.Add(words);
            }

            var dictionary = source.LookupOnly ? loaded with { Ngrams = builtIn, LookupOnly = true } : loaded;

            _byLanguage[source.Code] = dictionary;
            if (!_byScript.TryGetValue(source.Script, out var engines))
                _byScript[source.Script] = engines = [];
            engines.Add(dictionary);

            if (!_codesByScript.TryGetValue(source.Script, out var codes))
                _codesByScript[source.Script] = codes = [];
            codes.Add(source.Code);
        }
    }

    public bool HasDictionaries => _byLanguage.Count > 0;

    public CharNgramModel? NgramsOf(string languageCode)
    {
        return _byLanguage.TryGetValue(languageCode, out var loaded) ? loaded.Ngrams : null;
    }

    public bool HasLexicon(string languageCode)
    {
        return _lexiconByLanguage.ContainsKey(languageCode);
    }

    public bool Has(Script script)
    {
        return _byScript.TryGetValue(script, out var engines) && engines.Count > 0;
    }

    // A list that can vouch for a word it lacks being no word of the script; a lookup-only one cannot.
    public bool HasFullList(Script script)
    {
        return _byScript.TryGetValue(script, out var engines) && engines.Exists(l => !l.LookupOnly);
    }

    public bool HasNgrams(Script script)
    {
        if (!_ngrams || !_byScript.TryGetValue(script, out var engines))
            return false;

        foreach (var loaded in engines)
            if (loaded.Ngrams is not null)
                return true;

        return false;
    }

    public double Naturalness(string word, Script script, string? languageCode = null)
    {
        if (!_ngrams || string.IsNullOrEmpty(word))
            return 0.0;

        var best = 0.0;
        foreach (var loaded in EnginesFor(languageCode, script))
        {
            if (loaded.Ngrams is null)
                continue;

            var score = loaded.Ngrams.Score(loaded.Key(word));
            if (score > best)
                best = score;
        }

        return best;
    }

    public double? Plausibility(string word, Script script, string? languageCode = null)
    {
        if (!_ngrams || string.IsNullOrEmpty(word))
            return null;

        double? best = null;
        foreach (var loaded in EnginesFor(languageCode, script))
            if (loaded.Ngrams is { } model && model.Plausibility(loaded.Key(word)) is var score && (best is null || score > best))
                best = score;

        return best;
    }

    public double? LanguageFit(string word, Script script, string languageCode)
    {
        if (!_ngrams || string.IsNullOrEmpty(word) ||
            !_byLanguage.TryGetValue(languageCode, out var loaded) || loaded.Ngrams is null)
            return null;

        return loaded.Ngrams.AverageLogProb(loaded.Key(word));
    }

    public double LogCount(string word, Script script, string? languageCode = null)
    {
        if (string.IsNullOrEmpty(word))
            return 0.0;

        var best = 0.0;
        foreach (var loaded in EnginesFor(languageCode, script))
            if (loaded.CountOf(word) is { } count && Math.Log(1 + count) > best)
                best = Math.Log(1 + count);

        return best;
    }

    public bool HasFullListOf(string languageCode)
    {
        return _byLanguage.TryGetValue(languageCode, out var loaded) && !loaded.LookupOnly;
    }

    // ln of how often the language uses the word; null for one no list of it holds. Not counted: only the word
    // forms or a stem under a prefix know it.
    public double? LogProbability(string word, string languageCode, out bool counted)
    {
        counted = false;
        if (word.Length == 0 || !_byLanguage.TryGetValue(languageCode, out var loaded))
            return null;

        const double uncounted = 0.5;
        if (loaded.CountOf(word) is { } count)
        {
            counted = true;
            return Math.Log(count + uncounted) - loaded.LogTotal;
        }

        counted = _byScript[loaded.Script].Exists(l => l.LookupOnly && l.CountOf(word) is not null);
        return counted || IsLexiconWord(word, loaded.Script, languageCode, typedInScript: true) ||
               IsKnownStem(word, loaded.Script, languageCode, out _)
            ? Math.Log(uncounted) - loaded.LogTotal
            : null;
    }

    public bool IsKnownInLanguage(string word, string languageCode)
    {
        if (string.IsNullOrEmpty(word) || !_byLanguage.TryGetValue(languageCode, out var loaded))
            return false;

        return loaded.CountOf(word) is not null;
    }

    public IReadOnlyList<string> LanguagesFor(Script script)
    {
        return _codesByScript.TryGetValue(script, out var codes) ? codes : [];
    }

    public bool IsKnownWord(string word, Script script, string? languageCode = null)
    {
        if (string.IsNullOrEmpty(word))
            return false;

        foreach (var loaded in EnginesFor(languageCode, script))
            if (loaded.CountOf(word) is not null)
                return true;

        return false;
    }

    public const int DefaultMinLexiconLetters = 4;

    public const int DefaultMinAbjadLexiconLetters = 5;

    private readonly int? _minLexiconLetters;

    public static int MinLexiconLetters(Script script)
    {
        return Scripts.IsAbjad(script) ? DefaultMinAbjadLexiconLetters : DefaultMinLexiconLetters;
    }

    public bool IsLexiconWord(string word, Script script, string? languageCode = null, bool typedInScript = false)
    {
        var floor = _minLexiconLetters ?? (typedInScript ? DefaultMinLexiconLetters : MinLexiconLetters(script));
        if (string.IsNullOrEmpty(word) || word.Length < floor)
            return false;

        if (languageCode is not null)
            return _lexiconByLanguage.TryGetValue(languageCode, out var own) && LookupKeys.InLexicon(own, word);

        if (!_lexiconsByScript.TryGetValue(script, out var lexicons))
            return false;

        foreach (var lexicon in lexicons)
            if (LookupKeys.InLexicon(lexicon, word))
                return true;

        return false;
    }

    public bool IsKnownStem(string word, Script script, string? languageCode, out double frequency)
    {
        frequency = 0.0;
        if (!_clitics || string.IsNullOrEmpty(word) || !(Scripts.IsAbjad(script) || script == Script.Hangul))
            return false;

        foreach (var stem in WordAffixes.Stems(LookupKeys.For(word, script), script))
            foreach (var loaded in EnginesFor(languageCode, script))
            {
                if (loaded.CountOf(stem) is not { } count)
                    continue;

                frequency = loaded.Normalise(count);
                return true;
            }

        return false;
    }

    public double Frequency(string word, Script script, string? languageCode = null)
    {
        if (string.IsNullOrEmpty(word))
            return 0.0;

        var best = 0.0;
        foreach (var loaded in EnginesFor(languageCode, script))
        {
            if (loaded.CountOf(word) is not { } count)
                continue;

            var frequency = loaded.Normalise(count);
            if (frequency > best)
                best = frequency;
        }

        return best;
    }

    public double FrequencyInLanguage(string word, string languageCode)
    {
        if (string.IsNullOrEmpty(word) || !_byLanguage.TryGetValue(languageCode, out var loaded))
            return 0.0;

        return loaded.CountOf(word) is { } count ? loaded.Normalise(count) : 0.0;
    }

    public const double SlipWeight = 0.35;

    public bool TryCorrect(string word, Script script, out string suggestion, out int distance,
        string? languageCode = null, KeyboardMap? map = null)
    {
        suggestion = word;
        distance = 0;

        if (word.Length < 2)
            return false;

        string? bestTerm = null;
        LoadedDictionary bestIn = default;
        var bestDistance = int.MaxValue;
        var bestFrequency = 0.0;

        foreach (var loaded in EnginesFor(languageCode, script))
        {
            if (loaded.LookupOnly)
                continue;

            var hits = loaded.Engine.Lookup(loaded.Key(word),
                map is null ? SymSpellEngine.Verbosity.Top : SymSpellEngine.Verbosity.Closest, MaxEditDistance);
            if (hits.Count == 0)
                continue;

            var top = hits[0];
            var frequency = loaded.Normalise(top.count);
            if (map is not null)
            {
                frequency -= SlipWeight * Correction.TypoCost.Between(word, top.term, map);
                foreach (var hit in hits.Skip(1))
                {
                    var rank = loaded.Normalise(hit.count) -
                               SlipWeight * Correction.TypoCost.Between(word, hit.term, map);
                    if (rank > frequency)
                    {
                        top = hit;
                        frequency = rank;
                    }
                }
            }

            // Strict ">" so equal distance keeps the language's own list, not load order.
            if (top.distance < bestDistance ||
                (top.distance == bestDistance && frequency > bestFrequency))
            {
                bestDistance = top.distance;
                bestFrequency = frequency;
                bestTerm = top.term;
                bestIn = loaded;
            }
        }

        if (bestTerm is not null)
            bestTerm = Written(bestIn, bestTerm, word);

        if (bestDistance > 1 && LexiconFix(word, script, languageCode, map) is { } form)
        {
            bestTerm = form;
            bestDistance = 1;
        }

        if (bestTerm is null)
            return false;

        suggestion = LookupKeys.RestoreLeadingCase(word, bestTerm);
        distance = bestDistance;
        return true;
    }

    public IReadOnlyList<(string Word, int Distance)> Suggestions(
        string word, Script script, int max, string? languageCode = null)
    {
        if (word.Length < 2 || max <= 0)
            return [];

        var found = new List<(string Term, int Distance, double Frequency)>();
        foreach (var loaded in EnginesFor(languageCode, script))
        {
            if (loaded.LookupOnly)
                continue;

            // "All", not "Closest": for a word the list already holds, Closest returns only the word itself (distance 0).
            foreach (var hit in loaded.Engine.Lookup(loaded.Key(word), SymSpellEngine.Verbosity.All,
                         MaxEditDistance))
                if (hit.distance > 0 && Written(loaded, hit.term, word) is var term && !found.Exists(f => f.Term == term))
                    found.Add((term, hit.distance, loaded.Normalise(hit.count)));
        }

        if (found.Count > 0)
        {
            var nearest = found.Min(f => f.Distance);
            found.RemoveAll(f => f.Distance > nearest);
        }

        if (!found.Exists(f => f.Distance == 1) && _lexiconsByScript.TryGetValue(script, out var lexicons))
        {
            var lower = word.ToLowerInvariant();
            foreach (var lexicon in lexicons)
                foreach (var suggestion in lexicon.Suggest(lower).Take(max))
                {
                    var term = suggestion.ToLowerInvariant();
                    if (term.Contains(' ') || term.Contains('-') || found.Exists(f => f.Term == term))
                        continue;

                    var distance = Distance(lower, term);
                    if (distance is > 0 and <= MaxEditDistance)
                        found.Add((term, distance, 0.0));
                }
        }

        return found
            .OrderBy(f => f.Distance)
            .ThenByDescending(f => f.Frequency)
            .Take(max)
            .Select(f => (LookupKeys.RestoreLeadingCase(word, f.Term), f.Distance))
            .ToList();
    }

    // The word meant by one typed without its accents.
    public string? WithMarks(string word, string languageCode)
    {
        return _byLanguage.TryGetValue(languageCode, out var loaded) && !loaded.LookupOnly &&
               loaded.Marked?.Value.GetValueOrDefault(loaded.Key(word)) is { } marked
            ? LookupKeys.RestoreLeadingCase(word, marked)
            : null;
    }

    // One language's nearest words, without Hunspell's own search, which takes up to half a second.
    public IReadOnlyList<string> QuickFixes(string word, string languageCode, KeyboardMap map, int max)
    {
        if (word.Length < 2 || !_byLanguage.TryGetValue(languageCode, out var loaded) || loaded.LookupOnly)
            return [];

        var hits = loaded.Engine.Lookup(loaded.Key(word), SymSpellEngine.Verbosity.Closest, MaxEditDistance);
        // A form only Hunspell knows, one slip away, is nearer than any listed word two slips away.
        var fixes = hits is not [{ distance: <= 1 }, ..] && LexiconFix(word, loaded.Script, languageCode, map) is { } form
            ? [form]
            : hits.Take(max).Select(hit => Written(loaded, hit.term, word));
        return fixes.Select(fix => LookupKeys.RestoreLeadingCase(word, fix)).ToList();
    }

    // Of a key's spellings: one the word forms accept, then the nearest to what was typed, then the commonest.
    private string Written(in LoadedDictionary loaded, string key, string typed)
    {
        if (loaded.Spellings?.GetValueOrDefault(key) is not { } spellings)
            return key;

        var lexicons = _lexiconsByScript.GetValueOrDefault(loaded.Script) ?? [];
        var lower = typed.ToLowerInvariant();
        return spellings
            .OrderByDescending(s => lexicons.Exists(l => LookupKeys.InLexicon(l, s.Word)))
            .ThenBy(s => Distance(lower, s.Word))
            .ThenByDescending(s => s.Count)
            .First().Word;
    }

    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
            d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++)
            d[0, j] = j;

        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }

        return d[a.Length, b.Length];
    }

    private IEnumerable<LoadedDictionary> EnginesFor(string? languageCode, Script script)
    {
        if (languageCode is not null && _byLanguage.TryGetValue(languageCode, out var preferred))
            yield return preferred;

        if (!_byScript.TryGetValue(script, out var engines))
            yield break;

        foreach (var loaded in engines)
        {
            if (languageCode is not null &&
                _byLanguage.TryGetValue(languageCode, out var preferredEngine) &&
                ReferenceEquals(loaded.Index, preferredEngine.Index))
                continue;

            yield return loaded;
        }
    }

    public static bool CanRead(string path)
    {
        return DictionaryFiles.CanRead(path);
    }
}
