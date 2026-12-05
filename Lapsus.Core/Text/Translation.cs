using Lapsus.Core.Layout;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Lapsus.Core.Text;

public interface ITextTranslator
{
    Task<string?> TranslateAsync(string text, string? app = null, CancellationToken cancellationToken = default);

    void Prepare()
    {
    }
}

public enum TranslationStyle { Neutral, Formal, Informal }

public sealed class TranslationShownEventArgs(string source, string translation) : EventArgs
{
    public string Source { get; } = source;

    public string Translation { get; } = translation;
}

public sealed record TranslationOptions(
    string Target, string? Back = null, TranslationStyle Style = TranslationStyle.Neutral,
    IReadOnlyList<string>? Glossary = null, Func<string, string, double?>? KnownShare = null);

public static class TranslationPrompt
{
    public static string For(
        string text, string targetLanguage, TranslationStyle style = TranslationStyle.Neutral,
        IReadOnlyList<(string From, string To)>? terms = null, bool markers = false)
    {
        if (TranslationLanguages.ChineseNameOf(targetLanguage) is { } chinese)
            return ChinesePrompt(text, chinese, style, terms, markers);

        var prompt = new StringBuilder();
        if (terms is { Count: > 0 })
        {
            prompt.Append("Reference the following translations:\n");
            foreach (var (from, to) in terms)
                prompt.Append(from).Append(" translates to ").Append(to).Append('\n');
            prompt.Append('\n');
        }

        var language = EnglishName(targetLanguage);
        prompt.Append(style switch
        {
            TranslationStyle.Formal =>
                $"Please translate the following text into {language}. Note that the translation style must strictly conform to [formal, polite].",
            TranslationStyle.Informal =>
                $"Please translate the following text into {language}. Note that the translation style must strictly conform to [informal, friendly].",
            _ => $"Translate the following text into {language}.",
        });
        prompt.Append(" Note that you should only output the translated result without any additional explanation.");
        if (markers)
            prompt.Append(" Keep every {{number}} placeholder exactly as it is.");
        return prompt.Append("\n\n").Append(text.Trim()).ToString();
    }

    // The model card's Chinese templates, for languages listed by Chinese name (TranslationLanguages.ChineseNameOf).
    private static string ChinesePrompt(
        string text, string language, TranslationStyle style, IReadOnlyList<(string From, string To)>? terms, bool markers)
    {
        var prompt = new StringBuilder();
        if (terms is { Count: > 0 })
        {
            prompt.Append("参考下面的翻译：\n");
            foreach (var (from, to) in terms)
                prompt.Append(from).Append(" 翻译成 ").Append(to).Append('\n');
        }

        prompt.Append(style switch
        {
            TranslationStyle.Formal => $"请将以下文本翻译为{language}。\n注意翻译的风格要严格符合【正式、礼貌】，",
            TranslationStyle.Informal => $"请将以下文本翻译为{language}。\n注意翻译的风格要严格符合【口语、亲切】，",
            _ => $"将以下文本翻译为{language}，",
        });
        prompt.Append("注意只需要输出翻译后的结果，不要额外解释");
        if (markers)
            prompt.Append("，保持所有 {{数字}} 占位符不变");
        return prompt.Append("：\n\n").Append(text.Trim()).ToString();
    }

    public static string EnglishName(string code)
    {
        if (TranslationLanguages.EnglishNameOf(code) is { } name)
            return name;
        try
        {
            return CultureInfo.GetCultureInfo(code).EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }

    public static bool SameText(string source, string translated)
    {
        var words = Words(source);
        if (words.Count == 0)
            return false;
        var answer = Words(translated);
        return words.Count(answer.Contains) >= words.Count * 0.6;
    }

    private static HashSet<string> Words(string text) =>
        Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value).ToHashSet();


    public static IReadOnlyList<string> Pieces(string text, int maxLength)
    {
        var pieces = new List<string>();
        var rest = text;
        while (rest.Length > maxLength)
        {
            var cut = CutAt(rest, maxLength);
            pieces.Add(rest[..cut]);
            rest = rest[cut..];
        }
        if (rest.Length > 0)
            pieces.Add(rest);
        return pieces;
    }

