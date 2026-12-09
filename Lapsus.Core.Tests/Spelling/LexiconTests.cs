using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;
using System.Text;

namespace Lapsus.Core.Tests.Spelling;

public sealed class LexiconTests
{
    private const string EnKeys = "`qwertyuiop[]asdfghjkl;'zxcvbnm,./";
    private const string UkrainianKeys = "ʼйцукенгшщзхїфівапролджєячсмитьбю.";

    private static readonly KeyboardMap EnMap = new(EnKeys.ToCharArray());
    private static readonly KeyboardMap UkMap = new(UkrainianKeys.ToCharArray());

    private const string UkAffix = "SET UTF-8\nSFX A Y 2\nSFX A я ею я\nSFX A я і я\n";
    private const string UkWords = "1\nполуниця/A\n";

    [Fact]
    public void Knows_a_form_the_frequency_list_lacks()
    {
        var spell = Ukrainian(lexicon: true);

        Assert.False(spell.IsKnownWord("полуницею", Script.Cyrillic, "uk"));
        Assert.True(spell.IsLexiconWord("полуницею", Script.Cyrillic, "uk"));
        Assert.False(spell.IsLexiconWord("полуницеюю", Script.Cyrillic, "uk"));
    }

    [Fact]
    public void A_short_word_is_the_frequency_list_s_to_answer_for()
    {
        var words = TestDictionaries.Hunspell("lexicon", "2\nкіт\nкоти\n", "SET UTF-8\n");
        var spell = new SpellChecker([new DictionarySource("uk", TestDictionaries.Text("lexicon", "кава 10\n"), Script.Cyrillic, words)]);

        Assert.False(spell.IsLexiconWord("кіт", Script.Cyrillic, "uk"));
        Assert.True(spell.IsLexiconWord("коти", Script.Cyrillic, "uk"));
        Assert.Equal(5, SpellChecker.MinLexiconLetters(Script.Arabic));
    }

    [Fact]
    public void Off_consults_nothing()
    {
        Assert.False(Ukrainian(lexicon: false).IsLexiconWord("полуницею", Script.Cyrillic, "uk"));
    }

    [Fact]
    public void Another_language_s_lexicon_is_no_evidence_for_this_one()
    {
        Assert.False(Ukrainian(lexicon: true).IsLexiconWord("полуницею", Script.Cyrillic, "ru"));
    }

    [Fact]
    public void A_word_the_lexicon_knows_is_not_spell_fixed_into_a_commoner_one()
    {
        var words = TestDictionaries.Hunspell("lexicon", "1\nполуниця/B\n", "SET UTF-8\nSFX B Y 1\nSFX B я і я\n");
        var list = TestDictionaries.Text("lexicon", "полиці 500\nполиця 400\n");

        var withLexicon = new WordScorer(new SpellChecker([new DictionarySource("uk", list, Script.Cyrillic, words)]));
        var withoutLexicon = new WordScorer(new SpellChecker(
            [new DictionarySource("uk", list, Script.Cyrillic, words)], lexicon: false));

        Assert.Equal(("полуниці", 0), withLexicon.SpellFix("полуниці", Script.Cyrillic, "uk"));
        Assert.Equal("полиці", withoutLexicon.SpellFix("полуниці", Script.Cyrillic, "uk").Text);
    }

    [Fact]
    public void A_slip_one_key_from_an_inflected_form_beats_a_listed_word_two_keys_off()
    {
        var words = TestDictionaries.Hunspell("lexicon", "1\nполуниця/B\n", "SET UTF-8\nSFX B Y 1\nSFX B я і я\n");
        var list = TestDictionaries.Text("lexicon", "полиці 500\nполиця 400\n");

        var withLexicon = new WordScorer(new SpellChecker([new DictionarySource("uk", list, Script.Cyrillic, words)]));
        var withoutLexicon = new WordScorer(new SpellChecker(
            [new DictionarySource("uk", list, Script.Cyrillic, words)], lexicon: false));

        Assert.Equal(("полуниці", 1), withLexicon.SpellFix("полунці", Script.Cyrillic, "uk", map: UkMap));
        Assert.Equal(("полиці", 2), withoutLexicon.SpellFix("полунці", Script.Cyrillic, "uk", map: UkMap));
    }

    [Fact]
    public void Completions_are_the_commonest_listed_words_and_never_a_key_that_lost_its_apostrophe()
    {
        var words = TestDictionaries.Hunspell("lexicon", "5\nп'ять\nп'ятниця\nполе\nполуниця\nпоряд\n", "SET UTF-8\n");
        var list = TestDictionaries.Text("lexicon", "пять 400\nполе 300\nполуниця 200\nпоряд 100\nпятниця 50\n");
        var spell = new SpellChecker([new DictionarySource("uk", list, Script.Cyrillic, words)]);

        Assert.Equal(["поле", "полуниця"], spell.Completions("По", Script.Cyrillic, 2));
        Assert.Equal(["поле", "полуниця", "поряд"], spell.Completions("п", Script.Cyrillic, 5));
        Assert.Equal(["п'ять", "п'ятниця"], spell.Completions("п'я", Script.Cyrillic, 5, "uk"));
    }

