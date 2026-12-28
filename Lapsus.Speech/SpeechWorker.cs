using Lapsus.Core.Speech;
using Lapsus.Neural;
using System.Runtime.InteropServices;

namespace Lapsus.Speech;

internal sealed record WhisperModel(string Path, string? Vad, bool PreferGpu);

internal sealed record WhisperRequest(WhisperModel Model, byte[] Pcm, SpeechRequest Speech);

internal sealed record WhisperReply(SpeechResult Result, string DeviceLabel, bool FullWindowIsCheap);

public static class WhisperWorker
{
    public const string Arg = "--speech-worker";

    public static void Run()
    {
        var recognizer = new WhisperRecognizer();
        WorkerHost.Run<WhisperRequest, WhisperReply>(async (request, cancel) =>
        {
            if (!recognizer.IsLoaded)
                recognizer.Load(request.Model.Path, request.Model.Vad, request.Model.PreferGpu);
            var pcm = MemoryMarshal.Cast<byte, float>(request.Pcm).ToArray();
            var result = await recognizer.TranscribeAsync(pcm, request.Speech, cancel).ConfigureAwait(false);
            return new WhisperReply(result, recognizer.DeviceLabel, recognizer.FullWindowIsCheap);
        });
    }
}

public sealed class WhisperClient(string? workerPath = null)
{
    private readonly WorkerClient _worker = new(WhisperWorker.Arg, workerPath);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile WhisperModel? _model;
    private volatile WhisperReply? _last;

    public bool IsLoaded => _last is not null;

    public bool FullWindowIsCheap => _last?.FullWindowIsCheap == true;

    public string DeviceLabel => _last?.DeviceLabel ?? "";

    public Task LoadAsync(string modelPath, string? vadPath, bool preferGpu)
    {
        Unload();
        _model = new WhisperModel(modelPath, vadPath, preferGpu);
        return TranscribeAsync(WhisperRecognizer.WarmUpAudio, WhisperRecognizer.WarmUpRequest);
    }

    // The request names the model, so a worker started after a crash loads it again.
    public Task<SpeechResult> TranscribeAsync(
        ReadOnlyMemory<float> pcm, SpeechRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var model = _model ?? throw new InvalidOperationException("No Whisper model is loaded.");
                var reply = await _worker.AskAsync<WhisperRequest, WhisperReply>(
                    new WhisperRequest(model, MemoryMarshal.AsBytes(pcm.Span).ToArray(), request), cancellationToken)
                    .ConfigureAwait(false);
                _last = reply;
                return reply.Result;
            }
            catch when (!_worker.IsRunning)
            {
                _last = null;
                throw;
            }
            finally
            {
                _gate.Release();
            }
        }, cancellationToken);

    public void Unload()
    {
        _model = null;
        _last = null;
        _worker.Stop();
    }
}
