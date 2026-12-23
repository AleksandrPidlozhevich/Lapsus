using Lapsus.Core.Speech;

namespace Lapsus.Core.Spelling;

public static class EnglishTerms
{
    private const int MinLetters = 3;

    public static IReadOnlyList<string> All { get; } = Load();

    private static IReadOnlyList<string> Load()
    {
        using var stream = typeof(EnglishTerms).Assembly
            .GetManifestResourceStream("Lapsus.Core.Spelling.Data.en.terms.txt")!;
        using var reader = new StreamReader(stream);
        return SpeechData.Lines("terms.txt").Select(line => line.Split('|')[0].Trim())
            .Concat(reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries))
            .Where(term => term.Length >= MinLetters && term.All(char.IsAsciiLetter))
            .Select(term => term.ToLowerInvariant())
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}