    private static int CutAt(string text, int maxLength)
    {
        var floor = maxLength / 4;
        var window = text.AsSpan(0, maxLength);

        var paragraph = window.LastIndexOf('\n');
        if (paragraph >= floor)
            return AfterWhitespace(text, paragraph);

        for (var i = maxLength - 2; i >= floor; i--)
            if (EndsSentence(text[i]) && (IsFullWidthStop(text[i]) || char.IsWhiteSpace(text[i + 1])))
                return AfterWhitespace(text, i + 1);

        for (var i = maxLength - 1; i >= floor; i--)
            if (char.IsWhiteSpace(text[i]))
                return AfterWhitespace(text, i);

        // Never between the halves of a surrogate pair.
        return char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength;
    }

    private static bool EndsSentence(char ch) =>
        ch is '.' or '!' or '?' or '…' or '։' or '؟' or '۔' or '।' or '॥' or '።' or '။' || IsFullWidthStop(ch);

    // CJK writing puts no space after a sentence.
    private static bool IsFullWidthStop(char ch) => ch is '。' or '！' or '？' or '．';

    private static int AfterWhitespace(string text, int at)
    {
        var end = at;
        while (end < text.Length && char.IsWhiteSpace(text[end]))
            end++;
        return end;
    }

    public static string KeepEdges(string source, string translated)
    {
        var body = translated.Trim();
        if (body.Length == 0)
            return source;
        var start = source.Length - source.TrimStart().Length;
        var end = source.Length - source.TrimEnd().Length;
        return source[..start] + body + source[(source.Length - end)..];
    }
}

public static class TranslationGlossary
{
    public static (IReadOnlyList<string> Keep, IReadOnlyList<(string From, string To)> Pairs) Parse(
        IEnumerable<string>? lines)
    {
        var keep = new List<string>();
        var pairs = new List<(string, string)>();
        foreach (var line in lines ?? [])
        {
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts[0].Length == 0)
                continue;
            if (parts.Length == 2 && parts[1].Length > 0)
                pairs.Add((parts[0], parts[1]));
            else
                keep.Add(parts[0]);
        }
        return (keep, pairs);
    }

    public static IReadOnlyList<(string From, string To)> In(string text, IReadOnlyList<(string From, string To)> pairs) =>
        pairs.Where(p => text.Contains(p.From, StringComparison.InvariantCultureIgnoreCase)).ToList();
}

public static class TranslationMask
{
    private static readonly Regex Protected = new(
        @"```[\s\S]*?```" +                                  // fenced code
        @"|`[^`\n]+`" +                                      // inline code
        @"|\b(?:https?://|www\.)[^\s<>""]*[^\s<>"".,;:!?)\]}]" + // links, without the punctuation after them
        @"|\b[\w.+-]+@[\w-]+(?:\.[\w-]+)+\b" +               // e-mail addresses
        @"|(?<![\w@])@[\w.-]*\w" +                            // @mentions
        @"|(?<![\w&#])#[\p{L}\p{N}_-]+" +                     // #channels and #tags
        @"|\$?\{[^{}\s]+\}" +                                  // {placeholder}, ${var}
        @"|%[sd]",                                            // printf placeholders
        RegexOptions.Compiled);

    private static readonly Regex Marker = new(@"\{\{(\d+)\}\}", RegexOptions.Compiled);

    private sealed record KeepPattern(string Key, Regex Pattern);

    private static KeepPattern? _keep;

    public static (string Masked, IReadOnlyList<string> Spans) Protect(string text, IReadOnlyList<string>? keep = null)
    {
        var spans = new List<string>();
        MatchEvaluator swap = m =>
        {
            spans.Add(m.Value);
            return "{{" + spans.Count + "}}";
        };

        var masked = Protected.Replace(text, swap);
        if (KeepRegex(keep) is { } terms)
            masked = terms.Replace(masked, swap);
        return (masked, spans);
    }

    private static Regex? KeepRegex(IReadOnlyList<string>? keep)
    {
        if (keep is not { Count: > 0 })
            return null;
        var key = string.Join('\n', keep);
        if (_keep is { } cached && cached.Key == key)
            return cached.Pattern;
        var alternatives = string.Join('|', keep.OrderByDescending(t => t.Length).Select(Regex.Escape));
        var pattern = new Regex(@"(?<![\p{L}\p{N}])(?:" + alternatives + @")(?![\p{L}\p{N}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        _keep = new KeepPattern(key, pattern);
        return pattern;
    }

    public static IReadOnlyList<string> MarkersIn(string masked) =>
        Marker.Matches(masked).Select(m => m.Value).ToList();

    public static bool Keeps(string translated, IReadOnlyList<string> markers)
    {
        foreach (var marker in markers)
        {
            var at = translated.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0 || translated.IndexOf(marker, at + marker.Length, StringComparison.Ordinal) >= 0)
                return false;
        }
        return true;
    }

