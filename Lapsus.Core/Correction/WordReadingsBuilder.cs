using Lapsus.Core.Layout;

namespace Lapsus.Core.Correction;

internal readonly record struct Reading(string Text, double Prior);

internal sealed record WordReadings(
    List<Reading> All, string?[] ByLayout, bool Spellings = false, string?[]? ByLigature = null)
{
    public double PriorOf(string text)
    {
        var at = All.FindIndex(r => r.Text == text);
        return at < 0 ? 0.0 : All[at].Prior;
    }
}

internal sealed class WordReadingsBuilder(IPhraseCorrector? adviser, IReadOnlySet<string>? spellingLanguages)
{
    // Priors in nats, added to the model's log-probability.
    internal const double KeepBias = 1.0;

    internal const double KnownBias = 3.0;

    internal const double ShortKnownBias = 0.5;

    internal const double LexiconBias = 2.0;

    internal const double KeptUnknownBias = 3.0;

    private const int MinLettersForKnownBias = 3;

    internal const double AdviserBias = 2.0;

    internal const double EditPenalty = 2.0;

    internal const double SpellingAdviserBias = 2.5;

    private const int MaxReadingsPerWord = 10;

    private const int MaxSpellingsPerWord = 5;

    private static readonly char[] GluedPunctuation = ['.', ',', '!', '?', ';', ':'];

    public WordReadings Build(
        string typed,
        string? advised,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        bool lineSwitched)
    {
        var readings = new List<Reading>();
        var byLayout = new string?[candidates.Count];

        void Add(string reading, double prior)
        {
            if (reading.Length == 0 || readings.Count >= MaxReadingsPerWord)
                return;

            var at = readings.FindIndex(r => r.Text == reading);
            if (at < 0)
                readings.Add(new Reading(reading, prior));
            else if (prior > readings[at].Prior)
                readings[at] = new Reading(reading, prior);
        }

        void AddSpellFixes(string word, KeyboardMap map, string? language)
        {
            var (lead, core, trail) = Split(word);
            if (core.Length == 0 || Scripts.Dominant(core) is not { } script || !ModelSpellsIn(language) ||
                adviser is not { IsReady: true } dictionary || !dictionary.Knows(script))
                return;

            var spellings = dictionary.SpellSuggestions(core, script)
                .Select(s => (s.Word, Cost: TypoCost.Between(core, s.Word, map)))
                .OrderBy(s => s.Cost)
                .Take(MaxSpellingsPerWord);
            foreach (var (fix, cost) in spellings)
                Add(lead + fix + trail, -EditPenalty * cost);
        }

        var fixedInPlace = !lineSwitched && advised is not null && advised != typed && !Knows(typed) &&
                           Scripts.Dominant(advised) == Scripts.Dominant(typed) &&
                           Split(typed).Core.All(char.IsLetter);
        var source = MapFor(typed, active, installed, candidates);
        var language = LanguageOf(typed, active, installed);

        if (fixedInPlace && !ModelSpellsIn(language))
            return new WordReadings([new Reading(advised!, AdviserBias)], byLayout);
        if (!fixedInPlace)
            Add(typed, KeepBias + (Knows(typed) ? KnownBiasOf(typed)
                : Accepts(typed) ? LexiconBias
                : advised is null || advised == typed ? KeptUnknownBias
                : 0.0));

        if (advised is not null)
            Add(advised, fixedInPlace && source is not null
                ? SpellingAdviserBias - EditPenalty * TypoCost.Between(Split(typed).Core, Split(advised).Core, source)
                : AdviserBias);

        var remaps = new List<string>();
        var remapMaps = new List<(KeyboardMap Map, string? Language)>();
        string?[]? byLigature = null;
        if (!fixedInPlace && source is not null)
            for (var c = 0; c < candidates.Count; c++)
            {
                var candidate = candidates[c];
                if (ReferenceEquals(candidate.Map, source))
                    continue;

                var remap = LayoutTranscoder.Transcode(typed, source, candidate.Map);
                if (remap == typed || (HasLetter(typed) && !HasLetter(remap)))
                    continue;

                byLayout[c] = remap;
                remaps.Add(remap);
                remapMaps.Add((candidate.Map, candidate.LanguageCode));
                Add(remap, 0.0);

                if (source.HasLigatures &&
                    LayoutTranscoder.TranscodeLigaturesAsKeys(typed, source, candidate.Map) is var keyed &&
                    keyed != remap && HasLetter(keyed))
                {
                    byLigature ??= new string?[candidates.Count];
                    byLigature[c] = keyed;
                    remaps.Add(keyed);
                    remapMaps.Add((candidate.Map, candidate.LanguageCode));
                    Add(keyed, 0.0);
                }

                if (typed.Length > 1 && Array.IndexOf(GluedPunctuation, typed[^1]) >= 0)
                    Add(LayoutTranscoder.Transcode(typed[..^1], source, candidate.Map) + typed[^1], 0.0);
            }

        if (source is not null && !Accepts(typed))
            AddSpellFixes(typed, source, language);

        if (typed.All(char.IsLetter))
            for (var r = 0; r < remaps.Count; r++)
                AddSpellFixes(remaps[r], remapMaps[r].Map, remapMaps[r].Language);

        return new WordReadings(readings, byLayout, fixedInPlace, byLigature);
    }

    private bool ModelSpellsIn(string? language)
    {
        return spellingLanguages is null ||
               (language is not null && spellingLanguages.Contains(language.Split('-')[0]));
    }

    private static string? LanguageOf(string word, LayoutSource active, IReadOnlyList<LayoutSource> installed)
    {
        var script = Scripts.Dominant(word);
        if (script is null || script == active.Script)
            return active.LanguageCode;

        foreach (var layout in installed)
            if (layout.Script == script)
                return layout.LanguageCode;

        return null;
    }

    private double KnownBiasOf(string word)
    {
        if (!Knows(word))
            return 0.0;

        var script = Scripts.Dominant(word)!.Value;
        return WordScanner.TrimToLetters(word, script).Length >= MinLettersForKnownBias ? KnownBias : ShortKnownBias;
    }
    private bool Accepts(string word)
    {
        return adviser is { IsReady: true } dictionary && Scripts.Dominant(word) is { } script &&
               dictionary.Knows(script) && dictionary.AcceptsSpelling(word, script);
    }

    public bool Knows(string word)
    {
        return adviser is { IsReady: true } dictionary && Scripts.Dominant(word) is { } script &&
               dictionary.Knows(script) && dictionary.KnowsWord(word, script);
    }
    public static bool HasLetter(string text)
    {
        return text.Any(char.IsLetter);
    }

    private static KeyboardMap? MapFor(
        string word, LayoutSource active, IReadOnlyList<LayoutSource> installed, IReadOnlyList<LayoutCandidate> candidates)
    {
        var script = Scripts.Dominant(word);
        if (script is null || script == active.Script)
            return active.Map;

        foreach (var layout in installed)
            if (layout.Script == script)
                return layout.Map;

        foreach (var candidate in candidates)
            if (candidate.ScoringScript == script)
                return candidate.Map;

        return null;
    }

    private static (string Lead, string Core, string Trail) Split(string word)
    {
        var start = 0;
        var end = word.Length;
        while (start < end && !char.IsLetter(word[start])) start++;
        while (end > start && !char.IsLetter(word[end - 1])) end--;
        return (word[..start], word[start..end], word[end..]);
    }
}
