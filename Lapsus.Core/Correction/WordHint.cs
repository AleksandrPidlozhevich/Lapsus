namespace Lapsus.Core.Correction;

public static class WordHint
{
    public const int MaxCompletions = 8;

    // A word one letter from done is as quick to finish as to accept.
    internal const int MinLettersSaved = 2;

    // One letter starts too many words for the commonest to be the one meant.
    public const int MinPrefix = 2;

    public static string? For(string? previous, string partial, IReadOnlyList<string> completions, WordPairs? pairs)
    {
        if (previous is not null && pairs?.Likeliest(previous, partial) is { } habit && Finish(partial, habit) is { } usual)
            return usual;

        // The start is itself the commonest word: the user is likelier done than halfway.
        if (partial.Length < MinPrefix || completions.Count == 0 ||
            string.Equals(completions[0], partial, StringComparison.OrdinalIgnoreCase))
            return null;

        foreach (var word in completions)
            if (Finish(partial, word) is { } finished)
                return finished;

        return null;
    }

    private static string? Finish(string partial, string word) =>
        word.Length >= partial.Length + MinLettersSaved && word.StartsWith(partial, StringComparison.OrdinalIgnoreCase)
            ? partial + word[partial.Length..]
            : null;
}
