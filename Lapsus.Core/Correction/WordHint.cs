namespace Lapsus.Core.Correction;

public static class WordHint
{
    public const int MaxCompletions = 8;

    internal const int MinLettersSaved = 2;

    public const int MinPrefix = 2;

    public static string? For(string? previous, string partial, IReadOnlyList<string> completions, WordPairs? pairs)
    {
        if (previous is not null && pairs?.Likeliest(previous, partial) is { } habit && Finish(partial, habit) is { } usual)
            return usual;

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
