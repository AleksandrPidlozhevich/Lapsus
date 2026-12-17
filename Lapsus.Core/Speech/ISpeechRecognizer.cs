namespace Lapsus.Core.Speech;

public sealed record SpeechRequest(
    string Language,
    string? Prompt = null,
    IReadOnlyList<string>? DetectAmong = null,
    IReadOnlyList<string>? Glossary = null);

public sealed record SpeechResult(
    string Text,
    string Language,
    double SpeechSeconds,
    float LanguageProbability = 1f,
    float MinTokenProbability = 1f,
    float MeanTokenProbability = 1f)
{
    public static SpeechResult Silence(string language) => new("", language, 0);
}

public interface ISpeechRecognizer : IDisposable
{
    bool IsLoaded { get; }

    Task<SpeechResult> TranscribeAsync(
        ReadOnlyMemory<float> pcm, SpeechRequest request, CancellationToken cancellationToken = default);
}
