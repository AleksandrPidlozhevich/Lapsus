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

    [Fact]
    public void Posted_fixes_run_even_if_another_thread_touched_the_dispatcher_first()
    {
        var other = new Thread(() => UiThread.BindToThisThread());
        other.Start();
        other.Join();
        Assert.False(Dispatcher.UIThread.CheckAccess());

        Without_learned_pairs_the_dictionary_s_pick_stands();
    }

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

    [Fact]
    public void Enter_teaches_the_words_left_standing_but_not_one_the_brain_would_still_change()
    {
        var backend = new FakeInputBackend(new TypoCorrector()).Listening().Focused();
        backend.Pairs = new WordPairs();

        backend.Type("my goat, teh end\r");
        backend.LearningKeptWords.GetAwaiter().GetResult();

        Assert.Equal(1, backend.Pairs.KeptCount("goat"));
        Assert.Equal(1, backend.Pairs.KeptCount("end"));
        Assert.Equal(0, backend.Pairs.KeptCount("teh"));
    }

    [Theory]
    [InlineData("hunterpass\r", 0)]
    [InlineData("my hunterpass\r", 1)]
    public void Where_a_password_goes_unseen_a_line_of_one_word_is_not_learned(string line, int learned)
    {
        var backend = new FakeInputBackend(new TypoCorrector()) { HidesPasswords = true }.Listening().Focused();
        backend.Pairs = new WordPairs();

        backend.Type(line);
        backend.LearningKeptWords.GetAwaiter().GetResult();

        Assert.Equal(learned, backend.Pairs.KeptCount("hunterpass"));
    }

    [Fact]
    public void Nothing_is_learned_at_a_line_end_unless_learning_is_on()
    {
        var backend = new FakeInputBackend(new TypoCorrector()).Listening().Focused();

        backend.Type("my goat\r");
        Dispatcher.UIThread.RunJobs();

        Assert.Null(backend.Pairs);
    }
}
