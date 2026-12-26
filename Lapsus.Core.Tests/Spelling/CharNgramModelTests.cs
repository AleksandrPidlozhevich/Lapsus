using Lapsus.Core.Layout;
using Lapsus.Core.Spelling;

namespace Lapsus.Core.Tests.Spelling;

public class CharNgramModelTests
{
    public static TheoryData<string> Keys => Layouts.Keys;

    private static List<(string Word, long Count)> Words(string code)
    {
        return File.ReadLines(TestDictionaries.Fixture(code)).Select(l => l.Split(' '))
            .Select(f => (f[0], long.Parse(f[1]))).ToList();
    }

    // Every fifth word is held back, so what the model is asked about it has not seen.
    [Theory]
    [MemberData(nameof(Keys))]
    public void Unseen_words_of_the_language_read_better_than_english_typed_on_its_keys(string key)
    {
        var own = Layouts.Find(key);
        var words = Words(own.Code).Where(w => w.Word.Length >= 4 || own.Script == Script.Hangul).ToList();
        var model = CharNgramModel.Build(words.Where((_, i) => i % 5 != 0), own.Script, minWords: 1)!;

        var unseen = words.Where((_, i) => i % 5 == 0).Average(w => model.Score(w.Word));
        var noise = Words("en").Where(w => w.Word.Length >= 4).Take(300)
            .Average(w => model.Score(Layouts.English.TypedOn(own, w.Word)));

        Assert.True(unseen > noise + 0.2, $"{key}: unseen {unseen:0.00}, English on its keys {noise:0.00}");
    }

    [Theory]
    [InlineData("ru", "привет")]
    [InlineData("el", "καλά")]
    [InlineData("hy", "հայ")]
    [InlineData("de", "nicht")]
    public void Case_does_not_matter_and_an_empty_word_scores_nothing(string code, string word)
    {
        var model = CharNgramModel.Build(Words(code), Scripts.Dominant(word)!.Value, minWords: 1)!;

        Assert.True(model.Score(word) > 0);
        Assert.Equal(model.Score(word), model.Score(char.ToUpperInvariant(word[0]) + word[1..]));
        Assert.Equal(0.0, model.Score(""));
    }

    [Fact]
    public void Too_small_a_list_teaches_no_model()
    {
        Assert.Null(CharNgramModel.Build([("привет", 10L), ("мир", 5L)], Script.Cyrillic));
    }

    [Fact]
    public void Words_with_characters_outside_the_script_are_skipped()
    {
        var words = new List<(string, long)> { ("co-op", 10L), ("don't", 5L), ("123", 4L) };
        Assert.Null(CharNgramModel.Build(words, Script.Latin, minWords: 1));
    }
}
