using Lapsus.Core.Speech;
using Lapsus.Neural;
using System.Runtime.InteropServices;

namespace Lapsus.Speech;

// Onnx: Path is the folder NemoRecognizer reads; else it is a Whisper file.
internal sealed record SpeechModelFiles(string Path, bool Onnx, string? Vad, bool PreferGpu);

internal sealed record TranscribeRequest(SpeechModelFiles Model, byte[] Pcm, SpeechRequest Speech);

internal sealed record TranscribeReply(SpeechResult Result, string DeviceLabel, bool FullWindowIsCheap);

public static class SpeechWorker
{
    public const string Arg = "--speech-worker";

    public static void Run()
    {
        var whisper = new WhisperRecognizer();
        var nemo = new NemoRecognizer();
        WorkerHost.Run<TranscribeRequest, TranscribeReply>(async (request, cancel) =>
        {
            var pcm = MemoryMarshal.Cast<byte, float>(request.Pcm).ToArray();
            if (request.Model.Onnx)
            {
                if (!nemo.IsLoaded)
                {
                    nemo.Load(request.Model.Path);
                    await nemo.WarmUpAsync().ConfigureAwait(false);
                }
                var heard = await nemo.TranscribeAsync(pcm, request.Speech, cancel).ConfigureAwait(false);
                return new TranscribeReply(heard, nemo.DeviceLabel, FullWindowIsCheap: true);
            }

            if (!whisper.IsLoaded)
                whisper.Load(request.Model.Path, request.Model.Vad, request.Model.PreferGpu);
            var result = await whisper.TranscribeAsync(pcm, request.Speech, cancel).ConfigureAwait(false);
            return new TranscribeReply(result, whisper.DeviceLabel, whisper.FullWindowIsCheap);
        });
    }
}

public sealed class SpeechClient(string? workerPath = null)
{
    private readonly WorkerClient _worker = new(SpeechWorker.Arg, workerPath);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile SpeechModelFiles? _model;
    private volatile TranscribeReply? _last;

    public bool IsLoaded => _last is not null;

    public bool FullWindowIsCheap => _last?.FullWindowIsCheap == true;

    public string DeviceLabel => _last?.DeviceLabel ?? "";

    public Task LoadWhisperAsync(string modelPath, string? vadPath, bool preferGpu)
    {
        Unload();
        _model = new SpeechModelFiles(modelPath, Onnx: false, vadPath, preferGpu);
        return TranscribeAsync(WhisperRecognizer.WarmUpAudio, WhisperRecognizer.WarmUpRequest);
    }

    // No audio: the worker warms the model up itself, past the check for speech.
    public Task LoadOnnxAsync(string folder)
    {
        Unload();
        _model = new SpeechModelFiles(folder, Onnx: true, Vad: null, PreferGpu: false);
        return TranscribeAsync(ReadOnlyMemory<float>.Empty, new SpeechRequest("en"));
    }

    // The request names the model, so a worker started after a crash loads it again.
    public Task<SpeechResult> TranscribeAsync(
        ReadOnlyMemory<float> pcm, SpeechRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var model = _model ?? throw new InvalidOperationException("No speech model is loaded.");
                var reply = await _worker.AskAsync<TranscribeRequest, TranscribeReply>(
                    new TranscribeRequest(model, MemoryMarshal.AsBytes(pcm.Span).ToArray(), request), cancellationToken)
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
