using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;

namespace Lapsus.Core.Tests.Correction;

public sealed class WordExceptionsTests
{
    private readonly string _enPath;
    private readonly string _ruPath;

    private static readonly List<LayoutCandidate> ToCyrillic =
        [new(Script.Cyrillic, KeyboardLayout.Ru, BundledKeyboardMaps.Ru, "ru", "ru-id")];

    public WordExceptionsTests()
    {
        _enPath = TestDictionaries.List("en", "car 900", "cat 800", "hello 700");
        _ruPath = TestDictionaries.List("ru", "привет 900", "молоко 800");
    }

    [Fact]
    public void An_excluded_word_is_not_switched()
    {
        var exceptions = new WordExceptions(["сфк"]);
        var corrector = Build(exceptions);

        var result = corrector.CorrectPhrase("сфк", Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin);

        Assert.False(result.Changed);
        Assert.Equal("сфк", result.Corrected);
    }

    [Fact]
    public void The_same_word_is_switched_when_it_is_not_excluded()
    {
        var result = Build(new WordExceptions())
            .CorrectPhrase("сфк", Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin);

        Assert.True(result.Changed);
        Assert.Equal("car", result.Corrected);
    }

    [Fact]
    public void Exclusion_also_stops_a_typo_fix()
    {
        var corrector = Build(new WordExceptions(["молок"]));

        var result = corrector.CorrectPhrase("молок", Script.Cyrillic, BundledKeyboardMaps.Ru, ToCyrillic);

        Assert.False(result.Changed);
        Assert.Equal("молок", result.Corrected);
    }

    [Fact]
    public void Only_the_excluded_word_of_a_phrase_is_spared()
    {
        var result = Build(new WordExceptions(["сфк"]))
            .CorrectPhrase("сфк сфe", Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin);

        Assert.True(result.Changed);
        Assert.StartsWith("сфк ", result.Corrected);
        Assert.NotEqual("сфк сфe", result.Corrected);
    }

    [Theory]
    [InlineData("Сфк")]
    [InlineData("сфк,")]
    [InlineData("«сфк»")]
    public void Matching_ignores_case_and_surrounding_punctuation(string typed)
    {
        var result = Build(new WordExceptions(["сфк"]))
            .CorrectPhrase(typed, Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin);

        Assert.False(result.Changed);
    }

    [Fact]
    public void A_hyphenated_entry_is_matched_before_the_word_scanner_splits_it()
    {
        // "-" is a letter on no installed layout, so the scanner splits the word
        var result = Build(new WordExceptions(["сфк-сфе"]))
            .CorrectPhrase("сфк-сфе", Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin);

        Assert.False(result.Changed);
        Assert.Equal("сфк-сфе", result.Corrected);
    }

    [Fact]
    public void The_same_hyphenated_text_is_corrected_when_it_is_not_listed()
    {
        var result = Build(new WordExceptions())
            .CorrectPhrase("сфк-сфе", Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin);

        Assert.Equal("car-cat", result.Corrected);
    }

    [Fact]
    public void An_entry_matching_half_a_chunk_still_spares_its_own_token()
    {
        var result = Build(new WordExceptions(["сфк"]))
            .CorrectPhrase("сфк-сфе", Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin);

        Assert.Equal("сфк-cat", result.Corrected);
    }

    [Fact]
    public void Adding_and_removing_reports_whether_anything_changed()
    {
        var exceptions = new WordExceptions();
        var changes = 0;
        exceptions.Changed += (_, _) => changes++;

        Assert.True(exceptions.Add("Сфк"));
        Assert.False(exceptions.Add("сфк"));
        Assert.True(exceptions.Contains("сфк,"));
        Assert.True(exceptions.Remove("СФК"));
        Assert.False(exceptions.Remove("сфк"));

        Assert.Equal(2, changes);
    }

