using Lapsus.Core.Layout;
using Lapsus.Core.Text;

namespace Lapsus.Core.Tests;

public class TranslationPromptTests
{
    [Theory]
    [InlineData("uk", "en", "uk", "en")]   // ordinary: own choice
    [InlineData("en", "en", "uk", "uk")]   // app rule picked the back language: back goes to the main target
    [InlineData("uk", "uk", "uk", "de")]   // back equal to the main target: first other installed language
    [InlineData("ja", null, "uk", "uk")]   // no choice: first installed language that is not the target
    [InlineData("uk", null, "uk", "de")]
    public void Text_already_in_the_target_has_somewhere_else_to_go(string target, string? chosen, string main, string expected)
    {
        Assert.Equal(expected, TranslationLanguages.BackFor(target, chosen, main, ["uk", "de"]));
    }

    [Theory]
    [InlineData("  Привіт  ", "uk", "Ukrainian", "Привіт")]
    [InlineData("  Bonjour  ", "ja", "Japanese", "Bonjour")]
    [InlineData(" 안녕하세요 ", "es", "Spanish", "안녕하세요")]
    [InlineData("שלום", "el", "Greek", "שלום")]
    public void Names_the_target_language_in_English(string text, string target, string name, string trimmed)
    {
        var prompt = TranslationPrompt.For(text, target);
        Assert.StartsWith($"Translate the following text into {name}.", prompt);
        Assert.EndsWith("\n\n" + trimmed, prompt);
    }

    [Theory]
    [InlineData("Привіт", " Hello\n", "Hello")]
    [InlineData(" γεια σου \n", "hello", " hello \n")]
    [InlineData("こんにちは\n", "Hello", "Hello\n")]
    [InlineData("שלום", "   ", "שלום")]
    public void Keeps_the_whitespace_around_the_selection(string source, string translated, string expected)
    {
        Assert.Equal(expected, TranslationPrompt.KeepEdges(source, translated));
    }

    [Theory]
    [InlineData("Привіт, світе.")]
    [InlineData("Bonjour le monde.")]
    [InlineData("こんにちは世界。")]
    [InlineData("Γεια σου κόσμε.")]
    public void A_short_text_is_one_piece(string text)
    {
        Assert.Equal([text], TranslationPrompt.Pieces(text, 100));
    }

    [Theory]
    [InlineData("Речення тут.")]
    [InlineData("Das ist ein Satz.")]
    [InlineData("Αυτή είναι μια πρόταση.")]
    [InlineData("これは短い文です。")]
    public void A_long_text_is_cut_at_paragraphs_and_joins_back_exactly(string sentence)
    {
        var paragraph = string.Join(" ", Enumerable.Repeat(sentence, 6));
        var text = string.Join("\n\n", Enumerable.Repeat(paragraph, 5));

        var pieces = TranslationPrompt.Pieces(text, 200);

        Assert.Equal(text, string.Concat(pieces));
        Assert.True(pieces.Count > 1);
        Assert.All(pieces, p => Assert.True(p.TrimEnd().Length <= 200));
        Assert.All(pieces.SkipLast(1), p => Assert.EndsWith("\n\n", p));
    }

    [Theory]
    [InlineData("Перше речення довге. Друге теж", ". ")]
    [InlineData("La première phrase est longue. La seconde aussi", ". ")]
    [InlineData("Η πρώτη πρόταση είναι μεγάλη. Η δεύτερη επίσης", ". ")]
    [InlineData("Առաջին նախադասությունը երկար է։ Երկրորդը նույնպես", "։ ")]
    public void Without_paragraphs_it_cuts_after_a_sentence(string sentences, string stop)
    {
        var text = string.Join(" ", Enumerable.Repeat(sentences, 20));

        var pieces = TranslationPrompt.Pieces(text, 100);

        Assert.Equal(text, string.Concat(pieces));
        Assert.All(pieces.SkipLast(1), p => Assert.EndsWith(stop, p));
    }

    [Theory]
    [InlineData("今天服务器又宕机了。我们需要检查日志。", "。")]
    [InlineData("هل أرسلت التقرير؟ سأتحقق غداً من السجلات", "؟ ")]
    [InlineData("आज सर्वर फिर से बंद हो गया। हमें लॉग देखने होंगे", "। ")]
    public void Long_text_is_cut_after_sentences_in_any_script(string sentence, string stop)
    {
        var text = string.Concat(Enumerable.Repeat(sentence, 30));

        var pieces = TranslationPrompt.Pieces(text, 100);

        Assert.Equal(text, string.Concat(pieces));
        Assert.All(pieces.SkipLast(1), p => Assert.EndsWith(stop, p));
    }

