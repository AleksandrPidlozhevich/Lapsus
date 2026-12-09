using Lapsus.Core.Layout;
using System.Collections.Concurrent;
using WeCantSpell.Hunspell;

namespace Lapsus.Core.Spelling;

public sealed partial class SpellChecker
{
    // Every one-edit spelling is checked: Hunspell's Suggest took 80–160 ms a word whatever its time limit.
    private string? LexiconFix(string word, Script script, string? languageCode, KeyboardMap? map)
    {
        // In an abjad nearly any string of letters is one edit from some form: an English word's keys would cross.
        if (Scripts.IsAbjad(script) || word.Length < (_minLexiconLetters ?? MinLexiconLetters(script)))
            return null;

        IReadOnlyList<WordList> lexicons = languageCode is null
            ? _lexiconsByScript.GetValueOrDefault(script) ?? []
            : _lexiconByLanguage.TryGetValue(languageCode, out var own) ? [own] : [];
        var lower = word.ToLowerInvariant();
        string? best = null;
        var bestCost = double.MaxValue;
        foreach (var lexicon in lexicons)
            foreach (var term in OneEditAway(lower, TryLetters(lexicon) is { Length: > 0 } tried ? tried : KeyLetters(map)))
            {
                if (!lexicon.Check(term))
                    continue;

                var cost = map is null ? 0.0 : Correction.TypoCost.Between(lower, term, map);
                if (cost < bestCost)
                {
                    best = term;
                    bestCost = cost;
                }
            }

        return best;
    }

    private readonly ConcurrentDictionary<WordList, string> _tryLetters =
        new(ReferenceEqualityComparer.Instance);

    private string TryLetters(WordList lexicon) => _tryLetters.GetOrAdd(lexicon, l =>
        new string(l.Affix.TryString.Where(char.IsLetter).Select(char.ToLowerInvariant).Distinct().ToArray()));

    // No TRY line: the keyboard's letters.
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

    // Only the language's own list: Ukrainian typed must not finish as Russian.
    // shortcut: Cyrillic keys drop the apostrophe, so one still to come is never offered ("п" → "п'ять"); keep list spellings if missed.
    public IReadOnlyList<string> Completions(string prefix, Script script, int max, string? languageCode = null)
    {
        if (prefix.Length == 0 || max <= 0 || !_byScript.TryGetValue(script, out var engines))
            return [];

        var own = languageCode is not null && _byLanguage.TryGetValue(languageCode, out var mine) && mine.Script == script;
        if (own)
            engines = [_byLanguage[languageCode!]];

        var typed = prefix.ToLowerInvariant();
        var found = new Dictionary<string, double>(StringComparer.Ordinal);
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
                if (!found.TryGetValue(spelled, out var known) || known < frequency)
                    found[spelled] = frequency;
            }
        }

        var lexicons = script != Script.Cyrillic ? null
            : own ? _lexiconByLanguage.TryGetValue(languageCode!, out var words) ? [words] : null
            : _lexiconsByScript.GetValueOrDefault(script);
        return found
            .OrderByDescending(f => f.Value)
            .Select(f => f.Key)
            .Where(term => lexicons is null || term.Length < (_minLexiconLetters ?? MinLexiconLetters(script)) ||
                           lexicons.Exists(l => LookupKeys.InLexicon(l, term)))
            .Take(max)
            .ToList();
    }
}
