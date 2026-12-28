using System.Runtime.CompilerServices;
using System.Text;
using WeCantSpell.Hunspell;

namespace Lapsus.Core.Spelling;

// A Hunspell dictionary that keeps its words as the file's own bytes, not as an object each (Ukrainian: 44 MB of them).
// The library still judges a word, over a list of only the lines it could come from, so its answers do not change.
internal sealed class WordForms
{
    private readonly AffixConfig _affix;
    private readonly WordList? _whole;

    private readonly byte[] _text = [];
    private readonly char[] _alphabet = [];
    private readonly int[] _lineAt = [];
    private readonly ushort[] _tags = [];
    private readonly int[] _digitLines = [];

    private readonly string _ignored;
    private readonly Endings _suffixes;
    private readonly Endings _innerSuffixes;
    private readonly Endings _prefixes;

    public string TryLetters { get; }

    public bool IsCompact => _whole is null;

    private WordForms(AffixConfig affix, WordList? whole)
    {
        _affix = affix;
        _whole = whole;
        _ignored = affix.IgnoredChars.ToString().ToLowerInvariant();
        TryLetters = new string(affix.TryString.Where(char.IsLetter).Select(char.ToLowerInvariant).Distinct().ToArray());
        _suffixes = _innerSuffixes = _prefixes = new Endings([]);
    }