    public static string Restore(string translated, IReadOnlyList<string> spans) =>
        spans.Count == 0
            ? translated
            : Marker.Replace(translated, m =>
                int.TryParse(m.Groups[1].Value, out var n) && n >= 1 && n <= spans.Count ? spans[n - 1] : m.Value);
}

public static class TranslationFlow
{
    public static async Task<string> RunAsync(
        string text, TranslationOptions options, Func<string, CancellationToken, Task<string>> run, int pieceLength,
        CancellationToken cancellationToken = default)
    {
        var (keep, pairs) = TranslationGlossary.Parse(options.Glossary);
        var (masked, spans) = TranslationMask.Protect(text, keep);
        var target = options.Target;
        var decided = false;
        var output = new StringBuilder(text.Length + text.Length / 4);
        foreach (var piece in TranslationPrompt.Pieces(masked, pieceLength))
        {
            if (string.IsNullOrWhiteSpace(piece))
            {
                output.Append(piece);
                continue;
            }

            string translated;
            if (decided || options.Back is not { } back || back == target)
                translated = await Once(piece, target).ConfigureAwait(false);
            else
            {
                decided = true;
                var already = AlreadyIn(piece, target, back, options.KnownShare);
                if (already == true)
                    target = back;
                translated = await Once(piece, target).ConfigureAwait(false);
                if (already is null && TranslationPrompt.SameText(piece, translated))
                {
                    target = back;
                    translated = await Once(piece, target).ConfigureAwait(false);
                }
            }
            output.Append(TranslationPrompt.KeepEdges(piece, translated));
        }
        return SingleLineIfSo(text, TranslationMask.Restore(output.ToString(), spans));

        // A piece whose markers were lost or doubled is translated again unmasked.
        async Task<string> Once(string piece, string language)
        {
            var markers = TranslationMask.MarkersIn(piece);
            var translated = await run(Prompt(piece, language, markers.Count > 0), cancellationToken).ConfigureAwait(false);
            if (markers.Count == 0 || TranslationMask.Keeps(translated, markers))
                return translated;
            var plain = TranslationMask.Restore(piece, spans);
            return await run(Prompt(plain, language, false), cancellationToken).ConfigureAwait(false);
        }

        string Prompt(string piece, string language, bool markers) =>
            TranslationPrompt.For(piece, language, options.Style, TranslationGlossary.In(piece, pairs), markers);
    }

    // Drops line breaks a one-line source did not have: typed, they act as Enter.
    public static string SingleLineIfSo(string source, string translated) =>
        source.AsSpan().IndexOfAny('\r', '\n') >= 0 || translated.AsSpan().IndexOfAny('\r', '\n') < 0
            ? translated
            : Regex.Replace(translated, @"\s*[\r\n]+\s*", " ");

    public static bool? AlreadyIn(string text, string target, string? back, Func<string, string, double?>? knownShare)
    {
        // Not a single letter of the target's script: whatever the text is, it is not the target. A syllable of Hangul
        // or a Han character outweighs any letter count, so the mere presence of the script is what is asked.
        if (ScriptOf(target) is { } expected && !HasLettersOf(text, expected))
            return false;
        if (knownShare?.Invoke(text, target) is not { } inTarget)
            return null;
        var inBack = back is null ? null : knownShare(text, back);
        if (inTarget >= 0.6 && (inBack is null || inTarget > inBack))
            return true;
        return inTarget < 0.3 ? false : null;
    }

    public static double? KnownShare(string text, Func<string, bool> knows)
    {
        var words = Regex.Matches(text, @"\p{L}{2,}").Select(m => m.Value.ToLowerInvariant()).ToList();
        return words.Count == 0 ? null : words.Count(knows) / (double)words.Count;
    }

    public static bool HasLettersOf(string text, Script script)
    {
        foreach (var ch in text)
            if (Scripts.Of(ch) == script)
                return true;
        return false;
    }

    public static Script? ScriptOf(string language) => language switch
    {
        "uk" or "ru" or "be" or "bg" or "mk" or "kk" or "ky" or "tg" or "tt" or "ba" or "mn" => Script.Cyrillic,
        "el" => Script.Greek,
        "he" or "yi" => Script.Hebrew,
        "ar" or "fa" or "ur" or "ps" or "ckb" or "ug" or "sd" => Script.Arabic,
        "kk-Arab" => Script.Arabic,
        "ka" => Script.Georgian,
        "hy" => Script.Armenian,
        "ko" => Script.Hangul,
        "zh-Hant" or "yue" or "mn-Mong" or "sr" or "zh" or "ja" or "hi" or "th" or "bn" or "ta" or "te" or "gu" or "mr" or "km" or "my" or "lo" or "si"
            or "am" or "kn" or "ml" or "pa" or "ne" or "or" or "as" or "bo" or "sa" => null,
        _ => Script.Latin,
    };
}

