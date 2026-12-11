using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Models;
using Lapsus.Core.Spelling;
using Lapsus.Core.Text;
using Lapsus.Audio;
using Lapsus.Input;
using Lapsus.Input.Dictation;
using Lapsus.Licensing;
using Lapsus.Licensing.AppStore;
using Lapsus.Localization;
using Lapsus.Neural;
using Lapsus.Settings;
using Lapsus.Speech;
using Lapsus.Startup;
using Lapsus.Translation;
using Lapsus.Updates;
using Lapsus.ViewModels;
using Lapsus.Views;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Lapsus;

public partial class App : Application
{
    private IInputBackend? _backend;
    private SettingsViewModel? _settingsViewModel;
    private DictionaryStore? _dictionaryStore;
    private ModelStore? _modelStore;
    private BrainBuilder? _brain;
    private Window? _window;
    private TrayIcon? _trayIcon;
    private SingleInstance? _singleInstance;
    private WordExceptions? _exceptions;
    private AppExclusions? _excludedApps;
    private LayoutBadge? _layoutBadge;
#if !MAS
    private DictationEngine? _dictationEngine;
    private DictationSession? _dictation;
    private DictationIndicator? _dictationIndicator;
    private readonly DictationHistory _translations = new(() => DateTime.UtcNow);
#endif

    private StoreViewModel? _storeViewModel;
    private LicenseReminder? _licenseReminder;

    private Window? _onboardingWindow;
    private bool _exiting;
    private bool _creatingWindow;
    private readonly AppUpdater _updater = new();
    private NativeMenuItem? _updateItem;
    private TrayMenu? _tray;
    private UpdateNotice? _updateNotice;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    internal void AttachSingleInstance(SingleInstance instance)
    {
        _singleInstance = instance;
    }

    public override void OnFrameworkInitializationCompleted()
    {

        if (Design.IsDesignMode)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        if (OperatingSystem.IsMacOS() && !MacSandbox.IsSandboxed)
            _ = Task.Run(MacOsStartupRegistration.RefreshIfEnabled);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _dictionaryStore = new DictionaryStore();
            _modelStore = new ModelStore();
            var installed = _dictionaryStore.Installed();

            var store = new SettingsStore();
            var firstRun = !store.Exists;
            var settings = store.Load();

            _exceptions = new WordExceptions(settings.ExcludedWords);
            _exceptions.SetGlossary(settings.DictationGlossary);
            _exceptions.Changed += (_, _) =>
            {
                settings.ExcludedWords = [.. _exceptions.Snapshot()];
                store.Save(settings);
            };

            _excludedApps = new AppExclusions(settings.ExcludedApps);
            _excludedApps.Changed += (_, _) =>
            {
                settings.ExcludedApps = [.. _excludedApps.Snapshot()];
                store.Save(settings);
            };

            foreach (var name in settings.AutoFixOffApps)
                _excludedApps.AutoFixOff.Add(name);
            _excludedApps.AutoFixOff.Changed += (_, _) =>
            {
                settings.AutoFixOffApps = [.. _excludedApps.AutoFixOff.Snapshot()];
                store.Save(settings);
            };

            _backend = InputBackendFactory.CreateForCurrentPlatform(
                new LayoutCorrector(new SpellChecker(), exceptions: _exceptions), _excludedApps);
            _brain = new BrainBuilder(_backend, _dictionaryStore, _modelStore, _exceptions);
            var rejections = new AutoFixRejections(settings, store, _exceptions);
            _backend.AutoFixRejected += (_, word) => rejections.Note(word);
            // A crash loses at most these minutes of learned pairs.
            var savePairs = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            savePairs.Tick += (_, _) => WordPairsFile.Save(_backend?.Pairs);
            savePairs.Start();
            var supported = InputBackendFactory.IsSupported(_backend);

            ThemeApplier.Apply(this, settings.ThemePreference);
            UiScale.Set(settings.UiScale);
            Localizer.Instance.SetLanguage(settings.InterfaceLanguage);
            _layoutBadge = new LayoutBadge(_excludedApps);

            var licenses = new LicenseStore();
            var licenseStatus = new LicenseStatus(
                licenses, new ActivationStore(), new ActivationClient(), settings, store);
            var licenseViewModel = new LicenseViewModel(
                licenses, licenseStatus, ShowLicensePage, () => _licenseReminder?.Close());
            _licenseReminder = new LicenseReminder(licenseStatus, licenseViewModel);

            _storeViewModel = new StoreViewModel(StorePurchasesFactory.CreateForCurrentBuild());
            _ = _storeViewModel.RefreshAsync();

            _settingsViewModel = new SettingsViewModel(
                _backend, store, settings, supported, _dictionaryStore, _modelStore,
                _brain.RebuildAsync, _exceptions, _excludedApps, _layoutBadge, _updater, licenseViewModel,
                _storeViewModel);
            _brain.Settings = _settingsViewModel;

#if !MAS
            SetupDictation(settings, store);
            SetupTranslation(settings, store);
#endif

            SetupTrayIcon(desktop);
            ActualThemeVariantChanged += (_, _) => ApplyThemedIcon();
            _singleInstance?.StartWatching(ShowWindow);

            // Store build: Launch Services is the single-instance check, so a reopen is the only signal.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
                activatable.Activated += (_, e) =>
                {
                    if (e.Kind == ActivationKind.Reopen)
                        ShowWindow();
                };

            _updateNotice = new UpdateNotice(settings, store);
            _updater.UpdateReadyToInstall += (_, _) => Dispatcher.UIThread.Post(ShowUpdateAvailable);
            _ = CheckForUpdateLaterAsync();

            _ = _licenseReminder.CheckAsync();

            var nothingToCorrectWith =
                installed.Count == 0 && !settings.NeuralCorrectionEnabled && !settings.PlainLayoutSwitch;
            _ = _brain.RebuildAsync();

            // An install that already has settings was here before the introduction existed: it is not
            // shown one unasked.
            if (firstRun || _settingsViewModel.OnboardingPending)
                Dispatcher.UIThread.Post(ShowOnboarding, DispatcherPriority.Loaded);
            else if (nothingToCorrectWith || Environment.GetCommandLineArgs().Contains(SingleInstance.RestartArg))
                Dispatcher.UIThread.Post(ShowWindow, DispatcherPriority.Loaded);
            else
                Dispatcher.UIThread.Post(
                    () => AnnounceMissingDictionaries(settings, store), DispatcherPriority.Background);
        }

