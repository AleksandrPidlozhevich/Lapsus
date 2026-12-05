using Lapsus.Core.Models;
using Lapsus.Core.Speech;
using Lapsus.Speech;
using System.Net;
using System.Text;

namespace Lapsus.Tests;

// Blocking on purpose: an awaited test resumes on a pool thread, and the Avalonia tests after it then run off
// the thread Dispatcher.UIThread belongs to.
public sealed class RemoteSpeechRecognizerTests
{
    private sealed class FakeServer(HttpStatusCode status, string body, bool cannotConnect = false) : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string Form = "";
        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Request = request;
            Form = Encoding.Latin1.GetString(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
            // HttpClient's connect timeout, as its caller sees it: a cancel well before the request's own timeout.
            // The real timeout is tried over sockets in Lapsus.Core.Tests; a real wait here upset the Avalonia tests.
            if (cannotConnect)
                throw new TaskCanceledException();
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static readonly ServerTarget Server = new(new Uri("http://ai-box:8000/v1"), "whisper-large-v3", "secret");

    private static float[] Speech(int samples = 1600) =>
        Enumerable.Range(0, samples).Select(i => 0.1f * MathF.Sin(i * 0.2f)).ToArray();

    private static SpeechResult Transcribe(FakeServer server, float[] pcm, SpeechRequest request) =>
        new RemoteSpeechRecognizer(Server, new HttpClient(server)).TranscribeAsync(pcm, request).GetAwaiter().GetResult();

    [Fact]
    public void Sends_the_recording_and_reads_the_text_back()
    {
        var server = new FakeServer(HttpStatusCode.OK, """{"text":" Привіт, світ "}""");

        var result = Transcribe(server, Speech(16000), new SpeechRequest("uk", "Kubernetes"));

        Assert.Equal("Привіт, світ", result.Text);
        Assert.Equal("uk", result.Language);
        Assert.Equal(1.0, result.SpeechSeconds);
        Assert.Equal("http://ai-box:8000/v1/audio/transcriptions", server.Request!.RequestUri!.ToString());
        Assert.Equal("Bearer secret", server.Request.Headers.Authorization!.ToString());
        Assert.Contains("name=model", server.Form);
        Assert.Contains("whisper-large-v3", server.Form);
        Assert.Contains("name=language", server.Form);
        Assert.Contains("Kubernetes", server.Form);
        Assert.Contains("RIFF", server.Form);
    }

    [Fact]
    public void Silence_never_reaches_the_server()
    {
        var server = new FakeServer(HttpStatusCode.OK, """{"text":"Thank you for watching."}""");

        var result = Transcribe(server, new float[16000], new SpeechRequest("en"));

        Assert.Equal(0, server.Calls);
        Assert.Equal("", result.Text);
        Assert.Equal(0, result.SpeechSeconds);
    }

    [Fact]
    public void An_empty_answer_is_silence()
    {
        var result = Transcribe(new FakeServer(HttpStatusCode.OK, """{"text":""}"""), Speech(), new SpeechRequest("en"));

        Assert.Equal(0, result.SpeechSeconds);
        Assert.Equal("", result.Text);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", false, ServerProblem.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound, "{\"detail\":\"Not Found\"}", false, ServerProblem.NotFound)]
    [InlineData(HttpStatusCode.OK, "not json", false, ServerProblem.BadAnswer)]
    [InlineData(HttpStatusCode.OK, "{}", false, ServerProblem.BadAnswer)]
    [InlineData(HttpStatusCode.OK, "{}", true, ServerProblem.Unreachable)]
    public void A_failure_says_what_went_wrong(HttpStatusCode status, string body, bool cannotConnect, ServerProblem problem)
    {
        var error = Assert.Throws<ServerException>(() =>
            Transcribe(new FakeServer(status, body, cannotConnect), Speech(), new SpeechRequest("en")));

        Assert.Equal(problem, error.Problem);
    }

    [Fact]
    public void The_users_own_cancel_stays_a_cancel()
    {
        var recognizer = new RemoteSpeechRecognizer(Server, new HttpClient(new FakeServer(HttpStatusCode.OK, "{}")));

        Assert.ThrowsAny<OperationCanceledException>(() => recognizer
            .TranscribeAsync(Speech(), new SpeechRequest("en"), new CancellationToken(true)).GetAwaiter().GetResult());
    }

    [Fact]
    public void The_probe_names_a_server_without_the_endpoint()
    {
        var error = RemoteSpeechRecognizer.ProbeAsync(Server,
            new HttpClient(new FakeServer(HttpStatusCode.NotFound, "File Not Found"))).GetAwaiter().GetResult();

        Assert.Equal(ServerProblem.NotFound, error!.Problem);
    }

    [Fact]
    public void Wav_header_says_16_kHz_mono_16_bit()
    {
        var wav = RemoteSpeechRecognizer.Wav([0f, 1f, -1f, 2f]);

        Assert.Equal(44 + 8, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
        Assert.Equal(1, BitConverter.ToInt16(wav, 22));
        Assert.Equal(16, BitConverter.ToInt16(wav, 34));
        Assert.Equal(short.MaxValue, BitConverter.ToInt16(wav, 46));
        Assert.Equal(-short.MaxValue, BitConverter.ToInt16(wav, 48));
        Assert.Equal(short.MaxValue, BitConverter.ToInt16(wav, 50));
    }
}
