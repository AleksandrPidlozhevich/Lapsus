using Lapsus.Core.Correction;
using Lapsus.Core.Layout;

namespace Lapsus.Tests;

public class WordHintTests
{
    [Fact]
    public void The_commonest_word_shows_by_the_caret_and_tab_types_the_rest_with_a_space()
    {
        var backend = new FakeInputBackend(new CompletingCorrector()).Listening().Focused();
        backend.WordHints = true;
        var shown = new List<string?>();
        backend.WordHintChanged += (_, hint) => shown.Add(hint);

        backend.Type("Go to the Mor");
        Assert.True(backend.TabTaken);
        backend.Tab();

        Assert.Equal((0, "ning "), Assert.Single(backend.Injected));
        Assert.Equal(["Morning", null], shown);
        Assert.False(backend.TabTaken);
    }

    [Fact]
    public void After_a_space_only_a_learned_habit_is_offered()
    {
        var backend = new FakeInputBackend(new CompletingCorrector()).Listening().Focused();
        backend.WordHints = true;
        backend.Pairs = new WordPairs();
        backend.Pairs.Note("good", "morning");
        backend.Pairs.Note("good", "morning");

        backend.Type("very ");
        Assert.False(backend.TabTaken);

        backend.Type("good ");
        backend.Tab();

        Assert.Equal((0, "morning "), Assert.Single(backend.Injected));
    }

    [Fact]
    public void Off_takes_no_tab()
    {
        var backend = new FakeInputBackend(new CompletingCorrector()).Listening().Focused();

        backend.Type("mor");

        Assert.False(backend.TabTaken);
    }

    private sealed class CompletingCorrector : IPhraseCorrector
    {
        public bool IsReady => true;

        public bool SupportsLayoutCycle => false;

        public bool PreferAsync => false;

        public IReadOnlyList<string> Completions(string prefix, Script script, string? languageCode)
        {
            return "morning".StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? ["morning"] : [];
        }

        public PhraseCorrection CorrectPhrase(
            string text,
            LayoutSource active,
            IReadOnlyList<LayoutSource> installed,
            IReadOnlyList<LayoutCandidate> candidates,
            KeyboardLayout? preferred = null)
        {
            return new PhraseCorrection(text, text, false, null);
        }
    }
}