        base.OnFrameworkInitializationCompleted();
    }

    // A layout whose language has no word list is named once; after that the Library tab keeps offering it.
    // Nothing is downloaded until the user clicks there.
    private void AnnounceMissingDictionaries(AppSettings settings, SettingsStore store)
    {
        if (_settingsViewModel is null || _trayIcon is null)
            return;

        var fresh = _settingsViewModel.Dictionaries.Suggested
            .Where(d => Array.IndexOf(settings.SuggestedDictionaries, d.Code) < 0)
            .ToList();
        if (fresh.Count == 0)
            return;

        settings.SuggestedDictionaries = [.. settings.SuggestedDictionaries, .. fresh.Select(d => d.Code)];
        store.Save(settings);

        var loc = Localizer.Instance;
        if (OperatingSystem.IsWindows())
            WindowsTrayBalloon.TryShow(_trayIcon, loc["Notify_DictMissingTitle"],
                loc.Format("Notify_DictMissingBody", string.Join(", ", fresh.Select(d => d.DisplayName))));
    }

#if !MAS
    // The speech model loads on the first dictation (or, with "never unload", half a minute after start); the microphone opens only while recording.
    private void SetupDictation(AppSettings settings, SettingsStore store)
    {
        if (_backend is not IDictationHost host || _settingsViewModel is null || _dictionaryStore is null)
            return;

        var audio = AudioCaptureFactory.CreateForCurrentPlatform(() => _settingsViewModel.SettingsSnapshot().MicrophoneName);
        var supported = audio is not NullAudioCapture;
        var speech = new SpeechModelStore();
        var dictionaries = _dictionaryStore;
        _dictationEngine = new DictationEngine(speech, _settingsViewModel.SettingsSnapshot, dictionaries.Installed,
            () => _brain?.LoadedModel);
        string HotkeyName() => HotkeyNames.Format(settings.DictationHotkey);
        _dictationIndicator = new DictationIndicator(_layoutBadge,
            () => Localizer.Instance.Format("Voice_ListeningHint", HotkeyName()),
            () => settings.DictationSounds);
        _dictation = new DictationSession(host, audio, _dictationEngine, _dictationIndicator,
            () => _settingsViewModel.SettingsSnapshot().DictationEnabled && _settingsViewModel.Voice?.Removing != true,
            translator: () => _backend?.Translator);
        _dictationIndicator.ButtonClicked = _dictation.Toggle;
        if (settings is { DictationButtonX: { } x, DictationButtonY: { } y })
            _dictationIndicator.ButtonSpot = new PixelPoint(x, y);
        _dictationIndicator.ButtonMoved = spot =>
        {
            (settings.DictationButtonX, settings.DictationButtonY) = (spot.X, spot.Y);
            store.Save(settings);
        };

        var history = _dictation.History;
        var stats = _settingsViewModel.Stats;
        history.Changed += () => stats.NoteDictation(history.Recent()[0]);

        void UpdateButton() => _dictationIndicator?.SetButton(
            supported && OperatingSystem.IsWindows() && settings.DictationEnabled && settings.DictationShowButton
            && !_settingsViewModel.NeuralLocked,
            settings.DictationHotkey == 0 ? "" : HotkeyName(),
            Localizer.Instance.Format("Voice_ButtonTip", settings.DictationHotkey == 0 ? "—" : HotkeyName()));

        void Apply(bool enabled)
        {
            _settingsViewModel.ApplyDictationHotkey();
            UpdateButton();
            if (!enabled)
            {
                _dictation?.Cancel();
                _ = Task.Run(() => _dictationEngine?.Unload());
            }
            else if (settings.SpeechUnloadAfter == SpeechUnloadAfter.Never)
            {
                PreloadSpeechLater();
            }
        }

        _settingsViewModel.Voice = new VoiceViewModel(settings, store, speech, supported, Apply,
            // Immediately would unload again on the next idle tick — warm-up would be wasted.
            modelReady: () =>
            {
                if (settings.SpeechUnloadAfter != SpeechUnloadAfter.Immediately)
                    _dictationEngine?.Prepare();
            },
            // Cancel touches the UI; the unload waits for a running recognition or load, so it goes off the UI thread.
            releaseModel: () =>
            {
                _dictation?.Cancel();
                return _dictationEngine is { } engine ? Task.Run(engine.Unload) : Task.CompletedTask;
            },
            locked: () => _settingsViewModel.NeuralLocked,
            deviceLabel: () => _dictationEngine?.DeviceLabel ?? "",
            layouts: host.InstalledLanguages,
            recommend: languages => SpeechModelCatalog.Recommended(
                ComputeDeviceProbe.Capabilities().Providers.Count > 0, languages));
        _dictationEngine.Loaded += () => Dispatcher.UIThread.Post(() => _settingsViewModel.Voice?.RefreshLabels());
        _settingsViewModel.Voice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VoiceViewModel.Hint))
                UpdateButton();
        };
        host.GlossaryTermSelected += term => _settingsViewModel.Voice?.AddGlossaryTerm(term);
        _settingsViewModel.Voice.GlossaryChanged += terms => _exceptions?.SetGlossary(terms);
        Apply(supported && settings.DictationEnabled);
    }

    private void PreloadSpeechLater()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_exiting)
                _dictationEngine?.Preload();
        };
        timer.Start();
    }
