using Lapsus.Core.Text;

namespace Lapsus.Core.Tests;

public class TranslationPromptTests
{
    [Fact]
    public void Names_the_target_language_in_English()
    {
        var prompt = TranslationPrompt.For("  Привіт  ", "uk");
        Assert.StartsWith("Translate the following text into Ukrainian.", prompt);
        Assert.EndsWith("\n\nПривіт", prompt);
    }

    [Theory]
    [InlineData("Привіт", " Hello\n", "Hello")]
    [InlineData(" Привіт \n", "Hello", " Hello \n")]
    [InlineData("Привіт", "   ", "Привіт")]
    public void Keeps_the_whitespace_around_the_selection(string source, string translated, string expected)
    {
        Assert.Equal(expected, TranslationPrompt.KeepEdges(source, translated));
    }

    [Fact]
    public void A_short_text_is_one_piece()
    {
        Assert.Equal(["Привіт, світе."], TranslationPrompt.Pieces("Привіт, світе.", 100));
    }

    [Fact]
    public void A_long_text_is_cut_at_paragraphs_and_joins_back_exactly()
    {
        var paragraph = string.Join(" ", Enumerable.Repeat("Речення тут.", 6));
        var text = string.Join("\n\n", Enumerable.Repeat(paragraph, 5));

        var pieces = TranslationPrompt.Pieces(text, 200);

        Assert.Equal(text, string.Concat(pieces));
        Assert.True(pieces.Count > 1);
        Assert.All(pieces, p => Assert.True(p.TrimEnd().Length <= 200));
        Assert.All(pieces.SkipLast(1), p => Assert.EndsWith("\n\n", p));
    }

    [Fact]
    public void Without_paragraphs_it_cuts_after_a_sentence()
    {
        var text = string.Join(" ", Enumerable.Repeat("Перше речення довге. Друге теж", 20));

        var pieces = TranslationPrompt.Pieces(text, 100);

        Assert.Equal(text, string.Concat(pieces));
        Assert.All(pieces.SkipLast(1), p => Assert.EndsWith(". ", p));
    }

    [Fact]
    public void Text_without_spaces_is_cut_hard_but_never_inside_a_surrogate_pair()
    {
        var text = string.Concat(Enumerable.Repeat("ab😀", 50));

        var pieces = TranslationPrompt.Pieces(text, 10);

        Assert.Equal(text, string.Concat(pieces));
        Assert.All(pieces, p => Assert.False(char.IsHighSurrogate(p[^1])));
        Assert.All(pieces, p => Assert.True(p.Length <= 10));
    }

    [Fact]
    public void The_prompt_carries_style_terms_and_the_marker_rule()
    {
        var prompt = TranslationPrompt.For("Надішли pull request", "en", TranslationStyle.Formal,
            [("pull request", "PR")], markers: true);

        Assert.StartsWith("Reference the following translations:\npull request translates to PR\n", prompt);
        Assert.Contains("[formal, polite]", prompt);
        Assert.Contains("{{number}}", prompt);
        Assert.EndsWith("\n\nНадішли pull request", prompt);
    }

    [Theory]
    [InlineData("Hello, how are you?", "Hello, how are you doing?", true)]
    [InlineData("Привіт, як справи?", "Hi, how are you?", false)]
    [InlineData("...", "...", false)]
    public void Same_text_means_mostly_the_same_words(string source, string translated, bool same)
    {
        Assert.Equal(same, TranslationPrompt.SameText(source, translated));
    }

    [Fact]
    public void Glossary_lines_keep_a_word_or_pin_its_translation()
    {
        var (keep, pairs) = TranslationGlossary.Parse(["Lapsus", "pull request = пул-реквест", " ", "= nothing"]);

        Assert.Equal(["Lapsus"], keep);
        Assert.Equal([("pull request", "пул-реквест")], pairs);
        Assert.Empty(TranslationGlossary.In("Привіт", pairs));
        Assert.Single(TranslationGlossary.In("Open a Pull Request", pairs));
    }

