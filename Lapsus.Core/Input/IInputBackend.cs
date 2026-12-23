using Lapsus.Core.Correction;
using Lapsus.Core.Layout;
using Lapsus.Core.Text;

namespace Lapsus.Core.Input;

public interface IInputBackend : IDisposable
{
    bool IsRunning { get; }

    int HotkeyVirtualKey { get; set; }

    void SetSelectionHotkey(SelectionAction action, int trigger);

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

    bool HotkeyCyclesLayout { get; set; }

    KeyboardLayout? PreferredLayout { get; set; }

    bool SkipPasswordFields { get; set; }

    void SetCorrector(IPhraseCorrector corrector);

    IReadOnlyList<LayoutCandidate> LayoutCandidates();

    void Start();

    void Stop();

    event EventHandler<CorrectionResult>? Corrected;

    event EventHandler<string>? Diagnostic;

    event EventHandler<bool>? Fixed;

    event EventHandler? AutoFixApplied;

    event EventHandler<string>? AutoFixRejected;

    // How a fix after Space ended, with its kind and odds: "taken typo 1.5"; never the words.
    event EventHandler<string>? FixCounted;
}
