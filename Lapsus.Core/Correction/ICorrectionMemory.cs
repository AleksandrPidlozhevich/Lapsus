namespace Lapsus.Core.Correction;

// What this user said about past fixes, kept on this computer only.
public interface ICorrectionMemory
{
    // A fix of this word was taken back too often: offer it beside the caret, don't make it.
    bool Doubts(string word);

    void Rejected(string word);

    void Accepted(string word);

    // The reading the user keeps picking for this word over the brain's, once it is a habit.
    ChosenReading? ChoiceFor(string word);

    void Chose(string word, ChosenReading reading);
}

public sealed record ChosenReading(string Text, string? LayoutId);
