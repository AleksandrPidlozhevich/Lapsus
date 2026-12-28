using System.Text;
using Lapsus.Core.Spelling;
using WeCantSpell.Hunspell;
using Xunit;

namespace Lapsus.Core.Tests.Spelling;

public sealed class WordFormsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("lapsus-forms").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private const string Affixes = """
        SET UTF-8
        TRY аоиеabcdefghilnorstuy
        ICONV 1
        ICONV ’ '
        NEEDAFFIX x
        FORBIDDENWORD f
        KEEPCASE k
        COMPOUNDRULE 1
        COMPOUNDRULE n*t
        ONLYINCOMPOUND c
        PFX U Y 1
        PFX U 0 un .
        SFX S Y 3
        SFX S 0 s [^y]
        SFX S y ies/P y
        SFX S 0 er/P [^y]
        SFX P Y 1
        SFX P 0 ly .
        SFX A Y 2
        SFX A а у а
        SFX A а ою а
        """;

    private const string Words = """
        20
        kind/US
        happy/US
        rock'n'roll
        read/xU
        Paris/S
        NATO/k
        kinds/f
        мова/A	po:noun
        п'ята/A
        Київ
        İzmir
        and\/or
        new york
        etc.
        0/n
        1/n
        1st/ct
        2th/ct
        хата/A
        x
        """;

    private (WordForms Compact, WordList Library) Load(string affixes)
    {
        var (dic, aff) = (Path.Combine(_dir, "t.dic"), Path.Combine(_dir, "t.aff"));
        File.WriteAllText(dic, Words, new UTF8Encoding(false));
        File.WriteAllText(aff, affixes, new UTF8Encoding(false));
        return (WordForms.Load(dic, aff), WordList.CreateFromFiles(dic, aff));
    }

    [Theory]
    [InlineData(Affixes)]
    [InlineData(Affixes + "\nBREAK 0")]
    [InlineData(Affixes + "\nBREAK 2\nBREAK '\nBREAK ^un-")]
    [InlineData(Affixes + "\nIGNORE \u0301o")]
    public void Every_word_is_judged_as_the_library_judges_it(string affixes)
    {
        var (compact, library) = Load(affixes);
        Assert.True(compact.IsCompact);

        string[] stems =
        [
            "kind", "kinds", "kindly", "kinder", "kinderly", "unkind", "unkinderly", "happies", "happiesly", "happys", "unhappy",
            "read", "unread", "Paris", "Pariss", "NATO", "rock'n'roll", "rock’n’roll", "мова", "мову", "мовою", "мо\u0301ва",
            "п’яту", "п'ятою", "Київ", "Izmir", "İzmir", "and/or", "new york", "york", "etc", "101st", "12th", "11", "xx", "",
        ];
        var words = stems
            .SelectMany(s => new[] { s, s + ".", "-" + s, s + "-", "un-" + s, s + "-мову", "Київ-" + s + "-kind.", "un" + s })
            .SelectMany(s => new[] { s, s.ToLowerInvariant(), s.ToUpperInvariant(), s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s })
            .Distinct().ToList();

        Assert.Equal(words.Where(library.Check), words.Where(compact.Check));
        Assert.Contains("unkinderly", words.Where(compact.Check));
    }

    [Theory]
    [InlineData("мовую")]
    [InlineData("unkindr")]
    [InlineData("hapies")]
    [InlineData("Pairs")]
    public void Suggestions_are_the_librarys(string typo)
    {
        var (compact, library) = Load(Affixes);

        Assert.Equal(library.Suggest(typo), compact.Suggest(typo));
    }

    [Fact]
    public void A_language_that_joins_words_is_left_to_the_library()
    {
        var (forms, library) = Load(Affixes + "\nCOMPOUNDFLAG S");

        Assert.False(forms.IsCompact);
        Assert.Equal(library.Check("kindhappy"), forms.Check("kindhappy"));
    }
}
