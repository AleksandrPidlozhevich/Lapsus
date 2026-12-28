using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Neural;

internal sealed record LlamaRequest(string Path, bool Gpu, string? Prompt);

public static class LlamaWorker
{
    public const string Arg = "--translation-worker";

    public static void Run()
    {
        NativeLibraryConfig.All.WithLogCallback((_, _) => { });
        var model = new LlamaModel();
        WorkerHost.Run<LlamaRequest, string>(async (request, cancel) =>
        {
            await model.EnsureLoadedAsync(request.Path, request.Gpu, cancel).ConfigureAwait(false);
            return request.Prompt is null ? "" : await model.RunAsync(request.Prompt, cancel).ConfigureAwait(false);
        });
    }
}

internal sealed class LlamaModel
{
    private const int ContextSize = 4096;

    // On top of the weights Hy-MT3 1.8B commits 1.1 GB beside a GPU and 0.6 GB on a CPU; the rest is an estimate for the 7B's larger context.
    private const long GpuWorkingMemory = 1500L << 20;
    private const long CpuWorkingMemory = 1000L << 20;

    // The first decode on a GPU commits another 235 MB.
    private const long DecodingMemory = 256L << 20;

    private static readonly int CpuThreads = Environment.ProcessorCount <= 4
        ? Environment.ProcessorCount
        : Math.Min(Environment.ProcessorCount - 2, 8);

    private readonly LLamaBatch _batch = new();
    private LLamaWeights? _weights;
    private LLamaContext? _context;
    private string? _loadedPath;
    private bool _loadedGpu;

    // A failed GPU load is recorded as the GPU choice so it is not retried.
    public async Task EnsureLoadedAsync(string path, bool gpu, CancellationToken cancellationToken)
    {
        if (_context is not null && _loadedPath == path && _loadedGpu == gpu)
            return;
        try
        {
            await LoadAsync(path, gpu, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (gpu && !cancellationToken.IsCancellationRequested)
        {
            await LoadAsync(path, false, cancellationToken).ConfigureAwait(false);
            _loadedGpu = true;
        }
    }

    public async Task<string> RunAsync(string prompt, CancellationToken cancellationToken)
    {
        NativeMemory.Require(DecodingMemory);
        var context = _context!;
        var template = new LLamaTemplate(_weights!) { AddAssistant = true };
        template.Add("user", prompt);
        // The chat template writes the begin-of-sentence token itself.
        var tokens = context.Tokenize(Encoding.UTF8.GetString(template.Apply()), addBos: false, special: true);

        context.NativeHandle.MemoryClear(true);
        var batchSize = (int)context.BatchSize;
        for (var at = 0; at < tokens.Length; at += batchSize)
        {
            _batch.Clear();
            var end = Math.Min(at + batchSize, tokens.Length);
            for (var i = at; i < end; i++)
                _batch.Add(tokens[i], i, LLamaSeqId.Zero, i == tokens.Length - 1);
            await DecodeAsync(context, cancellationToken).ConfigureAwait(false);
        }

        using var sampler = new DefaultSamplingPipeline
            { Temperature = 0.1f, TopP = 0.6f, TopK = 20, RepeatPenalty = 1.05f, Seed = 42 };
        var decoder = new StreamingTokenDecoder(context);
        var limit = Math.Min(ContextSize / 2, ContextSize - tokens.Length - 1);
        for (var position = tokens.Length; position < tokens.Length + limit; position++)
        {
            var token = sampler.Sample(context.NativeHandle, _batch.TokenCount - 1);
            if (token.IsEndOfGeneration(context.Vocab))
                break;
            sampler.Accept(token);
            decoder.Add(token);
            _batch.Clear();
            _batch.Add(token, position, LLamaSeqId.Zero, true);
            await DecodeAsync(context, cancellationToken).ConfigureAwait(false);
        }
        return decoder.Read();
    }

    private async Task DecodeAsync(LLamaContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = await context.DecodeAsync(_batch, cancellationToken).ConfigureAwait(false);
        if (result != DecodeResult.Ok)
            throw new InvalidOperationException($"llama.cpp decode failed: {result}");
    }

    private async Task LoadAsync(string path, bool gpu, CancellationToken cancellationToken)
    {
        Free();
        NativeMemory.Require(new FileInfo(path).Length + (gpu ? GpuWorkingMemory : CpuWorkingMemory));
        // GpuLayerCount 0 alone still leaves llama.cpp's compute buffers on Vulkan.
        var parameters = gpu
            ? new ModelParams(path) { ContextSize = ContextSize, GpuLayerCount = 99 }
            : new ModelParams(path)
            {
                ContextSize = ContextSize, GpuLayerCount = 0, Devices = ["CPU"], NoKqvOffload = true, OpOffload = false,
                Threads = CpuThreads, BatchThreads = CpuThreads
            };
        _weights = await LLamaWeights.LoadFromFileAsync(parameters, cancellationToken).ConfigureAwait(false);
        _context = _weights.CreateContext(parameters);
        _loadedPath = path;
        _loadedGpu = gpu;
    }

    private void Free()
    {
        _context?.Dispose();
        _context = null;
        _weights?.Dispose();
        _weights = null;
        _loadedPath = null;
    }
}
