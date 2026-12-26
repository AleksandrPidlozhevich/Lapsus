using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Layout;
using Lapsus.Core.Models;
using Lapsus.Core.Spelling;
using Lapsus.Input;
using Lapsus.Input.Dictation;
using Lapsus.Neural;
using Lapsus.Settings;
using Lapsus.Speech;
using Lapsus.Startup;
using Lapsus.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus;

internal sealed class BrainBuilder(
    IInputBackend backend, DictionaryStore dictionaryStore, ModelStore modelStore, WordExceptions exceptions)
{

    private readonly SemaphoreSlim _gate = new(1, 1);

    private OnnxGenAiLlm? _llm = new();

    private (string Path, ComputeDevicePreference Device)? _loadedModel;

    private IReadOnlyList<ExecutionAttempt> _plan = [];

    private string _modelName = "";

    private long _wakeAgainAt;

    private bool _dictionaryStandsIn;

    private long _lastUse;

    private DispatcherTimer? _idle;

    private DispatcherTimer? _compact;

    private bool _releaseWorkingSet;

    private RemoteLlm? _remote;

    private bool _shutDown;

    public SettingsViewModel? Settings { get; set; }

    public Func<bool>? OtherModelLoaded { get; set; }

    public ILocalLlm? ModelInUse()
    {
        if (_remote is { IsLoaded: true } remote)
            return remote;

        _llm?.KeepAwake();
        return _llm is { IsLoaded: true } llm ? llm : null;
    }

    public async Task RebuildAsync()
    {
        if (_shutDown || Settings is null)
            return;

        await _gate.WaitAsync().ConfigureAwait(true);
        try
        {
            await Task.Run(dictionaryStore.CleanOutdatedLists).ConfigureAwait(true);

            var settings = Settings.SettingsSnapshot();
            IPhraseCorrector corrector;

            backend.SetCorrector(new InactiveCorrector(settings.NeuralCorrectionEnabled));
            backend.SkipPasswordFields = settings.SkipsPasswordFields();

            var installed = dictionaryStore.Installed();
            var plain = settings.PlainLayoutSwitch || installed.Count == 0;

            if (!settings.NeuralCorrectionEnabled)
                UnloadNeural();

            if (settings.NeuralCorrectionEnabled)
            {
                corrector = await BuildNeuralAsync(settings, Settings.Models);
            }
            else if (plain)
            {
                corrector = new PlainLayoutSwitcher(exceptions);
            }
            else
            {
                // shortcut: words learned this session count from the next rebuild (start, a settings change); rebuild on the pairs' save if that lag matters.
                var languages = Settings.LayoutLanguages().ToArray();
                var kept = backend.Pairs?.KeptWords();
                corrector = await Task
                    .Run(() => new LayoutCorrector(
                        new SpellChecker(dictionaryStore.ForCorrection(languages, kept)), exceptions: exceptions))
                    .ConfigureAwait(true);
            }

            backend.SetCorrector(corrector);

            backend.AutoMode = settings.AutoMode;
        }
        finally
        {
            _gate.Release();
        }

        CompactWhenNotTyping();
    }

    public void CompactWhenNotTyping(bool releaseWorkingSet = false)
    {
        _releaseWorkingSet |= releaseWorkingSet;
        if (_compact is null)
        {
            _compact = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _compact.Tick += (_, _) =>
            {
                // the GC pause could drop recorded audio
                if (backend is IDictationHost { DictationActive: true }
                    || LayoutBadge.MsSinceInput() < LayoutBadge.ActiveAfterInput.TotalMilliseconds)
                    return;
                _compact.Stop();
                // a loaded model would be pushed out of memory too
                var release = _releaseWorkingSet && _llm is not { IsLoaded: true } && OtherModelLoaded?.Invoke() != true;
                _releaseWorkingSet = false;
                _ = Task.Run(() =>
                {
                    ProcessFootprint.Compact();
                    if (release)
                        ProcessFootprint.ReleaseWorkingSet();
                });
            };
        }

        _compact.Stop();
        _compact.Start();
    }

    private void OnModelWanted()
    {
        Interlocked.Exchange(ref _lastUse, DateTime.UtcNow.Ticks);
        if (_llm is { IsLoaded: false })
            Dispatcher.UIThread.Post(() => _ = WakeAsync());
    }

    private void SleepIfIdle()
    {
        if (_dictionaryStandsIn && _llm is { IsLoaded: true } && IdleTooLong())
            _ = SleepAsync(onlyIfIdle: true);
    }

    private bool IdleTooLong() =>
        Settings?.SettingsSnapshot().NeuralUnloadAfter.Delay(ProcessFootprint.MemoryIsTight()) is { } delay
        && DictationEngine.IsIdle(Interlocked.Read(ref _lastUse), DateTime.UtcNow, delay);

    public async Task SleepAsync(bool onlyIfIdle = false)
    {
        await _gate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_llm is { IsLoaded: true } llm && (!onlyIfIdle || IdleTooLong()))
            {
                await Task.Run(llm.Unload).ConfigureAwait(true);
                if (onlyIfIdle)
                    CompactWhenNotTyping(releaseWorkingSet: true);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task WakeAfterGameAsync() =>
        !_dictionaryStandsIn || Settings?.SettingsSnapshot().NeuralUnloadAfter == SpeechUnloadAfter.Never
            ? WakeAsync()
            : Task.CompletedTask;

    private async Task WakeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_shutDown || _loadedModel is not { } model || _llm is not { IsLoaded: false } llm
                || Environment.TickCount64 < _wakeAgainAt)
                return;

            await Task.Run(() => llm.Load(model.Path, _plan)).ConfigureAwait(true);
            Interlocked.Exchange(ref _lastUse, DateTime.UtcNow.Ticks);
            _ = llm.WarmUpAsync();
            Settings?.Models.ReportReady(_modelName, llm.ExecutionProvider);
        }
        catch (Exception ex)
        {
            _wakeAgainAt = Environment.TickCount64 + 60_000;
            Settings?.Models.ReportLoadFailed(ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    // abandoned, not freed: native threads may still be decoding at exit
    public void AbandonForShutdown()
    {
        _shutDown = true;
        var llm = _llm;
        _llm = null;
        llm?.AbandonForShutdown();
    }

    private void UnloadNeural()
    {
        _remote = null;
        _loadedModel = null;
        if (_llm is { } llm)
            _ = Task.Run(llm.Unload);
    }

    private async Task<IPhraseCorrector> BuildNeuralAsync(AppSettings settings, ModelsViewModel models)
    {
        var llm = _llm!;
        if (settings.NeuralServer.UseServer)
        {
            _loadedModel = null;
            await Task.Run(llm.Unload).ConfigureAwait(true);
            var server = settings.NeuralServer;
            _remote ??= new RemoteLlm(server.Target, error => ReportServer(models, error));
            if (server.Target() is { } target)
                models.ReportReady(target.Model.Length > 0 ? target.Model : target.Root.Authority, target.Root.Authority);
            else
                models.ReportNeedsModel();
            return new NeuralPhraseRewriter(_remote, await BuildAdviserAsync(), exceptions);
        }

        _remote = null;
        if (settings.SelectedModelId is not { } modelId || !modelStore.IsInstalled(modelId))
        {
            _loadedModel = null;
            await Task.Run(llm.Unload).ConfigureAwait(true);
            models.ReportNeedsModel();
            return await WithoutModelAsync(llm);
        }

        var path = modelStore.PathFor(modelId);
        var display = modelStore.Describe(modelId)?.DisplayName ?? modelId;
        var plan = ExecutionPlan.Build(
            settings.ComputeDevice,
            ComputeDeviceProbe.Capabilities(),
            modelStore.InstalledVariant(modelId).Device,
            modelStore.DeclaredProviders(modelId));
        try
        {
            var wanted = (path, settings.ComputeDevice);
            if (!llm.IsLoaded || _loadedModel != wanted)
            {
                models.ReportLoading(display);
                _loadedModel = null;

                await Task.Run(() => llm.Load(path, plan)).ConfigureAwait(true);
                _loadedModel = wanted;
                _plan = plan;
                _modelName = display;
                Interlocked.Exchange(ref _lastUse, DateTime.UtcNow.Ticks);
                if (_idle is null)
                {
                    llm.Wanted += OnModelWanted;
                    _idle = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background,
                        (_, _) => SleepIfIdle());
                }

                _ = llm.WarmUpAsync();
            }

            var adviser = await BuildAdviserAsync();
            _dictionaryStandsIn = adviser is { IsReady: true };
            var corrector = new NeuralPhraseRewriter(llm, adviser, exceptions,
                spellingLanguages: SpellingLanguages.For(modelId));
            models.ReportReady(display, llm.ExecutionProvider);
            return corrector;
        }
        catch (Exception ex)
        {
            _loadedModel = null;
            await Task.Run(llm.Unload).ConfigureAwait(true);
            models.ReportLoadFailed(ex.Message);

            return await WithoutModelAsync(llm);
        }
    }

    private void ReportServer(ModelsViewModel models, ServerException? error)
    {
        CaptureLog.Write(error is null ? "neural server: answering again" : $"neural server: {error.Problem}");
        var server = Settings?.SettingsSnapshot().NeuralServer.Target();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => models.Server.Status = error is null
            ? string.Empty
            : Localization.Localizer.Instance.Format("Server_CorrectionOnDictionary",
                ServerMessages.Describe(error, server, RemoteLlm.Path)));
    }

    // No model and no word list: swap characters by key instead of leaving the hotkey dead.
    private async Task<IPhraseCorrector> WithoutModelAsync(ILocalLlm llm)
    {
        return await BuildAdviserAsync() is { } adviser
            ? new NeuralPhraseRewriter(llm, adviser, exceptions)
            : new PlainLayoutSwitcher(exceptions);
    }

    private async Task<IPhraseCorrector?> BuildAdviserAsync()
    {
        var languages = Settings?.LayoutLanguages().ToArray() ?? [];
        var kept = backend.Pairs?.KeptWords();
        return await Task
            .Run(IPhraseCorrector? () => dictionaryStore.ForCorrection(languages, kept) is { Count: > 0 } sources
                ? new LayoutCorrector(new SpellChecker(sources), exceptions: exceptions)
                : null)
            .ConfigureAwait(true);
    }
}
