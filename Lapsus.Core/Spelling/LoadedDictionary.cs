using Lapsus.Core.Layout;
using SymSpellEngine = SymSpell;

namespace Lapsus.Core.Spelling;

internal readonly record struct LoadedDictionary(
    Dictionary<string, long> Counts, Lazy<SymSpellEngine> Index, double LogMaxCount, CharNgramModel? Ngrams,
    Script Script, bool CommaBelow)
{
    // A short list: its words are known, but nothing is respelled from it.
    public bool LookupOnly { get; init; }

    public double LogTotal { get; init; }

    // The commonest word with accents for each spelling without them; no search by edits finds "zaczac" → "zacząć".
    public Lazy<Dictionary<string, string>>? Marked { get; init; }

    // How the list writes each word its key folds: "رساله" is only the key of "رسالة".
    public Dictionary<string, List<(string Word, long Count)>>? Spellings { get; init; }

    public SymSpellEngine Engine => Index.Value;

    public string Key(string word)
    {
        var key = LookupKeys.For(word, Script);
        return CommaBelow ? LookupKeys.FoldCedilla(key) : key;
    }

    public long? CountOf(string word)
    {
        if (Counts.TryGetValue(Key(word), out var known))
            return known;

        if (Script != Script.Cyrillic || !LookupKeys.HasInternalMark(word, Script))
            return null;

        long? rarest = null;
        foreach (var part in Scripts.FoldMarks(word.ToLowerInvariant(), Script).Split('\''))
        {
            if (part.Length == 0)
                return null;

            if (!Counts.TryGetValue(Key(part), out var partCount))
                return null;

            if (rarest is null || partCount < rarest)
                rarest = partCount;
        }

        return rarest;
    }

    public double Normalise(long count)
    {
        return LogMaxCount <= 0.0 ? 0.0 : Math.Clamp(Math.Log(1 + count) / LogMaxCount, 0.0, 1.0);
    }
}
