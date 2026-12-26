namespace Lapsus.Core.Speech;

public static class DictationText
{
    public static string FitAfter(string before, string text)
    {
        if (before.Length == 0 || text.Length == 0)
            return text;

        if (!EndsSentence(before))
            text = Decapitalize(text);

        return !char.IsWhiteSpace(before[^1]) && !char.IsWhiteSpace(text[0]) && !ClosesUp(text[0])
            ? " " + text
            : text;
    }

    private static bool EndsSentence(string before)
    {
        var i = before.Length - 1;
        while (i >= 0 && (char.IsWhiteSpace(before[i]) || IsClosing(before[i])))
            i--;
        return i < 0 || before[i] is '.' or '!' or '?' or '…' or ':' or '؟' or '։';
    }

    // A name or term starting the text is lowercased too; the lists keep no case.
    internal static string Decapitalize(string text)
    {
        var end = 0;
        while (end < text.Length && char.IsLetter(text[end]))
            end++;
        var word = text[..end];
        if (word.Length == 0 || !char.IsUpper(word[0]) || word.Skip(1).Any(char.IsUpper) || word == "I")
            return text;
        return char.ToLowerInvariant(word[0]) + text[1..];
    }

    private static bool IsClosing(char ch) => ch is '"' or '\'' or ')' or ']' or '»' or '”' or '’';

    private static bool ClosesUp(char ch) => ch is '.' or ',' or '!' or '?' or '…' or ':' or ';' or ')' or ']' or '»' or '،' or '؛' or '؟' or '։';
}
