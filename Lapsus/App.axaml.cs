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
    private DictationEngine? _dictationEngine;
    private DictationSession? _dictation;
    private DictationIndicator? _dictationIndicator;
    private LlamaTranslator? _translator;
    private readonly DictationHistory _translations = new(() => DateTime.UtcNow);

    private LicenseReminder? _licenseReminder;

    private Window? _onboardingWindow;
    private Window? _permissionGuide;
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

        if (OperatingSystem.IsMacOS())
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

            _exceptions = new WordExceptions(settings.ExcludedWords, settings.AutoExcludedWords);
            _exceptions.SetGlossary(settings.DictationGlossary);
            _exceptions.Changed += (_, _) =>
            {
                settings.ExcludedWords = [.. _exceptions.Snapshot()];
                settings.AutoExcludedWords = [.. _exceptions.AutoAdded()];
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
            _backend.Memory = new AutoFixRejections(settings, store, _exceptions);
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

            _settingsViewModel = new SettingsViewModel(
                _backend, store, settings, supported, _dictionaryStore, _modelStore,
                _brain.RebuildAsync, _exceptions, _excludedApps, _layoutBadge, _updater, licenseViewModel);
            _settingsViewModel.Permissions.GuideNeeded += ShowPermissionGuide;
            _brain.Settings = _settingsViewModel;
            _brain.OtherModelLoaded = () => _dictationEngine?.HoldsModel == true;

            SetupDictation(settings, store);
            SetupTranslation(settings, store);
            _settingsViewModel.Pausing.GameChanged += () => _ = OnGameChangedAsync(settings);

            SetupTrayIcon(desktop);
            ActualThemeVariantChanged += (_, _) => ApplyThemedIcon();
            _singleInstance?.StartWatching(ShowWindow);

            // Store build: Launch Services does single-instance, so a reopen is the only signal
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
                activatable.Activated += (_, e) =>
                {
                    if (e.Kind == ActivationKind.Reopen)
                        ShowWindow();
                };

            _updateNotice = new UpdateNotice(settings, store);
            _updater.UpdateReadyToInstall += (_, _) => Dispatcher.UIThread.Post(ShowUpdateAvailable);
            _ = CheckForUpdatesAsync();

            _ = _licenseReminder.CheckAsync();

            var nothingToCorrectWith =
                installed.Count == 0 && !settings.NeuralCorrectionEnabled && !settings.PlainLayoutSwitch;
            _ = _brain.RebuildAsync();

            if (firstRun || _settingsViewModel.OnboardingPending)
                Dispatcher.UIThread.Post(ShowOnboarding, DispatcherPriority.Loaded);
            else if (nothingToCorrectWith || Environment.GetCommandLineArgs().Contains(SingleInstance.RestartArg))
                Dispatcher.UIThread.Post(ShowWindow, DispatcherPriority.Loaded);
            else
                Dispatcher.UIThread.Post(
                    () => AnnounceMissingDictionaries(settings, store), DispatcherPriority.Background);

            // last: a failure before the tray icon exists must end the app
            Dispatcher.UIThread.UnhandledException += CrashLog.OnUiException;
        }

        base.OnFrameworkInitializationCompleted();
    }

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

    private void SetupDictation(AppSettings settings, SettingsStore store)
    {
        if (_backend is not IDictationHost host || _settingsViewModel is null || _dictionaryStore is null)
            return;

        var audio = AudioCaptureFactory.CreateForCurrentPlatform(() => _settingsViewModel.SettingsSnapshot().MicrophoneName);
        var supported = audio is not NullAudioCapture;
        var speech = new SpeechModelStore();
        var dictionaries = _dictionaryStore;
        _dictationEngine = new DictationEngine(speech, _settingsViewModel.SettingsSnapshot, dictionaries.Installed,
            () => _brain?.ModelInUse());
        string HotkeyName() => HotkeyNames.Format(settings.DictationHotkey);
        _dictationIndicator = new DictationIndicator(_layoutBadge,
            () => Localizer.Instance.Format("Voice_ListeningHint", HotkeyName()),
            () => settings.DictationSounds);
        _dictation = new DictationSession(host, audio, _dictationEngine, _dictationIndicator,
            () => _settingsViewModel.SettingsSnapshot().DictationEnabled && _settingsViewModel.Voice?.Removing != true,
            translator: () => _backend?.Translator);
        _dictationIndicator.ButtonClicked = _dictation.Toggle;
        _dictationIndicator.ButtonCancelled = _dictation.Cancel;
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
            && !GameRunning,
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
                PreloadKeptModelsLater(settings);
            }
        }

        _settingsViewModel.Voice = new VoiceViewModel(settings, store, speech, supported, Apply,
            // not immediately: the next idle tick would unload it again
            modelReady: () =>
            {
                if (settings.SpeechUnloadAfter != SpeechUnloadAfter.Immediately)
                    _dictationEngine?.Prepare();
            },
            // the unload waits for a running recognition or load, so keep it off the UI thread
            releaseModel: () =>
            {
                _dictation?.Cancel();
                return _dictationEngine is { } engine ? Task.Run(engine.Unload) : Task.CompletedTask;
            },
            deviceLabel: () => _dictationEngine?.DeviceLabel ?? "",
            layouts: host.InstalledLanguages,
            recommend: languages => SpeechModelCatalog.Recommended(
                ComputeDeviceProbe.Capabilities().Providers.Count > 0, languages));
        _dictationEngine.Loaded += () => Dispatcher.UIThread.Post(() => _settingsViewModel.Voice?.RefreshLabels());
        _dictationEngine.UnloadedIdle += ReleaseMemoryLater;
        _settingsViewModel.Voice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VoiceViewModel.Hint))
                UpdateButton();
        };
        _settingsViewModel.Pausing.GameChanged += UpdateButton;
        host.GlossaryTermSelected += term => _settingsViewModel.Voice?.AddGlossaryTerm(term);
        _settingsViewModel.Voice.GlossaryChanged += terms => _exceptions?.SetGlossary(terms);
        Apply(supported && settings.DictationEnabled);
    }

    private bool GameRunning => _settingsViewModel?.Pausing.GameRunning == true;

    private void ReleaseMemoryLater() =>
        Dispatcher.UIThread.Post(() => _brain?.CompactWhenNotTyping(releaseWorkingSet: true));

    private void PreloadKeptModelsLater(AppSettings settings) => DispatcherTimer.RunOnce(() =>
    {
        if (_exiting || GameRunning)
            return;
        if (settings is { DictationEnabled: true, SpeechUnloadAfter: SpeechUnloadAfter.Never })
            _dictationEngine?.Preload();
        if (settings.TranslationUnloadAfter == SpeechUnloadAfter.Never)
            _ = _translator?.PreloadAsync();
    }, TimeSpan.FromSeconds(30));

    private async Task OnGameChangedAsync(AppSettings settings)
    {
        try
        {
            if (_exiting)
                return;

            ProcessFootprint.StepAside(GameRunning);
            if (!GameRunning)
            {
                PreloadKeptModelsLater(settings);
                if (_brain is not null)
                    await _brain.WakeAfterGameAsync();
                return;
            }

            _dictation?.Cancel();
            await Task.WhenAll(
                Task.Run(() => _dictationEngine?.Unload()),
                _translator?.UnloadAsync() ?? Task.CompletedTask,
                _brain?.SleepAsync() ?? Task.CompletedTask);

            if (!GameRunning || _exiting)
                return;
            await Task.Run(() =>
            {
                ProcessFootprint.Compact();
                ProcessFootprint.ReleaseWorkingSet();
            });
        }
        catch (Exception ex)
        {
            CrashLog.Log(ex, "stepping aside for a game");
        }
    }

    private void SetupTranslation(AppSettings settings, SettingsStore store)
    {
        if (_backend is null || _settingsViewModel is null)
            return;

        TranslationViewModel? card = null;
        var host = _backend as IDictationHost;

        // UI thread only, it reads the keyboard layouts
        TranslationOptions OptionsFor(string? app)
        {
            var target = app is not null && settings.TranslationAppTargets.TryGetValue(app, out var own)
                ? own
                : settings.TranslationTarget;
            var back = TranslationLanguages.BackFor(target, settings.TranslationBack, settings.TranslationTarget,
                host?.InstalledLanguages() ?? []);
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

        var translator = new LlamaTranslator(() => card?.ActiveModelPath, OptionsFor,
            () => settings.TranslationDevice != ComputeDevicePreference.Cpu,
            () => settings.TranslationUnloadAfter.Delay(ProcessFootprint.MemoryIsTight()));
        _translator = translator;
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
            var path = card?.ActiveModelPath;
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
            PreloadKeptModelsLater(settings);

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

    private async Task CheckForUpdatesAsync()
    {
        var soon = TimeSpan.FromMinutes(3);
        var wait = soon;
        while (AppUpdater.CanSelfUpdate)
        {
            await Task.Delay(wait).ConfigureAwait(true);
            if (_exiting)
                return;

            if (GameDetector.GameInFront())
                wait = soon;
            else if (await _updater.CheckSilentlyAsync().ConfigureAwait(true))
                wait = TimeSpan.FromDays(1);
            else
                wait = TimeSpan.FromHours(1);
        }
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
            _dictation?.History,
            _translations,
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

        try
        {
            _dictation?.Dispose();
            _dictationIndicator?.Dispose();
            // abandoned, not freed: native threads may still be decoding
            _dictationEngine?.AbandonForShutdown();
        }
        catch
        {
        }

        _translator?.Dispose();

        try
        {
            _backend?.Dispose();
        }
        catch
        {
        }

        try
        {
            // no Dispose: ORT threads may still be inside
            _brain?.AbandonForShutdown();
        }
        catch
        {
        }
    }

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

        // claimed even when nothing pops up, so a later start doesn't announce it again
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
        if (_window is { IsVisible: true, WindowState: not WindowState.Minimized })
            HideWindow();
        else
            ShowWindow();
    }

    private static readonly TimeSpan KeepHiddenWindow = TimeSpan.FromMinutes(10);

    private DispatcherTimer? _dropWindow;

    private void HideWindow()
    {
        _window?.Hide();
        if (_dropWindow is null)
        {
            _dropWindow = new DispatcherTimer { Interval = KeepHiddenWindow };
            _dropWindow.Tick += (_, _) => DropWindow();
        }
        _dropWindow.Stop();
        _dropWindow.Start();
    }

    // Hidden, it reopens at once; after a while its ~30 MB matter more.
    private void DropWindow()
    {
        _dropWindow?.Stop();
        if (_window is not { IsVisible: false } window)
            return;

        _window = null;
        window.Close();
        window.DataContext = null;
        // A program that once read the window's elements would keep all of it in memory.
        if (OperatingSystem.IsWindows())
            NativeMethods.UiaDisconnectAllProviders();
        ReleaseMemoryLater();
    }

    private void ShowWindow()
    {
        if (_creatingWindow)
            return;

        _dropWindow?.Stop();
        if (_window is null)
        {
            _creatingWindow = true;
            try
            {
                _window = new SettingsWindow { DataContext = _settingsViewModel };
                ApplyThemedIcon();
                _window.Closing += (_, e) =>
                {
                    if (_exiting || _window is null)
                        return;
                    e.Cancel = true;
                    HideWindow();
                };
            }
            finally
            {
                _creatingWindow = false;
            }
        }

        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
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

            if (!settings.OnboardingPending && !settings.Dictionaries.HasInstalled)
                ShowWindow();
        };
        _onboardingWindow = window;
        window.Show();
        window.Activate();
    }

    private void ShowPermissionGuide()
    {
        if (_permissionGuide is not null || _settingsViewModel is null)
            return;

        _permissionGuide = new PermissionGuideWindow { DataContext = _settingsViewModel.Permissions };
        _permissionGuide.Closed += (_, _) => _permissionGuide = null;
        _permissionGuide.Show();
    }

    private void ShowLicensePage()
    {
        ShowWindow();
        (_window as SettingsWindow)?.ShowLicensePage();
    }
}