    [Theory]
    [InlineData("ab😀")]
    [InlineData("日本語😀")]
    public void Text_without_spaces_is_cut_hard_but_never_inside_a_surrogate_pair(string unit)
    {
        var text = string.Concat(Enumerable.Repeat(unit, 50));

        var pieces = TranslationPrompt.Pieces(text, 10);

        Assert.Equal(text, string.Concat(pieces));
        Assert.All(pieces, p => Assert.False(char.IsHighSurrogate(p[^1])));
        Assert.All(pieces, p => Assert.True(p.Length <= 10));
    }

    [Theory]
    [InlineData("Schick mir den pull request", "en", TranslationStyle.Formal, "[formal, polite]", "into English")]
    [InlineData("Envoie-moi la pull request", "ko", TranslationStyle.Informal, "[informal, friendly]", "into Korean")]
    [InlineData("Надішли pull request", "he", TranslationStyle.Formal, "[formal, polite]", "into Hebrew")]
    public void The_prompt_carries_style_terms_and_the_marker_rule(
        string text, string target, TranslationStyle style, string tag, string into)
    {
        var prompt = TranslationPrompt.For(text, target, style, [("pull request", "PR")], markers: true);

        Assert.StartsWith("Reference the following translations:\npull request translates to PR\n", prompt);
        Assert.Contains(tag, prompt);
        Assert.Contains(into, prompt);
        Assert.Contains("{{number}}", prompt);
        Assert.EndsWith("\n\n" + text, prompt);
    }

    [Theory]
    [InlineData("Hello, how are you?", "Hello, how are you doing?", true)]
    [InlineData("Guten Morgen, wie geht es?", "Guten Morgen, wie geht es dir?", true)]
    [InlineData("こんにちは", "こんにちは", true)]
    [InlineData("Привіт, як справи?", "Hi, how are you?", false)]
    [InlineData("Bonjour à tous", "Hello everyone", false)]
    [InlineData("Γεια σας", "Hello", false)]
    [InlineData("...", "...", false)]
    public void Same_text_means_mostly_the_same_words(string source, string translated, bool same)
    {
        Assert.Equal(same, TranslationPrompt.SameText(source, translated));
    }

    [Fact]
    public void Glossary_lines_keep_a_word_or_pin_its_translation()
    {
        var (keep, pairs) = TranslationGlossary.Parse(
            ["Lapsus", "pull request = Pull-Request", "release = リリース", " ", "= nothing"]);

        Assert.Equal(["Lapsus"], keep);
        Assert.Equal([("pull request", "Pull-Request"), ("release", "リリース")], pairs);
        Assert.Empty(TranslationGlossary.In("Привіт", pairs));
        Assert.Equal([("pull request", "Pull-Request")], TranslationGlossary.In("Öffne einen Pull Request", pairs));
        Assert.Equal([("release", "リリース")], TranslationGlossary.In("新しいrelease", pairs));
    }

    [Fact]
    public void Code_links_mentions_and_kept_terms_come_back_exactly()
    {
        const string text = "Mira `npm run build` en https://example.com/a?b=1. @olena, #dev, {name}, escribe a me@x.org — Lapsus.";

        var (masked, spans) = TranslationMask.Protect(text, ["Lapsus"]);

        Assert.DoesNotContain("example.com", masked);
        Assert.DoesNotContain("@olena", masked);
        Assert.DoesNotContain("Lapsus", masked);
        Assert.EndsWith("— {{7}}.", masked);
        Assert.Equal(["`npm run build`", "https://example.com/a?b=1", "@olena", "#dev", "{name}", "me@x.org"],
            spans.Take(6));
        Assert.Equal(text, TranslationMask.Restore(masked, spans));
    }

    [Theory]
    [InlineData("詳細は https://example.jp/docs を見て、@taro に連絡してください。", "https://example.jp/docs", "@taro")]
    [InlineData("راجع https://example.com/ar ثم اكتب إلى @omar", "https://example.com/ar", "@omar")]
    [InlineData("Δες το `make test` και γράψε στο #ops", "`make test`", "#ops")]
    public void Spans_are_kept_in_any_script(string text, string first, string second)
    {
        var (masked, spans) = TranslationMask.Protect(text);

        Assert.Equal([first, second], spans);
        Assert.DoesNotContain(first, masked);
        Assert.Equal(text, TranslationMask.Restore(masked, spans));
    }

    [Theory]
    [InlineData("Look at {{1}}", false)]
    [InlineData("{{1}} and {{1}} and {{2}}", false)]
    [InlineData("{{2}} then {{1}}", true)]
    [InlineData("{{2}} の後に {{1}}", true)]
    public void Every_marker_must_come_back_once(string translated, bool kept)
    {
        Assert.Equal(kept, TranslationMask.Keeps(translated, ["{{1}}", "{{2}}"]));
    }

