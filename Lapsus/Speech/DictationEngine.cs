using Lapsus.Core.Correction;
using Lapsus.Core.Models;
using Lapsus.Core.Speech;
using Lapsus.Core.Spelling;
using Lapsus.Input.Dictation;
using Lapsus.Settings;
using Lapsus.Startup;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Speech;

internal sealed class DictationEngine : IDictationEngine, IDisposable
{
    private static readonly TimeSpan IdleCheck = TimeSpan.FromSeconds(10);
    private static readonly int MaxLoaded = Capacity(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    private readonly WhisperClient _recognizer = new();
    private readonly SpeechModelStore _store;
    private readonly Func<AppSettings> _settings;
    private readonly Func<IReadOnlyList<DictionarySource>> _dictionaries;
    private readonly Func<ILocalLlm?> _llm;
    private readonly object _gate = new();
    private readonly Timer _idleTimer;

    private readonly List<Slot> _slots = [];
    private volatile Slot? _current;
    private int _busy;
    private sealed record CachedRestorer(string Key, TermRestorer Restorer);
    private CachedRestorer? _restorer;
    private bool _disposed;

    public DictationEngine(
        SpeechModelStore store, Func<AppSettings> settings, Func<IReadOnlyList<DictionarySource>> dictionaries,
        Func<ILocalLlm?>? llm = null)
    {
        _llm = llm ?? (() => null);
        _store = store;
        _settings = settings;
        _dictionaries = dictionaries;
        _idleTimer = new Timer(_ => UnloadIfIdle(), null, IdleCheck, IdleCheck);
    }

    public bool HasModel => _settings().DictationServer.UseServer
        ? _settings().DictationServer.Target() is not null
        : _store.IsInstalled(Model(_settings()));

    public string? NotReadyReason => _settings().DictationServer.UseServer && !HasModel
        ? Localization.Localizer.Instance["Server_DictationNoServer"]
        : null;

    public bool IsLoaded => _settings().DictationServer.UseServer
                            || (_current is { } slot && (slot.Nemo?.IsLoaded ?? _recognizer.IsLoaded));

    // Whisper's memory belongs to its own process
    public bool HoldsModel
    {
        get
        {
            lock (_gate)
                return _slots.Exists(s => s.Nemo is not null);
        }
    }

    public bool CanStream => !_settings().DictationServer.UseServer
                             && _current is { } slot
                             && (slot.Nemo?.IsLoaded ?? (_recognizer.IsLoaded && _recognizer.FullWindowIsCheap));

    public string DeviceLabel => _current switch
    {
        _ when _settings().DictationServer.UseServer => _settings().DictationServer.Target()?.Root.Authority ?? "",
        null => "",
        { Nemo: { } nemo } => nemo.IsLoaded ? nemo.DeviceLabel : "",
        _ => _recognizer.DeviceLabel,
    };

    public event Action? Loaded;

    public event Action? UnloadedIdle;

    // a class, not a record: slots are compared by identity
    private sealed class Slot(SpeechModel model, bool preferGpu, NemoRecognizer? nemo)
    {
        public SpeechModel Model { get; } = model;
        public bool PreferGpu { get; } = preferGpu;
        public NemoRecognizer? Nemo { get; } = nemo;
        public Task Load { get; set; } = Task.CompletedTask;

        public long LastUse = DateTime.UtcNow.Ticks;
    }

    // 15, not 16: Windows reports a 16 GB machine as 15
    internal static int Capacity(long memoryBytes) => memoryBytes >= 15L << 30 ? 2 : 1;

    internal static bool IsIdle(long lastUseTicks, DateTime now, TimeSpan delay) =>
        now - new DateTime(lastUseTicks, DateTimeKind.Utc) >= delay;

    public void Prepare(string? language = null)
    {
        if (!_settings().DictationServer.UseServer)
            Start(Pick(_settings(), language));
    }

    private static RemoteSpeechRecognizer? Remote(AppSettings settings) =>
        settings.DictationServer.Target() is { } server ? new RemoteSpeechRecognizer(server) : null;

    private SpeechModel Pick(AppSettings settings, string? language)
    {
        var chosen = Model(settings);
        return (settings.DictationLanguage ?? language) is { } lang
            ? SpeechModelCatalog.ForLanguage(chosen, DictationLanguagePicker.Normalize(lang), _store.IsInstalled)
            : chosen;
    }

    private Slot? Start(SpeechModel model)
    {
        if (!_store.IsInstalled(model))
            return null;

        var preferGpu = _settings().DictationDevice != ComputeDevicePreference.Cpu;
        lock (_gate)
        {
            if (_disposed)
                return null;
            var found = _slots.FirstOrDefault(s => s.Model.Id == model.Id && s.PreferGpu == preferGpu
                                                   && s.Load is { IsFaulted: false, IsCanceled: false });
            if (found is not null)
            {
                Interlocked.Exchange(ref found.LastUse, DateTime.UtcNow.Ticks);
                _slots.Remove(found);
                _slots.Add(found);
                return _current = found;
            }

            var whisper = model.Engine == SpeechEngine.Whisper;
            // _busy > 1 means a Transcribe is running; don't swap the shared Whisper instance under it
            var protectInFlight = Volatile.Read(ref _busy) > 1;
            if (protectInFlight && whisper
                && _slots.LastOrDefault(s => s.Nemo is null && s.Load is { IsFaulted: false, IsCanceled: false })
                    is { } whispering)
            {
                Interlocked.Exchange(ref whispering.LastUse, DateTime.UtcNow.Ticks);
                return _current = whispering;
            }

            var evicted = new List<Slot>();
            if (!protectInFlight)
            {
                evicted = _slots.Where(s => s.Model.Id == model.Id || (whisper && s.Nemo is null)).ToList();
                _slots.RemoveAll(evicted.Contains);
                while (_slots.Count >= MaxLoaded)
                {
                    evicted.Add(_slots[0]);
                    _slots.RemoveAt(0);
                }
            }

            var slot = new Slot(model, preferGpu, whisper ? null : new NemoRecognizer());
            var path = _store.PathFor(model);
            var folder = _store.FolderFor(model);
            var vad = _store.VadPath;
            slot.Load = Task.Run(async () =>
            {
                await Release(evicted).ConfigureAwait(false);
                if (slot.Nemo is { } nemo)
                {
                    // always CPU, DirectML was twice as slow
                    nemo.Load(folder);
                    await nemo.WarmUpAsync().ConfigureAwait(false);
                }
                else
                {
                    await _recognizer.LoadAsync(path, vad, preferGpu).ConfigureAwait(false);
                }
                Loaded?.Invoke();
            });
            _slots.Add(slot);
            return _current = slot;
        }
    }

    // waits for each load to settle so an unload never races it
    private async Task Release(IEnumerable<Slot> slots)
    {
        foreach (var slot in slots)
        {
            await slot.Load.ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
            if (slot.Nemo is { } nemo)
            {
                nemo.Unload();
                nemo.Dispose();
            }
            else
            {
                bool replaced;
                lock (_gate)
                    replaced = _slots.Any(s => s.Nemo is null);
                if (!replaced)
                    _recognizer.Unload();
            }
        }
    }

    public void Preload() => Prepare();

    public IDisposable Hold(string? language = null)
    {
        Interlocked.Increment(ref _busy);
        Prepare(language);
        return new ModelHold(this);
    }

    private void ReleaseHold()
    {
        if (_current is { } slot)
            Interlocked.Exchange(ref slot.LastUse, DateTime.UtcNow.Ticks);
        Interlocked.Decrement(ref _busy);
        if (_settings().SpeechUnloadAfter == SpeechUnloadAfter.Immediately)
            _ = Task.Run(UnloadIfIdle);
    }

    private sealed class ModelHold(DictationEngine engine) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                engine.ReleaseHold();
        }
    }

    public async Task<DictationResult> TranscribeAsync(float[] pcm, DictationRequest request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _busy);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long waited = 0, decoded = 0, restored = 0;
        SpeechResult? first = null;
        SpeechModel? model = null;
        Slot? slot = null;
        var loading = false;
        try
        {
            var settings = _settings();
            var glossary = settings.DictationGlossary.Where(g => g.Trim().Length > 0).ToArray();
            SpeechResult result;
            if (settings.DictationServer.UseServer)
            {
                var remote = Remote(settings)
                             ?? throw new InvalidOperationException(Localization.Localizer.Instance["Server_DictationNoServer"]);
                var spoken = DictationLanguagePicker.Normalize(settings.DictationLanguage ?? request.Language);
                // glossary only, never what the user typed
                var prompt = SpeechPromptBuilder.Build(spoken, glossary.Select(g => g.Split('|')[0]), null);
                try
                {
                    result = await remote.TranscribeAsync(pcm, new SpeechRequest(spoken, prompt), cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (ServerException e)
                {
                    CaptureLog.Write($"dictation: server {e.Problem}");
                    throw new InvalidOperationException(
                        ViewModels.ServerMessages.Describe(e, settings.DictationServer.Target(), RemoteSpeechRecognizer.Path), e);
                }
            }
            else
            {
                model = Pick(settings, request.Language);
                slot = Start(model) ?? throw new InvalidOperationException("No speech model is installed.");
                loading = !slot.Load.IsCompleted;

                await slot.Load.WaitAsync(cancellationToken).ConfigureAwait(false);
                waited = clock.ElapsedMilliseconds;

                var language = model.Languages is { Count: 1 } only ? only.First()
                    : DictationLanguagePicker.Normalize(settings.DictationLanguage ?? request.Language);

                var nemo = slot.Nemo;
                result = await (nemo is not null
                    ? nemo.TranscribeAsync(pcm, new SpeechRequest(language, Glossary: [.. glossary.Select(g => g.Split('|')[0])]), cancellationToken)
                    : _recognizer.TranscribeAsync(
                        pcm,
                        new SpeechRequest(language, SpeechPromptBuilder.Build(language, glossary.Select(g => g.Split('|')[0]),
                            request.PreviousText), [language]),
                        cancellationToken)).ConfigureAwait(false);
            }
            first = result;
            decoded = clock.ElapsedMilliseconds;

            var text = HallucinationFilter.Clean(result.Text);
            if (text.Length > 0 && settings.DictationRemoveFillers)
                text = FillerWords.Remove(text);
            if (text.Length > 0 && settings.DictationSpokenPunctuation)
                text = SpokenPunctuation.Apply(text, result.Language);
            if (text.Length > 0 && settings.KeepEnglishTermsLatin)
            {
                var restorer = Restorer(glossary);
                text = await Task.Run(() => restorer.Restore(text, result.Language), cancellationToken)
                    .ConfigureAwait(false);
                if (!request.Live && _llm() is { } llm && restorer.Guesses(text, result.Language) is { Count: > 0 } guesses)
                    text = await new DictationTermRanker(llm).RankAsync(text, guesses, cancellationToken).ConfigureAwait(false);
            }
            restored = clock.ElapsedMilliseconds;
            return new DictationResult(text, result.Language);
        }
        finally
        {
            // timings only, never the text
            var load = loading ? $"load {waited} ms (model was unloaded)" : $"model wait {waited} ms";
            if (!request.Live)
                CaptureLog.Write($"dictation: {model?.Id ?? "server"}, {DeviceLabel}, audio {pcm.Length / 16000.0:0.0} s, speech " +
                                 $"{first?.SpeechSeconds ?? 0:0.0} s, {first?.Language ?? "-"}; {load}, decode " +
                                 $"{Math.Max(decoded - waited, 0)} ms, terms " +
                                 $"{Math.Max(restored - decoded, 0)} ms, total {clock.ElapsedMilliseconds} ms");
            if (slot is not null)
                Interlocked.Exchange(ref slot.LastUse, DateTime.UtcNow.Ticks);
            Interlocked.Decrement(ref _busy);
            if (_settings().SpeechUnloadAfter == SpeechUnloadAfter.Immediately)
                _ = Task.Run(UnloadIfIdle);
        }
    }

    public void Unload()
    {
        var deadline = Environment.TickCount64 + 20_000;
        while (Volatile.Read(ref _busy) > 0 && Environment.TickCount64 < deadline)
            Thread.Sleep(20);

        List<Slot> slots;
        lock (_gate)
        {
            slots = [.. _slots];
            _slots.Clear();
            _current = null;
        }
        Release(slots).GetAwaiter().GetResult();
    }

    private void UnloadIfIdle()
    {
        if (_disposed || Volatile.Read(ref _busy) > 0
                      || _settings().SpeechUnloadAfter.Delay(ProcessFootprint.MemoryIsTight()) is not { } delay)
            return;

        var now = DateTime.UtcNow;
        List<Slot> idle;
        lock (_gate)
        {
            if (Volatile.Read(ref _busy) > 0)
                return;
            idle = _slots.Where(s => s.Load.IsCompleted && IsIdle(Interlocked.Read(ref s.LastUse), now, delay)).ToList();
            if (idle.Count == 0)
                return;
            _slots.RemoveAll(idle.Contains);
            if (_current is { } current && idle.Contains(current))
                _current = _slots.LastOrDefault();
        }
        Release(idle).GetAwaiter().GetResult();
        UnloadedIdle?.Invoke();
    }

    private TermRestorer Restorer(string[] glossary)
    {
        var sources = _dictionaries();
        var key = string.Join('\n', glossary) + "\0" + string.Join('|', sources.Select(s =>
            $"{s.Path}@{File.GetLastWriteTimeUtc(s.Path).Ticks}@{(s.WordFormsPath is { } forms ? File.GetLastWriteTimeUtc(forms).Ticks : 0)}"));
        if (_restorer is { } cached && cached.Key == key)
            return cached.Restorer;

        var restorer = new TermRestorer(new SpellChecker(sources), glossary);
        _restorer = new CachedRestorer(key, restorer);
        return restorer;
    }

    private static SpeechModel Model(AppSettings settings) =>
        SpeechModelCatalog.Find(settings.SpeechModelId) ?? SpeechModelCatalog.Default;

    public void AbandonForShutdown()
    {
        _disposed = true;
        _idleTimer.Dispose();
        _recognizer.Unload();
        // Nemo decodes may still be running; leaking on exit beats disposing under them
        lock (_gate)
        {
            _slots.Clear();
            _current = null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _idleTimer.Dispose();
        _recognizer.Unload();
        List<Slot> slots;
        lock (_gate)
        {
            slots = [.. _slots];
            _slots.Clear();
            _current = null;
        }
        foreach (var slot in slots)
            slot.Nemo?.Dispose();
    }
}