#endif

#if !MAS
    // The backend gets the translator once a model is on disk. Not freed at exit: native threads may still be decoding.
    private void SetupTranslation(AppSettings settings, SettingsStore store)
    {
        if (_backend is null || _settingsViewModel is null)
            return;

        TranslationViewModel? card = null;
        var host = _backend as IDictationHost;

        // Called on the UI thread: it reads the keyboard layouts.
        TranslationOptions OptionsFor(string? app)
        {
            var target = app is not null && settings.TranslationAppTargets.TryGetValue(app, out var own)
                ? own
                : settings.TranslationTarget;
            var back = settings.TranslationBack
                       ?? host?.InstalledLanguages().FirstOrDefault(l => !string.Equals(l, target, StringComparison.OrdinalIgnoreCase));
            var sources = new Lazy<IReadOnlyList<DictionarySource>>(() => _dictionaryStore?.Installed() ?? []);
            return new TranslationOptions(target, back, settings.TranslationStyle, settings.TranslationGlossary,
                back is null ? null : (text, language) => KnownShare(sources.Value, text, language));
        }

        (string Codes, SpellChecker Checker)? lists = null;
        var listsLock = new object();
        double? KnownShare(IReadOnlyList<DictionarySource> sources, string text, string language)
        {
            if (!sources.Any(d => d.Code == language))
                return null;
            var codes = string.Join(",", sources.Select(d => d.Code));
            SpellChecker checker;
            lock (listsLock)
            {
                if (lists is not { } cached || cached.Codes != codes)
                    lists = cached = (codes, new SpellChecker(sources, ngrams: false, clitics: false, lexicon: false));
                checker = cached.Checker;
            }
            return TranslationFlow.KnownShare(text, word => checker.IsKnownInLanguage(word, language));
        }

        var translator = new LlamaTranslator(() => card?.InstalledModelPath, OptionsFor,
            () => settings.TranslationDevice != ComputeDevicePreference.Cpu,
            () => settings.TranslationUnloadAfter.Delay());
        void PreloadIfKept()
        {
            if (settings.TranslationUnloadAfter == SpeechUnloadAfter.Never)
                _ = translator.PreloadAsync();
            else
                translator.ScheduleUnload();
        }

        string? applied = null;
        void Apply()
        {
            var path = card?.InstalledModelPath;
            _backend.Translator = path is null ? null : translator;
            if (applied is not null && path != applied)
                _ = translator.UnloadAsync();
            applied = path;
        }
        card = new TranslationViewModel(settings, store, TranslationModelCatalog.CreateStore(), () =>
            {
                Apply();
                PreloadIfKept();
            },
            translator.UnloadAsync, PreloadIfKept);
        _settingsViewModel.Translation = card;
        Apply();
        if (settings.TranslationUnloadAfter == SpeechUnloadAfter.Never)
            DispatcherTimer.RunOnce(PreloadIfKept, TimeSpan.FromSeconds(30));

        translator.Translated += text => Dispatcher.UIThread.Post(() =>
        {
            _translations.Add(text);
            _settingsViewModel.Stats.NoteTranslation();
        });
        _backend.TranslationShown += (_, e) => TranslationPopup.ShowNearPointer(e.Translation);

        var badge = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        var shown = false;
        badge.Tick += (_, _) =>
        {
            badge.Stop();
            // During a dictation the session owns the badge.
            if (_dictation is { Current: not DictationSession.State.Idle })
                return;
            shown = true;
            _dictationIndicator?.ShowBusy();
        };
        translator.Working += on => Dispatcher.UIThread.Post(() =>
        {
            badge.Stop();
            if (on)
                badge.Start();
            else if (shown)
            {
                shown = false;
                _dictationIndicator?.Hide();
            }
        });
    }
