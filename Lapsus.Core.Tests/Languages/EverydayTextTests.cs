using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;
using System.Collections.Concurrent;

namespace Lapsus.Core.Tests.Languages;

// Whole sentences and the commonest words, one case each, as many for one language as for any other.
public sealed class EverydayTextTests
{
    private const int CommonWords = 450;

    private static readonly ConcurrentDictionary<string, Lazy<LayoutCorrector>> Correctors = new();

    private static readonly Lazy<HashSet<string>> EnglishWords = new(() => [.. Words("en")]);

    // Typed like this, still read wrong; a line that comes right must be taken off.
    private static readonly HashSet<string> Pending =
    [
        // a short word at the end goes the way of the forgotten English term before it
        "우유랑 빵을 사야 ㅡㄷㄷ샤ㅜㅎ 해", "출시 전에 그 버그를 고쳐야 ㅡㄷㄷ샤ㅜㅎ 해",
        // the forgotten word is an English word too
        "우유랑 빵을 사야 go", "შარშან ისინი უფრო did ბინაში გადავიდნენ",
        "строят нов most над реката", "градат нов most преку реката", "минатата година тие се преселија во поголем stan",
        "тя се учи да свири на меетинг пиано",
        // "что," and "чтоб" are the same keys
        "xnj,", "xnj,!",
    ];

    private static IEnumerable<TestLayout> Tested => Layouts.Others.DistinctBy(l => l.Code);

    public static TheoryData<string, string> Sentences()
    {
        var data = new TheoryData<string, string>();
        foreach (var own in Tested)
        foreach (var line in SentencesOf(own.Code))
            data.Add(own.Key, line);
        return data;
    }

    public static TheoryData<string, string> EnglishSentences()
    {
        var data = new TheoryData<string, string>();
        foreach (var own in Tested)
        foreach (var line in SentencesOf("en"))
            data.Add(own.Key, line);
        return data;
    }

    public static TheoryData<string, string> Common()
    {
        var data = new TheoryData<string, string>();
        foreach (var own in Tested)
        foreach (var word in CommonWordsOf(own))
            data.Add(own.Key, word);
        return data;
    }

    [Fact]
    public void Every_language_has_as_many_sentences_and_words()
    {
        Assert.All(Tested, own =>
        {
            Assert.Equal(40, SentencesOf(own.Code).Count);
            Assert.Equal(CommonWords, CommonWordsOf(own).Count());
        });
    }

    [Theory]
    [MemberData(nameof(Sentences))]
    public void A_sentence_typed_on_the_english_layout_comes_back(string key, string line)
    {
        var own = Layouts.Find(key);
        Expect(line, own, Layouts.English, own.TypedOn(Layouts.English, line));
    }

    [Theory]
    [MemberData(nameof(Sentences))]
    public void A_sentence_typed_right_stays(string key, string line)
    {
        Expect(line, Layouts.Find(key), Layouts.Find(key), line);
    }

    [Theory]
    [MemberData(nameof(Sentences))]
    public void The_first_words_forgotten_on_the_english_layout_come_back(string key, string line)
    {
        ExpectForgotten(key, line, 0, 2);
    }

    [Theory]
    [MemberData(nameof(Sentences))]
    public void A_word_in_the_middle_forgotten_on_the_english_layout_comes_back(string key, string line)
    {
        ExpectForgotten(key, line, line.Split(' ').Length / 2, 1);
    }

    [Theory]
    [MemberData(nameof(Sentences))]
    public void The_last_word_forgotten_on_the_english_layout_comes_back(string key, string line)
    {
        ExpectForgotten(key, line, line.Split(' ').Length - 1, 1);
    }

    [Theory]
    [MemberData(nameof(Sentences))]
    public void An_english_term_in_a_sentence_stays_and_comes_back_when_it_was_forgotten(string key, string line)
    {
        var own = Layouts.Find(key);
        var words = line.Split(' ');
        string With(string term) => string.Join(' ', words[..^1].Append(term).Append(words[^1]));

        Expect(With("meeting"), own, own, With("meeting"));
        Expect(With("meeting"), own, own, With(Layouts.English.TypedOn(own, "meeting")));
    }

    [Theory]
    [MemberData(nameof(EnglishSentences))]
    public void An_english_sentence_typed_on_the_layout_comes_back(string key, string line)
    {
        var own = Layouts.Find(key);
        var kept = own.Script is Script.Hebrew or Script.Arabic or Script.Hangul ? line.ToLowerInvariant() : line;
        Expect(kept, own, own, Layouts.English.TypedOn(own, line));
    }

