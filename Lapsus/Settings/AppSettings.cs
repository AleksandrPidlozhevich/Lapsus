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

    public bool AutoMode { get; set; }

    public bool AutoFixTypos { get; set; }

    public bool SwitchSystemLayout { get; set; }

    public bool HotkeyCyclesLayout { get; set; }

    public bool RunAtStartup { get; set; }

    public KeyboardLayout? PreferredLayout { get; set; }

    public bool SkipPasswordFields { get; set; } = true;

    // What the input backend is told: with correction on a server, password fields are skipped whatever the
    // user set, or what is typed into them would leave this computer.
    public bool SkipsPasswordFields() => SkipPasswordFields || (NeuralCorrectionEnabled && NeuralServer.UseServer);

    public bool ShowLayoutIndicator { get; set; }

    // Windows: capture is off while a Direct3D application owns the whole screen.
    public bool PauseInGames { get; set; } = true;

    // The badge flashes at the caret when a word is fixed after Space.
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

    public ServerConnection NeuralServer { get; set; } = new();

    public DateOnly? OrganizationDetectedOn { get; set; }

    // macOS: the first-launch explanation of what Lapsus reads was answered (OnboardingWindow).
    public bool OnboardingDone { get; set; }

    public bool DictationEnabled { get; set; }

    public int DictationHotkey { get; set; } = DictationChord;

    // Held while speaking, tapped for hands-free. Two modifiers next to each other at the bottom left, which do
    // nothing on their own: Ctrl+Win on Windows, ⌃⌥ on a Mac.
    public static int DictationChord => HotkeyCombo.Encode(0,
        HotkeyModifiers.Control | (OperatingSystem.IsMacOS() ? HotkeyModifiers.Alt : HotkeyModifiers.Meta));

    public bool DictationSounds { get; set; } = true;

    public bool DictationShowButton { get; set; } = true;
    
    public int? DictationButtonX { get; set; }
    public int? DictationButtonY { get; set; }

    public string SpeechModelId { get; set; } = Speech.SpeechModelCatalog.DefaultId;

    [JsonConverter(typeof(JsonStringEnumConverter<SpeechUnloadAfter>))]
    public SpeechUnloadAfter SpeechUnloadAfter { get; set; } = SpeechUnloadAfter.Min5;

    // Separate from ComputeDevice: voice typing works with neural correction off. Auto takes a GPU when there is one.
    [JsonConverter(typeof(JsonStringEnumConverter<ComputeDevicePreference>))]
    public ComputeDevicePreference DictationDevice { get; set; } = ComputeDevicePreference.Auto;

    public ServerConnection DictationServer { get; set; } = new();

    // Null picks among the installed layouts' languages.
    public string? DictationLanguage { get; set; }

    public bool KeepEnglishTermsLatin { get; set; } = true;

    // "запятая", "question mark" said aloud are written as the mark.
    public bool DictationSpokenPunctuation { get; set; } = true;

    // Drops hesitation fillers ("э", "эм", "uh", "um") from the recognised text.
    public bool DictationRemoveFillers { get; set; }

    // The recording device by name (WinMM product name); null is the system default.
    public string? MicrophoneName { get; set; }

    // "Term" or "Term|how it sounds|…", one per entry.
    public string[] DictationGlossary { get; set; } = [];

    public string? AnnouncedUpdateVersion { get; set; }

    public string[] ExcludedWords { get; set; } = [];

    public string[] ExcludedApps { get; set; } = [];

    // Apps where the fix after Space is off but the hotkey works.
    public string[] AutoFixOffApps { get; set; } = [];

    // How many times each word's auto fix was taken back with Backspace (AutoFixRejections).
    public Dictionary<string, int> RejectedAutoFixes { get; set; } = [];

    // Languages whose missing dictionary was already announced from the tray.
    public string[] SuggestedDictionaries { get; set; } = [];
}

public sealed class ServerConnection
{
    public bool UseServer { get; set; }

    public string Url { get; set; } = "";

    public string Model { get; set; } = "";

    // SettingsStore.SealKey form. Never exported: it would not open on another computer, or leak where it would.
    public string Key { get; set; } = "";

    private sealed record Parsed(bool UseServer, string Url, string Model, string Key, ServerTarget? Target);

    private Parsed? _parsed;

    // Asked on every word: the parse and the unsealed key are kept until a field changes. One reference, so a
    // reader on another thread never sees half an update.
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
        // A key that would not open (a keychain locked just then) is asked again next time, not kept as empty.
        if (key.Length > 0 || Key.Length == 0)
            _parsed = new Parsed(UseServer, Url, Model, Key, target);
        return target;
    }
}
