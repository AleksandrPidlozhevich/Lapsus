using Lapsus.Core.Layout;
using System.Collections.Concurrent;
using System.Diagnostics;
using WeCantSpell.Hunspell;

namespace Lapsus.Core.Spelling;

public sealed partial class SpellChecker
{
    // Every one-edit spelling is checked: Hunspell's Suggest is too slow whatever its time limit.
    private string? LexiconFix(string word, Script script, string? languageCode, KeyboardMap? map)
    {
        // In an abjad nearly any string of letters is one edit from some form: an English word's keys would cross.
        if (Scripts.IsAbjad(script) || word.Length < (_minLexiconLetters ?? MinLexiconLetters(script)))
            return null;

        IReadOnlyList<WordList> lexicons = languageCode is null
            ? _lexiconsByScript.GetValueOrDefault(script) ?? []
            : _lexiconByLanguage.TryGetValue(languageCode, out var own) ? [own] : [];
        var lower = word.ToLowerInvariant();
        if (_lexiconFixes.Count >= MaxLexiconFixes)
            _lexiconFixes.Clear();
        return _lexiconFixes.GetOrAdd((lower, script, languageCode, map), _ => NearestForm(lower, lexicons, map));
    }

    private const int MaxLexiconFixes = 256;

    private readonly ConcurrentDictionary<(string Word, Script Script, string? Language, KeyboardMap? Map), string?> _lexiconFixes = new();

    // What is left of one correction's time for word forms: Hunspell can take seconds over a long name.
    [ThreadStatic]
    internal static TimeSpan? FormTimeLeft;

    private string? NearestForm(string lower, IReadOnlyList<WordList> lexicons, KeyboardMap? map)
    {
        var started = Stopwatch.GetTimestamp();
        var limit = FormTimeLeft;
        var found = lexicons
            .SelectMany(lexicon => OneEditAway(lower, TryLetters(lexicon) is { Length: > 0 } tried ? tried : KeyLetters(map))
                .Select(term => (Lexicon: lexicon, Term: term)))
            .OrderBy(c => map is null ? 0.0 : Correction.TypoCost.Between(lower, c.Term, map))
            .FirstOrDefault(c => InTime() && c.Lexicon.Check(c.Term)).Term;
        FormTimeLeft = limit - Stopwatch.GetElapsedTime(started);
        return found;

        bool InTime() => Stopwatch.GetElapsedTime(started) >= limit ? throw new TimeoutException() : true;
    }

    private readonly ConcurrentDictionary<WordList, string> _tryLetters =
        new(ReferenceEqualityComparer.Instance);

    private string TryLetters(WordList lexicon) => _tryLetters.GetOrAdd(lexicon, l =>
        new string(l.Affix.TryString.Where(char.IsLetter).Select(char.ToLowerInvariant).Distinct().ToArray()));

    private static string KeyLetters(KeyboardMap? map) => map is null ? string.Empty
        : new string(Enumerable.Range(0, map.SlotCount).Select(map.CharAtSlot).Where(char.IsLetter).Distinct().ToArray());

    internal static IEnumerable<string> OneEditAway(string word, string letters)
    {
        for (var i = 0; i < word.Length; i++)
            yield return word.Remove(i, 1);

        for (var i = 0; i + 1 < word.Length; i++)
            if (word[i] != word[i + 1])
                yield return string.Concat(word.AsSpan(0, i), [word[i + 1], word[i]], word.AsSpan(i + 2));

        foreach (var letter in letters)
        {
            for (var i = 0; i < word.Length; i++)
                if (word[i] != letter)
                    yield return string.Concat(word.AsSpan(0, i), [letter], word.AsSpan(i + 1));

            for (var i = 0; i <= word.Length; i++)
                yield return word.Insert(i, letter.ToString());
        }
    }

    private readonly ConcurrentDictionary<Dictionary<string, long>, string[]> _sortedKeys =
        new(ReferenceEqualityComparer.Instance);

    // Cyrillic keys drop the apostrophe, so a word with one still to come is never offered.
    public IReadOnlyList<string> Completions(string prefix, Script script, int max, string? languageCode = null)
    {
        if (prefix.Length == 0 || max <= 0 || !_byScript.TryGetValue(script, out var engines))
            return [];

        var own = languageCode is not null && _byLanguage.TryGetValue(languageCode, out var mine) && mine.Script == script;
        if (own)
            engines = [_byLanguage[languageCode!]];

        var typed = prefix.ToLowerInvariant();
        var found = new Dictionary<string, (double Frequency, LoadedDictionary In, string Key)>(StringComparer.Ordinal);
        foreach (var loaded in engines)
        {
            var key = loaded.Key(prefix);
            var keys = _sortedKeys.GetOrAdd(loaded.Counts, counts =>
            {
                var sorted = counts.Keys.ToArray();
                Array.Sort(sorted, StringComparer.Ordinal);
                return sorted;
            });

            var at = Array.BinarySearch(keys, key, StringComparer.Ordinal);
            for (var i = at < 0 ? ~at : at; i < keys.Length && keys[i].StartsWith(key, StringComparison.Ordinal); i++)
            {
                var frequency = loaded.Normalise(loaded.Counts[keys[i]]);
                var spelled = typed + keys[i][key.Length..];
                if (!found.TryGetValue(spelled, out var known) || known.Frequency < frequency)
                    found[spelled] = (frequency, loaded, keys[i]);
            }
        }

        var lexicons = script != Script.Cyrillic ? null
            : own ? _lexiconByLanguage.TryGetValue(languageCode!, out var words) ? [words] : null
            : _lexiconsByScript.GetValueOrDefault(script);
        return found
            .OrderByDescending(f => f.Value.Frequency)
            .Select(f => f.Key)
            .Where(term => lexicons is null || term.Length < (_minLexiconLetters ?? MinLexiconLetters(script)) ||
                           lexicons.Exists(l => LookupKeys.InLexicon(l, term)))
            .Take(max)
            .ToList()
            .ConvertAll(term => Finished(typed, term, found[term].In, found[term].Key));
    }

    private string Finished(string typed, string spelled, in LoadedDictionary loaded, string key)
    {
        var written = Written(loaded, key, spelled);
        return written.StartsWith(typed, StringComparison.Ordinal) ? written
            : written.Length == spelled.Length ? typed + written[typed.Length..]
            : spelled;
    }
}