    private WordForms(AffixConfig affix, byte[] text, char[] alphabet, List<(int Line, uint Hash)> roots, int[] digitLines)
        : this(affix, null)
    {
        (_text, _alphabet, _digitLines) = (text, alphabet, digitLines);

        var suffixes = affix.Suffixes.SelectMany(group => group).ToList();
        _suffixes = new Endings(suffixes.Select(s => (Fold(s.Append), Fold(s.Strip))));
        _innerSuffixes = new Endings(suffixes.Where(s => s.ContClass.HasItems).Select(s => (Fold(s.Append), Fold(s.Strip))));
        _prefixes = new Endings(affix.Prefixes.SelectMany(group => group).Select(p => (Fold(p.Append), Fold(p.Strip))));

        var size = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, roots.Count * 4 / 3));
        _lineAt = new int[size];
        _tags = new ushort[size];
        foreach (var (line, hash) in roots)
        {
            var slot = Slot(hash);
            while (_lineAt[slot] != 0)
                slot = (slot + 1) & (size - 1);
            (_lineAt[slot], _tags[slot]) = (line + 1, (ushort)hash);
        }
    }

    public static WordForms Load(string wordsPath, string affixPath)
    {
        var affix = AffixReader.ReadFile(affixPath);
        return Compact(wordsPath, affix) ?? new WordForms(affix, WordListReader.ReadFile(wordsPath, affix));
    }

    // Null where the lines a word comes from cannot be told from its letters: a compound may be cut anywhere.
    private static WordForms? Compact(string wordsPath, AffixConfig affix)
    {
        if (affix.ComplexPrefixes || affix.CompoundFlag.HasValue || affix.CompoundBegin.HasValue ||
            affix.CompoundMiddle.HasValue || affix.CompoundEnd.HasValue ||
            affix.InputConversions.Any(c => c.Value.Med is null || c.Value.Ini is not null || c.Value.Fin is not null ||
                                            c.Value.Isol is not null))
            return null;

        var forms = new WordForms(affix, null);
        var codes = new Dictionary<char, byte>();
        var text = new MemoryStream((int)new FileInfo(wordsPath).Length);
        var roots = new List<(int, uint)>();
        var digitLines = new List<int>();
        foreach (var line in File.ReadLines(wordsPath, affix.Encoding).Skip(1))
        {
            var root = RootOf(line);
            if (root.Length == 0)
                continue;

            roots.Add(((int)text.Length, Hash(forms.Fold(root))));
            if (char.IsDigit(root[0]))
                digitLines.Add((int)text.Length);
            foreach (var ch in line.Append('\n'))
            {
                if (!codes.TryGetValue(ch, out var code))
                {
                    if (codes.Count == 256)
                        return null;
                    codes[ch] = code = (byte)codes.Count;
                }
                text.WriteByte(code);
            }
        }

        var alphabet = codes.OrderBy(c => c.Value).Select(c => c.Key).ToArray();
        return new WordForms(affix, text.ToArray(), alphabet, roots, [.. digitLines]);
    }

    private static string RootOf(string line)
    {
        var end = 0;
        while (end < line.Length && line[end] != '\t' && (line[end] != '/' || end == 0 || line[end - 1] == '\\'))
            end++;
        // Morphological fields follow a space, but a root may have spaces of its own.
        var field = line.AsSpan(0, end).IndexOf(':');
        if (field >= 3 && line.LastIndexOf(' ', field) is > 0 and var space && field - space == 3)
            end = space;
        return line[..end].Replace("\\/", "/").Trim();
    }

    public bool Check(string word)
    {
        if (_whole is not null)
            return _whole.Check(word);

        var lines = new SortedSet<int>();
        Collect(word, lines);
        return lines.Count > 0 && ListOf(lines).Check(word);
    }

    public IEnumerable<string> Suggest(string word)
    {
        if (_whole is not null)
            return _whole.Suggest(word);

        var lines = new SortedSet<int>(Resembling(word));
        foreach (var form in SpellChecker.OneEditAway(word, TryLetters).Prepend(word))
            Collect(form, lines);
        return ListOf(lines).Suggest(word);
    }

    private const int ResemblingLines = 2000;

    // The library looks for far suggestions among the roots that share most letter pairs with the word.
    private List<int> Resembling(string word)
    {
        var letters = _alphabet.Select(ch => Fold(ch.ToString())).ToArray();
        var ids = letters.Select(l => l.Length == 0 ? 0 : Array.IndexOf(letters, l) + 1).ToArray();
        var typed = Fold(Convert(word)).Select(ch => Array.IndexOf(letters, ch.ToString()) + 1).Prepend(0).ToArray();
        var pairs = new bool[257 * 257];
        for (var i = 1; i < typed.Length; i++)
            pairs[typed[i - 1] * 257 + typed[i]] = true;

        var ends = _alphabet.Select(ch => ch is '/' or '\t' or ' ' or '\n').ToArray();
        var newLine = Array.IndexOf(_alphabet, '\n');
        var byScore = new List<int>[101];
        for (var at = 0; at < _text.Length; at++)
        {
            var (line, shared, previous) = (at, 0, 0);
            for (; !ends[_text[at]]; at++)
            {
                var id = ids[_text[at]];
                shared += pairs[previous * 257 + id] ? 1 : 0;
                previous = id;
            }
            if (shared * 4 >= at - line)
                (byScore[Math.Min(100, 200 * shared / (at - line + word.Length))] ??= []).Add(line);
            while (_text[at] != newLine)
                at++;
        }
        return byScore.Reverse().Where(l => l is not null).SelectMany(l => l).Take(ResemblingLines).ToList();
    }

    private WordList ListOf(SortedSet<int> lines)
    {
        var text = new StringBuilder().Append(lines.Count).Append('\n');
        foreach (var line in lines)
        {
            var at = line;
            char ch;
            do
                text.Append(ch = _alphabet[_text[at++]]);
            while (ch != '\n');
        }
        return WordListReader.Read(new MemoryStream(_affix.Encoding.GetBytes(text.ToString())), _affix);
    }

    // Every line whose root the word could be a form of, whatever the flags say: a line too many changes nothing.
    private void Collect(string word, SortedSet<int> lines)
    {
        if (_affix.CompoundRules.HasItems && word.Any(char.IsDigit))
            lines.UnionWith(_digitLines);

        var folded = Fold(Convert(word));
        foreach (var part in Parts(folded))
        {
            foreach (var prefix in _prefixes.StartsOf(part))
                CollectForms(string.Concat(prefix.Strip, part.AsSpan(prefix.Length)), lines);
            CollectForms(part, lines);
        }
    }

    private void CollectForms(string word, SortedSet<int> lines)
    {
        Span<uint> hashes = stackalloc uint[word.Length + 1];
        hashes[0] = HashStart;
        for (var i = 0; i < word.Length; i++)
            hashes[i + 1] = Next(hashes[i], word[i]);

        Find(hashes[^1], lines);
        for (var length = 0; length <= Math.Min(word.Length, _suffixes.Longest); length++)
        {
            foreach (var strip in _suffixes.StripsOf(word.AsSpan(word.Length - length)))
            {
                Find(Hash(strip, hashes[word.Length - length]), lines);
                if (_innerSuffixes.Longest < 0)
                    continue;

                var stem = string.Concat(word.AsSpan(0, word.Length - length), strip);
                for (var inner = 0; inner <= Math.Min(stem.Length, _innerSuffixes.Longest); inner++)
                    foreach (var second in _innerSuffixes.StripsOf(stem.AsSpan(stem.Length - inner)))
                        Find(Hash(second, Hash(stem.AsSpan(0, stem.Length - inner))), lines);
            }
        }
    }

    private void Find(uint hash, SortedSet<int> lines)
    {
        for (var slot = Slot(hash); _lineAt[slot] != 0; slot = (slot + 1) & (_lineAt.Length - 1))
            if (_tags[slot] == (ushort)hash)
                lines.Add(_lineAt[slot] - 1);
    }

    // Hunspell also takes a word in parts, around a hyphen as a rule.
    private List<string> Parts(string word)
    {
        List<string> parts = [word];
        List<(int From, int To)> cuts = [(0, 0), (word.Length, word.Length)];
        // A full stop after the word is not part of it.
        if (word.EndsWith('.'))
            cuts.Add((word.TrimEnd('.').Length, word.Length));
        foreach (var point in _affix.BreakPoints)
        {
            var mark = Fold(point.TrimStart('^').TrimEnd('$'));
            for (var at = mark.Length == 0 ? -1 : word.IndexOf(mark, StringComparison.Ordinal); at >= 0;
                 at = word.IndexOf(mark, at + 1, StringComparison.Ordinal))
                cuts.Add((at, at + mark.Length));
        }
        if (cuts.Count > 2)
            parts.AddRange(from start in cuts from end in cuts where start.To < end.From select word[start.To..end.From]);
        return parts;
    }

    private string Convert(string word)
    {
        if (!_affix.InputConversions.HasReplacements)
            return word;

        var text = new StringBuilder(word.Length);
        for (var i = 0; i < word.Length;)
        {
            var length = Math.Min(_longestConversion ??= _affix.InputConversions.Keys.Max(k => k.Length), word.Length - i);
            while (length > 0 && !_affix.InputConversions.ContainsKey(word.Substring(i, length)))
                length--;
            text.Append(length > 0 ? _affix.InputConversions[word.Substring(i, length)].Med : word[i].ToString());
            i += Math.Max(1, length);
        }
        return text.ToString();
    }

    private int? _longestConversion;

    // One case, and the Turkish i's as one letter: which case a root allows is for the library to say.
    private string Fold(string text)
    {
        var folded = string.Create(text.Length, text, (span, from) =>
        {
            for (var i = 0; i < from.Length; i++)
                span[i] = from[i] is 'İ' or 'ı' or 'I' ? 'i' : char.ToLowerInvariant(from[i]);
        });
        return _ignored.Length == 0 ? folded : string.Concat(folded.Where(ch => !_ignored.Contains(ch)));
    }

    private const uint HashStart = 2166136261;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Next(uint hash, char ch) => (hash ^ ch) * 16777619;

    private static uint Hash(ReadOnlySpan<char> text, uint hash = HashStart)
    {
        foreach (var ch in text)
            hash = Next(hash, ch);
        return hash;
    }

    private int Slot(uint hash) => (int)((hash * 0x9E3779B97F4A7C15UL) >> 40) & (_lineAt.Length - 1);

    private sealed class Endings
    {
        private readonly Dictionary<string, string[]> _strips;
        private readonly Dictionary<string, string[]>.AlternateLookup<ReadOnlySpan<char>> _lookup;

        public readonly int Longest;

        public Endings(IEnumerable<(string Append, string Strip)> affixes)
        {
            _strips = affixes.Distinct().GroupBy(a => a.Append, a => a.Strip).ToDictionary(g => g.Key, g => g.ToArray());
            _lookup = _strips.GetAlternateLookup<ReadOnlySpan<char>>();
            Longest = _strips.Count == 0 ? -1 : _strips.Keys.Max(k => k.Length);
        }

        public string[] StripsOf(ReadOnlySpan<char> append) => _lookup.TryGetValue(append, out var strips) ? strips : [];

        public IEnumerable<(int Length, string Strip)> StartsOf(string word)
        {
            for (var length = 0; length <= Math.Min(word.Length, Longest); length++)
                foreach (var strip in StripsOf(word.AsSpan(0, length)))
                    yield return (length, strip);
        }
    }
}