#endif

    // Wait until startup (dictionary load, hook install) has settled so the download does not compete with it and make the machine stutter.
    private async Task CheckForUpdateLaterAsync()
    {
        await Task.Delay(TimeSpan.FromMinutes(3)).ConfigureAwait(true);
        await _updater.CheckSilentlyAsync().ConfigureAwait(true);
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var loc = Localizer.Instance;

        desktop.ShutdownRequested += (_, _) => PerformExitCleanup();

        _tray = new TrayMenu(
            ShowWindow,
            () =>
            {
                PerformExitCleanup();
                desktop.Shutdown();
            },
            _settingsViewModel?.Pausing,
#if MAS
            null,
            null,
#else
            _dictation?.History,
            _translations,
#endif
            text => _ = (_backend as IDictationHost)?.CopyDictatedTextAsync(text));

        _trayIcon = new TrayIcon
        {
            ToolTipText = loc["Tray_Tooltip"],
            Menu = _tray.Menu
        };

        _trayIcon.Clicked += (_, _) => ToggleWindow();

        if (OperatingSystem.IsMacOS())
            MacOSProperties.SetIsTemplateIcon(_trayIcon, true);

        ApplyThemedIcon();

        loc.LanguageChanged += (_, _) =>
        {
            _tray.Relabel();

            _trayIcon.ToolTipText = _updateItem is null
                ? loc["Tray_Tooltip"]
                : UpdateNotice.TooltipText(loc, _updater.PendingVersion);
            if (_updateItem is not null)
                _updateItem.Header = UpdateNotice.MenuText(loc, _updater.PendingVersion);
        };

        TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });
    }

    private void PerformExitCleanup()
    {
        if (_exiting)
            return;
        _exiting = true;

        ShutdownGuard.Arm();

        _licenseReminder?.Stop();
        WordPairsFile.Save(_backend?.Pairs);

        try
        {
            _layoutBadge?.Dispose();
        }
        catch
        {
        }

#if !MAS
        try
        {
            _dictation?.Dispose();
            _dictationIndicator?.Dispose();
            // Like the LLM: native threads may still be decoding, so abandon rather than free.
            _dictationEngine?.AbandonForShutdown();
        }
        catch
        {
        }
#endif

        try
        {
            _backend?.Dispose();
        }
        catch
        {
        }

        try
        {
            // Do not Dispose here: that waits/frees natives while ORT threads may still be inside.
            _brain?.AbandonForShutdown();
        }
        catch
        {
        }
    }

    // Store builds never get here: their AppUpdater cannot check, so the event never fires.
    private void ShowUpdateAvailable()
    {
        if (!AppUpdater.CanSelfUpdate || _exiting || _updateItem is not null || _trayIcon?.Menu is not { } menu)
            return;

        var loc = Localizer.Instance;
        var version = _updater.PendingVersion;

        _updateItem = new NativeMenuItem(UpdateNotice.MenuText(loc, version));
        _updateItem.Click += (_, _) => _updater.ApplyAndRestart();
        menu.Items.Insert(0, _updateItem);
        menu.Items.Insert(1, new NativeMenuItemSeparator());
        _trayIcon.ToolTipText = UpdateNotice.TooltipText(loc, version);
        ApplyThemedIcon();

        // Claimed even when nothing pops up, so the same version is not announced on a later start.
        if (_updateNotice?.TryClaimAnnouncement(version) != true || version is null)
            return;

        if (_window is { IsActive: true })
            return;

        if (OperatingSystem.IsWindows())
            WindowsTrayBalloon.TryShow(_trayIcon, UpdateNotice.AnnouncementTitle(loc, version),
                UpdateNotice.AnnouncementBody(loc));
    }

    private void ApplyThemedIcon()
    {
        if (_trayIcon is null)
            return;

        var badge = _updateItem is not null;
        _trayIcon.Icon = OperatingSystem.IsMacOS()
            ? AppIcons.CreateTrayTemplateIcon(badge)
            : AppIcons.CreateTrayIcon(ActualThemeVariant, badge);

        if (_window is not null)
            _window.Icon = AppIcons.CreateWindowIcon(ActualThemeVariant);
    }

    private void ToggleWindow()
    {
        if (_window is { IsVisible: true })
            _window.Hide();
        else
            ShowWindow();
    }

    private void ShowWindow()
    {
        if (_window is { IsVisible: true })
        {
            _window.Activate();
            return;
        }

        if (_creatingWindow)
            return;

        if (_window is null)
        {
            _creatingWindow = true;
            try
            {
                _window = new SettingsWindow { DataContext = _settingsViewModel };
                ApplyThemedIcon();
                _window.Closing += (_, e) =>
                {
                    if (_exiting)
                        return;
                    e.Cancel = true;
                    _window!.Hide();
                };
            }
            finally
            {
                _creatingWindow = false;
            }
        }

        _window.Show();
        _window.Activate();
    }

    internal void Restart()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            Environment.ProcessPath is not { } exe)
            return;

        PerformExitCleanup();
        System.Diagnostics.Process.Start(exe, SingleInstance.RestartArg);
        desktop.Shutdown();
    }

    internal void ShowOnboarding()
    {
        if (_onboardingWindow is not null)
        {
            _onboardingWindow.Activate();
            return;
        }

        if (_settingsViewModel is not { } settings)
            return;

        var window = new OnboardingWindow();
        window.DataContext = new OnboardingViewModel(settings, settings.LayoutLanguages(), window.Close);
        window.Closed += (_, _) =>
        {
            _onboardingWindow = null;
            settings.MarkIntroductionSeen();

            // With no word list there is nothing to correct with yet; Settings is where one is added.
            if (!settings.OnboardingPending && !settings.Dictionaries.HasInstalled)
                ShowWindow();
        };
        _onboardingWindow = window;
        window.Show();
        window.Activate();
    }

    private void ShowLicensePage()
    {
        ShowWindow();
        (_window as SettingsWindow)?.ShowLicensePage();
    }
}