    [Fact]
    public async Task Only_the_piece_that_lost_a_marker_is_translated_again()
    {
        var text = "see https://a.io/x.\n\nsecond part";
        var (run, prompts) = Model((_, piece) => piece.Contains("{{1}}") ? piece.Replace("{{1}}", "").ToUpperInvariant() : piece.ToUpperInvariant());

        var result = await TranslationFlow.RunAsync(text, new TranslationOptions("en"), run, 20);

        Assert.Equal("SEE HTTPS://A.IO/X.\n\nSECOND PART", result);
        Assert.Equal(3, prompts.Count);
    }

    private static (Func<string, CancellationToken, Task<string>> Run, List<string> Prompts) Model(
        Func<string, string, string> answer)
    {
        var prompts = new List<string>();
        return ((prompt, _) =>
        {
            prompts.Add(prompt);
            var text = prompt[(prompt.LastIndexOf("\n\n", StringComparison.Ordinal) + 2)..];
            return Task.FromResult(answer(prompt, text));
        }, prompts);
    }

    [Theory]
    [InlineData(" Hello there ", "en", "uk", "English", "Ukrainian", "Привіт")]
    [InlineData(" Bonjour ", "fr", "de", "French", "German", "Hallo")]
    [InlineData(" こんにちは ", "ja", "en", "Japanese", "English", "Hello")]
    public async Task Text_already_in_the_target_goes_back_into_the_users_language(
        string text, string target, string back, string targetName, string backName, string answer)
    {
        var (run, prompts) = Model((prompt, piece) => prompt.Contains($"into {targetName}") ? piece : answer);

        var result = await TranslationFlow.RunAsync(text, new TranslationOptions(target, back), run, 1000);

        Assert.Equal($" {answer} ", result);
        Assert.Equal(2, prompts.Count);
        Assert.Contains($"into {backName}", prompts[1]);
    }

    [Fact]
    public async Task Protected_spans_survive_and_a_lost_marker_falls_back_to_plain_text()
    {
        var (keepsMarkers, _) = Model((_, text) => text.ToUpperInvariant());
        Assert.Equal("SEE https://a.io/x", await TranslationFlow.RunAsync(
            "see https://a.io/x", new TranslationOptions("en"), keepsMarkers, 1000));

        var (losesMarkers, prompts) = Model((_, text) => text.Replace("{{1}}", "").ToUpperInvariant());
        Assert.Equal("SEE HTTPS://A.IO/X", await TranslationFlow.RunAsync(
            "see https://a.io/x", new TranslationOptions("en"), losesMarkers, 1000));
        Assert.Equal(2, prompts.Count);
    }

    private static readonly Dictionary<string, HashSet<string>> Lists = new()
    {
        ["en"] = ["please", "send", "me", "the", "report", "before", "friday", "hello", "there"],
        ["uk"] = ["привіт", "надішли", "мені", "звіт", "до", "пʼятниці"],
        ["de"] = ["guten", "morgen", "zusammen", "bitte", "schick", "mir", "den", "bericht"],
    };

    private static double? Known(string text, string language) =>
        Lists.TryGetValue(language, out var list) ? TranslationFlow.KnownShare(text, list.Contains) : null;

    [Theory]
    [InlineData("Привіт, надішли мені звіт", "en", "uk", false)]
    [InlineData("Please send me the report", "en", "uk", true)]
    [InlineData("Guten Morgen zusammen", "de", "en", true)]
    [InlineData("Guten Morgen zusammen", "el", "de", false)]
    [InlineData("Redis Jira", "en", "uk", false)]
    [InlineData("Kubernetes Grafana", "de", "en", false)]
    [InlineData("Привіт, надішли мені звіт", "uk", "en", true)]
    [InlineData("Bonjour tout le monde", "fr", "uk", null)]
    [InlineData("Καλημέρα σε όλους", "el", "de", null)]
    [InlineData("おはようございます", "ja", "en", null)]
    [InlineData("안녕하세요 GitHub", "ko", "en", null)]
    [InlineData("Привіт, Redis", "en", "uk", false)]
    public void Script_and_word_lists_tell_whether_the_text_is_already_in_the_target(
        string text, string target, string back, bool? already)
    {
        Assert.Equal(already, TranslationFlow.AlreadyIn(text, target, back, Known));
    }

