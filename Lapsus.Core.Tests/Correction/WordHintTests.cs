using Lapsus.Core.Correction;

namespace Lapsus.Core.Tests.Correction;

public class WordHintTests
{
    [Fact]
    public void The_commonest_listed_word_finishes_the_start_as_typed()
    {
        Assert.Equal("Polunytsia", WordHint.For(null, "Pol", ["polunytsia", "polka"], null));
    }

    [Theory]
    [InlineData("the")] // itself the commonest word: likelier done than halfway
    [InlineData("t")] // one letter starts too much
    [InlineData("ther")] // "there" is one letter off: as quick to type
    public void Nothing_is_offered_where_typing_on_is_as_quick(string partial)
    {
        Assert.Null(WordHint.For(null, partial, ["the", "there", "then"], null));
    }

    [Fact]
    public void A_habit_after_the_word_before_beats_the_list_and_alone_fills_a_fresh_word()
    {
        var pairs = new WordPairs();
        pairs.Note("good", "morning");
        Assert.Null(WordHint.For("good", "", [], pairs));

        pairs.Note("good", "morning");
        Assert.Equal("morning", WordHint.For("good", "", [], pairs));
        Assert.Equal("morning", WordHint.For("good", "mo", ["more", "morning"], pairs));
        Assert.Equal("more", WordHint.For("very", "mo", ["more", "morning"], pairs));
    }
}
