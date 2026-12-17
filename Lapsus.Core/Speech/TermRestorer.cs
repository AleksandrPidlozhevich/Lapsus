using System.Text;
using System.Text.RegularExpressions;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;

namespace Lapsus.Core.Speech;

public readonly record struct TermGuess(int Start, int Length, string Term);

public sealed partial class TermRestorer
{
    public const double RareWordFrequency = 0.4;

    private const int MaxPhraseWords = 3;

    private enum Source { Glossary, BuiltIn }

    private sealed record Entry(string Text, string[] Parts, Source Source, double Weight)
    {
        public string Key { get; } = string.Concat(Parts);
    }

    private readonly SpellChecker _spell;
    private readonly Dictionary<string, List<Entry>> _terms = new(StringComparer.Ordinal);

    private static readonly Lazy<IReadOnlyList<(string Canonical, string[] Heard)>> BuiltIn = new(LoadBuiltIn);

    public TermRestorer(SpellChecker spell, IEnumerable<string>? glossary = null, bool builtInTerms = true)
    {
        _spell = spell;
        if (builtInTerms)
            foreach (var (canonical, heard) in BuiltIn.Value)
                AddTerm(canonical, heard, Source.BuiltIn);

        foreach (var line in glossary ?? [])
        {
            var parts = line.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0)
                AddTerm(parts[0], parts[1..], Source.Glossary);
        }
    }

    public string Restore(string text, string language)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;

        var words = Word().Matches(text).ToList();
        var replacements = new List<(int Start, int End, string Text)>();

        var glossaryOnly = DictationLanguagePicker.ScriptOf(language) == Script.Latin;

        for (var i = 0; i < words.Count;)
        {
            var taken = TryReplace(text, words, i, language, glossaryOnly, out var replacement);
            if (taken > 0)
            {
                var start = words[i].Index;
                var last = words[i + taken - 1];
                replacements.Add((start, last.Index + last.Length, replacement!));
                i += taken;
            }
            else
            {
                i++;
            }
        }

        if (replacements.Count == 0)
            return text;

        var sb = new StringBuilder(text.Length + 16);
        var at = 0;
        foreach (var (start, end, value) in replacements)
        {
            sb.Append(text, at, start - at).Append(value);
            at = end;
        }
        return sb.Append(text, at, text.Length - at).ToString();
    }

    public IReadOnlyList<TermGuess> Guesses(string text, string language)
    {
        if (string.IsNullOrWhiteSpace(text) || DictationLanguagePicker.ScriptOf(language) == Script.Latin)
            return [];

        var words = Word().Matches(text).ToList();
        var guesses = new List<TermGuess>();
        for (var i = 0; i < words.Count;)
        {
            var taken = 0;
            for (var n = Math.Min(MaxPhraseWords, words.Count - i); n >= 1 && taken == 0; n--)
            {
                if (!Adjacent(text, words, i, n, latin: false)
                    || Enumerable.Range(i, n).Any(k => !Unknown(words[k].Value, language)))
                    continue;

                var heard = string.Concat(Enumerable.Range(i, n).Select(k => PhoneticKey.Heard(words[k].Value)));
                if (heard.Length < MinGuessKey || Loose(heard) is not { } term)
                    continue;

                var last = words[i + n - 1];
                guesses.Add(new TermGuess(words[i].Index, last.Index + last.Length - words[i].Index,
                    Cased(words[i].Value, term)));
                taken = n;
            }
            i += Math.Max(taken, 1);
        }
        return guesses;
    }

    private const int MinGuessKey = 4;

    private bool Unknown(string word, string language) =>
        Scripts.Dominant(word) is { } script && script != Script.Latin && _spell.Has(script)
        && !Knows(word, script, language);

    private Entry? Loose(string heard)
    {
        Entry? best = null;
        var bestDistance = int.MaxValue;
        var skeleton = PhoneticKey.Skeleton(heard);
        foreach (var entry in _terms.Values.SelectMany(list => list))
        {
            var key = entry.Key;
            var allowed = key.Length <= 5 ? 1 : key.Length <= 9 ? 2 : 3;
            if (Math.Abs(key.Length - heard.Length) > allowed)
                continue;
            var distance = Distance(key, heard);
            if (distance > allowed || Distance(PhoneticKey.Skeleton(key), skeleton) > (key.Length > 8 ? 2 : 1))
                continue;
            if (distance < bestDistance || (distance == bestDistance && entry.Weight > best!.Weight))
            {
                best = entry;
                bestDistance = distance;
            }
        }
        return best;
    }

    private int TryReplace(
        string text, List<Match> words, int i, string language, bool glossaryOnly, out string? replacement)
    {
        replacement = null;
        var first = words[i].Value;
        var latin = Scripts.Dominant(first) == Script.Latin;

        for (var n = Math.Min(MaxPhraseWords, words.Count - i); n >= 1; n--)
        {
            if (!Adjacent(text, words, i, n, latin))
                continue;

            var parts = Enumerable.Range(i, n).Select(k => PhoneticKey.Heard(words[k].Value)).ToArray();
            if (parts.Any(p => p.Length == 0) || string.Concat(parts).Length < 2)
                continue;

            if (Best(_terms, parts, glossaryOnly) is { } term && MayReplace(words, i, n, term, language, latin))
            {
                replacement = Cased(first, term);
                return n;
            }
        }

        return 0;
    }

    private bool MayReplace(List<Match> words, int i, int n, Entry term, string language, bool latin)
    {
        if (latin)
        {
            var asWritten = string.Join(' ', words.Skip(i).Take(n).Select(w => w.Value));
            return !string.Equals(asWritten, term.Text, StringComparison.Ordinal) &&
                   (string.Equals(asWritten, term.Text, StringComparison.OrdinalIgnoreCase)
                       ? term.Text.Any(char.IsUpper)
                       : n > 1 || !_spell.IsKnownInLanguage(words[i].Value, "en"));
        }

        if (term.Source == Source.Glossary || n > 1)
            return true;

        var word = words[i].Value;
        if (!KnowsLanguage(word, out var script))
            return true;
        return !Knows(word, script, language) || _spell.Frequency(word, script, language) < RareWordFrequency;
    }

    private bool KnowsLanguage(string word, out Script script)
    {
        script = Scripts.Dominant(word) ?? Script.Latin;
        return script != Script.Latin && _spell.Has(script);
    }

    private bool Knows(string word, Script script, string language) =>
        _spell.IsKnownWord(word, script, language) ||
        _spell.IsLexiconWord(word, script, language, typedInScript: true) ||
        _spell.IsLexiconWord(word, script, typedInScript: true);

    private static bool Adjacent(string text, List<Match> words, int i, int n, bool latin)
    {
        for (var k = i; k < i + n; k++)
        {
            if ((Scripts.Dominant(words[k].Value) == Script.Latin) != latin)
                return false;
            if (k == i)
                continue;

            var gapStart = words[k - 1].Index + words[k - 1].Length;
            for (var c = gapStart; c < words[k].Index; c++)
                if (text[c] is not (' ' or '-'))
                    return false;
        }
        return true;
    }

    private static Entry? Best(Dictionary<string, List<Entry>> index, string[] heard, bool glossaryOnly = false)
    {
        var whole = string.Concat(heard);
        if (!index.TryGetValue(PhoneticKey.Skeleton(whole), out var entries))
            return null;

        Entry? best = null;
        var bestDistance = int.MaxValue;
        foreach (var entry in entries)
        {
            if (entry.Parts.Length != heard.Length || (glossaryOnly && entry.Source != Source.Glossary))
                continue;

            var distance = 0;
            for (var k = 0; k < heard.Length && distance != int.MaxValue; k++)
                distance = Close(entry.Parts[k], heard[k]) is { } d ? distance + d : int.MaxValue;
            if (distance == int.MaxValue)
                continue;

            if (distance < bestDistance || (distance == bestDistance && entry.Weight > best!.Weight))
            {
                best = entry;
                bestDistance = distance;
            }
        }
        return best;
    }

    private static int? Close(string term, string heard)
    {
        if (term.Length == 0 || heard.Length == 0 || term[^1] != heard[^1] ||
            PhoneticKey.Skeleton(term) != PhoneticKey.Skeleton(heard))
            return null;

        var distance = Distance(term, heard);
        return distance <= Allowed(Math.Max(term.Length, heard.Length)) ? distance : null;
    }
    private static int Allowed(int keyLength) => keyLength <= 4 ? 0 : keyLength <= 7 ? 1 : 2;

    private static string Cased(string original, Entry entry)
    {
        var text = entry.Text;
        if (text.Any(char.IsUpper) || original.Length == 0 || !char.IsUpper(original[0]))
            return text;
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private void AddTerm(string canonical, IEnumerable<string> heard, Source source)
    {
        var weight = source == Source.Glossary ? 2.0 : 1.0;
        if (canonical.All(c => char.IsLetter(c) || c is ' ' or '-'))
        {
            var parts = Word().Matches(canonical);
            Add(_terms, new Entry(canonical, parts.Select(m => PhoneticKey.English(m.Value)).ToArray(), source,
                weight), minSkeleton: 1);
        }
        foreach (var form in heard)
        {
            var parts = Word().Matches(form);
            Add(_terms, new Entry(canonical, parts.Select(m => PhoneticKey.Heard(m.Value)).ToArray(), source,
                weight), minSkeleton: 1);
        }
    }

    private static void Add(Dictionary<string, List<Entry>> index, Entry entry, int minSkeleton)
    {
        if (entry.Key.Length < 2 || entry.Parts.Any(p => p.Length == 0))
            return;

        var skeleton = PhoneticKey.Skeleton(entry.Key);
        if (skeleton.Length < minSkeleton)
            return;

        if (!index.TryGetValue(skeleton, out var list))
            index[skeleton] = list = [];
        list.Add(entry);
    }

    private static IReadOnlyList<(string, string[])> LoadBuiltIn()
    {
        return SpeechData.Lines("terms.txt")
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length > 0)
            .Select(parts => (parts[0], parts[1..]))
            .ToList();
    }

    internal static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
            prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    [GeneratedRegex(@"[\p{L}\p{M}](?:[\p{L}\p{M}\p{Nd}]|['’](?=\p{L}))*")]
    private static partial Regex Word();
}