    [Fact]
    public void Clearing_empties_the_list_in_one_change_and_keeps_the_glossary()
    {
        var exceptions = new WordExceptions(["сфк", "сфе"]);
        exceptions.SetGlossary(["helm"]);
        var changes = 0;
        exceptions.Changed += (_, _) => changes++;

        exceptions.Clear();
        exceptions.Clear();

        Assert.Empty(exceptions.Snapshot());
        Assert.False(exceptions.Contains("сфк"));
        Assert.True(exceptions.Contains("helm"));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_word_added_by_itself_is_marked_until_the_user_adds_or_removes_it()
    {
        var exceptions = new WordExceptions(["сфк", "hello"], ["сфк", "gone"]);
        Assert.Equal(["сфк"], exceptions.AutoAdded());

        exceptions.Add("hello", auto: true);
        exceptions.Add("helm", auto: true);
        Assert.Equal(["helm", "сфк"], exceptions.AutoAdded());

        exceptions.Add("helm");
        exceptions.Remove("сфк");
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

    [Fact]
    public void The_list_survives_a_rebuilt_brain()
    {
        var exceptions = new WordExceptions();
        var before = Build(exceptions);
        exceptions.Add("сфк");
        var after = Build(exceptions);

        Assert.False(before.CorrectPhrase("сфк", Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin).Changed);
        Assert.False(after.CorrectPhrase("сфк", Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin).Changed);
    }

    [Fact]
    public void A_glossary_term_is_left_alone_though_it_is_not_on_the_list()
    {
        var exceptions = new WordExceptions();
        exceptions.SetGlossary(["сфк"]);

        var result = Build(exceptions).CorrectPhrase("сфк", Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin);

        Assert.False(result.Changed);
        Assert.True(exceptions.Contains("сфк"));
        Assert.False(exceptions.IsEmpty);
        Assert.Empty(exceptions.Snapshot());
    }

    [Theory]
    [InlineData("Kubernetes|kuber|кубер", "kubernetes")]
    [InlineData("pull request", "request")]
    [InlineData("  GitHub  ", "github")]
    public void Only_the_term_of_a_glossary_line_counts_a_word_at_a_time(string line, string word)
    {
        var exceptions = new WordExceptions();
        exceptions.SetGlossary([line]);

        Assert.True(exceptions.Contains(word));
        Assert.False(exceptions.Contains("kuber"));
        Assert.False(exceptions.Contains("кубер"));
    }

    [Fact]
    public void Setting_the_glossary_again_replaces_the_old_terms_and_the_user_list_stays()
    {
        var exceptions = new WordExceptions(["сфк"]);
        exceptions.SetGlossary(["terra"]);
        exceptions.SetGlossary(["helm"]);

        Assert.False(exceptions.Contains("terra"));
        Assert.True(exceptions.Contains("helm"));
        Assert.True(exceptions.Contains("сфк"));

        exceptions.SetGlossary([]);
        Assert.False(exceptions.Contains("helm"));
        Assert.False(exceptions.IsEmpty);
    }

    [Fact]
    public void A_glossary_term_in_a_line_is_spared_the_way_a_listed_word_is()
    {
        var exceptions = new WordExceptions();
        exceptions.SetGlossary(["сфк"]);

        var result = Build(exceptions).CorrectPhrase("сфк сфe", Script.Cyrillic, BundledKeyboardMaps.Ru, ToLatin);

        Assert.StartsWith("сфк ", result.Corrected);
    }

    private static readonly List<LayoutCandidate> ToLatin =
        [new(Script.Latin, KeyboardLayout.En, BundledKeyboardMaps.En, "en", "en-id")];

    private LayoutCorrector Build(WordExceptions exceptions)
    {
        return new LayoutCorrector(
            new SpellChecker(
            [
                new DictionarySource("en", _enPath, Script.Latin),
                new DictionarySource("ru", _ruPath, Script.Cyrillic)
            ]),
            exceptions: exceptions);
    }
}
