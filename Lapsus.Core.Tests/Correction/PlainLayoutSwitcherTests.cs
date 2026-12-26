using Lapsus.Core.Correction;
using Lapsus.Core.Layout;

namespace Lapsus.Core.Tests.Correction;

public class PlainLayoutSwitcherTests
{
    private static readonly TestLayout English = Layouts.English;

    // key, one word, two words more
    public static TheoryData<string, string, string> Words => new()
    {
        { "uk", "вітання", "добрий день" },
        { "uk-apple", "вітання", "добрий день" },
        { "ru", "привет", "добрый день" },
        { "be", "прывітанне", "добры дзень" },
        { "bg", "здравей", "добър ден" },
        { "bg-phonetic", "здравей", "добър ден" },
        { "bg-bds", "здравей", "добър ден" },
        { "mk", "здраво", "добар ден" },
        { "el", "σωστα", "καλη μερα" },
        { "he", "שלום", "בוקר טוב" },
        { "ar", "مرحبا", "صباح الخير" },
        { "ka", "გამარჯობა", "დილა მშვიდობისა" },
        { "hy", "բարեւ", "բարի լույս" },
        { "ko", "안녕", "좋은 아침" }
    };

    public static TheoryData<string> Keys => Layouts.Keys;

    [Fact]
    public void Every_layout_has_its_words()
    {
        Assert.Equal(Layouts.Others.Select(l => l.Key).Order(), Words.Select(row => (string)row[0]).Order());
    }

    [Fact]
    public void It_is_ready_with_no_dictionary_and_no_model()
    {
        Assert.True(new PlainLayoutSwitcher().IsReady);
    }

    [Theory]
    [MemberData(nameof(Words))]
    public void Latin_keystrokes_are_read_as_the_other_layout(string key, string word, string phrase)
    {
        var own = Layouts.Find(key);

        var result = Switch(own, English, own.TypedOn(English, word));
        Assert.True(result.Changed);
        Assert.Equal(word, result.Corrected);
        Assert.Equal(own.Candidate.Target, result.TargetLayout);
        Assert.Equal(own.Candidate.LayoutId, result.TargetLayoutId);

        Assert.Equal(phrase, Switch(own, English, own.TypedOn(English, phrase)).Corrected);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void The_other_direction_works_the_same_way(string key)
    {
        var own = Layouts.Find(key);

        var result = Switch(own, own, English.TypedOn(own, "car"));

        Assert.Equal("car", result.Corrected);
        Assert.Equal(KeyboardLayout.En, result.TargetLayout);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void Nothing_is_known_so_a_typo_and_a_real_word_are_carried_across_alike(string key)
    {
        var own = Layouts.Find(key);

        foreach (var typed in new[] { "hello", "helo", "hello world" })
        {
            var result = Switch(own, English, typed);

            Assert.True(result.Changed);
            Assert.Equal(English.TypedOn(own, typed), result.Corrected);
        }
    }

    [Theory]
    [MemberData(nameof(Words))]
    public void The_typed_whitespace_is_left_exactly_as_it_was(string key, string word, string phrase)
    {
        var own = Layouts.Find(key);

        Assert.Equal($" {word}  {phrase} ", Switch(own, English, own.TypedOn(English, $" {word}  {phrase} ")).Corrected);
    }

    [Theory]
    [InlineData("rfdf", KeyboardLayout.Uk)]
    [InlineData("rfdf", KeyboardLayout.Be)]
    [InlineData("lvpfh", KeyboardLayout.Ar)]
    [InlineData("akuo", KeyboardLayout.He)]
    [InlineData("dkssud", KeyboardLayout.Ko)]
    [InlineData("kalo", KeyboardLayout.El)]
    [InlineData("gamarjoba", KeyboardLayout.Ka)]
    public void The_tie_break_language_picks_the_target(string typed, KeyboardLayout preferred)
    {
        var candidates = Layouts.Others.Select(l => l.Candidate).Prepend(English.Candidate).ToList();

        var result = new PlainLayoutSwitcher()
            .CorrectPhrase(typed, English.Source, [English.Source], candidates, preferred);

        Assert.Equal(preferred, result.TargetLayout);
    }

    [Theory]
    [InlineData("ru", "uk", "привет")]
    [InlineData("bg", "mk", "добре")]
    [InlineData("bg-bds", "bg", "добре")]
    public void Another_layout_of_the_same_script_is_not_the_first_answer(string active, string other, string typed)
    {
        var own = Layouts.Find(active);

        var result = new PlainLayoutSwitcher()
            .CorrectPhrase(typed, own.Source, [own.Source], [own.Candidate, Layouts.Find(other).Candidate]);

        Assert.False(result.Changed);
        Assert.Equal(typed, result.Corrected);
    }

    [Fact]
    public void With_no_candidate_layout_nothing_happens()
    {
        Assert.False(new PlainLayoutSwitcher().CorrectPhrase("akuo", English.Source, [English.Source], []).Changed);
    }

    [Fact]
    public void The_hotkey_may_cycle_the_other_layouts()
    {
        Assert.True(new PlainLayoutSwitcher().SupportsLayoutCycle);
    }

    [Fact]
    public void It_claims_no_vocabulary()
    {
        IPhraseCorrector plain = new PlainLayoutSwitcher();

        Assert.All(Enum.GetValues<Script>(), script => Assert.False(plain.Knows(script)));
    }

    [Theory]
    [MemberData(nameof(Words))]
    public void A_mixed_line_pulls_the_wrong_layout_tail_into_the_rest(string key, string word, string phrase)
    {
        var own = Layouts.Find(key);

        var result = Switch(own, English, $"{phrase} {own.TypedOn(English, word)}");

        Assert.True(result.Changed);
        Assert.Equal($"{phrase} {word}", result.Corrected);
        Assert.Equal(own.Candidate.Target, result.TargetLayout);
    }

    [Theory]
    [MemberData(nameof(Words))]
    public void An_even_split_is_read_as_a_slip_at_the_end(string key, string word, string phrase)
    {
        var own = Layouts.Find(key);
        var typed = $"{word} {own.TypedOn(English, word)}";

        Assert.Equal($"{word} {word}", Switch(own, English, typed).Corrected);
        Assert.Equal($"{word} {word}", Switch(own, own, typed).Corrected);
        Assert.Equal($"{phrase} {phrase}", Switch(own, own, $"{phrase} {own.TypedOn(English, phrase)}").Corrected);
    }

    [Theory]
    [MemberData(nameof(Words))]
    public void A_word_on_the_leave_alone_list_is_not_converted(string key, string word, string phrase)
    {
        var own = Layouts.Find(key);
        var exceptions = new WordExceptions(["hello", "we-on"]);

        Assert.False(Switch(own, English, "hello", exceptions).Changed);
        Assert.Equal($"hello {word}", Switch(own, English, $"hello {own.TypedOn(English, word)}", exceptions).Corrected);
        Assert.Equal($"we-on {phrase}", Switch(own, English, $"we-on {own.TypedOn(English, phrase)}", exceptions).Corrected);
    }

    private static PhraseCorrection Switch(TestLayout own, TestLayout active, string typed, WordExceptions? exceptions = null)
    {
        return new PlainLayoutSwitcher(exceptions).CorrectPhrase(
            typed, active.Source, [English.Source, own.Source], [English.Candidate, own.Candidate]);
    }
}
