using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Input.Dictation;

internal sealed record DictationRequest(
    string Language, IReadOnlyList<string> Languages, string? PreviousText = null, bool Live = false);

internal sealed record DictationResult(string Text, string Language);

internal interface IDictationEngine
{
    bool HasModel { get; }

    string? NotReadyReason => null;

    void Prepare(string? language = null);

    bool CanStream { get; }

    IDisposable Hold(string? language = null);

    Task<DictationResult> TranscribeAsync(float[] pcm, DictationRequest request, CancellationToken cancellationToken);
}
