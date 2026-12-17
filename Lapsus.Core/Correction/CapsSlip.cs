namespace Lapsus.Core.Correction;

internal static class CapsSlip
{
    // Shorter Caps Lock words have the shape of iOS or eSIM.
    private const int MinCapsLockLetters = 5;

    public static bool LooksLikeOne(ReadOnlySpan<char> word)
    {
        return IsCapsLockWord(word, MinCapsLockLetters) || IsDoubleCapital(word);
    }

    private static bool IsCapsLockWord(ReadOnlySpan<char> word, int minLetters)
    {
        if (word.Length < minLetters || !char.IsLower(word[0]))
            return false;

        foreach (var ch in word[1..])
            if (!char.IsUpper(ch))
                return false;

        return true;
    }

    private static bool IsDoubleCapital(ReadOnlySpan<char> word)
    {
        if (word.Length < 3 || !char.IsUpper(word[0]) || !char.IsUpper(word[1]) || word[2..] is "s")
            return false;

        foreach (var ch in word[2..])
            if (!char.IsLower(ch))
                return false;

        return true;
    }

    public static string UndoCapsLock(string text, Func<string, bool> skip)
    {
        char[]? fixedText = null;
        foreach (var (start, length) in Words(text))
        {
            var word = text.AsSpan(start, length);
            var slipped = IsCapsLockWord(word, fixedText is null ? MinCapsLockLetters : 2);
            if (!slipped && (fixedText is null || length < 2 || !IsAllUpper(word)))
                continue;

            if (skip(word.ToString()))
                continue;

            fixedText ??= text.ToCharArray();
            for (var i = start; i < start + length; i++)
                fixedText[i] = char.ToLowerInvariant(text[i]);
            if (slipped)
                fixedText[start] = char.ToUpperInvariant(text[start]);
        }

        return fixedText is null ? text : new string(fixedText);
    }

    public static string UndoDoubleCapitals(string text, Func<string, bool> known)
    {
        char[]? fixedText = null;
        foreach (var (start, length) in Words(text))
        {
            var word = text.AsSpan(start, length);
            if (!IsDoubleCapital(word) || !known(word.ToString().ToLowerInvariant()))
                continue;

            fixedText ??= text.ToCharArray();
            fixedText[start + 1] = char.ToLowerInvariant(text[start + 1]);
        }

        return fixedText is null ? text : new string(fixedText);
    }

    private static bool IsAllUpper(ReadOnlySpan<char> word)
    {
        foreach (var ch in word)
            if (!char.IsUpper(ch))
                return false;

        return true;
    }

    private static IEnumerable<(int Start, int Length)> Words(string text)
    {
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && char.IsLetter(text[i]))
            {
                if (start < 0)
                    start = i;
                continue;
            }

            if (start >= 0)
                yield return (start, i - start);
            start = -1;
        }
    }
}