    [Theory]
    [MemberData(nameof(Common))]
    public void A_common_word_typed_on_the_english_layout_comes_back(string key, string word)
    {
        var own = Layouts.Find(key);
        Expect(word, own, Layouts.English, own.TypedOn(Layouts.English, word));
    }

    [Theory]
    [MemberData(nameof(Common))]
    public void A_common_word_typed_right_stays_alone_and_beside_english(string key, string word)
    {
        var own = Layouts.Find(key);
        Expect(word, own, own, word);
        Expect($"{word} meeting", own, Layouts.English, $"{word} meeting");
    }

    [Theory]
    [MemberData(nameof(Common))]
    public void A_common_word_forgotten_after_a_sentence_comes_back(string key, string word)
    {
        var own = Layouts.Find(key);
        Expect(word, own, Layouts.English, own.TypedOn(Layouts.English, word),
            SentencesOf(own.Code)[0] + " ");
    }

    [Theory]
    [MemberData(nameof(Common))]
    public void Punctuation_after_a_forgotten_word_stays(string key, string word)
    {
        var own = Layouts.Find(key);
        Expect(word + "!", own, Layouts.English, own.TypedOn(Layouts.English, word) + "!");
    }

    private static void ExpectForgotten(string key, string line, int from, int count)
    {
        var own = Layouts.Find(key);
        var words = line.Split(' ');
        for (var i = from; i < from + count; i++)
            words[i] = own.TypedOn(Layouts.English, words[i]);

        Expect(line, own, from + count == words.Length ? Layouts.English : own, string.Join(' ', words));
    }

    private static void Expect(string expected, TestLayout own, TestLayout active, string typed, string? before = null)
    {
        var corrector = Correctors.GetOrAdd(own.Code, _ => new Lazy<LayoutCorrector>(() => Build(own))).Value;
        var got = corrector.CorrectPhrase(typed, active.Source, [Layouts.English.Source, own.Source],
            [Layouts.English.Candidate, own.Candidate], null, new CorrectionHints(Before: before, Pressed: before is null)).Corrected;

        if (Pending.Contains(typed))
            Assert.True(expected != got, $"\"{typed}\" comes right now: take it off Pending");
        else
            Assert.True(expected == got, $"\"{typed}\" → \"{got}\", wanted \"{expected}\"");
    }

    // The words of the sentences below the cut of the short lists join them, as rare as the rarest there.
    private static LayoutCorrector Build(TestLayout own)
    {
        return new TestDictionaries()
            .With("en", Script.Latin, WithSentences("en"))
            .With(own.Code, own.Script, WithSentences(own.Code))
            .Corrector();
    }

    private static IEnumerable<string> WithSentences(string code)
    {
        var lines = File.ReadLines(TestDictionaries.Fixture(code)).Where(l => l.Length > 0).ToList();
        var listed = lines.Select(l => l.Split(' ')[0]).ToHashSet();
        var rarest = lines.Min(l => long.Parse(l.Split(' ')[1]));
        return lines.Concat(SentencesOf(code).SelectMany(l => l.Split(' ')).Distinct()
            .Where(w => !listed.Contains(w)).Select(w => $"{w} {rarest}"));
    }

    private static List<string> SentencesOf(string code)
    {
        return File.ReadLines(Path.Combine(TestDictionaries.FixtureDir, "Sentences", $"{code}.txt"))
            .Where(l => l.Length > 0).ToList();
    }

    // Left out: words whose keys are an English word too, where only the line can tell, Greek ones listed without their accent, and
    // the neighbour language's, which the app takes off the list.
    private static IEnumerable<string> CommonWordsOf(TestLayout own)
    {
        return Words(own.Code)
            .Where(w => w is not ("ειναι" or "αυτο") && !NeighbourWords.IsListed(own.Code, w) && w.Length >= 2 && w.All(ch => Scripts.Of(ch) == own.Script && !char.IsUpper(ch)))
            .Where(w => own.TypedOn(Layouts.English, w) is { Length: >= 4 } typed &&
                        !EnglishWords.Value.Contains(typed.Trim([.. "`[]\\;',./"])) && typed.Any(char.IsLetter) &&
                        Layouts.English.TypedOn(own, typed) == w)
            .Take(CommonWords);
    }

    private static IEnumerable<string> Words(string code)
    {
        return File.ReadLines(TestDictionaries.Fixture(code)).Select(l => l.Split(' ')[0]);
    }
}
