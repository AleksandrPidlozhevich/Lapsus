using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using Lapsus.Core.Text;
using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Neural;

public sealed class LlamaTranslator(
    Func<string?> modelPath, Func<string?, TranslationOptions> options, Func<bool>? useGpu = null,
    Func<TimeSpan?>? unloadAfter = null) : ITextTranslator, IDisposable
{
    private const int ContextSize = 4096;

    private const int PieceLength = 1000;

    private static readonly TimeSpan DefaultUnload = TimeSpan.FromMinutes(15);

    private static readonly int CpuThreads = Environment.ProcessorCount <= 4
        ? Environment.ProcessorCount
        : Math.Min(Environment.ProcessorCount - 2, 8);

    private static int _logsSilenced;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LLamaBatch _batch = new();
    private LLamaWeights? _weights;
    // Reused across calls (memory cleared before each) rather than a StatelessExecutor's new context per call.
    private LLamaContext? _context;
    private string? _loadedPath;
    private bool _loadedGpu;
    private Timer? _idle;

    // True while a translation (and the load before it) runs; raised on a worker thread.
    public event Action<bool>? Working;

    // Each finished translation's text; raised on a worker thread.
    public event Action<string>? Translated;

    // Settings are read on the caller's (UI) thread; loading and decoding run on a worker.
    public Task<string?> TranslateAsync(string text, string? app = null, CancellationToken cancellationToken = default)
    {
        if (modelPath() is not { } path)
            return Task.FromResult<string?>(null);
        var settings = options(app);
        var gpu = useGpu?.Invoke() ?? true;
        return Task.Run(() => TranslateOnWorkerAsync(text, settings, path, gpu, cancellationToken), cancellationToken);
    }

    private async Task<string?> TranslateOnWorkerAsync(
        string text, TranslationOptions settings, string path, bool gpu, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Working?.Invoke(true);
        try
        {
            await EnsureLoadedAsync(path, gpu, cancellationToken).ConfigureAwait(false);
            var translated = await TranslationFlow.RunAsync(text, settings, RunAsync, PieceLength, cancellationToken)
                .ConfigureAwait(false);
            Translated?.Invoke(translated);
            return translated;
        }
        finally
        {
            Working?.Invoke(false);
            ScheduleUnload();
            _gate.Release();
        }
    }

    // Unlocked check; a redundant preload is harmless under the gate.
    public void Prepare()
    {
        if (_context is null || _loadedPath != modelPath() || _loadedGpu != (useGpu?.Invoke() ?? true))
            _ = PreloadAsync();
    }

    public Task PreloadAsync()
    {
        if (modelPath() is not { } path)
            return Task.CompletedTask;
        var gpu = useGpu?.Invoke() ?? true;
        return Task.Run(async () =>
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await EnsureLoadedAsync(path, gpu, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The next translation retries and reports the error.
            }
            finally
            {
                _gate.Release();
            }
            ScheduleUnload();
        });
    }

    // A failed GPU load falls back to the CPU and is recorded as the GPU choice, so it is not retried.
    private async Task EnsureLoadedAsync(string path, bool gpu, CancellationToken cancellationToken)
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

    public void ScheduleUnload()
    {
        var after = unloadAfter is null ? DefaultUnload : unloadAfter();
        LazyInitializer.EnsureInitialized(ref _idle, () => new Timer(_ => _ = UnloadAsync()))
            .Change(after ?? Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private async Task<string> RunAsync(string prompt, CancellationToken cancellationToken)
    {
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
        if (Interlocked.Exchange(ref _logsSilenced, 1) == 0)
            NativeLibraryConfig.All.WithLogCallback((_, _) => { });

        Free();
        // CPU: GpuLayerCount 0 alone still left llama.cpp's compute buffers on Vulkan, hence the device list.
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

    public async Task UnloadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Free();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _idle?.Dispose();
        UnloadAsync().GetAwaiter().GetResult();
    }
}
