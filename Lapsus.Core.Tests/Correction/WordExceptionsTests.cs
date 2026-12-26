using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;

namespace Lapsus.Core.Tests.Correction;

public sealed class WordExceptionsTests
{
    public static TheoryData<string> Keys => Layouts.Keys;

    public static TheoryData<string> CasedKeys => Layouts.CasedKeys;

    [Theory]
    [MemberData(nameof(Keys))]
    public void An_excluded_word_is_not_switched(string key)
    {
        var car = Forgotten(key, "car");

        var result = Correct(key, car, new WordExceptions([car]));

        Assert.False(result.Changed);
        Assert.Equal(car, result.Corrected);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void The_same_word_is_switched_when_it_is_not_excluded(string key)
    {
        var result = Correct(key, Forgotten(key, "cat"), new WordExceptions());

        Assert.True(result.Changed);
        Assert.Equal("cat", result.Corrected);
    }

    [Theory]
    [InlineData("ru", "молок", "молоко")]
    [InlineData("be", "малак", "малако")]
    [InlineData("el", "καλημερ", "καλημερα")]
    [InlineData("he", "תוד", "תודה")]
    [InlineData("ar", "مرحب", "مرحبا")]
    [InlineData("ka", "გამარჯობ", "გამარჯობა")]
    [InlineData("hy", "բարե", "բարեւ")]
    public void Exclusion_also_stops_a_typo_fix(string key, string typed, string meant)
    {
        var own = Layouts.Find(key);
        var spell = new TestDictionaries().With(own.Code, own.Script, $"{meant} 900").SpellChecker();

        Assert.Equal(meant, Correct(key, typed, new WordExceptions(), spell).Corrected);
        Assert.Equal(typed, Correct(key, typed, new WordExceptions([typed]), spell).Corrected);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void Only_the_excluded_word_of_a_phrase_is_spared(string key)
    {
        var car = Forgotten(key, "car");

        var result = Correct(key, $"{car} {Forgotten(key, "cat")}", new WordExceptions([car]));

        Assert.Equal($"{car} cat", result.Corrected);
    }

    [Theory]
    [MemberData(nameof(CasedKeys))]
    public void Matching_ignores_case(string key)
    {
        var car = Forgotten(key, "car");

        Assert.False(Correct(key, char.ToUpperInvariant(car[0]) + car[1..], new WordExceptions([car])).Changed);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void Matching_ignores_surrounding_punctuation(string key)
    {
        var car = Forgotten(key, "car");

        Assert.False(Correct(key, $"{car}!", new WordExceptions([car])).Changed);
        Assert.False(Correct(key, $"«{car}»", new WordExceptions([car])).Changed);
    }

    // "-" is a letter on no installed layout, so the scanner splits the word
    [Theory]
    [MemberData(nameof(Keys))]
    public void A_hyphenated_entry_is_matched_before_the_word_scanner_splits_it(string key)
    {
        var (car, cat) = (Forgotten(key, "car"), Forgotten(key, "cat"));

        Assert.Equal($"{car}-{cat}", Correct(key, $"{car}-{cat}", new WordExceptions([$"{car}-{cat}"])).Corrected);
        Assert.Equal("car-cat", Correct(key, $"{car}-{cat}", new WordExceptions()).Corrected);
        Assert.Equal($"{car}-cat", Correct(key, $"{car}-{cat}", new WordExceptions([car])).Corrected);
    }

    [Fact]
    public void Adding_and_removing_reports_whether_anything_changed()
    {
        var exceptions = new WordExceptions();
        var changes = 0;
        exceptions.Changed += (_, _) => changes++;

        Assert.True(exceptions.Add("Καλά"));
        Assert.False(exceptions.Add("καλά"));
        Assert.True(exceptions.Contains("καλά,"));
        Assert.True(exceptions.Remove("ΚΑΛΆ"));
        Assert.False(exceptions.Remove("καλά"));

        Assert.Equal(2, changes);
    }

    [Fact]
    public void Clearing_empties_the_list_in_one_change_and_keeps_the_glossary()
    {
        var exceptions = new WordExceptions(["שלום", "مرحبا"]);
        exceptions.SetGlossary(["helm"]);
        var changes = 0;
        exceptions.Changed += (_, _) => changes++;

        exceptions.Clear();
        exceptions.Clear();

        Assert.Empty(exceptions.Snapshot());
        Assert.False(exceptions.Contains("שלום"));
        Assert.True(exceptions.Contains("helm"));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_word_added_by_itself_is_marked_until_the_user_adds_or_removes_it()
    {
        var exceptions = new WordExceptions(["안녕", "hello"], ["안녕", "gone"]);
        Assert.Equal(["안녕"], exceptions.AutoAdded());

        exceptions.Add("hello", auto: true);
        exceptions.Add("helm", auto: true);
        Assert.Equal(["helm", "안녕"], exceptions.AutoAdded());

        exceptions.Add("helm");
        exceptions.Remove("안녕");
        Assert.Empty(exceptions.AutoAdded());
        Assert.Equal(["hello", "helm"], exceptions.Snapshot());
    }

    [Fact]
    public void Several_words_are_added_in_one_change()
    {
        var exceptions = new WordExceptions(["helm"]);
        var changes = 0;
        exceptions.Changed += (_, _) => changes++;

        Assert.True(exceptions.AddAll(["kubectl", "123", "Helm", "terra"]));
        Assert.False(exceptions.AddAll(["terra"]));

        Assert.Equal(["helm", "kubectl", "terra"], exceptions.Snapshot());
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_word_with_no_letters_is_not_remembered()
    {
        var exceptions = new WordExceptions();

        Assert.False(exceptions.Add("123"));
        Assert.False(exceptions.Add("!!!"));
        Assert.Empty(exceptions.Snapshot());
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void The_list_survives_a_rebuilt_brain(string key)
    {
        var car = Forgotten(key, "car");
        var exceptions = new WordExceptions();
        var before = Build(key, exceptions);
        exceptions.Add(car);
        var after = Build(key, exceptions);

        Assert.False(Correct(key, car, before).Changed);
        Assert.False(Correct(key, car, after).Changed);
    }


    [Theory]
    [MemberData(nameof(Keys))]
    public void A_glossary_term_is_left_alone_though_it_is_not_on_the_list(string key)
    {
        var car = Forgotten(key, "car");
        var exceptions = new WordExceptions();
        exceptions.SetGlossary([car]);

        Assert.Equal($"{car} cat", Correct(key, $"{car} {Forgotten(key, "cat")}", exceptions).Corrected);
        Assert.True(exceptions.Contains(car));
        Assert.False(exceptions.IsEmpty);
        Assert.Empty(exceptions.Snapshot());
    }


    [Theory]
    [InlineData("Kubernetes|kuber|쿠버", "kubernetes")]
    [InlineData("pull request", "request")]
    [InlineData("  GitHub  ", "github")]
    public void Only_the_term_of_a_glossary_line_counts_a_word_at_a_time(string line, string word)
    {
        var exceptions = new WordExceptions();
        exceptions.SetGlossary([line]);

        Assert.True(exceptions.Contains(word));
        Assert.False(exceptions.Contains("kuber"));
        Assert.False(exceptions.Contains("쿠버"));
    }

    [Fact]
    public void Setting_the_glossary_again_replaces_the_old_terms_and_the_user_list_stays()
    {
        var exceptions = new WordExceptions(["안녕"]);
        exceptions.SetGlossary(["terra"]);
        exceptions.SetGlossary(["helm"]);

        Assert.False(exceptions.Contains("terra"));
        Assert.True(exceptions.Contains("helm"));
        Assert.True(exceptions.Contains("안녕"));

        exceptions.SetGlossary([]);
        Assert.False(exceptions.Contains("helm"));
        Assert.False(exceptions.IsEmpty);
    }

    // English typed with the other layout on.
    private static string Forgotten(string key, string word)
    {
        return Layouts.English.TypedOn(Layouts.Find(key), word);
    }

    private static PhraseCorrection Correct(string key, string typed, WordExceptions exceptions, SpellChecker? spell = null)
    {
        return Correct(key, typed, Build(key, exceptions, spell));
    }

    private static PhraseCorrection Correct(string key, string typed, LayoutCorrector corrector)
    {
        var own = Layouts.Find(key);
        return corrector.CorrectPhrase(typed, own.Source, [Layouts.English.Source, own.Source],
            [Layouts.English.Candidate, own.Candidate]);
    }

    private static LayoutCorrector Build(string key, WordExceptions exceptions, SpellChecker? spell = null)
    {
        var own = Layouts.Find(key);
        return new LayoutCorrector(spell ?? new TestDictionaries()
            .With("en", Script.Latin, "car 900", "cat 800", "hello 700")
            .WithFixture(own.Code, own.Script)
            .SpellChecker(), exceptions: exceptions);
    }
}
