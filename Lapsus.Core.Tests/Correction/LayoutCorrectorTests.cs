using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;
using Lapsus.Core.Tests.Support;

namespace Lapsus.Core.Tests.Correction;

public class LayoutCorrectorTests
{
    private readonly LayoutCorrector _corrector = new(null);

    private static readonly LayoutSource Latin = new(Script.Latin, "en", BundledKeyboardMaps.En, "en");

    private static readonly LayoutSource Cyrillic = new(Script.Cyrillic, "ru", BundledKeyboardMaps.Ru, "ru");

    private static readonly LayoutCandidate[] EnRu =
    [
        new(Script.Latin, KeyboardLayout.En, BundledKeyboardMaps.En, "en", "en"),
        new(Script.Cyrillic, KeyboardLayout.Ru, BundledKeyboardMaps.Ru, "ru", "ru")
    ];

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Auto_handles_empty_input(string input)
    {
        var result = _corrector.CorrectPhrase(input);
        Assert.False(result.Changed);
        Assert.Equal(input, result.Corrected);
    }

    [Theory]
    [InlineData("тільки-но", "тільки-но")]
    [InlineData("тільки-но,", "тільки-но,")]
    [InlineData("тілки-на", "тільки-на")]
    public void Half_of_a_known_hyphenated_word_is_not_respelled(string typed, string expected)
    {
        var list = TestDictionaries.List("uk", "тільки 9000", "по 8000", "на 7000", "тільки-но 50");
        var corrector = new LayoutCorrector(new SpellChecker([new DictionarySource("uk", list, Script.Cyrillic)]));
        var ukrainian = new LayoutSource(Script.Cyrillic, "uk", BundledKeyboardMaps.Uk, "uk");

        var result = corrector.CorrectPhrase(typed, ukrainian, [ukrainian],
            [new LayoutCandidate(Script.Cyrillic, KeyboardLayout.Uk, BundledKeyboardMaps.Uk, "uk", "uk")]);

        Assert.Equal(expected, result.Corrected);
    }

    [Theory]
    [InlineData("-“cat")]
    [InlineData("-“привет")]
    [InlineData("=/«word")]
    public void Untypable_punctuation_does_not_drop_the_characters_before_it(string input)
    {
        var result = _corrector.CorrectPhrase(input);
        Assert.Equal(input, result.Corrected);
    }

    [Theory]
    [InlineData("ghbdtn vbh", "привет мир")]
    [InlineData("ghbdtn rfr ltkf", "привет как дела")]
    [InlineData("hello ghbdtn", "hello привет")]
    public void With_a_list_for_one_language_only_the_line_still_crosses_whole(string typed, string expected)
    {
        var en = TestDictionaries.List("en-only", "hello 500", "world 400", "car 300", "cat 200", "the 900");
        var corrector = new LayoutCorrector(new SpellChecker([new DictionarySource("en", en, Script.Latin)]));

        Assert.Equal(expected, corrector.CorrectPhrase(typed, Latin, [Latin], EnRu).Corrected);
    }

    [Theory]
    [InlineData("еру", "the")]
    [InlineData("еуые", "test")]
    [InlineData("сщву", "code")]
    [InlineData("нщг", "you")]
    public void A_built_in_english_list_brings_short_english_words_back_from_cyrillic_keys(string typed, string expected)
    {
        var ru = TestDictionaries.List("ru-short", "ему 900", "ее 800", "сегодня 700", "привет 600", "код 100");
        var en = TestDictionaries.List("en-core", "the 900", "you 800", "test 500", "code 400");
        var corrector = new LayoutCorrector(new SpellChecker([
            new DictionarySource("ru", ru, Script.Cyrillic),
            new DictionarySource("en", en, Script.Latin, LookupOnly: true)
        ]));

        Assert.Equal(expected, corrector.CorrectPhrase(typed, Cyrillic, [Latin, Cyrillic], EnRu).Corrected);
    }

    [Theory]
    [InlineData("ыучн", "sexy")]
    [InlineData("зштл", "pink")]
    [InlineData("сегодя", "сегодня")]
    public void With_no_english_list_the_likelier_of_two_unknown_readings_wins(string typed, string expected)
    {
        var en = TestDictionaries.List("en-core", "the 900", "you 800", "test 500", "code 400");
        var corrector = new LayoutCorrector(new SpellChecker([
            new DictionarySource("ru", TestDictionaries.Fixture("ru"), Script.Cyrillic),
            new DictionarySource("en", en, Script.Latin, LookupOnly: true)
        ]));

        Assert.Equal(expected, corrector.CorrectPhrase(typed, Cyrillic, [Latin, Cyrillic], EnRu).Corrected);
    }

    [Theory]
    [InlineData("goat", "goat")]
    [InlineData("пщфе", "goat")]
    public void A_word_the_user_keeps_writing_is_known_where_no_list_has_it(string typed, string expected)
    {
        var ru = TestDictionaries.List("ru-goat", "еще 900", "привет 800", "где 700", "как 600");
        var kept = TestDictionaries.List("user-goat", "goat 1");
        var corrector = new LayoutCorrector(new SpellChecker([
            new DictionarySource("ru", ru, Script.Cyrillic),
            new DictionarySource("user-Latin", kept, Script.Latin, LookupOnly: true)
        ]));
        var source = typed == "goat" ? Latin : Cyrillic;

        Assert.Equal(expected, corrector.CorrectPhrase(typed, source, [Latin, Cyrillic], EnRu).Corrected);
    }
}
