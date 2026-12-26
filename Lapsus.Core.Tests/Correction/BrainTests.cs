using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;

namespace Lapsus.Core.Tests.Correction;

public sealed class BrainTests
{
    private const string EnKeys = "`qwertyuiop[]asdfghjkl;'zxcvbnm,./";
    private const string UkrainianKeys = "ʼйцукенгшщзхїфівапролджєячсмитьбю.";
    private const string RussianKeys = "ёйцукенгшщзхъфывапролджэячсмитьбю.";
    private const string BelarusianKeys = "ёйцукенгшўзх'фывапролджэячсмітьбю.";

    private static readonly KeyboardMap EnMap = new(EnKeys.ToCharArray());
    private static readonly KeyboardMap UkMap = new(UkrainianKeys.ToCharArray());
    private static readonly KeyboardMap RuMap = new(RussianKeys.ToCharArray());
    private static readonly KeyboardMap BeMap = new(BelarusianKeys.ToCharArray());

    private readonly string _enPath;
    private readonly string _ukPath;
    private readonly string _ruPath;
    private readonly LayoutCorrector _corrector;

    public BrainTests()
    {
        _enPath = TestDictionaries.List("en", "cat 100", "car 80", "can 60", "milk 70", "with 90");
        _ukPath = TestDictionaries.List("uk", "кава 100", "молоко 90", "молоком 90", "молоток 90", "з 200");
        _ruPath = TestDictionaries.List("ru", "привет 100", "как 100", "как-цуке 100");

        var spell = new SpellChecker(new[]
        {
            new DictionarySource("en", _enPath, Script.Latin),
            new DictionarySource("uk", _ukPath, Script.Cyrillic),
            new DictionarySource("ru", _ruPath, Script.Cyrillic)
        });
        _corrector = new LayoutCorrector(spell);
    }

    private static readonly List<LayoutCandidate> ToRussian = [new(Script.Cyrillic, KeyboardLayout.Ru, RuMap)];

    [Fact]
    public void Keys_only_switches_the_layout_but_invents_no_edit()
    {
        var en = new LayoutSource(Script.Latin, "en", EnMap, "en");
        var keysOnly = new CorrectionHints(KeysOnly: true);

        var switched = _corrector.CorrectPhrase("ghbdtn", en, [en], ToRussian, null, keysOnly);
        Assert.Equal("привет", switched.Corrected);

        Assert.Equal("milk", _corrector.CorrectPhrase("mlik", en, [en], ToRussian).Corrected);
        Assert.False(_corrector.CorrectPhrase("mlik", en, [en], ToRussian, null, keysOnly).Changed);
    }

    // only "как-цуке" is listed; keys-only must not split off "цуке" as the Latin "wert"
    [Fact]
    public void Keys_only_does_not_strand_half_a_word_untransliterated()
    {
        var en = new LayoutSource(Script.Latin, "en", EnMap, "en");
        var keysOnly = new CorrectionHints(KeysOnly: true);

        var switched = _corrector.CorrectPhrase("rfrwert", en, [en], ToRussian, null, keysOnly);
        Assert.Equal("какцуке", switched.Corrected);

        var withTypos = _corrector.CorrectPhrase("rfrwert", en, [en], ToRussian);
        Assert.Equal("как-цуке", withTypos.Corrected);
    }

    // key, a line typed right, a word of the list, the same word mistyped (none for Korean: it is never typo-fixed)
    public static TheoryData<string, string, string, string?> Lines => new()
    {
        { "uk", "кава з молоком", "молоко", "молок" },
        { "ru", "кофе с молоком", "спасибо", "спосибо" },
        { "be", "кава з малаком", "дзякуй", "дзякй" },
        { "bg", "кафе със захар", "благодаря", "благдаря" },
        { "mk", "кафе со млеко", "благодарам", "благодрам" },
        { "el", "καφές με γάλα", "παρακαλώ", "παρκαλώ" },
        { "he", "קפה עם חלב", "תודה", "תודב" },
        { "ar", "قهوة مع حليب", "مرحبا", "مرحنا" },
        { "ka", "ყავა და რძე", "გმადლობთ", "გმადლობ" },
        { "hy", "սուրճ եւ կաթ", "խնդրեմ", "խնդեմ" },
        { "ko", "커피 하고 우유", "고마워요", null }
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void A_word_is_read_off_the_wrong_layout_both_ways(string key, string line, string word, string? slip)
    {
        _ = slip;
        var own = Layouts.Find(key);

        var into = Correct(own, line, word, Layouts.English, own.TypedOn(Layouts.English, word));
        Assert.Equal(word, into.Corrected);
        Assert.Equal(own.Candidate.Target, into.TargetLayout);

        var back = Correct(own, line, word, own, Layouts.English.TypedOn(own, "milk"));
        Assert.Equal("milk", back.Corrected);
        Assert.Equal(KeyboardLayout.En, back.TargetLayout);
    }

    public static TheoryData<string, string, string, string> Slips
    {
        get
        {
            var data = new TheoryData<string, string, string, string>();
            foreach (var row in Lines)
                if (row[3] is string slip)
                    data.Add((string)row[0], (string)row[1], (string)row[2], slip);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Slips))]
    public void An_in_place_typo_fix_does_not_switch_the_layout(string key, string line, string word, string slip)
    {
        var result = Correct(Layouts.Find(key), line, word, Layouts.Find(key), slip);

        Assert.Equal(word, result.Corrected);
        Assert.Null(result.TargetLayout);
    }

