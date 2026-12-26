using Lapsus.Core.Correction;
using Lapsus.Core.Layout;

namespace Lapsus.Core.Tests.Correction;

public class TypoCostTests
{
    // a letter dropped, against the same place hit with a key from the far side
    [Theory]
    [InlineData("uk", "мауть", "мабуть", "мають")]
    [InlineData("el", "καλμερα", "καλημερα", "καλσερα")]
    [InlineData("he", "שלם", "שלום", "שקם")]
    [InlineData("ar", "مرحا", "مرحبا", "مرضا")]
    [InlineData("ka", "მადლბა", "მადლობა", "მადლწა")]
    [InlineData("hy", "բարկամ", "բարեկամ", "բարզամ")]
    public void A_dropped_key_is_likelier_than_a_letter_from_across_the_board(
        string key, string typed, string dropping, string replacing)
    {
        var map = Layouts.Find(key).Map;
        var dropped = TypoCost.Between(typed, dropping, map);
        var far = TypoCost.Between(typed, replacing, map);

        Assert.True(dropped < far, $"dropped {dropped}, far {far}");
    }

    public static TheoryData<string> Keys =>
        [.. Layouts.Others.Where(l => !l.Map.ComposesHangul).Select(l => l.Key)];

    [Theory]
    [MemberData(nameof(Keys))]
    public void The_key_next_door_is_the_cheapest_slip_and_a_swap_is_one(string key)
    {
        var map = Layouts.Find(key).Map;
        string Typed(string keys) => LayoutTranscoder.Transcode(keys, BundledKeyboardMaps.En, map);

        Assert.True(TypoCost.Between(Typed("gine"), Typed("fine"), map) < TypoCost.Between(Typed("pine"), Typed("fine"), map));
        Assert.Equal(TypoCost.Transposition, TypoCost.Between(Typed("teh"), Typed("the"), map));
        Assert.Equal(TypoCost.Doubled, TypoCost.Between(Typed("thhe"), Typed("the"), map));
    }

    [Fact]
    public void English_slips_are_priced_the_same_way()
    {
        Assert.True(TypoCost.Between("gine", "fine", BundledKeyboardMaps.En) <
                    TypoCost.Between("pine", "fine", BundledKeyboardMaps.En));
        Assert.Equal(TypoCost.Transposition, TypoCost.Between("teh", "the", BundledKeyboardMaps.En));
    }

    [Fact]
    public void The_same_word_costs_nothing_whatever_its_case()
    {
        Assert.Equal(0.0, TypoCost.Between("Hello", "hello", BundledKeyboardMaps.En));
    }
}
