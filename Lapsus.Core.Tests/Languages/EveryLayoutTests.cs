using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;
using System.Collections.Concurrent;

namespace Lapsus.Core.Tests.Languages;

// The same checks, on as many words, for every layout the app ships.
public sealed class EveryLayoutTests
{
    private const int WordsPerLayout = 60;

    private static readonly char[] LetterKeysBesideAToZ = [.. "`[]\\;',./"];

    private static readonly ConcurrentDictionary<string, Lazy<LayoutCorrector>> Correctors = new();

    private static readonly Lazy<HashSet<string>> EnglishWords = new(() => [.. ListOf("en")]);

    public static TheoryData<string> Keys => Layouts.Keys;

    [Theory]
    [MemberData(nameof(Keys))]
    public void A_common_word_typed_on_the_english_layout_comes_back(string key)
    {
        var own = Layouts.Find(key);

        AllCorrect(own, Layouts.English, OwnWords(own).Select(w => (own.TypedOn(Layouts.English, w), w)));
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void A_common_english_word_typed_on_the_layout_comes_back(string key)
    {
        var own = Layouts.Find(key);
        var listed = ListOf(own.Code).ToHashSet();
        var words = ListOf("en").Where(w => w.Length >= 4 && w.All(char.IsAsciiLetterLower))
            .Select(w => (Typed: Layouts.English.TypedOn(own, w), Word: w))
            .Where(p => !listed.Contains(p.Typed) && own.TypedOn(Layouts.English, p.Typed) == p.Word)
            .Take(WordsPerLayout);

        AllCorrect(own, own, words);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void A_common_word_typed_right_stays(string key)
    {
        var own = Layouts.Find(key);

        AllCorrect(own, own, OwnWords(own).Select(w => (w, w)));
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void A_line_typed_on_the_english_layout_comes_back_whole(string key)
    {
        var own = Layouts.Find(key);

        AllCorrect(own, Layouts.English, Lines(own).Select(l => (own.TypedOn(Layouts.English, l), l)));
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void An_english_word_inside_a_line_typed_right_moves_nothing(string key)
    {
        var own = Layouts.Find(key);

        AllCorrect(own, own, Lines(own).Select(l => l.Replace(" ", " meeting ")).Select(l => (l, l)));
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void A_word_forgotten_after_a_line_in_the_language_comes_back(string key)
    {
        var own = Layouts.Find(key);

        AllCorrect(own, Layouts.English, OwnWords(own).Select(w => (own.TypedOn(Layouts.English, w), w)),
            new CorrectionHints(Before: Lines(own).First() + " "));
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void Where_only_the_keys_may_be_re_read_a_slip_is_never_respelled(string key)
    {
        var own = Layouts.Find(key);

        foreach (var typed in OwnWords(own).Select(w => w[..^2] + w[^1] + w[^2]))
            Assert.Contains(Correct(own, own, typed, new CorrectionHints(KeysOnly: true)),
                new[] { typed, own.TypedOn(Layouts.English, typed) });
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void An_english_word_before_a_forgotten_line_stays(string key)
    {
        var own = Layouts.Find(key);

        var listed = ListOf(own.Code).ToHashSet();

        // On a phonetic layout "ok" is "ок" as well.
        AllCorrect(own, Layouts.English, from line in Lines(own)
            from opener in new[] { "ok", "hello", "thanks" }
            where !listed.Contains(Layouts.English.TypedOn(own, opener))
            select ($"{opener}, {own.TypedOn(Layouts.English, line)}", $"{opener}, {line}"));
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void A_mark_typed_on_the_forgotten_layout_comes_back_with_the_word(string key)
    {
        var own = Layouts.Find(key);

        AllCorrect(own, Layouts.English, Lines(own).Select(l => l.Replace(" ", ", "))
            .Select(l => (own.TypedOn(Layouts.English, l), l)));
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void A_number_between_forgotten_words_comes_back_with_them(string key)
    {
        var own = Layouts.Find(key);

        AllCorrect(own, Layouts.English, OwnWords(own).Chunk(2).Select(w => $"{w[0]} 10:30 {w[1]}")
            .Select(l => (own.TypedOn(Layouts.English, l), l)));
    }

    // Hebrew "ת" is on the comma key, Russian "ю" on the full stop: after Space the last key is the letter.
    [Theory]
    [MemberData(nameof(Keys))]
    public void After_space_a_word_ending_on_a_mark_key_comes_back_without_asking(string key)
    {
        var own = Layouts.Find(key);
        var before = Lines(own).First();
        var counts = File.ReadLines(TestDictionaries.Fixture(own.Code)).Select(l => l.Split(' ')).ToDictionary(p => p[0], p => double.Parse(p[1]));
        // "yt." is "не." before it is "нею": what is left without the last letter must not be far commoner, nor so short it may be English.
        var words = ListOf(own.Code)
            .Where(w => w.Length >= 5 && w.All(ch => Scripts.Of(ch) == own.Script && !char.IsUpper(ch)) && !NeighbourWords.IsListed(own.Code, w))
            .Select(w => (Typed: own.TypedOn(Layouts.English, w), Word: w))
            .Where(p => p.Typed[^1] is ',' or '.' && p.Typed[..^1].All(char.IsAsciiLetterLower) &&
                        !EnglishWords.Value.Contains(p.Typed[..^1]) && p.Typed is not "muse," &&
                        counts.GetValueOrDefault(p.Word[..^1]) < 2.5 * counts[p.Word])
            .Take(WordsPerLayout).ToList();
        if (words.Count == 0)
            return;

        AllCorrect(own, Layouts.English, words, new CorrectionHints(KeysOnly: true, Before: before),
            Math.Min(words.Count, WordsPerLayout / 3), sure: true);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void An_address_or_a_file_name_in_a_line_stays(string key)
    {
        var own = Layouts.Find(key);

        AllCorrect(own, own, from line in Lines(own)
            from name in new[] { "https://example.com/tset?q=teh", "www.example.com", "someone@example.com", "file.txt" }
            select ($"{line} {name}", $"{line} {name}"));
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void An_english_word_comes_back_where_only_layouts_of_one_other_script_are_installed(string key)
    {
        var own = Layouts.Find(key);
        if (Layouts.Others.FirstOrDefault(l => l.Script == own.Script && l.Code != own.Code) is not { } second)
            return;

        var corrector = new TestDictionaries().WithFixture("en", Script.Latin)
            .WithFixture(own.Code, own.Script).WithFixture(second.Code, second.Script).Corrector();
        foreach (var word in new[] { "hello", "thanks", "world" })
            Assert.Equal(word, corrector.CorrectPhrase(Layouts.English.TypedOn(own, word), own.Source, [own.Source, second.Source],
                [own.Candidate, second.Candidate, Layouts.English.Candidate], null, new CorrectionHints(Pressed: true)).Corrected);
    }

    // The Latin languages have no layout of their own here: their words must survive every other script's.
    public static TheoryData<string> LatinCodes
    {
        get
        {
            var others = Layouts.Others.Select(l => l.Code).Append("en").ToHashSet();
            return [.. Directory.EnumerateFiles(TestDictionaries.FixtureDir, "*.words.txt")
                .Select(path => Path.GetFileName(path).Split('.')[0])
                .Where(code => !others.Contains(code) && ListOf(code).First(w => w.Length > 2) is var word &&
                               Scripts.Dominant(word) == Script.Latin)
                .Order(StringComparer.Ordinal)];
        }
    }

    [Theory]
    [MemberData(nameof(LatinCodes))]
    public void A_latin_word_typed_right_stays_whatever_other_script_is_installed(string code)
    {
        var words = ListOf(code).Where(w => w.Length >= 4 && w.All(char.IsLower)).Take(WordsPerLayout).ToList();
        Assert.Equal(WordsPerLayout, words.Count);

        var source = new LayoutSource(Script.Latin, code, BundledKeyboardMaps.En, code);
        foreach (var other in Layouts.Others.DistinctBy(l => l.Script))
        {
            var corrector = new TestDictionaries()
                .WithFixture(code, Script.Latin).WithFixture(other.Code, other.Script).Corrector();
            var moved = words.Where(w => corrector.CorrectPhrase(w, source, [source, other.Source],
                [new LayoutCandidate(Script.Latin, null, source.Map, code, code), other.Candidate]).Corrected != w);

            Assert.True(!moved.Any(), $"{code} with {other.Key}: {string.Join(", ", moved)}");
        }
    }

    private static void AllCorrect(TestLayout own, TestLayout active, IEnumerable<(string Typed, string Expected)> cases,
        CorrectionHints hints = default, int least = WordsPerLayout / 3, bool sure = false)
    {
        var tried = 0;
        var wrong = new List<string>();
        foreach (var (typed, expected) in cases)
        {
            tried++;
            var got = Correct(own, active, typed, hints, sure);
            if (got != expected)
                wrong.Add($"\"{typed}\" → \"{got}\", wanted \"{expected}\"");
        }

        Assert.True(tried >= least, $"only {tried} cases for {own.Key}");
        Assert.True(wrong.Count == 0, $"{own.Key}: {wrong.Count} of {tried}\n{string.Join("\n", wrong)}");
    }

    private static string Correct(TestLayout own, TestLayout active, string typed, CorrectionHints hints, bool sure = false)
    {
        var corrector = Correctors.GetOrAdd(own.Code, _ => new Lazy<LayoutCorrector>(() => new TestDictionaries()
            .WithFixture("en", Script.Latin).WithFixture(own.Code, own.Script).Corrector())).Value;
        var fix = corrector.CorrectPhrase(typed, active.Source, [Layouts.English.Source, own.Source],
            [Layouts.English.Candidate, own.Candidate], null, hints with { Pressed = !hints.KeysOnly && hints.Before is null });
        return fix.Doubtful && sure ? typed : fix.Corrected;
    }

    private static IEnumerable<string> OwnWords(TestLayout own)
    {
        var least = own.Script == Script.Hangul ? 2 : 4;
        return ListOf(own.Code)
            .Where(w => w.Length >= least && w.All(ch => Scripts.Of(ch) == own.Script && !char.IsUpper(ch)))
            .Where(w => !NeighbourWords.IsListed(own.Code, w))
            .Where(w => own.TypedOn(Layouts.English, w) is var typed && !EnglishWords.Value.Contains(typed.Trim(LetterKeysBesideAToZ)) &&
                        Layouts.English.TypedOn(own, typed) == w)
            .Take(WordsPerLayout);
    }

    private static IEnumerable<string> Lines(TestLayout own)
    {
        return OwnWords(own).Chunk(3).Select(words => string.Join(' ', words));
    }

    private static IEnumerable<string> ListOf(string code)
    {
        return File.ReadLines(TestDictionaries.Fixture(code)).Select(l => l.Split(' ')[0]);
    }
}
