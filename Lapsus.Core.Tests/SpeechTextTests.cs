using Lapsus.Core.Speech;

namespace Lapsus.Core.Tests;

public class SpeechTextTests
{
    [Theory]
    [InlineData("Субтитры создавал DimaTorzok")]
    [InlineData("Продолжение следует...")]
    [InlineData("Редактор субтитров А.Семкин Корректор А.Егорова")]
    [InlineData("Thank you for watching!")]
    [InlineData("   ")]
    public void Drops_what_whisper_writes_over_silence(string raw)
    {
        Assert.Equal("", HallucinationFilter.Clean(raw));
    }

    [Fact]
    public void Drops_a_credit_line_after_real_speech()
    {
        Assert.Equal("Буду через десять минут.",
            HallucinationFilter.Clean("Буду через десять минут. Продолжение следует..."));
    }

    [Fact]
    public void Collapses_a_looping_sentence_and_its_cut_off_copy()
    {
        var loop = "Спасибо за помощь, вечером напишу подробнее. Спасибо за помощь, вечером напишу подробнее. " +
                   "Спасибо за помощь, вечером напишу подробнее. Спасибо за помощь, вечером";

        Assert.Equal("Спасибо за помощь, вечером напишу подробнее.", HallucinationFilter.Clean(loop));
    }

    [Fact]
    public void Collapses_a_repeated_run_of_words_inside_a_sentence()
    {
        Assert.Equal("Открой файл и закрой",
            HallucinationFilter.Clean("Открой файл и открой файл и открой файл и закрой"));
    }

    [Theory]
    [InlineData("Σε ευχαριστώ πολύ. Σε ευχαριστώ πολύ.", "Σε ευχαριστώ πολύ.")]
    [InlineData("תודה רבה לך. תודה רבה לך.", "תודה רבה לך.")]
    [InlineData("هل أنت هنا؟ هل أنت هنا؟", "هل أنت هنا؟")]
    [InlineData("도와줘서 고마워요. 도와줘서 고마워요.", "도와줘서 고마워요.")]
    [InlineData("დიდი მადლობა. დიდი მადლობა.", "დიდი მადლობა.")]
    [InlineData("Շատ շնորհակալ եմ։ Շատ շնորհակալ եմ։", "Շատ շնորհակալ եմ։")]
    [InlineData("Bis morgen dann. Bis morgen dann.", "Bis morgen dann.")]
    public void A_sentence_heard_twice_in_a_row_is_written_once(string heard, string expected)
    {
        Assert.Equal(expected, HallucinationFilter.Clean(heard));
    }

    [Theory]
    [InlineData("Нет, нет, нет, я не согласен.")]
    [InlineData("Привет, я буду минут через десять, начинайте без меня.")]
    [InlineData("Закинул pull request в GitHub. Посмотри, когда будет время.")]
    public void Leaves_ordinary_speech_alone(string text)
    {
        Assert.Equal(text, HallucinationFilter.Clean(text));
    }

    [Theory]
    [InlineData("Э, привет", "привет")]
    [InlineData("Ну эм я думаю", "Ну я думаю")]
    [InlineData("uh well um yes", "well yes")]
    [InlineData("Закинул pull request.", "Закинул pull request.")]
    public void Drops_hesitation_fillers(string heard, string expected)
    {
        Assert.Equal(expected, FillerWords.Remove(heard));
    }

    [Fact]
    public void Filler_removal_does_not_eat_real_short_words()
    {
        Assert.Equal("а я иду", FillerWords.Remove("а я иду"));
        Assert.Equal("I am here", FillerWords.Remove("I am here"));
    }

    [Fact]
    public void The_prompt_shows_the_language_mixing_with_english_then_glossary_then_earlier_text()
    {
        var prompt = SpeechPromptBuilder.Build("ru-RU", ["Lapsus", "Avalonia"], "Я уже написал первую часть.");

        Assert.StartsWith(SpeechPromptBuilder.SampleFor("ru")!, prompt);
        Assert.Contains("pull request", prompt);
        Assert.True(prompt.IndexOf("Lapsus, Avalonia.", StringComparison.Ordinal) <
                    prompt.IndexOf("Я уже написал", StringComparison.Ordinal));
        Assert.EndsWith("Я уже написал первую часть.", prompt);
    }

    [Fact]
    public void The_prompt_stays_within_whisper_budget()
    {
        var glossary = Enumerable.Range(0, 200).Select(i => $"Term{i}");
        var previous = string.Join(' ', Enumerable.Repeat("слово", 200));

        var prompt = SpeechPromptBuilder.Build("uk", glossary, previous);

        Assert.True(prompt.Length <= SpeechPromptBuilder.MaxChars, $"{prompt.Length} chars");
        Assert.StartsWith(SpeechPromptBuilder.SampleFor("uk")!, prompt);
        Assert.EndsWith("слово", prompt);
    }

    [Fact]
    public void A_language_without_a_sample_still_gets_the_glossary()
    {
        Assert.Equal("Lapsus.", SpeechPromptBuilder.Build("tr", ["Lapsus"]));
    }

