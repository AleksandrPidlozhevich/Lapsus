using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using Lapsus.Core.Text;
using System;
using System.IO;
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

    // On top of the weights Hy-MT3 1.8B commits 1.1 GB beside a GPU and 0.6 GB on a CPU; the rest is an estimate for the 7B's larger context.
    private const long GpuWorkingMemory = 1500L << 20;
    private const long CpuWorkingMemory = 1000L << 20;

    // The first decode on a GPU commits another 235 MB.
    private const long DecodingMemory = 256L << 20;

    private static readonly TimeSpan DefaultUnload = TimeSpan.FromMinutes(15);

    private static readonly int CpuThreads = Environment.ProcessorCount <= 4
        ? Environment.ProcessorCount
        : Math.Min(Environment.ProcessorCount - 2, 8);

    private static int _logsSilenced;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LLamaBatch _batch = new();
    private LLamaWeights? _weights;
    private LLamaContext? _context;
    private string? _loadedPath;
    private bool _loadedGpu;
    private static readonly TimeSpan IdleCheck = TimeSpan.FromSeconds(10);

    private Timer? _idle;
    private long _lastUse;

    public bool IsLoaded => _weights is not null;

    public event Action<bool>? Working;

    public event Action<string>? Translated;

    public event Action? UnloadedIdle;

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
            _gate.Release();
            ScheduleUnload();
        }
    }

    public void Prepare()
    {
        Interlocked.Exchange(ref _lastUse, Environment.TickCount64);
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
                // the next translation retries and reports it
            }
            finally
            {
                _gate.Release();
            }
            ScheduleUnload();
        });
    }

    // A failed GPU load is recorded as the GPU choice so it is not retried.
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
        Interlocked.Exchange(ref _lastUse, Environment.TickCount64);
        var first = UnloadDelay() is { } after && after < IdleCheck ? after : IdleCheck;
        LazyInitializer.EnsureInitialized(ref _idle, () => new Timer(_ => UnloadIfIdle())).Change(first, IdleCheck);
    }

    private TimeSpan? UnloadDelay() => unloadAfter is null ? DefaultUnload : unloadAfter();

    private bool IdleTooLong() =>
        UnloadDelay() is { } delay && Environment.TickCount64 - Interlocked.Read(ref _lastUse) >= delay.TotalMilliseconds;

    private void UnloadIfIdle()
    {
        // weights outlive a context that failed to load
        if (_weights is null || !IdleTooLong() || !_gate.Wait(0))
            return;
        try
        {
            if (!IdleTooLong())
                return;
            Free();
        }
        finally
        {
            _gate.Release();
        }
        UnloadedIdle?.Invoke();
    }

    private async Task<string> RunAsync(string prompt, CancellationToken cancellationToken)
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
        if (Interlocked.Exchange(ref _logsSilenced, 1) == 0)
            NativeLibraryConfig.All.WithLogCallback((_, _) => { });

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
