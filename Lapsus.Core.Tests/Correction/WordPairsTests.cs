using Lapsus.Core.Correction;

namespace Lapsus.Core.Tests.Correction;

public class WordPairsTests
{
    [Fact]
    public void A_habit_seen_twice_outvotes_the_dictionary_s_pick_and_keeps_the_typed_case()
    {
        var pairs = new WordPairs();
        pairs.Note("in", "The");
        Assert.Null(pairs.Prefer("in", "Teh", "ten", ["ten", "the"]));

        pairs.Note("In", "the");
        Assert.Equal("The", pairs.Prefer("in", "Teh", "ten", ["ten", "the"]));
    }

    [Theory]
    [InlineData("hello,", "world")]
    [InlineData("h2o", "is")]
    [InlineData("", "word")]
    public void Only_words_are_counted(string previous, string word)
    {
        var pairs = new WordPairs();
        pairs.Note(previous, word);
        pairs.Note(previous, word);

        Assert.False(pairs.HasFollowers(previous));
    }

    [Theory]
    [InlineData("добрий", "день")]
    [InlineData("Good", "morning")]
    [InlineData("καλή", "μέρα")]
    [InlineData("בוקר", "טוב")]
    [InlineData("صباح", "الخير")]
    [InlineData("좋은", "아침")]
    [InlineData("დილა", "მშვიდობისა")]
    [InlineData("բարի", "լույս")]
    public void Counts_survive_a_save_and_forgetting_empties_them(string previous, string word)
    {
        var path = TestDictionaries.NewFile("pairs", ".tsv");
        var pairs = new WordPairs();
        pairs.Note(previous, word);
        pairs.Note(previous, word);
        pairs.SaveIfChanged(path);

        var loaded = WordPairs.Load(path);
        Assert.Equal(2, loaded.CountOf(previous.ToUpperInvariant(), word));

        loaded.Clear();
        Assert.False(loaded.HasFollowers(previous));
    }

    [Fact]
    public void Past_the_cap_counts_fade_and_one_off_pairs_go()
    {
        var pairs = new WordPairs();
        pairs.Note("good", "morning");
        pairs.Note("good", "morning");
        for (var i = 0; i < WordPairs.MaxPairs; i++)
            pairs.Note("w" + ToLetters(i), "x");

        Assert.Equal(1, pairs.CountOf("good", "morning"));
        Assert.Equal(0, pairs.CountOf("wa", "x"));
    }

    private static string ToLetters(int n)
    {
        var s = "";
        do
        {
            s = (char)('a' + n % 26) + s;
            n /= 26;
        } while (n > 0);

        return s;
    }

    [Fact]
    public void A_word_kept_three_times_is_known_and_survives_a_save_beside_the_pairs()
    {
        var path = TestDictionaries.NewFile("pairs", ".tsv");
        var pairs = new WordPairs();
        pairs.Note("good", "goat");
        pairs.NoteKept("Goat");
        pairs.NoteKept("goat");
        Assert.Empty(pairs.KeptWords());

        pairs.NoteKept("goat");
        pairs.NoteKept("kid");
        Assert.Equal(["goat"], pairs.KeptWords());

        pairs.SaveIfChanged(path);
        var loaded = WordPairs.Load(path);
        Assert.Equal(["goat"], loaded.KeptWords());
        Assert.Equal(1, loaded.KeptCount("kid"));
        Assert.Equal(1, loaded.CountOf("good", "goat"));

        loaded.Clear();
        Assert.Empty(loaded.KeptWords());
    }
}
