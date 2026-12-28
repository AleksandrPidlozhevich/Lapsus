using Lapsus.Core.Text;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Neural;

public sealed class LlamaTranslator(
    Func<string?> modelPath, Func<string?, TranslationOptions> options, Func<bool>? useGpu = null,
    Func<TimeSpan?>? unloadAfter = null, string? workerPath = null) : ITextTranslator, IDisposable
{
    private const int PieceLength = 1000;

    private static readonly TimeSpan DefaultUnload = TimeSpan.FromMinutes(15);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly WorkerClient _worker = new(LlamaWorker.Arg, workerPath);
    private (string Path, bool Gpu)? _loaded;
    private static readonly TimeSpan IdleCheck = TimeSpan.FromSeconds(10);

    private Timer? _idle;
    private long _lastUse;

    public event Action<bool>? Working;

    public event Action<string>? Translated;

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
            var translated = await TranslationFlow.RunAsync(
                text, settings, (prompt, cancel) => AskAsync(path, gpu, prompt, cancel), PieceLength, cancellationToken)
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
        if (_loaded is not { } loaded || loaded.Path != modelPath() || loaded.Gpu != (useGpu?.Invoke() ?? true))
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
                await AskAsync(path, gpu, null, CancellationToken.None).ConfigureAwait(false);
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
        if (!_worker.IsRunning || !IdleTooLong() || !_gate.Wait(0))
            return;
        try
        {
            if (IdleTooLong())
                Free();
        }
        finally
        {
            _gate.Release();
        }
    }

    // A null prompt only loads the model.
    private async Task<string> AskAsync(string path, bool gpu, string? prompt, CancellationToken cancellationToken)
    {
        try
        {
            var reply = await _worker.AskAsync<LlamaRequest, string>(new LlamaRequest(path, gpu, prompt), cancellationToken)
                .ConfigureAwait(false);
            _loaded = (path, gpu);
            return reply;
        }
        catch when (!_worker.IsRunning)
        {
            _loaded = null;
            throw;
        }
    }

    private void Free()
    {
        _loaded = null;
        _worker.Stop();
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
        Free();
    }
}
