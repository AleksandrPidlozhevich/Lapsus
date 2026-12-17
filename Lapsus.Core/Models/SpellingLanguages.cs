namespace Lapsus.Core.Models;

public static class SpellingLanguages
{
    private static readonly Dictionary<string, string[]> Measured = new(StringComparer.OrdinalIgnoreCase)
    {
        ["qwen3-0.6b-instruct-int4"] = ["en", "ru", "uk", "he", "ar"]
    };

    public static IReadOnlySet<string>? For(string? modelId)
    {
        return modelId is not null && Measured.TryGetValue(modelId, out var languages)
            ? new HashSet<string>(languages, StringComparer.OrdinalIgnoreCase)
            : null;
    }
}
