using Lapsus.Core.Layout;

namespace Lapsus.Core.Speech;

public static class GlossaryLearner
{
    public static IReadOnlyList<(string Term, string Heard)> Learn(string dictated, string corrected)
    {
        var same = 0;
        while (same < dictated.Length && same < corrected.Length && dictated[same] == corrected[same])
            same++;
        if (same == dictated.Length)
            return [];

        var start = same;
        while (start > 0 && char.IsLetterOrDigit(dictated[start - 1]))
            start--;

        // Word by word: two-word terms are not learned, and an added or dropped word misaligns the rest.
        var removed = Words(dictated[start..]);
        var typed = Words(corrected[start..]);
        var learned = new List<(string, string)>();
        for (var i = 0; i < Math.Min(removed.Length, typed.Length); i++)
            if (Teaches(removed[i], typed[i]))
                learned.Add((typed[i], removed[i].ToLowerInvariant()));
        return learned;
    }

    private static bool Teaches(string heard, string written) =>
        heard != written
        && Scripts.Dominant(written) == Script.Latin && written.Any(char.IsLetter)
        && Scripts.Dominant(heard) is { } script && script != Script.Latin
        && SoundsLike(PhoneticKey.Heard(heard), PhoneticKey.English(written));

    private static bool SoundsLike(string heard, string term)
    {
        if (heard.Length < 2 || term.Length < 2 || heard[0] != term[0])
            return false;
        var longest = Math.Max(heard.Length, term.Length);
        var allowed = longest <= 5 ? 1 : longest <= 9 ? 2 : 3;
        return TermRestorer.Distance(heard, term) <= allowed;
    }

    private static string[] Words(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim(',', '.', '!', '?', ':', ';', '«', '»', '"', '(', ')'))
            .Where(w => w.Length > 0)
            .ToArray();
}
