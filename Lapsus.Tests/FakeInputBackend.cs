using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Layout;
using Lapsus.Core.Text;
using Lapsus.Input;

namespace Lapsus.Tests;

internal readonly record struct FakeFocus(int Container, int Element) : ITypingFocus
{
    public bool IsEmpty => Container == 0;
}

internal sealed class FakeInputBackend(IPhraseCorrector corrector, AppExclusions? excludedApps = null)
    : InputBackendBase<FakeFocus>(corrector, excludedApps)
{
    private readonly bool _onUiThread = UiThread.BindToThisThread();

    public static readonly InstalledLayout En = new(
        "en-US", 1, Script.Latin, "en", KeyboardLayout.En, BundledKeyboardMaps.En);

    public static readonly InstalledLayout Uk = new(
        "uk-UA", 2, Script.Cyrillic, "uk", KeyboardLayout.Uk, BundledKeyboardMaps.Uk);

    public static readonly InstalledLayout Ru = new(
        "ru-RU", 3, Script.Cyrillic, "ru", KeyboardLayout.Ru, BundledKeyboardMaps.Ru);

    public static readonly InstalledLayout Ko = new(
        "ko-KR", 4, Script.Hangul, "ko", KeyboardLayout.Ko, BundledKeyboardMaps.Ko);

    public static readonly InstalledLayout El = new(
        "el-GR", 5, Script.Greek, "el", KeyboardLayout.El, BundledKeyboardMaps.El);

    public static readonly InstalledLayout He = new(
        "he-IL", 6, Script.Hebrew, "he", KeyboardLayout.He, BundledKeyboardMaps.He);

    public static readonly InstalledLayout Ar = new(
        "ar-SA", 7, Script.Arabic, "ar", KeyboardLayout.Ar, BundledKeyboardMaps.Ar);

    // The answer of a scripted corrector, on the layout that types it.
    public static PhraseCorrection Answer(string text, string to)
    {
        var layout = new[] { Uk, El, He, Ar, Ko }.FirstOrDefault(l => l.Script == Scripts.Dominant(to)) ?? Uk;
        return new PhraseCorrection(text, to, true, layout.Target, layout.LayoutId);
    }

    public List<InstalledLayout> InstalledLayouts { get; set; } = [En, Uk];

    public string? BlockedReason { get; set; }

    public int BlockedReasonAsked { get; private set; }

    public List<(int Backspaces, string Text)> Injected { get; } = [];

    public bool InjectionFails { get; set; }

    public List<string> Diagnostics { get; } = [];

    public List<(KeyboardLayout? Target, string? Id)> LayoutSwitches { get; } = [];

    public FakeInputBackend Listening()
    {
        Diagnostic += (_, message) => Diagnostics.Add(message);
        return this;
    }

    public void PressHotkey()
    {
        ApplyCorrection();
    }

    public void DoubleTap(TapModifier modifier)
    {
        NoteModifierKey(modifier, true);
        NoteModifierKey(modifier, false);
        NoteModifierKey(modifier, true);
        NoteModifierKey(modifier, false);
    }

    public void Modifiers(params HotkeyModifiers[] steps)
    {
        foreach (var held in steps)
            NoteDictationModifiers(held);
    }

    public void OtherKey() => NoteDictationOtherKey();

    public void Tab() => AcceptWordHint();

    public bool TabTaken => WordHintShowing;

    public bool KeepUnreadableFocus { get; set; }

    public FakeInputBackend Focused()
    {
        ApplyFocusSnapshot(new FakeFocus(1, 1), false);
        return this;
    }

    public bool MoveFocus(FakeFocus focus)
    {
        return ApplyFocusSnapshot(focus, false);
    }

    protected override bool RetainBufferOnUnreadableFocus => KeepUnreadableFocus;

    public void Type(string text)
    {
        TypeOn(1, text);
    }

    public void TypeOn(long layoutToken, string text)
    {
        foreach (var ch in text)
        {
            EndCorrectionCycle();
            NoteKeystrokeLayout(layoutToken);
            AppendCapturedChar(ch);
        }
    }

    public void DiscardLine()
    {
        ResetTypingBuffer();
    }

    // As the hooks on Ctrl+Z (⌘Z): noted, then the line is dropped like any shortcut.
    public void UndoShortcut()
    {
        NoteUndoShortcut();
        ResetTypingBuffer();
    }

    public void Backspace(bool withModifier = false)
    {
        EndCorrectionCycle();
        BackspaceTypingBuffer(withModifier);
    }

    public string? StartFailure { get; init; }

    public override bool IsRunning => StartFailure is null;

    public override bool SkipPasswordFields { get; set; }

    public override void Start()
    {
        if (StartFailure is not null)
            throw new InvalidOperationException(StartFailure);
    }

    public override void Stop()
    {
    }

    protected override List<InstalledLayout> EnumerateLayouts()
    {
        return InstalledLayouts;
    }

    public InstalledLayout? Active { get; set; }

    public bool FollowLayoutSwitches { get; set; }

    protected override InstalledLayout? FindActiveLayout(IReadOnlyList<InstalledLayout> layouts)
    {
        return Active is not null && layouts.Contains(Active) ? Active : layouts[0];
    }

    protected override bool TryInject(int backspaces, string text)
    {
        if (InjectionFails)
            return false;

        Injected.Add((backspaces, text));
        return true;
    }

    protected override void ApplyLayoutSwitch(KeyboardLayout? target, string? layoutId)
    {
        LayoutSwitches.Add((target, layoutId));
        if (FollowLayoutSwitches)
            Active = InstalledLayouts.FirstOrDefault(l => !string.IsNullOrEmpty(layoutId) && l.LayoutId == layoutId)
                     ?? InstalledLayouts.FirstOrDefault(l => target is not null && l.Target == target)
                     ?? Active;
    }

    protected override string ForegroundAppName()
    {
        return "TestApp";
    }

    protected override string? ForegroundProcessName()
    {
        return "TestApp";
    }

    protected override string? PlatformInputBlockedReason(bool passwords, bool ime)
    {
        return passwords ? BlockedReason : null;
    }

    protected override string? TypingBlockedReason()
    {
        BlockedReasonAsked++;
        return base.TypingBlockedReason();
    }

    public string? Selection { get; set; }

    public Task RunSelectionAction(SelectionAction action) => ApplySelectionActionAsync(action);

    public bool SelectionReadOnly { get; set; }

    protected override Task<bool> SelectionIsReadOnlyAsync() => Task.FromResult(SelectionReadOnly);

    protected override Task<string?> CopySelectionAsync()
    {
        return Task.FromResult(Selection);
    }

    public List<string> Pasted { get; } = [];

    protected override Task<bool> PasteTextAsync(string text)
    {
        Pasted.Add(text);
        return Task.FromResult(true);
    }

    public Queue<TaskCompletionSource<bool>> HeldReplaces { get; } = [];

    public List<string> ReplacesStarted { get; } = [];

    protected override Task<bool> ReplaceTypedAsync(int backspaces, string text)
    {
        ReplacesStarted.Add(text);
        if (HeldReplaces.Count == 0)
            return base.ReplaceTypedAsync(backspaces, text);
        var held = HeldReplaces.Dequeue();
        Injected.Add((backspaces, text));
        return held.Task;
    }

    public bool HidesPasswords { get; set; }

    protected override bool PasswordMayGoUnseen => HidesPasswords;

    public bool PasteIgnored { get; set; }

    protected override Task<bool> PasteLandedAsync() => Task.FromResult(!PasteIgnored);

    protected override Task RestoreClipboardAsync()
    {
        return Task.CompletedTask;
    }

    protected override bool IsSameContainer(FakeFocus owner, FakeFocus focus)
    {
        return owner.Container == focus.Container;
    }

    protected override bool IsStillFocused(FakeFocus ownerAtStart)
    {
        return !ownerAtStart.IsEmpty && (BufferOwner.IsEmpty || BufferOwner.Container == ownerAtStart.Container);
    }
}

