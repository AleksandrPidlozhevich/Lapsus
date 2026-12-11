using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Text;

namespace Lapsus.Core.Input;

public interface IInputBackend : IDisposable
{
    bool IsRunning { get; }

    int HotkeyVirtualKey { get; set; }

    void SetSelectionHotkey(SelectionAction action, int trigger);

    // Hands the next shortcut the user presses to sink instead of the app, until it is captured or cancelled.
    void BeginHotkeyCapture(Action<HotkeyCaptureEvent> sink);

    void CancelHotkeyCapture();

    ITextTranslator? Translator { get; set; }

    event EventHandler<TranslationShownEventArgs>? TranslationShown;

    bool AutoMode { get; set; }

    bool AutoFixTypos { get; set; }

    WordPairs? Pairs { get; set; }

    // Rejections and choices the user made before; null learns nothing.
    ICorrectionMemory? Memory { get; set; }

    bool WordHints { get; set; }

    // The badge's text: a word hint, or "→ fix" for a fix offered instead of made; Tab takes either.
    event EventHandler<string?>? WordHintChanged;

    bool SwitchSystemLayout { get; set; }

    /// <summary>With nothing to correct, the hotkey still moves to the next installed layout.</summary>
    bool HotkeyCyclesLayout { get; set; }

    KeyboardLayout? PreferredLayout { get; set; }

    bool SkipPasswordFields { get; set; }

    void SetCorrector(IPhraseCorrector corrector);

    IReadOnlyList<LayoutCandidate> LayoutCandidates();

    void Start();

    void Stop();

    event EventHandler<CorrectionResult>? Corrected;

    event EventHandler<string>? Diagnostic;

    /// <summary>A correction landed, by hotkey, after Space or on a selection; true when it changed the layout.</summary>
    event EventHandler<bool>? Fixed;

    /// <summary>A word was fixed after Space, unasked.</summary>
    event EventHandler? AutoFixApplied;

    /// <summary>The user took an auto fix back; the argument is the word as typed.</summary>
    event EventHandler<string>? AutoFixRejected;
}