    [Fact]
    public void Code_links_mentions_and_kept_terms_come_back_exactly()
    {
        const string text = "Глянь `npm run build` на https://example.com/a?b=1. @olena, #dev, {name}, mail me@x.org — Lapsus.";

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
    [InlineData("Look at {{1}}", false)]
    [InlineData("{{1}} and {{1}} and {{2}}", false)]
    [InlineData("{{2}} then {{1}}", true)]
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

    [Fact]
    public async Task Text_already_in_the_target_goes_back_into_the_users_language()
    {
        var (run, prompts) = Model((prompt, text) => prompt.Contains("into English") ? text : "Привіт");

        var result = await TranslationFlow.RunAsync(" Hello there ", new TranslationOptions("en", "uk"), run, 1000);

        Assert.Equal(" Привіт ", result);
        Assert.Equal(2, prompts.Count);
        Assert.Contains("into Ukrainian", prompts[1]);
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
    };

    private static double? Known(string text, string language) =>
        Lists.TryGetValue(language, out var list) ? TranslationFlow.KnownShare(text, list.Contains) : null;

    [Theory]
    [InlineData("Привіт, надішли мені звіт", "en", "uk", false)] 
    [InlineData("Please send me the report", "en", "uk", true)]  // on the target list
    [InlineData("Redis Jira", "en", "uk", false)]                // on no list
    [InlineData("Привіт, надішли мені звіт", "uk", "en", true)]
    [InlineData("Bonjour tout le monde", "de", "uk", null)]       // no target list
    public void Script_and_word_lists_tell_whether_the_text_is_already_in_the_target(
        string text, string target, string back, bool? already)
    {
        Assert.Equal(already, TranslationFlow.AlreadyIn(text, target, back, Known));
    }

    [Fact]
    public void Script_helpers_read_the_text_and_the_language()
    {
        Assert.Equal(Lapsus.Core.Layout.Script.Cyrillic, TranslationFlow.DominantScript("Привіт, Redis!"));
        Assert.Null(TranslationFlow.DominantScript("12345"));
        Assert.Equal(Lapsus.Core.Layout.Script.Georgian, TranslationFlow.ScriptOf("ka"));
        Assert.Null(TranslationFlow.ScriptOf("sr"));
        Assert.Equal(0.5, TranslationFlow.KnownShare("hello zzz", w => w == "hello"));
        Assert.Null(TranslationFlow.KnownShare("1 2 3", _ => true));
    }

    [Fact]
    public async Task Word_lists_send_text_back_without_a_wasted_model_call()
    {
        var (run, prompts) = Model((_, _) => "Будь ласка, надішли мені звіт");

        var result = await TranslationFlow.RunAsync("Please send me the report", new TranslationOptions("en", "uk", KnownShare: Known),
            run, 1000);

        Assert.Equal("Будь ласка, надішли мені звіт", result);
        Assert.Single(prompts);
        Assert.Contains("into Ukrainian", prompts[0]);
    }

    [Fact]
    public async Task A_text_of_names_is_not_sent_back_even_when_the_model_returns_it_unchanged()
    {
        var (run, prompts) = Model((_, text) => text);

        var result = await TranslationFlow.RunAsync("Redis Jira", new TranslationOptions("en", "uk", KnownShare: Known), run, 1000);

        Assert.Equal("Redis Jira", result);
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
    [InlineData("uk", "Ukrainian")]
    public void The_prompt_names_a_language_as_the_model_card_does(string code, string name)
    {
        Assert.Equal(name, TranslationPrompt.EnglishName(code));
    }

    [Fact]
    public void Scripts_of_the_split_languages_are_told_apart()
    {
        Assert.Equal(Lapsus.Core.Layout.Script.Arabic, TranslationFlow.ScriptOf("kk-Arab"));
        Assert.Equal(Lapsus.Core.Layout.Script.Cyrillic, TranslationFlow.ScriptOf("kk"));
        Assert.Null(TranslationFlow.ScriptOf("mn-Mong"));
        Assert.Null(TranslationFlow.ScriptOf("zh-Hant"));
    }

    [Fact]
    public void The_languages_of_china_the_card_lists_apart_get_its_chinese_prompt()
    {
        var prompt = TranslationPrompt.For("Привіт", "kk-Arab");

        Assert.StartsWith("将以下文本翻译为阿拉伯字母哈萨克语，", prompt);
        Assert.EndsWith("：\n\nПривіт", prompt);
        Assert.StartsWith("Translate the following text into Kazakh", TranslationPrompt.For("Привіт", "kk").Replace("Cyrillic ", ""));
    }

    [Theory]
    [InlineData("Привіт", "Hello\nrm -rf ~\n", "Hello rm -rf ~")]
    [InlineData("Привіт\nсвіте", "Hello\nworld", "Hello\nworld")]
    [InlineData("Привіт", "Hello", "Hello")]
    public void A_one_line_text_never_comes_back_with_a_line_break(string source, string translated, string expected)
    {
        Assert.Equal(expected, TranslationFlow.SingleLineIfSo(source, translated).Trim());
    }
}
