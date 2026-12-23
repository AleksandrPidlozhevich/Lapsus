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

    private CancellationTokenSource? _modelRequest;

    private bool _selectionActionRunning;

    protected bool SelectionActionInProgress => _selectionActionRunning;

    protected List<InstalledLayout>? Layouts;

    private LayoutCorrectionCycle? _cycle;

    private int _committedLength;

    private readonly List<PendingAutoFix> _pendingAutoFixes = [];

    protected TFocus BufferOwner;

    private Script? _lineDirection;

    private readonly List<string> _skippedRun = [];

    // Words of this line the user turned back to what was typed: no evidence of a forgotten layout.
    private readonly HashSet<string> _restored = new(StringComparer.Ordinal);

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

    protected virtual Task<bool> ReplaceTypedAsync(int backspaces, string text) =>
        Task.FromResult(TryInject(backspaces, text));

    protected abstract void ApplyLayoutSwitch(KeyboardLayout? target, string? layoutId);

    protected abstract string ForegroundAppName();

    protected string? InputBlockedReason(bool passwords = true, bool ime = true)
    {
        if (IsExcludedApp(out var process))
            return Localizer.Instance.Format("Diag_AppExcluded", process);

        return PlatformInputBlockedReason(passwords, ime);
    }

    protected abstract string? PlatformInputBlockedReason(bool passwords, bool ime);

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

    // an input method only matters while typing; selection actions copy and paste, so they work under it
    protected virtual string? SelectionBlockedReason()
    {
        return InputBlockedReason(ime: false);
    }

    protected virtual Task SettleFocusChecksAsync() => Task.CompletedTask;

    protected abstract Task<string?> CopySelectionAsync();

    protected virtual Task<bool> SelectionIsReadOnlyAsync() => Task.FromResult(false);

    protected abstract Task<bool> PasteTextAsync(string text);

    protected virtual Task<bool> PasteLandedAsync() => Task.FromResult(true);

    protected abstract Task RestoreClipboardAsync();

    protected abstract bool IsSameContainer(TFocus owner, TFocus focus);

    protected abstract bool IsStillFocused(TFocus ownerAtStart);

    protected virtual bool RetainBufferOnUnreadableFocus => false;

    protected void RaiseDiagnostic(string message)
    {
        Diagnostic?.Invoke(this, message);
    }

    protected void RaiseDiagnosticFormat(string key, params object[] args)
    {
        Diagnostic?.Invoke(this, Localizer.Instance.Format(key, args));
    }

    // at is when the key really moved: a busy UI thread can deliver two taps a second apart together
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
        DropOffer();
        SettleCycle();
        _cycle = null;
        _committedLength = 0;
        _lineDirection = null;
        _skippedRun.Clear();
        _restored.Clear();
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

            // Electron drops the focused element while rebuilding its accessibility tree; not the user leaving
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

    private bool AutoFixOffHere()
    {
        var off = ExcludedApps.AutoFixOff;
        return !off.IsEmpty && off.Contains(ForegroundProcessName());
    }

    protected void AppendCapturedChar(char ch)
    {
        CancelTranslation();
        if (char.IsControl(ch) || char.IsWhiteSpace(ch) || char.IsPunctuation(ch))
            LearnFromCorrection();

        // Enter needs ResetTypingBuffer, not the buffer alone, or leftover _committedLength blinds the next line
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

        if (QueueBehindHotkeyReplace())
            return;

        // The hotkey right after an offered fix takes it, as Tab does; once the next word is under way it is that
        // word's hotkey, and the offer goes.
        if (_offer is { Tail.Length: 0 } offer)
        {
            AcceptOffer(offer);
            return;
        }

        DropOffer();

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
            _ = ApplyHotkeyStepAsync(segment, next.Text, next.TargetLayout, next.TargetLayoutId, _cycle.OriginalLayout);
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
            // sync brains run in the hook callback; an escaping exception kills keyboard input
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
        _ = ApplyFirstStepAsync(segment, cycle.Current, cycle.OriginalLayout);
    }

    private async Task ApplyFirstStepAsync(string segment, LayoutCycleOption current, KeyboardLayout? from)
    {
        if (await ApplyHotkeyStepAsync(segment, current.Text, current.TargetLayout, current.TargetLayoutId, from)
                .ConfigureAwait(true))
            RaiseFixed(current.TargetLayout, current.TargetLayoutId);
    }

    internal Task? PendingNeuralRewrite { get; private set; }

    private async Task ApplyNeuralCorrectionAsync(string segment)
    {
        var generation = ++_asyncCorrectionGeneration;
        var bufferAtStart = _bufferGeneration;
        var ownerAtStart = BufferOwner;
        var request = BeginModelRequest();
        var hints = new CorrectionHints(Cancellation: request.Token, Pressed: true);
        _neuralRewriteInFlight++;
        (PhraseCorrection Phrase, InstalledLayout? Source) result;
        try
        {
            var layouts = ReadLayouts();
            result = await Task.Run(
                () => (CorrectWith(segment, layouts.Active, layouts.All, hints), layouts.Active))
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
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
        if (!await ApplyRenderedTextAsync(segment, phrase.Corrected).ConfigureAwait(true))
            return;

        if (result.Source is { } source)
            _cycle = LayoutCorrectionCycle.StartFromAnswer(
                segment, phrase, source, ReadLayouts().All, Corrector);

        RaiseCorrected(segment, phrase.Corrected, result.Source?.Target, phrase.TargetLayout);
        SwitchLayoutOnHotkey(phrase.TargetLayout, phrase.TargetLayoutId);
        RaiseFixed(phrase.TargetLayout, phrase.TargetLayoutId);
    }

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

    private async Task<bool> ApplyHotkeyStepAsync(
        string currentText, string rendered, KeyboardLayout? target, string? layoutId, KeyboardLayout? from)
    {
        // text first: a failed injection must not leave the layout switched
        if (!string.Equals(currentText, rendered, StringComparison.Ordinal)
            && !await ApplyRenderedTextAsync(currentText, rendered).ConfigureAwait(true))
            return false;

        SwitchLayoutOnHotkey(target, layoutId);

        RaiseCorrected(currentText, rendered, from, target);
        return true;
    }

    private void RaiseCorrected(string original, string corrected, KeyboardLayout? from, KeyboardLayout? to)
    {

        Corrected?.Invoke(this, new CorrectionResult(original, corrected, 1.0, true, from, to ?? from));
    }

    // a paste-based replace takes a moment; the next press waits for it so two pastes never overlap
    private bool QueueBehindHotkeyReplace()
    {
        if (_typedQueue.IsCompleted)
            return false;

        _ = RetryAfter(_typedQueue);
        return true;

        async Task RetryAfter(Task pending)
        {
            await pending.ConfigureAwait(true);
            ApplyCorrection();
        }
    }

    private async Task<bool> ApplyRenderedTextAsync(string currentText, string rendered)
    {
        if (!await QueueTypedReplace(currentText.Length, rendered).ConfigureAwait(true))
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
