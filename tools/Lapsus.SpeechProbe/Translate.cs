using System.Diagnostics;
using Lapsus.Core.Text;
using Lapsus.Neural;
using Whisper.net;

// translate <model.gguf> [--whisper model.bin] [--long] [--cpu]: the app's LlamaTranslator on Hy-MT3, optionally with Whisper loaded in
// the same process first, to check the two ggml builds coexist.
static class TranslateProbe
{
    private static readonly (string Text, string Target)[] Phrases =
    [
        ("Привіт, я завтра не зможу прийти на зустріч, давай перенесемо на п'ятницю.", "en"),
        ("Сьогодні вранці сервер знову впав, треба перевірити логи Redis.", "en"),
        ("Я написав тобі в Telegram, але ти ще не відповів.", "en"),
        ("Нам нужно до конца недели закрыть все задачи в Jira.", "en"),
        ("Can you send me the latest build before the release on Monday?", "uk"),
        ("The meeting has been moved to 3 pm, please update your calendar.", "uk"),
        ("Заўтра будзе цёплае надвор'е, пойдзем у парк.", "en"),
        ("אני אגיע מאוחר היום בגלל הפקקים.", "en"),
        ("Վաղը առավոտյան կզանգեմ քեզ։", "en"),
        ("ხვალ დილით დაგირეკავ.", "en"),
        (" word in a sentence ", "uk")
    ];

    public static async Task<int> RunAsync(string modelPath, string[] args)
    {
        var whisperIndex = Array.IndexOf(args, "--whisper");
        WhisperFactory? whisper = null;
        if (whisperIndex >= 0)
        {
            var sw = Stopwatch.StartNew();
            whisper = WhisperFactory.FromPath(args[whisperIndex + 1], new WhisperFactoryOptions { UseGpu = true });
            using var processor = whisper.CreateBuilder().WithLanguage("uk").Build();
            await foreach (var _ in processor.ProcessAsync(new float[16000 * 2])) { }
            Console.WriteLine($"whisper loaded and ran in {sw.ElapsedMilliseconds} ms");
        }

        var target = "en";
        var gpu = !args.Contains("--cpu");
        var style = TranslationStyle.Neutral;
        string[] glossary = [];
        using var translator = new LlamaTranslator(
            () => modelPath, _ => new TranslationOptions(target, "uk", style, glossary), () => gpu);

        // One phrase into several targets.
        if (args.Contains("--targets"))
        {
            foreach (var code in args.Contains("--names") ? new[] { "kk-Arab", "mn-Mong", "bo", "ug", "yue" } : new[] { "ja", "zh", "zh-Hant", "kk", "kk-Arab", "sw", "hi", "vi", "ta" })
            {
                target = code;
                Console.WriteLine($"{code,-42} {await translator.TranslateAsync("Сьогодні ввечері я надішлю звіт команді.")}");
            }
            return 0;
        }

        // Masking, direction, style and glossary.
        if (args.Contains("--extras"))
        {
            async Task Show(string label, string text)
            {
                var sw = Stopwatch.StartNew();
                var output = await translator.TranslateAsync(text);
                Console.WriteLine($"[{label}, {sw.ElapsedMilliseconds} ms] «{text}»");
                Console.WriteLine($"   → «{output}»");
            }

            await Show("links/code", "Глянь `npm run build` і посилання https://github.com/x/y?tab=1, напиши @olena в #dev.");
            await Show("already English", "Please send me the report before Friday.");
            target = "uk";
            style = TranslationStyle.Formal;
            await Show("formal", "Can you send me the report by Friday?");
            style = TranslationStyle.Informal;
            await Show("informal", "Can you send me the report by Friday?");
            style = TranslationStyle.Neutral;
            target = "en";
            glossary = ["Lapsus", "звіт = status report"];
            await Show("glossary", "Lapsus надішле звіт команді.");
            return 0;
        }

        // Long text, translated piece by piece.
        if (args.Contains("--long"))
        {
            const string paragraph = "Сьогодні вранці ми обговорили план релізу. Сервер знову впав, тому треба перевірити логи Redis " +
                                     "і налаштування черги. Після обіду команда оновить документацію та відповість клієнтам у Telegram.";
            const string gap = "\n\n";
            var text = string.Join(gap, Enumerable.Range(1, 25).Select(i => $"{i}. {paragraph}"));
            var clock = Stopwatch.StartNew();
            var output = await translator.TranslateAsync(text) ?? "";
            var paragraphs = output.Split(gap);
            Console.WriteLine($"long: {text.Length} chars in {clock.ElapsedMilliseconds} ms → {output.Length} chars, {paragraphs.Length} paragraphs");
            Console.WriteLine("first: " + paragraphs[0]);
            Console.WriteLine("last:  " + paragraphs[^1]);
            return 0;
        }

        foreach (var (text, language) in Phrases)
        {
            target = language;
            var sw = Stopwatch.StartNew();
            var output = await translator.TranslateAsync(text);
            Console.WriteLine($"[{sw.ElapsedMilliseconds,5} ms] «{text}»\n          → «{output}»");
        }

        whisper?.Dispose();
        return 0;
    }
}
