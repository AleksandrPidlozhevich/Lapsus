using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Layout;
using Lapsus.Core.Text;
using Lapsus.Input.Dictation;
using Lapsus.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Input;

internal interface ITypingFocus
{
    bool IsEmpty { get; }
}

internal abstract partial class InputBackendBase<TFocus> : IInputBackend, IDictationHost
    where TFocus : struct, ITypingFocus, IEquatable<TFocus>
{

    private static readonly TimeSpan IdleWindow = TimeSpan.FromMinutes(1);

    private readonly TypingBuffer _buffer = new();

    private readonly ModifierTapDetector _tapDetector = new();

    private int _asyncCorrectionGeneration;

    private int _bufferGeneration;

    private int _neuralRewriteInFlight;

    // The request a model is working on; the next one, or a brain swap, cancels it so the model is free.
    private CancellationTokenSource? _modelRequest;

    private bool _selectionActionRunning;

    protected bool SelectionActionInProgress => _selectionActionRunning;

    protected List<InstalledLayout>? Layouts;

    private LayoutCorrectionCycle? _cycle;

    private int _committedLength;

    // Words ended by a space whose auto-correction is queued on the UI thread, oldest first.
    private readonly List<PendingAutoFix> _pendingAutoFixes = [];

    protected TFocus BufferOwner;

    private Script? _lineDirection;

    // Short words just before this one that auto mode passed over for want of a line direction; if this word
    // settles one, they are read again with it. Cleared by anything else that happens on the line.
    private readonly List<string> _skippedRun = [];

    protected InputBackendBase(IPhraseCorrector corrector, AppExclusions? excludedApps = null)
    {
        Corrector = corrector;

        ExcludedApps = excludedApps ?? new AppExclusions();
        _dictationChord = new DictationChordDetector(
            () => DictationHotkey, RaiseDictationHotkey, interrupted => RaiseDictationReleased(interrupted));
        _translateChord = new DictationChordDetector(
            () => DictationTranslateHotkey, RaiseTranslatedDictationHotkey,
            interrupted => RaiseDictationReleased(interrupted));
    }

    protected AppExclusions ExcludedApps { get; }

    protected IPhraseCorrector Corrector { get; private set; }

    public abstract bool IsRunning { get; }

    public int HotkeyVirtualKey { get; set; }

    private readonly SelectionTriggers _selectionTriggers = new();

    private readonly HotkeyRecorder _hotkeyRecorder = new();

    private readonly DictationChordDetector _dictationChord;

    private readonly DictationChordDetector _translateChord;

    public void SetSelectionHotkey(SelectionAction action, int trigger) => _selectionTriggers.Set(action, trigger);

    protected SelectionAction? SelectionActionFor(int trigger) => _selectionTriggers.For(trigger);

    protected SelectionAction? SelectionActionForKey(int key, HotkeyModifiers held, bool plainAllowed) =>
        _selectionTriggers.ForKey(key, held, plainAllowed);

    protected static bool TriggerMatches(int trigger, int key, HotkeyModifiers held, bool plainAllowed) =>
        SelectionTriggers.Matches(trigger, key, held, plainAllowed);

    protected bool IsCapturingHotkey => _hotkeyRecorder.IsActive;

    public void BeginHotkeyCapture(Action<HotkeyCaptureEvent> sink) => _hotkeyRecorder.Begin(sink);

    public void CancelHotkeyCapture() => _hotkeyRecorder.Cancel();

    // The platform hook calls this for every key event while IsCapturingHotkey; true swallows the event.
    protected bool FeedHotkeyCapture(int key, bool isDown, HotkeyKeyKind kind, HotkeyModifiers held) =>
        _hotkeyRecorder.Feed(key, isDown, kind, held);

    public ITextTranslator? Translator { get; set; }

    public event EventHandler<TranslationShownEventArgs>? TranslationShown;

    public bool AutoMode { get; set; }

    public bool AutoFixTypos { get; set; }

    public bool SwitchSystemLayout { get; set; }

    public bool HotkeyCyclesLayout { get; set; }

    public KeyboardLayout? PreferredLayout { get; set; }

    public abstract bool SkipPasswordFields { get; set; }

    public event EventHandler<CorrectionResult>? Corrected;

    public event EventHandler<string>? Diagnostic;

    public abstract void Start();

    public abstract void Stop();

    public virtual void Dispose()
    {
        Stop();
    }

    public void SetCorrector(IPhraseCorrector corrector)
    {
        Corrector = corrector;
        _cycle = null;
        _asyncCorrectionGeneration++;
        _modelRequest?.Cancel();
    }

    private CancellationTokenSource BeginModelRequest()
    {
        _modelRequest?.Cancel();
        _modelRequest = new CancellationTokenSource();
        return _modelRequest;
    }

    private void EndModelRequest(CancellationTokenSource request)
    {
        if (ReferenceEquals(_modelRequest, request))
            _modelRequest = null;
        request.Dispose();
    }

    public IReadOnlyList<LayoutCandidate> LayoutCandidates()
    {
        return InstalledLayoutCorrection.BuildCandidates(ReadLayouts().All);
    }

    protected abstract List<InstalledLayout> EnumerateLayouts();

    protected abstract InstalledLayout? FindActiveLayout(IReadOnlyList<InstalledLayout> layouts);

    protected abstract bool TryInject(int backspaces, string text);

    protected abstract void ApplyLayoutSwitch(KeyboardLayout? target, string? layoutId);

    protected abstract string ForegroundAppName();

    protected string? InputBlockedReason(bool passwords = true)
    {
        if (IsExcludedApp(out var process))
            return Localizer.Instance.Format("Diag_AppExcluded", process);

        return PlatformInputBlockedReason(passwords);
    }

    // passwords: false skips the password-field check (dictation reads nothing from the field).
    protected abstract string? PlatformInputBlockedReason(bool passwords);

    protected abstract string? ForegroundProcessName();

    protected bool IsExcludedApp(out string? process)
    {
        process = ForegroundProcessName();
        return ExcludedApps.Contains(process);
    }

    protected virtual string? TypingBlockedReason()
    {
        return InputBlockedReason();
    }

    // A selection travels through the clipboard, which a platform may allow where typing is held back.
    protected virtual string? SelectionBlockedReason()
    {
        return InputBlockedReason();
    }

    protected abstract Task<string?> CopySelectionAsync();

    protected abstract Task<bool> PasteTextAsync(string text);

    protected abstract Task RestoreClipboardAsync();

    protected abstract bool IsSameContainer(TFocus owner, TFocus focus);

    protected abstract bool IsStillFocused(TFocus ownerAtStart);

    // Electron drops the focused element on its own, in the middle of a word.
    protected virtual bool RetainBufferOnUnreadableFocus => false;

    protected void RaiseDiagnostic(string message)
    {
        Diagnostic?.Invoke(this, message);
    }

    protected void RaiseDiagnosticFormat(string key, params object[] args)
    {
        Diagnostic?.Invoke(this, Localizer.Instance.Format(key, args));
    }

    // defer is for a caller already on the UI thread inside an input callback: the correction must not run
    // before it returns. The platform hooks post the note themselves and run the correction inline,
    // still inside the epoch gate, so a stop cannot apply a stale double-tap afterwards.
    // at is when the key really moved: a posted note can land late, and two taps a second apart
    // that a busy UI thread delivers together must not read as a double tap.
    protected void NoteModifierKey(TapModifier modifier, bool isDown, bool defer = true, long? at = null)
    {
        if (_tapDetector.Note(modifier, isDown, at ?? Environment.TickCount64) is not { } tapped)
            return;

        var trigger = HotkeyTriggers.DoubleTap(tapped);
        Action? apply = null;
        if (trigger == HotkeyVirtualKey)
            apply = ApplyCorrection;
        else if (SelectionActionFor(trigger) is { } action)
            apply = () => _ = ApplySelectionActionAsync(action);
        else if (trigger == DictationHotkey || trigger == DictationTranslateHotkey)
            apply = () =>
            {
                if (trigger == DictationHotkey)
                    RaiseDictationHotkey();
                else
                    RaiseTranslatedDictationHotkey();
                RaiseDictationReleased();
            };

        if (apply is null)
            return;

        if (defer)
            Dispatcher.UIThread.Post(apply);
        else
            apply();
    }

    protected void NoteNonModifierInput()
    {
        _tapDetector.NoteOtherInput();
    }

    protected void ResetTypingBuffer()
    {
        CancelTranslation();
        _dictated = null;
        _bufferGeneration++;
        _buffer.Reset();
        _pendingAutoFixes.Clear();
        _lastAutoFix = null;
        _recentFix = null;
        DropOffer(declined: false);
        SettleCycle();
        _cycle = null;
        _committedLength = 0;
        _lineDirection = null;
        _skippedRun.Clear();
        _atWordStart = true;
        _layoutChangedMidWord = false;
        UpdateWordHint();
    }

    protected void EndCorrectionCycle()
    {
        if (_cycle is null)
            return;

        SettleCycle();
        _cycle = null;
        _committedLength = _buffer.Length;
    }

    protected void DropTypingBufferIfIdle()
    {
        if (_buffer.DropIfIdle(IdleWindow))
            ResetTypingBuffer();
    }

    protected void BackspaceTypingBuffer(bool withModifier = false)
    {
        CancelTranslation();
        if (withModifier)
        {
            EraseFromRecentFix(wholeWord: true);
            ResetTypingBuffer();
            return;
        }

        EraseFromRecentFix(wholeWord: false);
        BackspaceIntoOffer();

        if (_lastAutoFix is { } rejected)
        {
            _lastAutoFix = null;
            if (_buffer.Segment.EndsWith(rejected.Applied, StringComparison.Ordinal))
                Dispatcher.UIThread.Post(() => UndoAutoFix(rejected));
        }

        _bufferGeneration++;
        _buffer.Backspace();
        TrimPendingAutoFixes();
        _committedLength = Math.Min(_committedLength, _buffer.Length);

        _atWordStart = !_buffer.EndsInsideChunk;
        if (_atWordStart)
            _layoutChangedMidWord = false;
        UpdateWordHint();
    }

    protected void ClearTypingContext(TFocus newOwner)
    {
        _erasedFix = null;
        ResetTypingBuffer();
        BufferOwner = newOwner;
    }

    protected bool ApplyFocusSnapshot(TFocus focus, bool isTransient)
    {
        if (focus.IsEmpty)
        {
            if (_neuralRewriteInFlight > 0)
                return true;

            // A failed read is not the user leaving the field. Electron drops the focused
            // element while it rebuilds the accessibility tree between keystrokes.
            if (RetainBufferOnUnreadableFocus && (_buffer.Length > 0 || _cycle is not null))
                return false;

            if (_buffer.Length > 0 || _cycle is not null || !BufferOwner.IsEmpty)
                ClearTypingContext(default);
            return true;
        }

        if (isTransient)
            return false;

        if (BufferOwner.IsEmpty)
        {
            BufferOwner = focus;
            return false;
        }

        if (BufferOwner.Equals(focus))
            return false;

        if (IsSameContainer(BufferOwner, focus))
        {
            BufferOwner = focus;
            return false;
        }

        if (_neuralRewriteInFlight > 0)

            return true;

        ClearTypingContext(focus);
        return true;
    }

    protected void AppendCapturedText(ReadOnlySpan<char> text)
    {
        foreach (var ch in text)
            AppendCapturedChar(ch);
    }

    protected void NoteKeystrokeLayout(long layoutToken)
    {
        if (_atWordStart)
        {
            _wordLayoutToken = layoutToken;
            _layoutChangedMidWord = false;
            return;
        }

        if (layoutToken != _wordLayoutToken)
            _layoutChangedMidWord = true;
    }

    private long _wordLayoutToken;
    private bool _layoutChangedMidWord;
    private bool _atWordStart = true;

    // Asked on Space only, and not at all while no app has been set to hotkey-only.
    private bool AutoFixOffHere()
    {
        var off = ExcludedApps.AutoFixOff;
        return !off.IsEmpty && off.Contains(ForegroundProcessName());
    }

    protected void AppendCapturedChar(char ch)
    {
        CancelTranslation();
        // A word ends here: a correction of the last dictation is now whole.
        if (char.IsControl(ch) || char.IsWhiteSpace(ch) || char.IsPunctuation(ch))
            LearnFromCorrection();

        // Enter must ResetTypingBuffer (not buffer alone), or leftover _committedLength blinds the next line.
        NoteKeyForOffer(ch);
        if (_recentFix is { } recent)
            recent.Tail += ch;

        if (char.IsControl(ch))
        {
            if (Pairs is { } learner && _pendingAutoFixes.Count == 0 && !AutoFixOffHere())
                LearnKeptWords(learner, _buffer.Segment);
            ResetTypingBuffer();
            return;
        }

        _lastAutoFix = null;

        // Keystrokes typed after a queued word's space are its tail; its correction rewrites the word and the tail.
        foreach (var pending in _pendingAutoFixes)
            pending.Tail += ch;

        if ((AutoMode || AutoFixTypos) && Corrector.SupportsAutoMode && ch == ' ' && !_layoutChangedMidWord &&
            !AutoFixOffHere())
        {
            var completed = _buffer.CurrentChunk;
            if (completed.Length > 0 && completed.Length <= _buffer.Length - _committedLength)
            {
                var pending = new PendingAutoFix(completed, BufferOwner);
                _pendingAutoFixes.Add(pending);
                Dispatcher.UIThread.Post(() => QueueAutoCorrect(pending));
            }
        }

        if (ch == ' ' && Pairs is { } pairs && _pendingAutoFixes.Count == 0 && !AutoFixOffHere())
            LearnPair(pairs);

        _bufferGeneration++;
        _buffer.Append(ch);

        _atWordStart = char.IsWhiteSpace(ch);
        if (_atWordStart)
            _layoutChangedMidWord = false;
        UpdateWordHint();
    }

    protected void ApplyCorrection()
    {
        if (TypingBlockedReason() is { } blocked)
        {
            RaiseDiagnostic(blocked);
            return;
        }

        if (UndoDictation())
            return;

        // The hotkey right after an offered fix takes it, as Tab does; once the next word is under way it is that
        // word's hotkey, and the offer goes.
        if (_offer is { Tail.Length: 0 } offer)
        {
            AcceptOffer(offer);
            return;
        }

        DropOffer(declined: false);

        _lastAutoFix = null;
        _lineDirection = null;
        _skippedRun.Clear();

        DropTypingBufferIfIdle();

        var segment = _buffer.Segment[Math.Min(_committedLength, _buffer.Length)..];
        if (string.IsNullOrWhiteSpace(segment))
        {
            if (!CycleSystemLayout())
                RaiseDiagnosticFormat("Diag_Empty", ForegroundAppName());
            return;
        }

        if (!Corrector.IsReady)
        {
            RaiseDiagnostic(Localizer.Instance[Corrector.PreferAsync ? "Diag_NoModel" : "Diag_NoDictionaries"]);
            return;
        }

        if (_cycle is not null && _cycle.MatchesCurrentText(segment))
        {
            var next = _cycle.MoveNext();
            ApplyHotkeyStep(segment, next.Text, next.TargetLayout, next.TargetLayoutId, _cycle.OriginalLayout);
            return;
        }

        if (Corrector.PreferAsync)
        {
            PendingNeuralRewrite = ApplyNeuralCorrectionAsync(segment);
            return;
        }

        LayoutCorrectionCycle? cycle;
        try
        {
            cycle = StartCorrectionCycle(segment);
        }
        catch (Exception ex)
        {
            // Sync brains run in the hook callback; an exception escaping kills process keyboard input.
            RaiseDiagnosticFormat("Diag_CorrectionFailed", ex.Message);
            return;
        }

        if (cycle is null)
        {
            if (!CycleSystemLayout())
                RaiseDiagnosticFormat("Diag_NoChange", segment);
            return;
        }

        _cycle = cycle;
        var current = cycle.Current;
        if (ApplyHotkeyStep(segment, current.Text, current.TargetLayout, current.TargetLayoutId, cycle.OriginalLayout))
            RaiseFixed(current.TargetLayout, current.TargetLayoutId);
    }

    internal Task? PendingNeuralRewrite { get; private set; }

    private async Task ApplyNeuralCorrectionAsync(string segment)
    {
        var generation = ++_asyncCorrectionGeneration;
        var bufferAtStart = _bufferGeneration;
        var ownerAtStart = BufferOwner;
        var request = BeginModelRequest();
        var hints = new CorrectionHints(Cancellation: request.Token);
        _neuralRewriteInFlight++;
        (PhraseCorrection Phrase, InstalledLayout? Source) result;
        try
        {
            // Snapshot layouts before hopping off the UI thread; Layouts is UI-thread state.
            var layouts = ReadLayouts();
            result = await Task.Run(
                () => (CorrectWith(segment, layouts.Active, layouts.All, hints), layouts.Active))
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A newer request replaced this one; it reports for both.
            return;
        }
        catch (Exception ex)
        {
            RaiseDiagnosticFormat("Diag_NeuralFailed", ex.Message);
            return;
        }
        finally
        {
            _neuralRewriteInFlight--;
            EndModelRequest(request);
        }

        if (generation != _asyncCorrectionGeneration)
            return;

        if (!IsStillFocused(ownerAtStart))
        {
            RaiseDiagnosticFormat("Diag_FocusChanged", ForegroundAppName());
            return;
        }

        if (bufferAtStart != _bufferGeneration)
        {
            RaiseDiagnosticFormat("Diag_BufferChanged", segment);
            return;
        }

        var phrase = result.Phrase;
        if (!phrase.Changed)
        {
            if (!CycleSystemLayout())
                RaiseDiagnosticFormat("Diag_NoChange", segment);
            return;
        }

        _cycle = null;
        if (!ApplyRenderedText(segment, phrase.Corrected))
            return;

        if (result.Source is { } source)
            _cycle = LayoutCorrectionCycle.StartFromAnswer(
                segment, phrase, source, ReadLayouts().All, Corrector);

        RaiseCorrected(segment, phrase.Corrected, result.Source?.Target, phrase.TargetLayout);
        SwitchLayoutOnHotkey(phrase.TargetLayout, phrase.TargetLayoutId);
        RaiseFixed(phrase.TargetLayout, phrase.TargetLayoutId);
    }

    // Hotkey with nothing to fix: step to the next installed layout (ru → uk → ru with two of them).
    private bool CycleSystemLayout()
    {
        if (!HotkeyCyclesLayout)
            return false;

        var (active, all) = ReadLayouts();
        if (active is null || all.Count < 2)
            return false;

        var at = 0;
        while (at < all.Count - 1 && all[at].LayoutId != active.LayoutId)
            at++;

        var next = all[(at + 1) % all.Count];
        ApplyLayoutSwitch(next.Target, next.LayoutId);
        return true;
    }

    private void SwitchLayoutIfRequested(KeyboardLayout? target, string? layoutId)
    {
        if (SwitchSystemLayout && (target is not null || !string.IsNullOrEmpty(layoutId)))
            ApplyLayoutSwitch(target, layoutId);
    }

    private void SwitchLayoutOnHotkey(KeyboardLayout? target, string? layoutId)
    {
        if (target is not null || !string.IsNullOrEmpty(layoutId))
            ApplyLayoutSwitch(target, layoutId);
    }

    private bool ApplyHotkeyStep(
        string currentText, string rendered, KeyboardLayout? target, string? layoutId, KeyboardLayout? from)
    {
        // Text first: a failed injection (e.g. a Mac app that refuses the synthetic keys) must not
        // leave the system layout switched while the text stays wrong, as every other caller already does.
        if (!string.Equals(currentText, rendered, StringComparison.Ordinal)
            && !ApplyRenderedText(currentText, rendered))
            return false;

        SwitchLayoutOnHotkey(target, layoutId);

        RaiseCorrected(currentText, rendered, from, target);
        return true;
    }

    private void RaiseCorrected(string original, string corrected, KeyboardLayout? from, KeyboardLayout? to)
    {

        Corrected?.Invoke(this, new CorrectionResult(original, corrected, 1.0, true, from, to ?? from));
    }

    private bool ApplyRenderedText(string currentText, string rendered)
    {
        if (!TryInject(currentText.Length, rendered))
            return false;

        _bufferGeneration++;
        if (!_buffer.TryReplaceTrailing(currentText, rendered))
            ResetTypingBuffer();

        return true;
    }

    private (InstalledLayout? Active, IReadOnlyList<InstalledLayout> All) ReadLayouts()
    {
        var active = ActiveInstalledLayout();
        return (active, Layouts ?? []);
    }

    private PhraseCorrection CorrectWith(
        string text, InstalledLayout? active, IReadOnlyList<InstalledLayout> all, CorrectionHints hints = default)
    {
        return active is null
            ? new PhraseCorrection(text, text, false, null)
            : InstalledLayoutCorrection.Correct(Corrector, text, active, all, PreferredLayout, hints);
    }

    private PhraseCorrection TryCorrectInstalled(string text, CorrectionHints hints, out InstalledLayout? source)
    {
        var (active, all) = ReadLayouts();
        source = active;
        return CorrectWith(text, active, all, hints);
    }

    private LayoutCorrectionCycle? StartCorrectionCycle(string segment)
    {
        var source = ActiveInstalledLayout();
        return source is null
            ? null
            : WithUsersChoice(LayoutCorrectionCycle.Start(Corrector, segment, source, Layouts!, PreferredLayout), segment);
    }

    private LayoutCorrectionCycle? WithUsersChoice(LayoutCorrectionCycle? cycle, string segment)
    {
        if (cycle is not null && Memory?.ChoiceFor(segment.Trim()) is { } choice)
            cycle.Prefer(choice.Text);
        return cycle;
    }

    // Ctrl+Z (⌘Z) right after a fix made after Space: the app takes it back itself, Lapsus only notes the no.
    protected void NoteUndoShortcut()
    {
        if (_lastAutoFix is { } fix && _buffer.Segment.EndsWith(fix.Applied, StringComparison.Ordinal))
            RejectFix(fix.Word);
    }

    private InstalledLayout? ActiveInstalledLayout()
    {
        Layouts ??= EnumerateLayouts();
        if (Layouts.Count == 0)
            return null;

        if (FindActiveLayout(Layouts) is { } known)
            return known;

        Layouts = EnumerateLayouts();
        return Layouts.Count == 0 ? null : FindActiveLayout(Layouts);
    }
}