internal sealed class TableCorrector(params (string From, string To)[] table) : IPhraseCorrector
{
    public List<string> Asked { get; } = [];

    public bool IsReady => true;

    public bool SupportsLayoutCycle => true;

    public bool PreferAsync => false;

    public bool SupportsAutoMode => true;

    public PhraseCorrection CorrectPhrase(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred = null)
    {
        Asked.Add(text);
        foreach (var (from, to) in table)
            if (text == from)
                return FakeInputBackend.Answer(text, to);

        return new PhraseCorrection(text, text, false, null);
    }
}

internal sealed class GatedAsyncCorrector(string from, string to) : IPhraseCorrector, IDisposable
{
    public ManualResetEventSlim Entered { get; } = new();

    public ManualResetEventSlim Release { get; } = new();

    public int Calls { get; private set; }

    public bool IsReady => true;

    public bool SupportsLayoutCycle => false;

    public bool PreferAsync => true;

    public PhraseCorrection CorrectPhrase(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred = null)
    {
        Calls++;
        Entered.Set();
        Release.Wait(TimeSpan.FromSeconds(5));
        return text == from
            ? FakeInputBackend.Answer(text, to)
            : new PhraseCorrection(text, text, false, null);
    }

    public void Dispose()
    {
        Entered.Dispose();
        Release.Dispose();
    }
}

internal sealed class CancellableAsyncCorrector : IPhraseCorrector, IDisposable
{
    public SemaphoreSlim Entered { get; } = new(0);

    public List<CancellationToken> Tokens { get; } = [];

    public bool IsReady => true;

    public bool SupportsLayoutCycle => false;

    public bool PreferAsync => true;

    public PhraseCorrection CorrectPhrase(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred = null)
    {
        return CorrectPhrase(text, active, installed, candidates, preferred, default);
    }

    public PhraseCorrection CorrectPhrase(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred,
        CorrectionHints hints)
    {
        lock (Tokens)
            Tokens.Add(hints.Cancellation);
        Entered.Release();
        hints.Cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
        hints.Cancellation.ThrowIfCancellationRequested();
        return new PhraseCorrection(text, text, false, null);
    }

    public void Dispose()
    {
        Entered.Dispose();
    }
}

internal sealed class ScriptedCorrector(string from, string to) : IPhraseCorrector
{
    public string To { get; set; } = to;

    public int Calls { get; private set; }

    public bool Async { get; init; }

    public bool IsReady => true;

    public bool SupportsLayoutCycle => false;

    public bool PreferAsync => Async;

    public bool SupportsAutoMode => true;

    public PhraseCorrection CorrectPhrase(
        string text,
        LayoutSource active,
        IReadOnlyList<LayoutSource> installed,
        IReadOnlyList<LayoutCandidate> candidates,
        KeyboardLayout? preferred = null)
    {
        Calls++;
        return text == from
            ? FakeInputBackend.Answer(text, To)
            : new PhraseCorrection(text, text, false, null);
    }
}
