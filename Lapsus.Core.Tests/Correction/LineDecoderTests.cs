using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;

namespace Lapsus.Core.Tests.Correction;

public sealed class LineDecoderTests
{
    private static readonly LayoutSource English = new(Script.Latin, "en", BundledKeyboardMaps.En, "en-US");
    private static readonly LayoutSource Ukrainian = new(Script.Cyrillic, "uk", BundledKeyboardMaps.Uk, "uk-UA");

    private readonly LayoutCorrector _corrector = new(new SpellChecker(
    [
        new DictionarySource("en", TestDictionaries.Fixture("en"), Script.Latin),
        new DictionarySource("uk", TestDictionaries.Fixture("uk"), Script.Cyrillic)
    ]));

    private PhraseCorrection Correct(string word, string before, LayoutSource? active = null, WordPairs? pairs = null, bool onlyByLine = false) =>
        _corrector.CorrectPhrase(word, active ?? English, [English, Ukrainian],
        [
            new LayoutCandidate(Script.Latin, KeyboardLayout.En, BundledKeyboardMaps.En, "en", "en-US"),
            new LayoutCandidate(Script.Cyrillic, KeyboardLayout.Uk, BundledKeyboardMaps.Uk, "uk", "uk-UA")
        ], null, new CorrectionHints(Before: before, Pairs: pairs, OnlyByLine: onlyByLine));

    [Theory]
    [InlineData("z", "я")]
    [InlineData("yt", "не")]
    [InlineData("yt,", "не,")]
    public void A_short_word_takes_the_language_of_the_line(string typed, string expected)
    {
        var result = Correct(typed, "вона знає що ", onlyByLine: true);

        Assert.Equal(expected, result.Corrected);
        Assert.Equal("uk-UA", result.TargetLayoutId);
        Assert.False(Correct(typed.TrimEnd(','), "this is what ", onlyByLine: true).Changed);
    }

    [Fact]
    public void A_slip_on_the_forgotten_layout_is_read_in_the_language_of_the_line()
    {
        Assert.Equal("тут", Correct("nea", "вона чекає на мене ").Corrected);
        Assert.NotEqual("тут", Correct("nea", "this house is very ").Corrected);
    }

    [Fact]
    public void An_unlisted_name_is_never_respelled_without_asking()
    {
        var result = Correct("Sintra", "the town of ");

        Assert.True(!result.Changed || result.Doubtful);
    }

    [Fact]
    public void A_term_with_the_keys_of_a_word_is_only_offered()
    {
        var result = Correct("csv", "вона знає що їх ");

        Assert.Equal("сім", result.Corrected);
        Assert.True(result.Doubtful);
    }

    [Fact]
    public void A_form_only_the_word_forms_know_beats_a_commoner_word_further_off()
    {
        var forms = TestDictionaries.Hunspell("line-forms", "1\nдокументацию\n", "SET UTF-8\nTRY аиюцдокментй\n");
        var spell = new SpellChecker(
        [
            new DictionarySource("ru", TestDictionaries.List("line-forms", "документами 5000", "она 9000"), Script.Cyrillic, forms)
        ]);

        Assert.Equal("документацию", Assert.Single(
            spell.QuickFixes("документацюи", "ru", BundledKeyboardMaps.Ru, 8)));
    }

    [Theory]
    [InlineData(300, true)]
    [InlineData(0, false)]
    public void A_word_whose_forms_take_too_long_to_check_is_left_alone(int limitMs, bool changed)
    {
        var forms = TestDictionaries.Hunspell("line-forms", "1\nдокументацию\n", "SET UTF-8\nTRY аиюцдокментй\n");
        var russian = new LayoutSource(Script.Cyrillic, "ru", BundledKeyboardMaps.Ru, "ru-RU");
        var corrector = new LayoutCorrector(new SpellChecker(
        [
            new DictionarySource("ru", TestDictionaries.List("line-forms", "документами 5000", "она 9000"), Script.Cyrillic, forms)
        ])) { FormTime = TimeSpan.FromMilliseconds(limitMs) };

        var result = corrector.CorrectPhrase("документацюи", russian, [russian],
            [new LayoutCandidate(Script.Cyrillic, KeyboardLayout.Ru, BundledKeyboardMaps.Ru, "ru", "ru-RU")],
            null, new CorrectionHints(Before: "она "));

        Assert.Equal(changed, result.Changed);
        Assert.Null(SpellChecker.FormTimeLeft);
    }

    private static PhraseCorrection Latin(string typed, string before, params LayoutSource[] layouts)
    {
        var corrector = new LayoutCorrector(new SpellChecker(layouts.Select(l =>
            new DictionarySource(l.LanguageCode!, TestDictionaries.Fixture(l.LanguageCode!), l.Script!.Value))));
        return corrector.CorrectPhrase(typed, layouts[0], layouts,
            layouts.Select(l => new LayoutCandidate(l.Script!.Value, null, l.Map, l.LanguageCode, l.LayoutId)).ToList(),
            null, new CorrectionHints(Before: before));
    }

    private PhraseCorrection Press(string line, LayoutSource active) =>
        _corrector.CorrectPhrase(line, active, [English, Ukrainian],
        [
            new LayoutCandidate(Script.Latin, KeyboardLayout.En, BundledKeyboardMaps.En, "en", "en-US"),
            new LayoutCandidate(Script.Cyrillic, KeyboardLayout.Uk, BundledKeyboardMaps.Uk, "uk", "uk-UA")
        ], null, new CorrectionHints(Pressed: true));