    [Theory]
    [MemberData(nameof(Lines))]
    public void A_word_and_a_line_typed_right_stay(string key, string line, string word, string? slip)
    {
        _ = slip;
        var own = Layouts.Find(key);

        Assert.False(Correct(own, line, word, own, word).Changed);
        Assert.False(Correct(own, line, word, own, line).Changed);
    }

    private static PhraseCorrection Correct(TestLayout own, string line, string word, TestLayout active, string typed)
    {
        return new TestDictionaries()
            .With("en", Script.Latin, "cat 100", "milk 70", "with 90")
            .With(own.Code, own.Script, line.Split(' ').Append(word).Select(w => $"{w} 100"))
            .Corrector()
            .CorrectPhrase(typed, active.Source, [Layouts.English.Source, own.Source],
                [Layouts.English.Candidate, own.Candidate]);
    }

    [Theory]
    [InlineData(KeyboardLayout.Uk, KeyboardLayout.Uk)]
    [InlineData(KeyboardLayout.Be, KeyboardLayout.Be)]
    [InlineData(null, KeyboardLayout.Be)]
    public void Preferred_layout_breaks_a_tie(KeyboardLayout? preferred, KeyboardLayout expected)
    {
        var candidates = new List<LayoutCandidate>
        {
            new(Script.Cyrillic, KeyboardLayout.Be, BeMap),
            new(Script.Cyrillic, KeyboardLayout.Uk, UkMap)
        };

        var result = _corrector.CorrectPhrase("rfdf", Script.Latin, EnMap, candidates, preferred);

        Assert.True(result.Changed);
        Assert.Equal("кава", result.Corrected);
        Assert.Equal(expected, result.TargetLayout);
    }

    [Theory]
    [InlineData(KeyboardLayout.Be, KeyboardLayout.Be)]
    [InlineData(KeyboardLayout.Uk, KeyboardLayout.Uk)]
    public void The_preferred_layout_still_breaks_a_tie_between_two_words_of_different_frequency(
        KeyboardLayout preferred, KeyboardLayout expected)
    {
        var bePath = TestDictionaries.List("be-freq", "кава 100", "дом 100000");
        var ukPath = TestDictionaries.List("uk-freq", "кава 5000", "хата 6000");
        var spell = new SpellChecker(
        [
            new DictionarySource("be", bePath, Script.Cyrillic),
            new DictionarySource("uk", ukPath, Script.Cyrillic)
        ]);
        var corrector = new LayoutCorrector(spell);

        var candidates = new List<LayoutCandidate>
        {
            new(Script.Cyrillic, KeyboardLayout.Be, BeMap, "be"),
            new(Script.Cyrillic, KeyboardLayout.Uk, UkMap, "uk")
        };

        var result = corrector.CorrectPhrase("rfdf", Script.Latin, EnMap, candidates, preferred);

        Assert.True(result.Changed);
        Assert.Equal("кава", result.Corrected);
        Assert.Equal(expected, result.TargetLayout);
    }

    [Theory]
    [InlineData(null, KeyboardLayout.Uk)]
    [InlineData(KeyboardLayout.Ru, KeyboardLayout.Ru)]
    public void A_word_no_list_has_goes_to_the_language_it_reads_as_when_both_layouts_type_it_alike(
        KeyboardLayout? preferred, KeyboardLayout expected)
    {
        string[] stems = ["кав", "мор", "дуб", "сир", "тин", "вер", "гор", "мак", "риб", "сок", "бук", "дим",
            "жар", "зуб", "кит", "мед", "ніс", "рак", "сад", "там"];
        string[] ukEndings = ["иця", "ицю", "иця", "ині", "ати", "ого", "ими", "ець", "ина", "ову", "иці", "ять"];
        string[] ruEndings = ["ица", "ицу", "ицы", "ине", "ать", "ого", "ыми", "ец", "ина", "ову", "ице", "ят"];
        string[] shared = ["полудень 900", "полумак 900", "полотно 900", "полоса 900", "луна 900", "лунка 900",
            "лунатик 900", "кунак 900", "гуни 900", "дуниш 900"];
        var ukPath = TestDictionaries.List("uk-ngrams", [.. shared, .. Words(stems, ukEndings)]);
        var ruPath = TestDictionaries.List("ru-ngrams", [.. shared, .. Words(stems, ruEndings)]);
        string[] enStems = ["play", "walk", "talk", "jump", "read", "work", "call", "help", "look", "turn", "move",
            "live", "love", "open", "rain", "stay", "wait", "want", "wish", "kick"];
        string[] enEndings = ["", "s", "ed", "ing", "er", "ers", "able", "ful", "less", "ly", "ness"];
        var enPath = TestDictionaries.List("en-ngrams", [.. Words(enStems, enEndings)]);
        var corrector = new LayoutCorrector(new SpellChecker(
        [
            new DictionarySource("en", enPath, Script.Latin),
            new DictionarySource("ru", ruPath, Script.Cyrillic),
            new DictionarySource("uk", ukPath, Script.Cyrillic)
        ]));
        var candidates = new List<LayoutCandidate>
        {
            new(Script.Cyrillic, KeyboardLayout.Ru, RuMap, "ru"),
            new(Script.Cyrillic, KeyboardLayout.Uk, UkMap, "uk")
        };

        var result = corrector.CorrectPhrase("gjkeybwz", Script.Latin, EnMap, candidates, preferred);

        Assert.Equal("полуниця", result.Corrected);
        Assert.Equal(expected, result.TargetLayout);

        static IEnumerable<string> Words(string[] stems, string[] endings)
        {
            var count = 1000;
            foreach (var stem in stems)
                foreach (var ending in endings)
                    yield return $"{stem}{ending} {count--}";
        }
    }
}