    [Fact]
    public void Script_helpers_read_the_text_and_the_language()
    {
        Assert.True(TranslationFlow.HasLettersOf("Привіт, Redis!", Script.Latin));
        Assert.True(TranslationFlow.HasLettersOf("שלום, Docker", Script.Hebrew));
        Assert.True(TranslationFlow.HasLettersOf("Բարեւ, աշխարհ", Script.Armenian));
        Assert.True(TranslationFlow.HasLettersOf("안녕하세요 GitHub", Script.Hangul));
        Assert.False(TranslationFlow.HasLettersOf("12345", Script.Latin));
        Assert.False(TranslationFlow.HasLettersOf("今日は", Script.Latin));
        Assert.Equal(Script.Georgian, TranslationFlow.ScriptOf("ka"));
        Assert.Equal(Script.Greek, TranslationFlow.ScriptOf("el"));
        Assert.Equal(Script.Latin, TranslationFlow.ScriptOf("vi"));
        Assert.Null(TranslationFlow.ScriptOf("sr"));
        Assert.Null(TranslationFlow.ScriptOf("hi"));
        Assert.Equal(0.5, TranslationFlow.KnownShare("hello zzz", w => w == "hello"));
        Assert.Equal(0.5, TranslationFlow.KnownShare("guten xyz", w => w == "guten"));
        Assert.Null(TranslationFlow.KnownShare("1 2 3", _ => true));
    }

    [Theory]
    [InlineData("Please send me the report", "en", "uk", "Ukrainian", "Будь ласка, надішли мені звіт")]
    [InlineData("Bitte schick mir den Bericht", "de", "en", "English", "Please send me the report")]
    public async Task Word_lists_send_text_back_without_a_wasted_model_call(
        string text, string target, string back, string backName, string answer)
    {
        var (run, prompts) = Model((_, _) => answer);

        var result = await TranslationFlow.RunAsync(text, new TranslationOptions(target, back, KnownShare: Known), run, 1000);

        Assert.Equal(answer, result);
        Assert.Single(prompts);
        Assert.Contains($"into {backName}", prompts[0]);
    }

    [Theory]
    [InlineData("Redis Jira", "en", "uk")]
    [InlineData("Kubernetes Grafana", "de", "en")]
    public async Task A_text_of_names_is_not_sent_back_even_when_the_model_returns_it_unchanged(
        string text, string target, string back)
    {
        var (run, prompts) = Model((_, piece) => piece);

        var result = await TranslationFlow.RunAsync(text, new TranslationOptions(target, back, KnownShare: Known), run, 1000);

        Assert.Equal(text, result);
        Assert.Single(prompts);
    }

    [Fact]
    public void All_102_languages_of_the_model_are_offered_once_each()
    {
        Assert.Equal(102, TranslationLanguages.All.Count);
        Assert.Equal(102, TranslationLanguages.All.Select(l => l.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(TranslationLanguages.All, l => System.Globalization.CultureInfo.GetCultureInfo(l.Code));
    }

    [Theory]
    [InlineData("zh-Hant", "Traditional Chinese")]
    [InlineData("kk", "Cyrillic Kazakh")]
    [InlineData("no", "Norwegian")]
    [InlineData("tl", "Filipino")]
    [InlineData("uk", "Ukrainian")]
    [InlineData("sw", "Swahili")]
    [InlineData("ckb", "Central Kurdish")]
    public void The_prompt_names_a_language_as_the_model_card_does(string code, string name)
    {
        Assert.Equal(name, TranslationPrompt.EnglishName(code));
    }

    [Fact]
    public void Scripts_of_the_split_languages_are_told_apart()
    {
        Assert.Equal(Script.Arabic, TranslationFlow.ScriptOf("kk-Arab"));
        Assert.Equal(Script.Cyrillic, TranslationFlow.ScriptOf("kk"));
        Assert.Null(TranslationFlow.ScriptOf("mn-Mong"));
        Assert.Null(TranslationFlow.ScriptOf("zh-Hant"));
    }

    [Theory]
    [InlineData("kk-Arab", "阿拉伯字母哈萨克语")]
    [InlineData("bo", "藏语")]
    [InlineData("yue", "粤语")]
    public void The_languages_of_china_the_card_lists_apart_get_its_chinese_prompt(string code, string name)
    {
        var prompt = TranslationPrompt.For("Hello", code);

        Assert.StartsWith($"将以下文本翻译为{name}，", prompt);
        Assert.EndsWith("：\n\nHello", prompt);
        Assert.StartsWith("Translate the following text into Cyrillic Kazakh", TranslationPrompt.For("Hello", "kk"));
    }

    [Theory]
    [InlineData("Привіт", "Hello\nrm -rf ~\n", "Hello rm -rf ~")]
    [InlineData("مرحبا", "Hello\r\nworld", "Hello world")]
    [InlineData("こんにちは\n世界", "Hello\nworld", "Hello\nworld")]
    [InlineData("Hola", "Hello", "Hello")]
    public void A_one_line_text_never_comes_back_with_a_line_break(string source, string translated, string expected)
    {
        Assert.Equal(expected, TranslationFlow.SingleLineIfSo(source, translated).Trim());
    }
}
