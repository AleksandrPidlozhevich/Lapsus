using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Layout;
using Lapsus.Core.Text;
using Lapsus.Input;
using Lapsus.Input.Dictation;
using Lapsus.Localization;
using Lapsus.Neural;
using Lapsus.Settings;
using Lapsus.Startup;
using Lapsus.Updates;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace Lapsus.ViewModels;

public sealed record HotkeyOption(string Name, int VirtualKey);

public sealed record PreferenceOption(string Name, KeyboardLayout? Layout);

public partial class SettingsViewModel : ViewModelBase
{
    private readonly IInputBackend _backend;
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private readonly bool _supported;
    private readonly Func<Task> _rebuildBrain;
    private readonly IStartupRegistration _startup;
    private readonly LayoutBadge _layoutBadge;

    private bool _turningOffTheOtherBrain;

    private bool _skipBrainRebuild;

    private bool _rebuildingPreferences;

    public SettingsViewModel(
        IInputBackend backend, SettingsStore store, AppSettings settings, bool supported,
        DictionaryStore dictionaryStore, ModelStore modelStore, Func<Task> rebuildBrain,
        WordExceptions exceptions, AppExclusions excludedApps, LayoutBadge layoutBadge,
        AppUpdater updater, LicenseViewModel license, StoreViewModel storeAccess)
    {
        _backend = backend;
        _layoutBadge = layoutBadge;
        _store = store;
        _settings = settings;
        Stats = new StatsViewModel(settings, () => _store.Save(_settings), () => Voice is { IsSupported: true });
        _supported = supported;
        _rebuildBrain = rebuildBrain;
        _startup = StartupRegistrationFactory.CreateForCurrentPlatform();
        Permissions = new PermissionsViewModel(() => Voice is { Enabled: true });
        // Capture that could not start for want of a permission starts as soon as it is given.
        Permissions.CaptureBecameGranted += () =>
        {
            if (!OnboardingPending && Enabled && !_backend.IsRunning)
                ApplyEnabled();
        };

        var capture = new HotkeyCapture(_backend, () => Enabled, message =>
        {
            StatusText = message;
            RefreshPermissionState();
        });
        // Store is set later in this constructor; until then nothing is locked.
        Shortcuts = new ShortcutsViewModel(
            backend, store, settings, supported, capture, () => Store is not { PaidFeatures: false },
            () => Voice?.RefreshLabels(), UpdateStatus);
        Updates = new UpdatesViewModel(updater, message => StatusText = message);
        Appearance = new AppearanceViewModel(store, settings);

        _enabled = settings.Enabled;
        _autoMode = settings.AutoMode;
        _autoFixTypos = settings.AutoFixTypos;
        _learnWordPairs = settings.LearnWordPairs;
        _wordHints = settings.WordHints;
        _switchSystemLayout = settings.SwitchSystemLayout;
        _hotkeyCyclesLayout = settings.HotkeyCyclesLayout;
        _runAtStartup = settings.RunAtStartup;
        // A trial may have ended while the app was closed; the App Store edition has no neural module at all.
        _neuralCorrectionEnabled = settings.NeuralCorrectionEnabled && storeAccess.PaidFeatures && AppEdition.HasPaidModules;
        if (_neuralCorrectionEnabled != settings.NeuralCorrectionEnabled)
        {
            settings.NeuralCorrectionEnabled = false;
            store.Save(settings);
        }

        _plainLayoutSwitch = settings.PlainLayoutSwitch;

        _skipPasswordFields = settings.SkipPasswordFields;
        _backend.SkipPasswordFields = settings.SkipsPasswordFields();
        _showLayoutBadge = settings.ShowLayoutBadge;
        _layoutBadge.Enabled = _showLayoutBadge;
        _autoFixSignal = settings.AutoFixSignal;
        Backup = new BackupViewModel(store, settings);
        Pausing = new PauseViewModel(settings, store, () =>
        {
            OnPropertyChanged(nameof(CaptureLabel));
            ApplyLayoutBadge();
            if (Enabled)
                ApplyEnabled();
        });
        _backend.AutoFixApplied += (_, _) =>
        {
            if (AutoFixSignal)
                _layoutBadge.Flash();
        };
        _backend.AutoMode = _autoMode;
        _backend.AutoFixTypos = _autoFixTypos;
        _backend.Pairs = _learnWordPairs ? WordPairsFile.Load() : null;
        _backend.WordHints = _wordHints;
        _backend.WordHintChanged += (_, hint) => Dispatcher.UIThread.Post(() => _layoutBadge.ShowHint(hint));
        _backend.SwitchSystemLayout = _switchSystemLayout;
        _backend.HotkeyCyclesLayout = _hotkeyCyclesLayout;
        _backend.Corrected += OnCorrected;
        // Posted: the hotkey's fix is reported from the keyboard hook, which must not wait on a file.
        _backend.Fixed += (_, switchedLayout) => Dispatcher.UIThread.Post(() =>
        {
            Stats.Note(switchedLayout);
        });
        _backend.AutoFixRejected += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            Stats.Undo();
        });
        _backend.Diagnostic += OnDiagnostic;

        Localizer.Instance.LanguageChanged += OnLanguageChanged;

        Exclusions = new ExclusionsViewModel(exceptions, excludedApps);

        Dictionaries = new DictionariesViewModel(dictionaryStore, _rebuildBrain, LayoutLanguages);
        Dictionaries.Installed.CollectionChanged += (_, _) =>
        {
            BuildPreferences(_settings.PreferredLayout);
            RefreshAutoModeSwitch();
        };

        Models = new ModelsViewModel(
            modelStore, settings, store, _rebuildBrain,
            () => NeuralCorrectionEnabled, EnableNeuralForInstalledModel);
        Models.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModelsViewModel.IsModelLoaded))
            {
                UpdateStatus();
                RefreshAutoModeSwitch();
            }
        };

        License = license;
        Store = storeAccess;
        Store.AccessChanged += (_, _) => OnStoreAccessChanged();

        BuildPreferences(settings.PreferredLayout);

        // macOS asks for Accessibility the moment capture starts. A first launch
        // explains why before that (App Store guideline 2.5.14), and capture waits for the answer.
        if (OperatingSystem.IsMacOS() && !settings.OnboardingDone)
        {
            OnboardingPending = !SystemPermissions.AccessibilityGranted;
            if (!OnboardingPending)
            {
                settings.OnboardingDone = true;
                store.Save(settings);
            }
        }

        if (!OnboardingPending)
            ApplyEnabled();
        ApplyRunAtStartup();
    }

    public bool OnboardingPending { get; private set; }

    // The user read the explanation and chose to go on: now macOS may ask.
    public void CompleteOnboarding()
    {
        if (!OnboardingPending)
            return;

        OnboardingPending = false;
        _settings.OnboardingDone = true;
        _store.Save(_settings);
        ApplyEnabled();
    }

    // The introduction was shown; it does not come back on its own. While macOS permissions are still to
    // be asked for it does, since capture has not started.
    public void MarkIntroductionSeen()
    {
        if (OnboardingPending || _settings.OnboardingDone)
            return;

        _settings.OnboardingDone = true;
        _store.Save(_settings);
    }

    public AppSettings SettingsSnapshot()
    {
        return _settings;
    }

    public BackupViewModel Backup { get; }

    public StatsViewModel Stats { get; }

    public PauseViewModel Pausing { get; }

    public ModelsViewModel Models { get; }

    [ObservableProperty] private TranslationViewModel? _translation;

    [ObservableProperty] private VoiceViewModel? _voice;

    // The microphone joins the permissions once voice typing is switched on.
    partial void OnVoiceChanged(VoiceViewModel? value)
    {
        if (value is not null)
            value.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(VoiceViewModel.Enabled))
                    Permissions.Refresh();
            };
        Permissions.Refresh();
        Stats.Refresh();
    }

    public DictionariesViewModel Dictionaries { get; }

    public LicenseViewModel License { get; }

    public string AppVersion { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "?";

    private void EnableNeuralForInstalledModel()
    {
        if (NeuralLocked)
            return;

        _skipBrainRebuild = true;
        try
        {
            NeuralCorrectionEnabled = true;
        }
        finally
        {
            _skipBrainRebuild = false;
        }
    }

    [ObservableProperty] private bool _neuralCorrectionEnabled;

    public StoreViewModel Store { get; }

    public bool NeuralLocked => !Store.PaidFeatures;

    public bool HasPaidModules => AppEdition.HasPaidModules;

    // Keys are neither sold nor accepted in the App Store edition, and it has nothing else to buy.
    public bool ShowLicenseTab => !AppEdition.IsAppStore;
    // The hint promises browser accessibility, which the sandbox denies.
    public bool ShowSkipPasswordsHint => !MacSandbox.IsSandboxed;

    private void OnStoreAccessChanged()
    {
        OnPropertyChanged(nameof(NeuralLocked));
        // Voice typing is a paid feature in the App Store edition too.
        if (NeuralLocked && Voice is { Enabled: true } voice)
            voice.Enabled = false;
        Voice?.RefreshLabels();
        ApplyDictationHotkey();
        if (!NeuralLocked || !NeuralCorrectionEnabled)
            return;

        NeuralCorrectionEnabled = false;
        StatusText = L["Store_TrialEnded"];
    }

    [ObservableProperty] private bool _plainLayoutSwitch;

    public ShortcutsViewModel Shortcuts { get; }

    public UpdatesViewModel Updates { get; }

    public AppearanceViewModel Appearance { get; }

    public void ApplyDictationHotkey() => Shortcuts.ApplyDictationHotkey();

    // The settings window losing focus must not leave the keyboard hook swallowing keys.
    public void CancelHotkeyRecording() => Shortcuts.CancelHotkeyRecording();

    public ExclusionsViewModel Exclusions { get; }

    public void RefreshRunningApps() => Exclusions.RefreshRunningApps();

    public Localizer L => Localizer.Instance;

    public FlowDirection FlowDirection =>
        Localizer.Instance.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    [ObservableProperty] private IReadOnlyList<PreferenceOption> _preferences = [];

    [ObservableProperty] private bool _enabled;

    [ObservableProperty] private bool _autoMode;

    [ObservableProperty] private bool _autoFixTypos;

    [ObservableProperty] private bool _learnWordPairs;

    [ObservableProperty] private bool _wordHints;

    [ObservableProperty] private bool _switchSystemLayout;

    [ObservableProperty] private bool _hotkeyCyclesLayout;

    [ObservableProperty] private bool _skipPasswordFields;

    [ObservableProperty] private bool _showLayoutBadge;

    public bool IsLayoutBadgeSupported => LayoutBadge.IsSupported;

    [ObservableProperty] private bool _runAtStartup;

    [ObservableProperty] private PreferenceOption _selectedPreference = null!;

    [ObservableProperty] private string _statusText = string.Empty;

    public PermissionsViewModel Permissions { get; }

    public bool IsSupported => _supported;

    public bool IsStartupSupported => _startup.IsSupported;

    public bool AutoModeSwitchEnabled => IsSupported && AutoModeAllowed;

    public bool AutoFixTyposSwitchEnabled => AutoModeSwitchEnabled;

    private bool AutoModeAllowed => !PlainLayoutSwitch && CanJudgeWords;

    // Without a dictionary or a loaded model the brain only swaps keys, and a fix after Space would do nothing.
    private bool CanJudgeWords => Dictionaries.HasInstalled || (NeuralCorrectionEnabled && Models.IsModelLoaded);

    public string? AutoModeBlockedHint =>
        !IsSupported ? null
        : PlainLayoutSwitch ? L["AutoCorrect_Blocked_Plain"]
        : !CanJudgeWords ? L["AutoCorrect_Blocked_NoBrain"]
        : null;

    // With a model loaded the hotkey and the fix after Space already read the layout; only typos wait for a list.
    public string NoDictionaryBody =>
        L[NeuralCorrectionEnabled && Models.IsModelLoaded ? "NoDict_Body_Neural" : "NoDict_Body"];

    private void RefreshAutoModeSwitch()
    {
        OnPropertyChanged(nameof(NoDictionaryBody));
        OnPropertyChanged(nameof(AutoModeSwitchEnabled));
        OnPropertyChanged(nameof(AutoFixTyposSwitchEnabled));
        OnPropertyChanged(nameof(AutoModeBlockedHint));
    }

    public string CaptureLabel => L[!Enabled ? "Capture_Off" : Pausing.IsPaused ? "Capture_Paused" : "Capture_On"];

    // On in Settings and not paused: the hooks are in.
    private bool Capturing => Enabled && !Pausing.IsPaused;

    partial void OnEnabledChanged(bool value)
    {
        if (!value)
            CancelHotkeyRecording();

        _settings.Enabled = value;
        _store.Save(_settings);
        OnPropertyChanged(nameof(CaptureLabel));
        ApplyEnabled();
    }

    partial void OnAutoModeChanged(bool value)
    {
        _settings.AutoMode = value;
        _backend.AutoMode = value;
        _store.Save(_settings);
        UpdateStatus();
    }

    partial void OnAutoFixTyposChanged(bool value)
    {
        _settings.AutoFixTypos = value;
        _backend.AutoFixTypos = value;
        _store.Save(_settings);
    }

    partial void OnLearnWordPairsChanged(bool value)
    {
        _settings.LearnWordPairs = value;
        _store.Save(_settings);
        WordPairsFile.Save(_backend.Pairs);
        _backend.Pairs = value ? WordPairsFile.Load() : null;
        OnPropertyChanged(nameof(ForgetWordPairsLabel));
    }

    partial void OnWordHintsChanged(bool value)
    {
        _settings.WordHints = value;
        _backend.WordHints = value;
        _store.Save(_settings);
    }

    public string ForgetWordPairsLabel => _confirming == nameof(ForgetWordPairs)
        ? L["Confirm_ClickAgain"]
        : L.Format("LearnWordPairs_ForgetCount", _backend.Pairs?.Count ?? 0);

    [RelayCommand]
    private void ForgetWordPairs()
    {
        if (!Confirmed(nameof(ForgetWordPairs)))
            return;
        WordPairsFile.Forget(_backend.Pairs);
        OnPropertyChanged(nameof(ForgetWordPairsLabel));
    }

    // Wiping data or several settings takes a second click within a few seconds; the button says so meanwhile.
    private string? _confirming;

    private bool Confirmed(string action)
    {
        if (_confirming == action)
        {
            SetConfirming(null);
            return true;
        }
        SetConfirming(action);
        DispatcherTimer.RunOnce(() => { if (_confirming == action) SetConfirming(null); }, TimeSpan.FromSeconds(4));
        return false;
    }

    private void SetConfirming(string? action)
    {
        _confirming = action;
        OnPropertyChanged(nameof(ForgetWordPairsLabel));
        OnPropertyChanged(nameof(ResetGeneralLabel));
        OnPropertyChanged(nameof(ResetAppsLabel));
        OnPropertyChanged(nameof(ResetAppearanceLabel));
    }

    private string ResetLabel(string action) => L[_confirming == action ? "Confirm_ClickAgain" : "Reset_Page"];
    public string ResetGeneralLabel => ResetLabel(nameof(ResetGeneral));
    public string ResetAppsLabel => ResetLabel(nameof(ResetApps));
    public string ResetAppearanceLabel => ResetLabel(nameof(ResetAppearance));

    // Only switches go back; start at login, word lists and downloads stay as the user left them.
    [RelayCommand]
    private void ResetGeneral()
    {
        if (!Confirmed(nameof(ResetGeneral)))
            return;
        var defaults = new AppSettings();
        PlainLayoutSwitch = defaults.PlainLayoutSwitch;
        AutoMode = defaults.AutoMode;
        AutoFixTypos = defaults.AutoFixTypos;
        LearnWordPairs = defaults.LearnWordPairs;
        WordHints = defaults.WordHints;
        AutoFixSignal = defaults.AutoFixSignal;
        SwitchSystemLayout = defaults.SwitchSystemLayout;
        HotkeyCyclesLayout = defaults.HotkeyCyclesLayout;
        ShowLayoutBadge = defaults.ShowLayoutBadge;
    }

    [RelayCommand]
    private void ResetApps()
    {
        if (!Confirmed(nameof(ResetApps)))
            return;
        var defaults = new AppSettings();
        SkipPasswordFields = defaults.SkipPasswordFields;
        Pausing.InGames = defaults.PauseInGames;
    }

    // The interface language stays: resetting it would leave the user unable to read the page.
    [RelayCommand]
    private void ResetAppearance()
    {
        if (!Confirmed(nameof(ResetAppearance)))
            return;
        var defaults = new AppSettings();
        Appearance.ThemePreference = defaults.ThemePreference;
        Appearance.SelectedScale = Appearance.ScaleOptions.FirstOrDefault(o => o.Value == defaults.UiScale)
                                   ?? Appearance.SelectedScale;
    }

    public string TryText => L.Format("Onb_Try_Body", TrySample, Shortcuts.SelectedHotkey.Name);

    public string TrySample => OnboardingViewModel.SampleFor(LayoutLanguages());

    // Brief "Saved" in the status bar after the user changes something; the usual status comes back after.
    public void FlashSaved()
    {
        var saved = L["Status_Saved"] + " ✓";
        StatusText = saved;
        DispatcherTimer.RunOnce(() => { if (StatusText == saved) UpdateStatus(); }, TimeSpan.FromSeconds(2));
    }

    public event Action? SettingsSaved
    {
        add => _store.Saved += value;
        remove => _store.Saved -= value;
    }

    partial void OnNeuralCorrectionEnabledChanged(bool value)
    {
        _settings.NeuralCorrectionEnabled = value;
        if (_turningOffTheOtherBrain)
            return;

        if (value)
            TurnOff(() => PlainLayoutSwitch = false);

        ApplyBrainChoice();
    }

    partial void OnPlainLayoutSwitchChanged(bool value)
    {
        _settings.PlainLayoutSwitch = value;
        if (_turningOffTheOtherBrain)
            return;

        if (value)
            TurnOff(() => NeuralCorrectionEnabled = false);

        ApplyBrainChoice();
    }

    private void TurnOff(Action theOtherBrain)
    {
        _turningOffTheOtherBrain = true;
        try
        {
            theOtherBrain();
        }
        finally
        {
            _turningOffTheOtherBrain = false;
        }
    }

    private void ApplyBrainChoice()
    {
        _store.Save(_settings);
        _backend.AutoMode = AutoMode;
        _backend.SkipPasswordFields = _settings.SkipsPasswordFields();
        RefreshAutoModeSwitch();
        UpdateStatus();
        if (!_skipBrainRebuild)
            _ = _rebuildBrain();
    }

    partial void OnSwitchSystemLayoutChanged(bool value)
    {
        _settings.SwitchSystemLayout = value;
        _backend.SwitchSystemLayout = value;
        _store.Save(_settings);
        UpdateStatus();
    }

    partial void OnHotkeyCyclesLayoutChanged(bool value)
    {
        _settings.HotkeyCyclesLayout = value;
        _backend.HotkeyCyclesLayout = value;
        _store.Save(_settings);
    }

    partial void OnSkipPasswordFieldsChanged(bool value)
    {
        _settings.SkipPasswordFields = value;
        _backend.SkipPasswordFields = _settings.SkipsPasswordFields();
        _store.Save(_settings);
    }

    [ObservableProperty] private bool _autoFixSignal;

    partial void OnAutoFixSignalChanged(bool value)
    {
        _settings.AutoFixSignal = value;
        _store.Save(_settings);
    }

    partial void OnShowLayoutBadgeChanged(bool value)
    {
        _settings.ShowLayoutBadge = value;
        ApplyLayoutBadge();
        _store.Save(_settings);
    }

    // A pause (by hand or for a game) takes the badge off the screen too.
    private void ApplyLayoutBadge() => _layoutBadge.Enabled = ShowLayoutBadge && !Pausing.IsPaused;

    partial void OnRunAtStartupChanged(bool value)
    {
        _settings.RunAtStartup = value;
        _store.Save(_settings);
        ApplyRunAtStartup();
    }

    partial void OnSelectedPreferenceChanged(PreferenceOption value)
    {

        if (value is null)
            return;

        _backend.PreferredLayout = value.Layout;

        if (_rebuildingPreferences)
            return;

        _settings.PreferredLayout = value.Layout;
        _store.Save(_settings);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {

        BuildPreferences(_settings.PreferredLayout);
        Shortcuts.RefreshLabels();
        Models.RefreshLabels();
        Updates.RefreshLabels();
        OnPropertyChanged(nameof(AutoModeBlockedHint));
        OnPropertyChanged(nameof(NoDictionaryBody));

        UpdateStatus();
        Stats.Refresh();
    }

    private void BuildPreferences(KeyboardLayout? select)
    {
        var options = new List<PreferenceOption> { new(L["Pref_Auto"], null) };

        foreach (var descriptor in Dictionaries.Installed
                     .Select(d => (d.Descriptor, Layout: LayoutLanguage.ToKeyboardLayout(d.Descriptor.Code)))
                     .Where(x => x.Layout is not null)
                     .GroupBy(x => x.Layout!.Value)
                     .Select(g => g.First())
                     .OrderBy(x => x.Descriptor.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            options.Add(new PreferenceOption(descriptor.Descriptor.DisplayName, descriptor.Layout));

        _rebuildingPreferences = true;
        try
        {
            Preferences = options;
            SelectedPreference = Preferences.FirstOrDefault(p => p.Layout == select) ?? Preferences[0];
        }
        finally
        {
            _rebuildingPreferences = false;
        }

        _backend.PreferredLayout = SelectedPreference.Layout;
    }

    private async void ApplyEnabled()
    {
        try
        {
            // macOS: Start can take seconds while the OS creates the event tap, so it runs on a worker.
            // Windows: the WH_KEYBOARD_LL hook must be installed on a thread that pumps messages (the UI
            // thread). On a pool thread Windows times out every key event and silently drops the hook.
            // Stop touches UI-owned typing state and stays on this thread.
            if (Capturing && OperatingSystem.IsMacOS())
                await Task.Run(() =>
                {
                    // Surfaces macOS's own permission dialogs on first use instead of only pointing at
                    // System Settings; a no-op once the user has already granted or denied them.
                    SystemPermissions.PromptForPermissionsIfNeeded();
                    _backend.Start();
                }).ConfigureAwait(true);
            else if (Capturing)
                _backend.Start();
            else
                _backend.Stop();
        }
        catch (Exception ex)
        {
            var detail = ex is TypeInitializationException { InnerException: { } inner } ? inner.Message : ex.Message;
            StatusText = L.Format("Status_StartFailed", detail);
            RefreshPermissionState();
            return;
        }

        RefreshPermissionState();
        UpdateStatus();
    }

    private void RefreshPermissionState() => Permissions.Refresh();

    // macOS knows a layout's language only where correction needs it, so a German layout is not named there.
    internal IEnumerable<string?> LayoutLanguages()
    {
        return OperatingSystem.IsWindows()
            ? InstalledLayouts.Languages()
            : _backend.LayoutCandidates().Select(c => c.LanguageCode);
    }

    public void OnWindowReopened()
    {
        RefreshRunningApps();
        Stats.Refresh();
        Dictionaries.RefreshSuggestion();
        OnPropertyChanged(nameof(ForgetWordPairsLabel));

        RefreshPermissionState();
    }

    private void ApplyRunAtStartup()
    {
        if (!_startup.IsSupported)
            return;

        try
        {
            _startup.SetEnabled(RunAtStartup);

            // Store builds: the user can switch the item off in the system's own settings, and
            // enabling it may still be waiting for their approval there.
            if ((PackageIdentity.IsPackaged || MacSandbox.IsSandboxed)
                && _startup.IsEnabled is var actual && actual != RunAtStartup)
                Dispatcher.UIThread.Post(() => RunAtStartup = actual);
        }
        catch (Exception ex)
        {
            StatusText = L.Format("Status_StartupFailed", ex.Message);
        }
    }

    public bool NeedsNeuralModel => _supported && Enabled && NeuralCorrectionEnabled && !Models.IsModelLoaded;

    private void UpdateStatus()
    {
        OnPropertyChanged(nameof(NeedsNeuralModel));
        OnPropertyChanged(nameof(TryText));
        if (!_supported)
        {
            StatusText = L["Status_UnsupportedPlatform"];
            return;
        }

        if (!Enabled)
        {
            StatusText = L["Status_Disabled"];
            return;
        }

        StatusText = NeuralCorrectionEnabled
            ? Models.IsModelLoaded
                ? L.Format("Status_NeuralHotkeyActive", Shortcuts.SelectedHotkey.Name)
                : L.Format("Status_NeuralFallbackActive", Shortcuts.SelectedHotkey.Name)
            : AutoMode && AutoModeAllowed
                ? L.Format("Status_AutoActive", Shortcuts.SelectedHotkey.Name)
                : L.Format("Status_HotkeyActive", Shortcuts.SelectedHotkey.Name);
    }

    private void OnCorrected(object? sender, CorrectionResult result)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _layoutBadge.Refresh();
            StatusText = L.Format("Status_Corrected", result.Original, result.CorrectedString);
        });
    }

    private void OnDiagnostic(object? sender, string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            StatusText = message;
            RefreshPermissionState();
        });
    }
}