    [Fact]
    public void A_wrong_layout_word_only_the_lexicon_knows_switches_to_it()
    {
        var corrector = new LayoutCorrector(Ukrainian(lexicon: true));

        var result = corrector.CorrectPhrase("gjkeybws", Script.Latin, EnMap, ToUkrainian);

        Assert.Equal("полуниці", result.Corrected);
        Assert.Equal(KeyboardLayout.Uk, result.TargetLayout);
    }

    [Fact]
    public void It_also_settles_a_letter_on_the_full_stop_key()
    {
        var corrector = new LayoutCorrector(Ukrainian(lexicon: true));

        Assert.Equal("полуницею", corrector.CorrectPhrase("gjkeybwt.", Script.Latin, EnMap, ToUkrainian).Corrected);
    }

    private static readonly List<LayoutCandidate> ToUkrainian = [new(Script.Cyrillic, KeyboardLayout.Uk, UkMap, "uk")];

    [Fact]
    public void Reads_a_dictionary_in_its_own_legacy_encoding()
    {
        // el_GR is ISO 8859-7; .NET needs the code-page provider registered.
        var words = TestDictionaries.NewFile("lexicon", ".dic");
        var greek = Encoding.GetEncoding("ISO-8859-7", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        File.WriteAllBytes(words, greek.GetBytes("1\nκαλός\n"));
        File.WriteAllText(Path.ChangeExtension(words, ".aff"), "SET ISO8859-7\n");
        var list = TestDictionaries.Text("lexicon", "νερό 10\n");

        var spell = new SpellChecker([new DictionarySource("el", list, Script.Greek, words)]);

        Assert.True(spell.IsLexiconWord("καλός", Script.Greek, "el"));
    }

    [Fact]
    public void A_missing_lexicon_costs_only_its_own_words()
    {
        var list = TestDictionaries.Text("lexicon", "кава 10\n");

        var spell = new SpellChecker([new DictionarySource("uk", list, Script.Cyrillic, TestDictionaries.NewFile("lexicon", ".dic"))]);

        Assert.True(spell.IsKnownWord("кава", Script.Cyrillic, "uk"));
        Assert.False(spell.IsLexiconWord("кава", Script.Cyrillic, "uk"));
    }

    [Fact]
    public void A_short_abjad_form_the_lexicon_knows_is_not_respelled_where_it_stands()
    {
        // Four letters: under the abjad floor that guards layout collisions, which a word typed in Arabic has none of.
        var words = TestDictionaries.Hunspell("lexicon", "1\nجسرا\n", "SET UTF-8\n");
        var list = TestDictionaries.Text("lexicon", "سرا 1401\n");
        var scorer = new WordScorer(new SpellChecker([new DictionarySource("ar", list, Script.Arabic, words)]));

        Assert.Equal(("جسرا", 0), scorer.SpellFix("جسرا", Script.Arabic, "ar", typedInScript: true));
        Assert.Equal("سرا", scorer.SpellFix("جسرا", Script.Arabic, "ar").Text);
    }

    [Theory]
    [InlineData("δον'τ", "el")]
    [InlineData("גםמ,א", "he")]
    public void A_contraction_typed_on_another_layout_comes_back_whole(string typed, string code)
    {
        var words = TestDictionaries.Hunspell("lexicon", "1\ndon't\n", "SET UTF-8\n");
        var english = TestDictionaries.Text("lexicon", "don 100\nknow 90\n");
        var (script, layout, map, list) = code == "el"
            ? (Script.Greek, KeyboardLayout.El, BundledKeyboardMaps.El, TestDictionaries.Text("lexicon", "νερό 10\n"))
            : (Script.Hebrew, KeyboardLayout.He, BundledKeyboardMaps.He, TestDictionaries.Text("lexicon", "שלום 10\n"));

        var corrector = new LayoutCorrector(new SpellChecker(
            [new DictionarySource("en", english, Script.Latin, words), new DictionarySource(code, list, script)]));
        var latin = new LayoutSource(Script.Latin, "en", BundledKeyboardMaps.En, "en-US");
        var native = new LayoutSource(script, code, map, $"{code}-id");
        LayoutCandidate[] candidates =
        [
            new(Script.Latin, KeyboardLayout.En, BundledKeyboardMaps.En, "en", "en-US"),
            new(script, layout, map, code, $"{code}-id")
        ];

        Assert.Equal("don't", corrector.CorrectPhrase(typed, native, [latin, native], candidates).Corrected);
    }

    private static SpellChecker Ukrainian(bool lexicon)
    {
        var words = TestDictionaries.Hunspell("lexicon", UkWords, UkAffix);
        var english = TestDictionaries.Text("lexicon", "the 100\nand 90\n");
        var list = TestDictionaries.Text("lexicon", "кава 100\nмолоко 90\n");
        return new SpellChecker(
            [new DictionarySource("en", english, Script.Latin), new DictionarySource("uk", list, Script.Cyrillic, words)],
            lexicon: lexicon);
    }
}
