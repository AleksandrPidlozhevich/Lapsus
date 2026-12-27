using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapsus.Core.Models;
using Lapsus.Core.Text;
using Lapsus.Input;
using Lapsus.Localization;
using Lapsus.Settings;
using Lapsus.Speech;
using Lapsus.Translation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.ViewModels;

public sealed record TranslationStyleOption(string Name, TranslationStyle Value);

public sealed partial class TranslationAppRule : ObservableObject
{
    private readonly Action<TranslationAppRule> _changed;

    public TranslationAppRule(string process, IReadOnlyList<VoiceLanguageOption> languages, string code,
        Action<TranslationAppRule> changed, Action<TranslationAppRule> remove)
    {
        Process = process;
        Languages = languages;
        _language = languages.FirstOrDefault(l => l.Code == code) ?? languages[0];
        _changed = changed;
        Remove = new RelayCommand(() => remove(this));
    }

    public string Process { get; }

    public IReadOnlyList<VoiceLanguageOption> Languages { get; }

    [ObservableProperty] private VoiceLanguageOption _language;

    // rebuilding the language list briefly sets null
    partial void OnLanguageChanged(VoiceLanguageOption value)
    {
        if (value is not null)
            _changed(this);
    }

    public IRelayCommand Remove { get; }
}

public partial class TranslationViewModel : ViewModelBase
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly SpeechModelStore _models;
    private readonly Action _modelChanged;
    private readonly Func<Task> _releaseModel;
    private readonly Action _unloadChanged;
    private CancellationTokenSource? _download;
    private bool _building;

    public TranslationViewModel(
        AppSettings settings, SettingsStore store, SpeechModelStore models, Action modelChanged, Func<Task> releaseModel,
        Action? unloadChanged = null)
    {
        _unloadChanged = unloadChanged ?? (() => { });
        _glossaryText = string.Join(Environment.NewLine, settings.TranslationGlossary);
        _settings = settings;
        _store = store;
        _models = models;
        _modelChanged = modelChanged;
        _releaseModel = releaseModel;
        BuildOptions();
        _enabled = settings.TranslationEnabled ?? ModelInstalled;
        Localizer.Instance.LanguageChanged += (_, _) =>
        {
            BuildOptions();
            RefreshLabels();
        };
    }

    [ObservableProperty] private bool _enabled;

    partial void OnEnabledChanged(bool value)
    {
        _settings.TranslationEnabled = value;
        _store.Save(_settings);
        _modelChanged();
    }

    public ObservableCollection<VoiceModelOption> ModelOptions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModelInstalled), nameof(ShowDownload), nameof(ShowRemove), nameof(ModelStatus))]
    private VoiceModelOption? _selectedModel;

    public ObservableCollection<VoiceLanguageOption> LanguageOptions { get; } = [];

    public ObservableCollection<VoiceDeviceOption> DeviceOptions { get; } = [];

    [ObservableProperty] private VoiceDeviceOption? _selectedDevice;

    partial void OnSelectedDeviceChanged(VoiceDeviceOption? value)
    {
        if (_building || value is null || value.Value == _settings.TranslationDevice)
            return;
        _settings.TranslationDevice = value.Value;
        _store.Save(_settings);
    }

    [ObservableProperty] private VoiceLanguageOption? _selectedLanguage;

    public ObservableCollection<VoiceLanguageOption> BackOptions { get; } = [];

    [ObservableProperty] private VoiceLanguageOption? _selectedBack;

    partial void OnSelectedBackChanged(VoiceLanguageOption? value)
    {
        if (_building || value is null || value.Code == _settings.TranslationBack)
            return;
        _settings.TranslationBack = value.Code;
        _store.Save(_settings);
    }

    public ObservableCollection<TranslationStyleOption> StyleOptions { get; } = [];

    [ObservableProperty] private TranslationStyleOption? _selectedStyle;

    partial void OnSelectedStyleChanged(TranslationStyleOption? value)
    {
        if (_building || value is null || value.Value == _settings.TranslationStyle)
            return;
        _settings.TranslationStyle = value.Value;
        _store.Save(_settings);
    }

    public ObservableCollection<UnloadOption> UnloadOptions { get; } = [];

    [ObservableProperty] private UnloadOption? _selectedUnload;

    partial void OnSelectedUnloadChanged(UnloadOption? value)
    {
        if (_building || value is null || value.Value == _settings.TranslationUnloadAfter)
            return;
        _settings.TranslationUnloadAfter = value.Value;
        _store.Save(_settings);
        _unloadChanged();
    }

    [ObservableProperty] private string _glossaryText;

    partial void OnGlossaryTextChanged(string value)
    {
        _settings.TranslationGlossary = value
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        _store.Save(_settings);
    }

    public ObservableCollection<TranslationAppRule> AppRules { get; } = [];

    public bool HasAppRules => AppRules.Count > 0;

    public ObservableCollection<RunningApp> RunningApps { get; } = [];

    public bool CanPickRunningApps => Lapsus.Input.RunningApps.IsSupported;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddAppCommand))]
    private RunningApp? _selectedRunningApp;

    public void RefreshRunningApps()
    {
        if (!CanPickRunningApps)
            return;
        RunningApps.Clear();
        foreach (var app in Lapsus.Input.RunningApps.List())
            if (!_settings.TranslationAppTargets.ContainsKey(app.ProcessName))
                RunningApps.Add(app);
    }

    private bool CanAddApp() => SelectedRunningApp is not null;

    [RelayCommand(CanExecute = nameof(CanAddApp))]
    private void AddApp()
    {
        if (SelectedRunningApp is not { } app)
            return;
        _settings.TranslationAppTargets[app.ProcessName] = _settings.TranslationTarget;
        _store.Save(_settings);
        SelectedRunningApp = null;
        BuildAppRules();
        RefreshRunningApps();
    }

    private void BuildAppRules()
    {
        AppRules.Clear();
        foreach (var (process, code) in _settings.TranslationAppTargets.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            AppRules.Add(new TranslationAppRule(process, LanguageOptions, code,
                rule =>
                {
                    if (rule.Language.Code is { } language)
                    {
                        _settings.TranslationAppTargets[rule.Process] = language;
                        _store.Save(_settings);
                    }
                },
                rule =>
                {
                    _settings.TranslationAppTargets.Remove(rule.Process);
                    _store.Save(_settings);
                    BuildAppRules();
                }));
        OnPropertyChanged(nameof(HasAppRules));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDownload), nameof(ShowRemove))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand), nameof(RemoveCommand))]
    private bool _busy;

    [ObservableProperty] private bool _downloading;

    [ObservableProperty] private double _progress;

    [ObservableProperty] private string? _status;

    public SpeechModel Model => SelectedModel?.Model ?? TranslationModelCatalog.Find(null);

    public bool ModelInstalled => _models.IsInstalled(Model);

    public bool ShowDownload => !ModelInstalled && !Busy;

    public bool ShowRemove => ModelInstalled && !Busy;

    public string ModelStatus => ModelInstalled
        ? Localizer.Instance.Format("Translation_ModelReady", Model.DisplayName)
        : Localizer.Instance.Format("Translation_ModelMissing", Model.SizeMb);

    public string? ActiveModelPath => Enabled && ModelInstalled ? _models.PathFor(Model) : null;

    partial void OnSelectedModelChanged(VoiceModelOption? value)
    {
        if (_building || value is null || value.Model.Id == _settings.TranslationModelId)
            return;
        _settings.TranslationModelId = value.Model.Id;
        _store.Save(_settings);
        Status = null;
        _modelChanged();
    }

    partial void OnSelectedLanguageChanged(VoiceLanguageOption? value)
    {
        if (_building || value?.Code is not { } code)
            return;
        _settings.TranslationTarget = code;
        _store.Save(_settings);
    }

    [RelayCommand(CanExecute = nameof(CanChangeModel))]
    private async Task DownloadAsync()
    {
        Busy = true;
        Downloading = true;
        Status = null;
        Progress = 0;
        _download = new CancellationTokenSource();
        try
        {
            var progress = new Progress<double>(p => Dispatcher.UIThread.Post(() => Progress = p));
            await _models.DownloadAsync(Model, progress, _download.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Status = Localizer.Instance.Format("Voice_DownloadFailed", ex.Message);
        }
        finally
        {
            _download.Dispose();
            _download = null;
            Downloading = false;
            Busy = false;
            RefreshLabels();
            _modelChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanChangeModel))]
    private async Task RemoveAsync()
    {
        var model = Model;
        Busy = true;
        try
        {
            await _releaseModel().ConfigureAwait(true);
            _models.Remove(model);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Status = ex.Message;
        }
        finally
        {
            Busy = false;
        }
        RefreshLabels();
        _modelChanged();
    }

    private bool CanChangeModel() => !Busy;

    public void RefreshLabels()
    {
        OnPropertyChanged(nameof(ModelInstalled));
        OnPropertyChanged(nameof(ShowDownload));
        OnPropertyChanged(nameof(ShowRemove));
        OnPropertyChanged(nameof(ModelStatus));
    }

    private static string NameOf(string code, string english)
    {
        var name = VoiceViewModel.LanguageName(code);
        return string.Equals(name, code, StringComparison.OrdinalIgnoreCase) ? english : name;
    }

    private void BuildOptions()
    {
        _building = true;
        try
        {
            ModelOptions.Clear();
            foreach (var model in TranslationModelCatalog.Available)
                ModelOptions.Add(new VoiceModelOption(() => $"{model.DisplayName} — {model.SizeMb} MB", model));
            SelectedModel = ModelOptions.FirstOrDefault(o => o.Model.Id == _settings.TranslationModelId)
                            ?? ModelOptions[0];

            LanguageOptions.Clear();
            foreach (var (code, name) in TranslationLanguages.All.Select(l => (l.Code, Name: NameOf(l.Code, l.English)))
                         .OrderBy(l => l.Name, StringComparer.CurrentCulture))
                LanguageOptions.Add(new VoiceLanguageOption(() => name, code));
            SelectedLanguage = LanguageOptions.FirstOrDefault(o => o.Code == _settings.TranslationTarget)
                               ?? LanguageOptions.First(o => o.Code == "en");

            DeviceOptions.Clear();
            DeviceOptions.Add(new VoiceDeviceOption(Localizer.Instance["Voice_DeviceAuto"], ComputeDevicePreference.Auto));
            DeviceOptions.Add(new VoiceDeviceOption(Localizer.Instance["Model_DeviceCpu"], ComputeDevicePreference.Cpu));
            SelectedDevice = DeviceOptions.FirstOrDefault(o => o.Value == _settings.TranslationDevice) ?? DeviceOptions[0];

            BackOptions.Clear();
            var auto = Localizer.Instance["Translation_BackAuto"];
            BackOptions.Add(new VoiceLanguageOption(() => auto, null));
            foreach (var language in LanguageOptions)
                BackOptions.Add(language);
            SelectedBack = BackOptions.FirstOrDefault(o => o.Code == _settings.TranslationBack) ?? BackOptions[0];

            StyleOptions.Clear();
            StyleOptions.Add(new TranslationStyleOption(Localizer.Instance["Translation_StyleNeutral"], TranslationStyle.Neutral));
            StyleOptions.Add(new TranslationStyleOption(Localizer.Instance["Translation_StyleFormal"], TranslationStyle.Formal));
            StyleOptions.Add(new TranslationStyleOption(Localizer.Instance["Translation_StyleInformal"], TranslationStyle.Informal));
            SelectedStyle = StyleOptions.FirstOrDefault(o => o.Value == _settings.TranslationStyle) ?? StyleOptions[0];

            UnloadOptions.Clear();
            foreach (var value in Enum.GetValues<SpeechUnloadAfter>())
                UnloadOptions.Add(new UnloadOption(VoiceViewModel.UnloadName(value), value));
            SelectedUnload = UnloadOptions.First(o => o.Value == _settings.TranslationUnloadAfter);

            BuildAppRules();
        }
        finally
        {
            _building = false;
        }
    }
}
