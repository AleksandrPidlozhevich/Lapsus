using Lapsus.Core.Models;
using Lapsus.Core.Speech;
using Lapsus.Core.Text;
using Lapsus.Neural;
using Lapsus.Speech;

namespace Lapsus.Tests;

public sealed class WorkerProcessTests
{
    private static readonly string Exe =
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Lapsus.exe" : "Lapsus");

    private static readonly string Missing = Path.Combine(Path.GetTempPath(), "немає-моделі.gguf");

    private static LlamaTranslator Translator(string worker) =>
        new(() => Missing, _ => new TranslationOptions("en"), () => false, workerPath: worker);

    [Fact]
    public async Task An_error_in_the_worker_comes_back_and_the_worker_answers_again()
    {
        using var translator = Translator(Exe);

        for (var i = 0; i < 2; i++)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => translator.TranslateAsync("привіт"));
            Assert.Contains("немає-моделі.gguf", error.Message);
        }
    }

    [Fact]
    public async Task Translation_recovers_after_an_unload()
    {
        using var translator = Translator(Exe);
        await Assert.ThrowsAsync<InvalidOperationException>(() => translator.TranslateAsync("привіт"));

        await translator.UnloadAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => translator.TranslateAsync("привіт"));
        Assert.Contains("немає-моделі.gguf", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_speech_model_that_does_not_load_says_why(bool onnx)
    {
        var speech = new SpeechClient(Exe);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => onnx ? speech.LoadOnnxAsync(Missing) : speech.LoadWhisperAsync(Missing, null, false));

        Assert.Contains("немає-моделі.gguf", error.Message);
        Assert.False(speech.IsLoaded);
        speech.Unload();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => speech.TranscribeAsync(new float[16000], new SpeechRequest("uk")));
    }

    [Fact]
    public async Task A_correction_model_that_does_not_load_says_why_and_leaves_scoring_to_the_dictionary()
    {
        using var llm = new CorrectionClient(Exe);

        // the runtime's own words: it need not name the folder
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => llm.LoadAsync(Missing, [ExecutionAttempt.Cpu]));

        Assert.NotEqual("the AI process stopped", error.Message);
        Assert.False(llm.IsLoaded);
        Assert.Null(await llm.ScoreAsync("\n", ["ok"], false));
    }

    [Fact]
    public async Task Stopping_under_a_request_cancels_it()
    {
        // a program that reads its input and never answers
        var worker = OperatingSystem.IsWindows()
            ? new WorkerClient("no-such-text", "findstr.exe")
            : new WorkerClient("no-such-text", "grep");
        var asked = worker.AskAsync<string, string>("привіт", CancellationToken.None);
        await Task.Delay(200);

        worker.Stop();

        await Assert.ThrowsAsync<OperationCanceledException>(() => asked);
        Assert.False(worker.IsRunning);
    }

    [Theory]
    [InlineData(LlamaWorker.Arg)]
    [InlineData(SpeechWorker.Arg)]
    [InlineData(CorrectionWorker.Arg)]
    public async Task The_worker_ends_when_its_parent_closes_the_pipe(string arg)
    {
        using var worker = WorkerClient.Start(arg, Exe);

        worker.StandardInput.Close();

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await worker.WaitForExitAsync(limit.Token);
    }
}
