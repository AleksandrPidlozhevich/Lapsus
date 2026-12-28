using Lapsus.Core.Correction;
using Lapsus.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Neural;

// Folder is set only to load that model.
internal sealed record CorrectionRequest(
    string? Folder, IReadOnlyList<ExecutionAttempt> Plan, string Context, IReadOnlyList<string> Texts, bool Ends);

// Device is empty while the worker has no model.
internal sealed record CorrectionReply(IReadOnlyList<double>? Scores, string Device);

public static class CorrectionWorker
{
    public const string Arg = "--correction-worker";

    public static void Run()
    {
        var llm = new OnnxGenAiLlm();
        WorkerHost.Run<CorrectionRequest, CorrectionReply>(async (request, cancel) =>
        {
            if (request.Folder is { } folder)
                llm.Load(folder, request.Plan);
            else if (llm.IsLoaded)
                return new CorrectionReply(
                    await llm.ScoreAsync(request.Context, request.Texts, request.Ends, cancel).ConfigureAwait(false),
                    llm.ExecutionProvider);
            return new CorrectionReply(null, llm.ExecutionProvider);
        });
    }
}

public sealed class CorrectionClient(string? workerPath = null) : ILocalLlm
{
    private readonly WorkerClient _worker = new(CorrectionWorker.Arg, workerPath);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile string _device = "";

    public event Action? Wanted;

    public void KeepAwake() => Wanted?.Invoke();

    public bool IsLoaded => _device.Length > 0 && _worker.IsRunning;

    public string ExecutionProvider => _device;

    public async Task LoadAsync(string folder, IReadOnlyList<ExecutionAttempt> plan)
    {
        Unload();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var reply = await _worker.AskAsync<CorrectionRequest, CorrectionReply>(
                new CorrectionRequest(folder, plan, "", [], false), CancellationToken.None).ConfigureAwait(false);
            _device = reply.Device;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Null when the worker is gone: the dictionary answers until the model is loaded again.
    public async Task<IReadOnlyList<double>?> ScoreAsync(
        string context, IReadOnlyList<string> texts, bool ends, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsLoaded)
                return null;
            var reply = await _worker.AskAsync<CorrectionRequest, CorrectionReply>(
                new CorrectionRequest(null, [], context, texts, ends), cancellationToken).ConfigureAwait(false);
            if (reply.Device.Length == 0)
                _device = "";
            return reply.Scores;
        }
        catch when (!_worker.IsRunning && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Unload()
    {
        _device = "";
        _worker.Stop();
    }

    public void Dispose() => Unload();
}
