using Lapsus.Core.Models;
using Lapsus.Core.Speech;
using System.Buffers.Binary;
using System.Net.Http.Headers;

namespace Lapsus.Speech;

// OpenAI-style /v1/audio/transcriptions (Speaches, whisper.cpp, vLLM). Failures come out as ServerException.
public sealed class RemoteSpeechRecognizer(ServerTarget server, HttpClient? http = null) : ISpeechRecognizer
{
    // A busy server may take seconds on a long phrase.
    private static readonly HttpClient SharedHttp =
        ServerHttp.Create(TimeSpan.FromSeconds(30), connectTimeout: TimeSpan.FromSeconds(5));

    // Below about −46 dBFS at its loudest a recording holds no speech; sending it only invites the model to
    // make up a phrase ("Thank you for watching") and costs the server a run.
    internal const float SilencePeak = 0.005f;

    public const string Path = "/audio/transcriptions";

    private readonly HttpClient _http = http ?? SharedHttp;

    public bool IsLoaded => true;

    public async Task<SpeechResult> TranscribeAsync(
        ReadOnlyMemory<float> pcm, SpeechRequest request, CancellationToken cancellationToken = default)
    {
        if (IsSilent(pcm.Span))
            return SpeechResult.Silence(request.Language);

        using var form = new MultipartFormDataContent();
        var audio = new ByteArrayContent(Wav(pcm.Span));
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "file", "speech.wav");
        // whisper.cpp ignores the model; Speaches and vLLM need it and say so if it is missing.
        if (server.Model.Length > 0)
            form.Add(new StringContent(server.Model), "model");
        form.Add(new StringContent(request.Language), "language");
        if (!string.IsNullOrWhiteSpace(request.Prompt))
            form.Add(new StringContent(request.Prompt), "prompt");
        form.Add(new StringContent("json"), "response_format");
        form.Add(new StringContent("0"), "temperature");

        using var message = new HttpRequestMessage(HttpMethod.Post, server.Root + Path) { Content = form };
        var body = await ServerHttp.SendAsync(_http, message, server, cancellationToken).ConfigureAwait(false);
        var text = ServerHttp.Read(body, root => root.GetProperty("text").GetString()?.Trim() ?? "");

        // The server cut no silence for us, so the whole recording stands in for the speech in it.
        return text.Length == 0
            ? SpeechResult.Silence(request.Language)
            : new SpeechResult(text, request.Language, pcm.Length / 16000.0);
    }

    // For "Check connection": a third of a second of a quiet tone through the real endpoint, so a server that lists
    // models but transcribes elsewhere (whisper.cpp without --inference-path) is found while setting up.
    public static async Task<ServerException?> ProbeAsync(ServerTarget server, HttpClient? http = null)
    {
        var tone = new float[5333];
        for (var i = 0; i < tone.Length; i++)
            tone[i] = 0.1f * MathF.Sin(i * 2 * MathF.PI * 440 / 16000);
        try
        {
            await new RemoteSpeechRecognizer(server, http).TranscribeAsync(tone, new SpeechRequest("en"))
                .ConfigureAwait(false);
            return null;
        }
        catch (ServerException e)
        {
            return e;
        }
    }

    internal static bool IsSilent(ReadOnlySpan<float> pcm)
    {
        foreach (var sample in pcm)
            if (Math.Abs(sample) >= SilencePeak)
                return false;
        return true;
    }

    internal static byte[] Wav(ReadOnlySpan<float> pcm)
    {
        var bytes = new byte[44 + pcm.Length * 2];
        var span = bytes.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], 16000);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], 32000);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], pcm.Length * 2);
        for (var i = 0; i < pcm.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + i * 2)..],
                (short)Math.Round(Math.Clamp(pcm[i], -1f, 1f) * short.MaxValue));
        return bytes;
    }

    public void Dispose()
    {
    }
}
