using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;

namespace Lapsus.Core.Tests.Correction;

public sealed class CapsSlipTests
{
    private static readonly List<LayoutCandidate> ToGreek =
        [new(Script.Greek, KeyboardLayout.El, BundledKeyboardMaps.El, "el")];

    private readonly LayoutCorrector _corrector = Corrector(new WordExceptions());

    private static LayoutCorrector Corrector(WordExceptions exceptions)
    {
        return new LayoutCorrector(
            new SpellChecker(
            [
                new DictionarySource("en", TestDictionaries.List(
                    "en", "hello 900", "world 800", "the 700", "how 600", "are 500", "you 400", "ids 300"), Script.Latin),
                new DictionarySource("el", TestDictionaries.List(
                    "el", "ευχαριστω 900", "κοσμε 800", "καλα 700"), Script.Greek)
            ]),
            exceptions: exceptions);
    }

    private string Latin(string typed)
    {
        return _corrector.CorrectPhrase(typed, Script.Latin, BundledKeyboardMaps.En, ToGreek).Corrected;
    }

    [Theory]
    [InlineData("hELLO", "Hello")]
    [InlineData("hELLO, wORLD!", "Hello, World!")]
    [InlineData("hELLO HOW ARE YOU", "Hello how are you")]
    [InlineData("hELLO HOW aRE YOU", "Hello how Are you")]
    public void Caps_lock_left_on_is_undone_from_the_word_that_shows_it(string typed, string expected)
    {
        Assert.Equal(expected, Latin(typed));
    }

    public static TheoryData<string, string, string> CasedLines => new()
    {
        { "uk", "привіт", "як справи" },
        { "ru", "привет", "как дела" },
        { "be", "прывітанне", "як справы" },
        { "bg", "здравей", "как вървят" },
        { "mk", "здраво", "како одат" },
        { "el", "ευχαριστω", "τι κανεις" },
        { "hy", "կատակ", "ինչպես լավ" }
    };

    [Theory]
    [MemberData(nameof(CasedLines))]
    public void A_slip_is_undone_in_every_cased_script_on_the_right_layout_and_on_the_wrong_one(
        string key, string word, string rest)
    {
        var own = Layouts.Find(key);
        var corrector = new TestDictionaries()
            .With("en", Script.Latin, "hello 900", "world 800")
            .With(own.Code, own.Script, $"{word} {rest}".Split(' ').Select(w => $"{w} 900"))
            .Corrector();
        var title = char.ToUpperInvariant(word[0]) + word[1..];
        var capsLock = word[0] + word[1..].ToUpperInvariant();
        var secondCapital = word[..2].ToUpperInvariant() + word[2..];

        Assert.Equal(title, Correct(capsLock, own));
        Assert.Equal($"{title}, {rest}", Correct($"{capsLock}, {rest.ToUpperInvariant()}", own));
        Assert.Equal(title, Correct(secondCapital, own));
        Assert.Equal(title, Correct(own.TypedOn(Layouts.English, capsLock), Layouts.English));
        Assert.Equal(title, Correct(own.TypedOn(Layouts.English, secondCapital), Layouts.English));
        Assert.True(AutoCorrectPolicy.IsEligible(capsLock));

        string Correct(string typed, TestLayout active) => corrector.CorrectPhrase(typed, active.Source,
            [Layouts.English.Source, own.Source], [Layouts.English.Candidate, own.Candidate]).Corrected;
    }

    [Theory]
    [InlineData("HEllo", "Hello")]
    [InlineData("THe", "The")]
    [InlineData("HEllo WOrld", "Hello World")]
    public void A_second_capital_on_a_word_the_list_knows_is_dropped(string typed, string expected)
    {
        Assert.Equal(expected, Latin(typed));
    }

    [Theory]
    [InlineData("iOS")]
    [InlineData("mRNA")]
    [InlineData("eSIM")]
    [InlineData("IDs")]
    [InlineData("MYvar")]
    [InlineData("HELLO WORLD")]
    [InlineData("McDonald")]
    [InlineData("iPhone")]
    public void Names_acronyms_and_shouting_are_not_slips(string typed)
    {
        var result = _corrector.CorrectPhrase(typed, Script.Latin, BundledKeyboardMaps.En, ToGreek);

        Assert.False(result.Changed);
        Assert.Equal(typed, result.Corrected);
    }

    [Fact]
    public void A_word_on_the_leave_alone_list_keeps_its_capitals()
    {
        var corrector = Corrector(new WordExceptions(["hELLO", "HEllo"]));

        Assert.Equal("hELLO", corrector.CorrectPhrase("hELLO", Script.Latin, BundledKeyboardMaps.En, ToGreek).Corrected);
        Assert.Equal("HEllo", corrector.CorrectPhrase("HEllo", Script.Latin, BundledKeyboardMaps.En, ToGreek).Corrected);
    }

    [Theory]
    [InlineData("hELLO")]
    [InlineData("HEllo")]
    public void Where_only_the_keys_may_be_re_read_a_slip_stays(string typed)
    {
        var source = new LayoutSource(Script.Latin, "en", BundledKeyboardMaps.En, "en");
        var result = _corrector.CorrectPhrase(
            typed, source, [source], ToGreek, null, new CorrectionHints(KeysOnly: true));

        Assert.False(result.Changed);
    }

    [Theory]
    [InlineData("hELLO", true)]
    [InlineData("HEllo", true)]
    [InlineData("myVar", false)]
    [InlineData("iPhone", false)]
    [InlineData("iOS", false)]
    [InlineData("IDs", false)]
    public void Auto_mode_reads_a_slip_and_still_skips_camel_case(string word, bool eligible)
    {
        Assert.Equal(eligible, AutoCorrectPolicy.IsEligible(word));
    }
}
