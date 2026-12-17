using Lapsus.Core.Layout;

namespace Lapsus.Core.Spelling;

public static class FrequencyListCleaner
{
    // Abjad clitic forms must stay; cleaning Latin shifts the English trigram model.
    public static int CleanFile(string listPath, Script script)
    {
        if (Scripts.IsAbjad(script) || script == Script.Latin)
            return 0;

        var lines = File.ReadAllLines(listPath);
        var removed = Misspellings(lines);
        if (removed.Count == 0)
            return 0;

        File.WriteAllLines(listPath, lines.Where(line => !removed.Contains(KeyOf(line))));
        return removed.Count;
    }

    public static HashSet<string> Misspellings(IReadOnlyList<string> lines)
    {
        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
            if (KeyOf(line) is { Length: > 0 } word && SpansAlphabets(word))
                removed.Add(word);

        return removed;
    }

    private static bool SpansAlphabets(string word)
    {
        Script? first = null;
        foreach (var ch in word)
        {
            if (!char.IsLetter(ch) || Scripts.Of(ch) is not { } script)
                continue;

            if (first is null)
                first = script;
            else if (script != first)
                return true;
        }

        return false;
    }

    private static string KeyOf(string line)
    {
        var fields = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return fields.Length >= 2 && long.TryParse(fields[^1], out _) ? fields[0].ToLowerInvariant() : string.Empty;
    }
}
