using System.Text;
using System.Text.RegularExpressions;

namespace Lapsus.Core.Speech;

public static partial class FillerWords
{
    private static readonly Lazy<HashSet<string>> Tokens = new(Load);

    public static string Remove(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;

        var fillers = Tokens.Value;
        var kept = new StringBuilder(text.Length);
        var lastWasSpace = true;
        foreach (Match m in Token().Matches(text))
        {
            if (m.Groups["word"].Success)
            {
                var word = m.Groups["word"].Value;
                if (fillers.Contains(word.ToLowerInvariant()))
                    continue;
                if (kept.Length > 0 && !lastWasSpace && !IsClosingPunctuation(word[0]))
                    kept.Append(' ');
                kept.Append(word);
                lastWasSpace = false;
            }
            else if (m.Groups["space"].Success)
            {
                if (kept.Length == 0 || lastWasSpace)
                    continue;
                kept.Append(' ');
                lastWasSpace = true;
            }
            else
            {
                var mark = m.Value;
                if (kept.Length == 0 && IsClosingPunctuation(mark[0]))
                    continue;
                if (kept.Length > 0 && lastWasSpace && IsClosingPunctuation(mark[0]))
                    kept.Length--;
                kept.Append(mark);
                lastWasSpace = false;
            }
        }

        return kept.ToString().Trim();
    }

    private static bool IsClosingPunctuation(char c) =>
        c is ',' or '.' or '!' or '?' or ';' or ':' or '…' or ')' or ']' or '}' or '»' or '"';

    private static HashSet<string> Load()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in SpeechData.Lines("fillers.txt"))
            set.Add(line.ToLowerInvariant());
        return set;
    }

    [GeneratedRegex(@"(?<word>[\p{L}\p{N}']+)|(?<space>\s+)|.", RegexOptions.CultureInvariant)]
    private static partial Regex Token();
}
