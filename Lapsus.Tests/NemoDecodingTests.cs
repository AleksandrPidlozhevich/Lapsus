using Lapsus.Speech;

namespace Lapsus.Tests;

public sealed class NemoDecodingTests
{
    [Fact]
    public void A_character_the_decoder_spells_in_bytes_is_put_together()
    {
        var text = CohereModel.JoinBytes(["▁a", "<0xED>", "<0x95>", "<0x9C>", ",", "▁b", "<|nospeech|>", "<unk>"]);

        Assert.Equal("a한, b", text);
    }

    private const int Blank = 9;

    [Fact]
    public void TokensAreKeptJumpsSkipFramesAndStateAdvancesOnlyOnATokenKept()
    {
        // frame 0: token 1 with no jump, then blank; frame 1: token 2 jumping 2 frames; frame 3: blank, end.
        var script = new Queue<(int, int)>([(1, 0), (Blank, 0), (2, 2), (Blank, 1)]);
        var seen = new List<(int Frame, int Last)>();
        var accepted = 0;

        var tokens = NemoModel.DecodeTdt(4, Blank, (t, last) =>
        {
            seen.Add((t, last));
            return script.Dequeue();
        }, _ => accepted++);

        Assert.Equal([1, 2], tokens);
        Assert.Equal([(0, Blank), (0, 1), (1, 1), (3, 2)], seen);
        Assert.Equal(2, accepted);
    }

    [Theory]
    [InlineData(10, 20)]
    [InlineData(3, 6)]
    public void AFrameThatNeverStopsEmittingMovesOnAfterItsLimit(int limit, int expected)
    {
        var tokens = NemoModel.DecodeTdt(2, Blank, (_, _) => (5, 0), _ => { }, limit);

        Assert.Equal(expected, tokens.Count);
    }

    [Fact]
    public void WordStartsBecomeSpacesButNotBeforePunctuation()
    {
        var text = NemoModel.Detokenize(["▁При", "вет", "▁", ",", "▁мир", "▁", "."]);

        Assert.Equal("Привет, мир.", text);
    }

    [Fact]
    public void CtcKeepsATokenWhereItChangesAndIsNotBlank()
    {
        int[] best = [1, 1, Blank, 1, 2, Blank, 2, 2];
        var accepted = new List<int>();
        Assert.Equal([1, 1, 2, 2], NemoModel.DecodeCtc(best.Length, Blank, t => best[t], accepted.Add));
        Assert.Equal([1, 1, 2, 2], accepted);
    }

    [Theory]
    [InlineData("Ես եւ դու, Եւ երթեւեկություն", "hy", "Ես և դու, Եվ երթևեկություն")]
    [InlineData("Ես եւ դու", "ru", "Ես եւ դու")]
    public void ArmenianTakesTheLigature(string text, string language, string expected)
    {
        Assert.Equal(expected, NemoRecognizer.Orthography(text, language));
    }

    [Theory]
    [InlineData(new[] { 0.9f, 0.9f, 0.1f, 0.9f, 0.9f }, false)]
    [InlineData(new[] { 0.1f, 0.6f, 0.7f, 0.8f, 0.1f }, true)]
    [InlineData(new float[0], false)]
    public void SpeechIsAFewHopsInARowNotOneClick(float[] probabilities, bool speech)
    {
        Assert.Equal(speech, SileroVad.Speaks(probabilities));
    }

    [Fact]
    public void PiecesOutsideTheLanguagesAlphabetAreLeftOut()
    {
        string[] vocab = ["▁при", "▁the", "ы", "і", "▁", ",", "<blk>"];

        Assert.Equal([false, true, true, false, false, false, false], NemoModel.ForeignPieces(vocab, 6, "uk")!);
        Assert.Equal([false, true, false, true, false, false, false], NemoModel.ForeignPieces(vocab, 6, "ru")!);
        Assert.Equal([true, false, true, true, false, false, false], NemoModel.ForeignPieces(vocab, 6, "en")!);
    }

    [Theory]
    [InlineData(0.9f, 2)]
    [InlineData(7.0f, 1)]
    public void AForeignPieceNeedsAMarginToBePicked(float foreign, int expected)
    {
        Assert.Equal(expected, NemoModel.ArgMax([0.1f, foreign, 0.5f], [false, true, false], NemoModel.ForeignPenalty));
    }

    [Fact]
    public void AGlossaryWordIsBoostedPieceByPieceWhateverTheSplitAndSparedTheForeignPenalty()
    {
        string[] vocab = ["▁ku", "ber", "netes", "▁ку", "б", "▁k", "<blk>"];
        bool[] foreign = [true, true, true, false, false, true, false];
        var bias = new GlossaryBias(new GlossaryBias.Pieces(vocab), ["Kubernetes"]);

        float[] Step()
        {
            var logits = new float[vocab.Length];
            bias.Apply(logits, foreign, NemoModel.ForeignPenalty);
            return logits;
        }

        var start = Step();
        Assert.Equal(GlossaryBias.Bonus + NemoModel.ForeignPenalty, start[0]);
        Assert.Equal(0, start[5]);
        Assert.Equal(0, start[1]);
        Assert.Equal(0, start[3]);

        bias.Accept(0);
        Assert.Equal(GlossaryBias.Bonus + NemoModel.ForeignPenalty, Step()[1]);
        bias.Accept(1);
        Assert.Equal(GlossaryBias.Bonus + NemoModel.ForeignPenalty, Step()[2]);
        bias.Accept(3);
        Assert.Equal(0, Step()[1]);
    }
}