public static class TranslationLanguages
{
    public static readonly IReadOnlyList<(string Code, string English)> All =
    [
        ("zh", "Chinese"), ("en", "English"), ("fr", "French"), ("pt", "Portuguese"), ("es", "Spanish"),
        ("ja", "Japanese"), ("tr", "Turkish"), ("ru", "Russian"), ("ar", "Arabic"), ("ko", "Korean"), ("th", "Thai"),
        ("it", "Italian"), ("de", "German"), ("vi", "Vietnamese"), ("ms", "Malay"), ("id", "Indonesian"),
        ("fil", "Filipino"), ("hi", "Hindi"), ("zh-Hant", "Traditional Chinese"), ("pl", "Polish"), ("cs", "Czech"),
        ("nl", "Dutch"), ("km", "Khmer"), ("my", "Burmese"), ("fa", "Persian"), ("gu", "Gujarati"), ("ur", "Urdu"),
        ("te", "Telugu"), ("mr", "Marathi"), ("he", "Hebrew"), ("bn", "Bengali"), ("ta", "Tamil"), ("uk", "Ukrainian"),
        ("bo", "Tibetan"), ("mn-Mong", "Traditional Mongolian"), ("yue", "Cantonese"), ("kk-Arab", "Arabic Kazakh"),
        ("ug", "Uyghur"),
        ("el", "Greek"), ("ro", "Romanian"), ("hu", "Hungarian"), ("bg", "Bulgarian"), ("sr", "Serbian"),
        ("hr", "Croatian"), ("sk", "Slovak"), ("sl", "Slovenian"), ("sq", "Albanian"), ("mk", "Macedonian"),
        ("be", "Belarusian"), ("lt", "Lithuanian"), ("lv", "Latvian"), ("et", "Estonian"), ("fi", "Finnish"),
        ("sv", "Swedish"), ("da", "Danish"), ("nb", "Norwegian"), ("nn", "Norwegian Nynorsk"), ("is", "Icelandic"),
        ("ga", "Irish"), ("gd", "Scottish Gaelic"), ("cy", "Welsh"), ("ca", "Catalan"), ("gl", "Galician"),
        ("eu", "Basque"), ("af", "Afrikaans"), ("lb", "Luxembourgish"), ("mt", "Maltese"), ("eo", "Esperanto"),
        ("yi", "Yiddish"), ("hy", "Armenian"), ("ka", "Georgian"), ("az", "Azerbaijani"), ("uz", "Uzbek"),
        ("ky", "Kyrgyz"), ("tk", "Turkmen"), ("tg", "Tajik"), ("tt", "Tatar"), ("ba", "Bashkir"), ("ku", "Kurdish"),
        ("ckb", "Central Kurdish"), ("ps", "Pashto"), ("ne", "Nepali"), ("si", "Sinhala"), ("pa", "Punjabi"),
        ("sd", "Sindhi"), ("as", "Assamese"), ("or", "Odia"), ("kn", "Kannada"), ("ml", "Malayalam"),
        ("sa", "Sanskrit"), ("lo", "Lao"), ("jv", "Javanese"), ("su", "Sundanese"), ("ceb", "Cebuano"),
        ("war", "Waray"), ("sw", "Swahili"), ("am", "Amharic"), ("so", "Somali"), ("mg", "Malagasy"),
        ("ht", "Haitian Creole"), ("kk", "Cyrillic Kazakh"), ("mn", "Cyrillic Mongolian"),
    ];

    private static readonly Dictionary<string, string> ByCode =
        All.ToDictionary(l => l.Code, l => l.English, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Chinese = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bo"] = "藏语", ["mn-Mong"] = "传统蒙古语", ["yue"] = "粤语", ["kk-Arab"] = "阿拉伯字母哈萨克语", ["ug"] = "维吾尔语",
    };

    public static string? ChineseNameOf(string code) => Chinese.GetValueOrDefault(code);

    public static string? EnglishNameOf(string code) =>
        ByCode.TryGetValue(code, out var name) ? name
        : code switch { "no" => "Norwegian", "tl" => "Filipino", _ => null };
}