    [Theory]
    [InlineData("ko")]
    [InlineData("hy")]
    [InlineData("he")]
    [InlineData("ar")]
    [InlineData("el")]
    [InlineData("ka")]
    [InlineData("be")]
    [InlineData("bg")]
    [InlineData("mk")]
    [InlineData("uk")]
    [InlineData("ru")]
    public void Every_layout_language_has_a_mixed_english_sample(string language)
    {
        var sample = SpeechPromptBuilder.SampleFor(language);
        Assert.False(string.IsNullOrWhiteSpace(sample));
        Assert.Contains("pull request", sample, StringComparison.Ordinal);
        Assert.Contains("GitHub", sample, StringComparison.Ordinal);
    }

    [Fact]
    public void Detection_chooses_only_among_the_user_languages_main_first()
    {
        Assert.Equal(["ru", "uk", "en"],
            DictationLanguagePicker.Candidates("ru-RU", ["uk-UA", "en-US", "ru", "xx"]));
        Assert.Equal(["de"], DictationLanguagePicker.Candidates("ru", ["en"], fixedLanguage: "de"));
        Assert.Equal(["en"], DictationLanguagePicker.Candidates("xx", []));
    }

    [Theory]
    [InlineData("en", 0.5f, "ru")]
    [InlineData("en", 0.9f, "en")]
    [InlineData("ru", 0.2f, "ru")]
    [InlineData(null, 0f, "ru")]
    [InlineData("en", 0.5f, "ko")]
    [InlineData("en", 0.9f, "en", "ko")]
    [InlineData("he", 0.2f, "ar")]
    [InlineData("he", 0.9f, "he", "ar")]
    public void Leaving_the_main_language_takes_a_confident_detection(
        string? detected, float p, string expected, string? main = null)
    {
        Assert.Equal(expected, DictationLanguagePicker.Resolve(main ?? (expected == "en" ? "ru" : expected), detected, p));
    }

    [Theory]
    [InlineData("", "Мы пойдём.", "Мы пойдём.")]
    [InlineData("Я думаю, что", "Мы пойдём.", " мы пойдём.")]
    [InlineData("Я думаю, что ", "Мы пойдём.", "мы пойдём.")]
    [InlineData("Готово.", "Мы пойдём.", " Мы пойдём.")]
    [InlineData("Он сказал: «Готово!» ", "Мы пойдём.", "Мы пойдём.")]
    [InlineData("Список:", "Хлеб и молоко.", " Хлеб и молоко.")]
    [InlineData("and then", "I left.", " I left.")]
    [InlineData("and then", "I'm out.", " I'm out.")]
    [InlineData("обновил", "README и конфиг.", " README и конфиг.")]
    [InlineData("закинул в", "GitHub.", " GitHub.")]
    [InlineData("Я думаю, что", "Я прав.", " я прав.")]
    [InlineData("Купи хлеб", ", молоко.", ", молоко.")]
    [InlineData("hello", "...", "...")]
    [InlineData("Νομίζω ότι", "Θα πάμε.", " θα πάμε.")]
    [InlineData("Έτοιμο.", "Θα πάμε.", " Θα πάμε.")]
    [InlineData("Ich denke, dass", "Wir gehen.", " wir gehen.")]
    [InlineData("Կարծում եմ, որ", "Մենք կգնանք։", " մենք կգնանք։")]
    [InlineData("Պատրաստ է։", "Մենք կգնանք։", " Մենք կգնանք։")]
    [InlineData("אני חושב ש", "נלך מחר.", " נלך מחר.")]
    [InlineData("أعتقد أننا", "سنذهب غدا.", " سنذهب غدا.")]
    [InlineData("هل أنت هنا؟", "README جاهز.", " README جاهز.")]
    [InlineData("اشتر الخبز", "، والحليب.", "، والحليب.")]
    [InlineData("제 생각에는", "내일 갈게요.", " 내일 갈게요.")]
    [InlineData("ვფიქრობ რომ", "ხვალ წავალთ.", " ხვალ წავალთ.")]
    public void Dictated_text_fits_the_line_before_the_caret(string before, string text, string expected)
    {
        Assert.Equal(expected, DictationText.FitAfter(before, text));
    }

    [Theory]
    [InlineData("ru", "Как дела вопросительный знак", "Как дела?")]
    [InlineData("ru", "Как дела? Вопросительный знак.", "Как дела?")]
    [InlineData("ru", "Привет. Запятая. Как дела", "Привет, как дела")]
    [InlineData("ru", "Привет, запятая, как дела", "Привет, как дела")]
    [InlineData("ru", "Готово. Точка. дальше", "Готово. Дальше")]
    [InlineData("ru", "Купи хлеб. Точка.", "Купи хлеб.")]
    [InlineData("uk", "Як справи, знак питання.", "Як справи?")]
    [InlineData("en", "Call me, comma, tomorrow", "Call me, tomorrow")]
    [InlineData("en", "Are you there question mark", "Are you there?")]
    public void Spoken_punctuation_becomes_the_mark(string language, string heard, string expected)
    {
        Assert.Equal(expected, SpokenPunctuation.Apply(heard, language));
    }

    [Theory]
    [InlineData("ru", "С моей точки зрения, это точка зрения автора.")]
    [InlineData("ru", "Это конечная точка.")]
    [InlineData("ru", "Точка входа в программу.")]
    [InlineData("en", "The period of time was short.")]
    [InlineData("de", "Wie geht es Fragezeichen")]
    public void A_mark_name_used_as_a_word_stays(string language, string heard)
    {
        Assert.Equal(heard, SpokenPunctuation.Apply(heard, language));
    }
}

