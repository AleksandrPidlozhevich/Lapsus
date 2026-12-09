using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Core.Layout;

namespace Lapsus.Tests;

public class WordPairsLearningTests
{
    [Fact]
    public void Each_space_teaches_the_two_words_before_the_one_it_ends()
    {
        var backend = new FakeInputBackend(new TypoCorrector()).Listening().Focused();
        backend.Pairs = new WordPairs();

        backend.Type("good morning dear friend ");

        Assert.Equal(1, backend.Pairs.CountOf("good", "morning"));
        Assert.Equal(1, backend.Pairs.CountOf("morning", "dear"));
        Assert.Equal(0, backend.Pairs.CountOf("dear", "friend"));
    }

    [Fact]
    public void A_typo_fixed_on_space_becomes_the_word_this_user_writes_after_the_one_before()
    {
        var backend = new FakeInputBackend(new TypoCorrector()).Listening().Focused();
        backend.AutoFixTypos = true;
        backend.Pairs = new WordPairs();
        backend.Pairs.Note("in", "the");
        backend.Pairs.Note("in", "the");

        backend.Type("in teh ");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal((4, "the "), Assert.Single(backend.Injected));
    }

    [Fact]
    public void Without_learned_pairs_the_dictionary_s_pick_stands()
    {
        var backend = new FakeInputBackend(new TypoCorrector()).Listening().Focused();
        backend.AutoFixTypos = true;

        backend.Type("in teh ");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal((4, "ten "), Assert.Single(backend.Injected));
    }

    // "teh" → "ten" by frequency; "the" is as close.
    private sealed class TypoCorrector : IPhraseCorrector
    {
        public bool IsReady => true;

        public bool SupportsLayoutCycle => false;

        public bool PreferAsync => false;

        public bool SupportsAutoMode => true;

        public IReadOnlyList<(string Word, int Edits)> SpellSuggestions(string word, Script script)
        {
            return word == "teh" ? [("ten", 1), ("the", 1)] : [];
        }

        public PhraseCorrection CorrectPhrase(
            string text,
            LayoutSource active,
            IReadOnlyList<LayoutSource> installed,
            IReadOnlyList<LayoutCandidate> candidates,
            KeyboardLayout? preferred = null)
        {
            return text == "teh"
                ? new PhraseCorrection(text, "ten", true, null)
                : new PhraseCorrection(text, text, false, null);
        }
    }
}
