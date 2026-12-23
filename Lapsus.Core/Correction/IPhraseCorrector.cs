using Lapsus.Core.Layout;

namespace Lapsus.Core.Correction;

public interface IPhraseCorrector
{
    bool IsReady { get; }

    bool SupportsLayoutCycle { get; }

    bool PreferAsync { get; }

    bool SupportsAutoMode
    {
        get { return false; }
    }

    bool ReadsShortWordsByLine
    {
        get { return false; }
    }

    bool Knows(Script script)
    {
        return false;
    }

    bool KnowsWord(string word, Script script)
    {
        return false;
    }

    // Too loose to vouch for a word moved in from another script; enough to keep one as typed.
    bool AcceptsSpelling(string word, Script script)
    {
        return KnowsWord(word, script);
    }

    IReadOnlyList<(string Word, int Edits)> SpellSuggestions(string word, Script script)
    {
        return [];
    }

    IReadOnlyList<string> Completions(string prefix, Script script, string? languageCode)
    {
        return [];
    }

    PhraseCorrection CorrectPhrase(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred = null);

    PhraseCorrection CorrectPhrase(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred,
        CorrectionHints hints)
    {
        return CorrectPhrase(text, active, installed, candidates, preferred);
    }
}