    [Theory]
    [InlineData("the good 's")]
    [InlineData("flat-out good")]
    public void The_hotkey_keeps_what_the_rules_read_with_an_apostrophe_or_a_hyphen(string meant)
    {
        var typed = LayoutTranscoder.Transcode(meant, BundledKeyboardMaps.En, BundledKeyboardMaps.Uk);

        Assert.Equal(meant, Press(typed, Ukrainian).Corrected);
    }

    [Fact]
    public void The_hotkey_reads_a_hyphenated_word_typed_on_the_english_layout()
    {
        var typed = LayoutTranscoder.Transcode("по-перше це добре", BundledKeyboardMaps.Uk, BundledKeyboardMaps.En);

        Assert.Equal("по-перше це добре", Press(typed, English).Corrected);
    }

    [Fact]
    public void A_contraction_does_not_lose_its_first_letter()
    {
        var typed = LayoutTranscoder.Transcode("i'm good", BundledKeyboardMaps.En, BundledKeyboardMaps.Uk);

        Assert.DoesNotMatch("^'m ", Press(typed, Ukrainian).Corrected);
    }

    [Fact]
    public void The_hotkey_reads_a_slip_by_the_words_after_it()
    {
        var result = Press("nea dscsv yt", English);

        Assert.StartsWith("тут ", result.Corrected);
        Assert.Equal("uk-UA", result.TargetLayoutId);
    }

    [Fact]
    public void A_word_no_list_has_is_not_respelled_where_its_keys_read_well()
    {
        Assert.Equal("містеру", Press("vscnthe", English).Corrected);
    }

    [Fact]
    public void The_hotkey_switches_to_the_layout_of_most_of_the_line()
    {
        var result = Press("nea dscsv yt github", English);

        Assert.EndsWith(" github", result.Corrected);
        Assert.Equal("uk-UA", result.TargetLayoutId);
    }

    [Fact]
    public void A_word_typed_without_any_of_its_accents_is_found()
    {
        var polish = new LayoutSource(Script.Latin, "pl", BundledKeyboardMaps.En, "pl-PL");
        var spell = new SpellChecker(
            [new DictionarySource("pl", TestDictionaries.List("pl-marks", "zacząć 9000", "zaczął 3000", "chce 8000", "on 9000"), Script.Latin)]);
        var result = new LayoutCorrector(spell).CorrectPhrase("zaczac", polish, [polish],
            [new LayoutCandidate(Script.Latin, null, polish.Map, "pl", "pl-PL")], null, new CorrectionHints(Before: "on chce "));

        Assert.Equal("zacząć", result.Corrected);
    }

    private static readonly LayoutSource German = new(Script.Latin, "de", TestKeyboardMaps.GermanQwertz, "de-DE");

    [Fact]
    public void Swapped_letters_of_two_latin_layouts_are_read_by_the_line()
    {
        var result = Latin("yusammen", "wir gehen ", English, German);

        Assert.Equal("zusammen", result.Corrected);
        Assert.Equal("de-DE", result.TargetLayoutId);
        Assert.False(Latin("yes", "this is what you want ", English, German).Changed);
    }

    [Fact]
    public void One_layout_alone_is_read_too()
    {
        Assert.Equal("nicht", Latin("nciht", "das ist ", German).Corrected);
        Assert.Null(Latin("nciht", "das ist ", German).TargetLayoutId);
    }

    [Fact]
    public void A_fix_nobody_asked_for_never_reads_a_layout_that_is_not_installed()
    {
        var result = Latin("Biosph're", "das ist die ", English, German);

        Assert.Equal(Script.Latin, Scripts.Dominant(result.Corrected));
    }

    [Fact]
    public void A_word_under_a_hebrew_prefix_is_a_word()
    {
        var hebrew = new LayoutSource(Script.Hebrew, "he", BundledKeyboardMaps.He, "he-IL");
        var spell = new SpellChecker([new DictionarySource("he", TestDictionaries.Fixture("he"), Script.Hebrew)]);

        Assert.NotNull(spell.LogProbability("שהבית", "he", out var counted));
        Assert.False(counted);
        Assert.False(Latin("שהבית", "אני חושב ", hebrew).Changed);
    }

    [Fact]
    public void The_pairs_this_user_writes_tip_the_choice()
    {
        var pairs = new WordPairs();
        for (var i = 0; i < 6; i++)
            pairs.Note("my", "house");

        Assert.Equal("house", Correct("hosue", "this is my ", pairs: pairs).Corrected);
        Assert.False(Correct("hosue", "this is my ", pairs: pairs).Doubtful);
    }

    [Fact]
    public void A_short_word_is_left_alone_where_a_language_has_no_full_list()
    {
        var belarusian = new LayoutSource(Script.Cyrillic, "be", BundledKeyboardMaps.Be, "be-BY");
        var result = _corrector.CorrectPhrase("yt", English, [English, Ukrainian, belarusian],
        [
            new LayoutCandidate(Script.Cyrillic, KeyboardLayout.Uk, BundledKeyboardMaps.Uk, "uk", "uk-UA"),
            new LayoutCandidate(Script.Cyrillic, KeyboardLayout.Be, BundledKeyboardMaps.Be, "be", "be-BY")
        ], null, new CorrectionHints(Before: "вона знає що ", OnlyByLine: true));

        Assert.False(result.Changed);
    }
}
