using Lapsus.Core.Input;
using Lapsus.Core.Layout;
using Lapsus.Core.Models;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Lapsus.Settings;

public sealed class AppSettings
{
    public bool Enabled { get; set; } = true;

    public int HotkeyVirtualKey { get; set; } = 0x13;

    public int SelectionHotkeyVirtualKey { get; set; } = 0x91;

    public int CaseHotkeyVirtualKey { get; set; }

    public int TransliterateHotkeyVirtualKey { get; set; }

    public int ReverseRtlHotkeyVirtualKey { get; set; }

    public int GlossaryHotkeyVirtualKey { get; set; }

    public int TranslateHotkeyVirtualKey { get; set; }

    public int ShowTranslationHotkeyVirtualKey { get; set; }

    // null in settings saved before the switch existed: on for those who had downloaded a model
    public bool? TranslationEnabled { get; set; }

    public string TranslationModelId { get; set; } = Translation.TranslationModelCatalog.DefaultId;

    public string TranslationTarget { get; set; } = "en";

    public ComputeDevicePreference TranslationDevice { get; set; } = ComputeDevicePreference.Auto;

    public string? TranslationBack { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<Lapsus.Core.Text.TranslationStyle>))]
    public Lapsus.Core.Text.TranslationStyle TranslationStyle { get; set; }

    public string[] TranslationGlossary { get; set; } = [];

    public Dictionary<string, string> TranslationAppTargets { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter<SpeechUnloadAfter>))]
    public SpeechUnloadAfter TranslationUnloadAfter { get; set; } = SpeechUnloadAfter.Min15;

    public bool AutoMode { get; set; }

    public bool AutoFixTypos { get; set; }

    public bool LearnWordPairs { get; set; }

    public bool WordHints { get; set; }

    public bool SwitchSystemLayout { get; set; }

    public bool HotkeyCyclesLayout { get; set; }

    public bool RunAtStartup { get; set; }

    public KeyboardLayout? PreferredLayout { get; set; }

    public bool SkipPasswordFields { get; set; } = true;

    public bool SkipsPasswordFields() => SkipPasswordFields || (NeuralCorrectionEnabled && NeuralServer.UseServer);

    // old JSON name, keeps existing settings
    [JsonPropertyName("ShowLayoutIndicator")]
    public bool ShowLayoutBadge { get; set; }

    public bool PauseInGames { get; set; } = true;

    public bool AutoFixSignal { get; set; } = true;

    public bool StatsShowVoice { get; set; }

    public bool StatsAllTime { get; set; }

    public string InterfaceLanguage { get; set; } = "en";

    public AppThemePreference ThemePreference { get; set; } = AppThemePreference.Dark;

    public double UiScale { get; set; } = 1;

    public bool NeuralCorrectionEnabled { get; set; }

    public bool PlainLayoutSwitch { get; set; }

    public string? SelectedModelId { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<ComputeDevicePreference>))]
    public ComputeDevicePreference ComputeDevice { get; set; } = ComputeDevicePreference.Auto;

    [JsonConverter(typeof(JsonStringEnumConverter<SpeechUnloadAfter>))]
    public SpeechUnloadAfter NeuralUnloadAfter { get; set; } = SpeechUnloadAfter.Min15;

    public ServerConnection NeuralServer { get; set; } = new();

    public DateOnly? OrganizationDetectedOn { get; set; }

    public bool OnboardingDone { get; set; }

    public bool DictationEnabled { get; set; }

    public int DictationHotkey { get; set; } = DictationChord;

    public int DictationTranslateHotkey { get; set; }

    public static int DictationChord => HotkeyCombo.Encode(0,
        HotkeyModifiers.Control | (OperatingSystem.IsMacOS() ? HotkeyModifiers.Alt : HotkeyModifiers.Meta));

    public bool DictationSounds { get; set; } = true;

    public bool DictationShowButton { get; set; } = true;
    
    public int? DictationButtonX { get; set; }
    public int? DictationButtonY { get; set; }

    public string SpeechModelId { get; set; } = Speech.SpeechModelCatalog.DefaultId;

    [JsonConverter(typeof(JsonStringEnumConverter<SpeechUnloadAfter>))]
    public SpeechUnloadAfter SpeechUnloadAfter { get; set; } = SpeechUnloadAfter.Min5;

    [JsonConverter(typeof(JsonStringEnumConverter<ComputeDevicePreference>))]
    public ComputeDevicePreference DictationDevice { get; set; } = ComputeDevicePreference.Auto;

    public ServerConnection DictationServer { get; set; } = new();

    public string? DictationLanguage { get; set; }

    public bool KeepEnglishTermsLatin { get; set; } = true;

    public bool DictationSpokenPunctuation { get; set; } = true;

    public bool DictationRemoveFillers { get; set; }

    public string? MicrophoneName { get; set; }

    // "Term" or "Term|how it sounds|…"
    public string[] DictationGlossary { get; set; } = [];

    public string? AnnouncedUpdateVersion { get; set; }

    public string[] ExcludedWords { get; set; } = [];

    public string[] AutoExcludedWords { get; set; } = [];

    public string[] ExcludedApps { get; set; } = [];

    public string[] AutoFixOffApps { get; set; } = [];

    public Dictionary<string, int> RejectedAutoFixes { get; set; } = [];

    public bool ExcludeRejectedWords { get; set; } = true;

    public int RejectionsToExclude { get; set; } = 3;

    // The reading the user picked in the hotkey's circle instead of the first one offered, per word.
    public Dictionary<string, ChosenReadingSetting> ChosenReadings { get; set; } = [];

    public string[] SuggestedDictionaries { get; set; } = [];
}

public sealed class ChosenReadingSetting
{
    public string Text { get; set; } = string.Empty;

    public string? LayoutId { get; set; }

    public int Count { get; set; }
}

public sealed class ServerConnection
{
    public bool UseServer { get; set; }

    public string Url { get; set; } = "";

    public string Model { get; set; } = "";

    public string Key { get; set; } = "";

    private sealed record Parsed(bool UseServer, string Url, string Model, string Key, ServerTarget? Target);

    private Parsed? _parsed;

    public ServerTarget? Target()
    {
        var parsed = _parsed;
        if (parsed is not null && parsed.UseServer == UseServer && parsed.Url == Url && parsed.Model == Model
            && parsed.Key == Key)
            return parsed.Target;

        if (!UseServer || ServerEndpoint.TryParse(Url, out var root) != ServerEndpointError.None)
        {
            _parsed = new Parsed(UseServer, Url, Model, Key, null);
            return null;
        }

        var key = SettingsStore.UnsealKey(Key);
        var target = new ServerTarget(root!, Model.Trim(), key);
        if (key.Length > 0 || Key.Length == 0)
            _parsed = new Parsed(UseServer, Url, Model, Key, target);
        return target;
    }
}
