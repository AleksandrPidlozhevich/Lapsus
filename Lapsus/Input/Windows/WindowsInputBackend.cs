using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Layout;
using Lapsus.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Input;

[SupportedOSPlatform("windows")]
internal sealed class WindowsInputBackend : InputBackendBase<TypingFocus>
{

    private const int CopyTimeoutMs = 500;

    private const int CopyPollMs = 10;

    private const int ReadAttempts = 3;

    private const int RestoreDelayMs = 500;

    private const int RestoreSettleMs = 150;

    private readonly WindowsFocusProbe _focus = new();

    // Keep the hook delegate alive for process life (otherwise GC → crash).
    private readonly LowLevelKeyboardProc _proc;
    private readonly LowLevelMouseProc _mouseProc;
    private readonly WinEventDelegate _winEventProc;
    private IntPtr _mouseHookHandle;
    private IntPtr _hookHandle;
    private IntPtr _foregroundEventHook;
    private IntPtr _focusEventHook;

    private static readonly TimeSpan HookThreadJoin = TimeSpan.FromSeconds(2);
    private Thread? _hookThread;
    private uint _hookThreadId;
    private volatile bool _running;
    private int _hookEpoch;
    private const uint WM_APP_REHOOK = 0x8000 + 1;
    private const long RehookLogIntervalMs = 60_000;
    private uint _lastHookEventTick;
    private Timer? _hookWatchdog;
    private long _lastRehookLog = long.MinValue;
    private HotkeyModifiers _chordHeldSeen;
    private readonly record struct CapturedKey(uint Vk, uint ScanCode, IntPtr Layout, bool Shift, bool RightAlt, bool Shortcut);

    private readonly WindowsModifierKeys _modifiers = new();

    private readonly WindowsKeyTranslator _translator = new();

    private uint _swallowedKeyDown;

    private Action? _pendingHotkeyAction;

    public WindowsInputBackend(IPhraseCorrector corrector, AppExclusions? excludedApps = null)
        : base(corrector, excludedApps)
    {
        HotkeyVirtualKey = VK_PAUSE;
        _proc = HookCallback;
        _mouseProc = MouseHookCallback;
        _winEventProc = OnWinEvent;
    }

    public override bool IsRunning => _running;

    public override bool SkipPasswordFields
    {
        get => _focus.SkipPasswordFields;
        set => _focus.SkipPasswordFields = value;
    }

    public override void Start()
    {
        if (IsRunning)
            return;

        ResetModifierState();

        var installed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => RunHookThread(installed))
        {
            IsBackground = true,
            Name = "Lapsus key hook",
            Priority = ThreadPriority.Highest
        };
        thread.Start();

        var error = installed.Task.GetAwaiter().GetResult();
        if (error != 0)
        {
            thread.Join(HookThreadJoin);
            throw new InvalidOperationException($"SetWindowsHookEx failed (error {error}).");
        }

        _hookThread = thread;
        _running = true;
        Volatile.Write(ref _lastHookEventTick, (uint)Environment.TickCount);
        _hookWatchdog = new Timer(_ => CheckHookAlive(), null,
            CaptureWatchdogPolicy.PeriodMs, CaptureWatchdogPolicy.PeriodMs);

        // Out-of-context WinEvents arrive asynchronously, so leaving them on the UI thread holds no other app.
        _foregroundEventHook = SetWinEventHook(
            EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        _focusEventHook = SetWinEventHook(
            EVENT_OBJECT_FOCUS, EVENT_OBJECT_FOCUS,
            IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);

        ClearTypingContext(default);
        _focus.Reset();
    }

    private void RunHookThread(TaskCompletionSource<int> installed)
    {
        PeekMessage(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);
        _hookThreadId = GetCurrentThreadId();

        var module = GetModuleHandle(null);
        _hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, module, 0);
        if (_hookHandle == IntPtr.Zero)
        {
            installed.SetResult(Marshal.GetLastWin32Error());
            return;
        }

        _mouseHookHandle = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
        installed.SetResult(0);

        try
        {
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WM_APP_REHOOK)
                    Rehook(module);
            }
        }
        finally
        {
            if (_mouseHookHandle != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_mouseHookHandle);
                _mouseHookHandle = IntPtr.Zero;
            }

            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private void Rehook(IntPtr module)
    {
        var keyboard = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, module, 0);
        if (keyboard != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = keyboard;
        }

        var mouse = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
        if (mouse != IntPtr.Zero)
        {
            if (_mouseHookHandle != IntPtr.Zero)
                UnhookWindowsHookEx(_mouseHookHandle);
            _mouseHookHandle = mouse;
        }
    }

    private void CheckHookAlive()
    {
        try
        {
            if (!_running)
                return;

            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref info)
                || !CaptureWatchdogPolicy.HookMissedInput(info.dwTime, Volatile.Read(ref _lastHookEventTick)))
                return;

            Volatile.Write(ref _lastHookEventTick, info.dwTime);
            PostThreadMessage(_hookThreadId, WM_APP_REHOOK, IntPtr.Zero, IntPtr.Zero);

            var now = Environment.TickCount64;
            if (now - _lastRehookLog >= RehookLogIntervalMs)
            {
                _lastRehookLog = now;
                CaptureLog.Write("Keyboard hook missed input the system saw; hooks reinstalled.");
            }
        }
        catch (Exception ex)
        {
            CrashLog.Log(ex, "Hook watchdog");
        }
    }

    private void PostFromHook(int epoch, Action action)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (TapUiGate.Accept(epoch, Volatile.Read(ref _hookEpoch), IsRunning))
                action();
        });
    }

    public override void Stop()
    {
        if (!IsRunning)
            return;

        _running = false;
        Interlocked.Increment(ref _hookEpoch);
        _hookWatchdog?.Dispose();
        _hookWatchdog = null;

        if (_foregroundEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_foregroundEventHook);
            _foregroundEventHook = IntPtr.Zero;
        }

        if (_focusEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_focusEventHook);
            _focusEventHook = IntPtr.Zero;
        }

        if (_hookThread is { } thread)
        {
            PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (!thread.Join(HookThreadJoin))
                CrashLog.Log(new TimeoutException("Key hook thread did not stop."), "WindowsInputBackend.Stop");
            _hookThread = null;
        }

        ClearTypingContext(default);
        ResetModifierState();
        _focus.Reset();
    }

    private void ResetModifierState()
    {
        _modifiers.Reset();
        _translator.Reset();
        _swallowedKeyDown = 0;
        _pendingHotkeyAction = null;
        _chordHeldSeen = HotkeyModifiers.None;
    }

    protected override List<InstalledLayout> EnumerateLayouts()
    {
        return InstalledLayouts.Enumerate().ToList();
    }

    protected override InstalledLayout? FindActiveLayout(IReadOnlyList<InstalledLayout> layouts)
    {
        var activeHkl = ForegroundKeyboardLayout();
        return layouts.FirstOrDefault(l => l.Hkl == activeHkl);
    }

    // shortcut: 200 is a guess, not measured; tune it once long dictation in Firefox has been timed.
    private const int PasteFromChars = 200;

    private const int SnapshotWaitMs = 300;

    protected override bool TryInject(int backspaces, string text)
    {
        if (backspaces == 0 && text.Length >= PasteFromChars
                            && WindowsUiAutomation.IsBrowserEngineWindow(_focus.Read().Focus)
                            && TryPasteIntoBrowser(text))
            return true;

        if (WindowsTextInjection.ReplaceTrailing(backspaces, text))
            return true;

        RaiseDiagnosticFormat("Diag_SendFailed",
            0, backspaces * 2, 0, text.Length * 2,
            Marshal.GetLastWin32Error(), WindowsFocusProbe.ForegroundWindowName());
        return false;
    }

    // A browser runs page scripts, the editor and the spell checker for every injected key, and drops characters
    // when hundreds arrive at once; one paste is one edit. The user's clipboard is put back afterwards.
    private bool TryPasteIntoBrowser(string text)
    {
        // The snapshot can wait on the clipboard owner rendering its data; typing is the fallback, not a stall.
        var capture = Task.Run(WindowsClipboard.CaptureSnapshot);
        if (!capture.Wait(SnapshotWaitMs))
            return false;
        var saved = capture.Result;
        if (saved is { Complete: false })
            return false;

        var read = WindowsClipboard.Promise.Offer(text, ForegroundProcessId());
        if (read is null || !WindowsTextInjection.SendCtrlChord(VK_V))
        {
            WindowsClipboard.RestoreSnapshot(saved);
            return false;
        }

        _ = RestoreAfterReadAsync(saved, read);
        return true;
    }

    // Long enough for a page that is busy loading; past it the promise stays and the old contents are not put back.
    private const int PasteReadTimeoutMs = 5000;

    // A target may read the clipboard twice for one paste (formats, then data); the second read must still get the text.
    private const int AfterReadMs = 500;

    // Restored only once the target has read the pasted text, and only if nobody has copied anything since.
    // Not read in time means the paste may still land: the user's old contents would go into the field, so they stay out.
    private static async Task RestoreAfterReadAsync(WindowsClipboard.Snapshot? saved, Task<WindowsClipboard.PasteOutcome> read)
    {
        if (await Task.WhenAny(read, Task.Delay(PasteReadTimeoutMs)).ConfigureAwait(true) != read
            || read.Result != WindowsClipboard.PasteOutcome.Read)
            return;

        await Task.Delay(AfterReadMs).ConfigureAwait(true);
        if (WindowsClipboard.Promise.IsOwner)
            await Task.Run(() => WindowsClipboard.RestoreSnapshot(saved)).ConfigureAwait(true);
    }

    private static uint ForegroundProcessId()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid;
    }

    protected override void ApplyLayoutSwitch(KeyboardLayout? target, string? layoutId)
    {
        if (WindowsLayoutSwitch.Apply(target, layoutId, ref Layouts) is { } notInstalled)
            RaiseDiagnostic(notInstalled);
    }

    protected override string ForegroundAppName()
    {
        return WindowsFocusProbe.ForegroundWindowName();
    }

    protected override string? ForegroundProcessName()
    {
        return _focus.ForegroundProcessName();
    }

    protected override string? PlatformInputBlockedReason(bool passwords)
    {

        if (passwords && _focus.IsPassword(_focus.Read().Focus))
            return Localizer.Instance["Diag_SecureField"];

        if (InstalledLayouts.IsImeLanguage(ForegroundKeyboardLayout()))
            return Localizer.Instance["Diag_ImeActive"];

        return null;
    }

    // Korean is the one IME language Lapsus reads, and a selection needs no keystrokes rebuilt.
    protected override string? SelectionBlockedReason()
    {
        if (!InstalledLayouts.IsKoreanLanguage(ForegroundKeyboardLayout()))
            return base.SelectionBlockedReason();

        if (IsExcludedApp(out var process))
            return Localizer.Instance.Format("Diag_AppExcluded", process);

        return _focus.IsPassword(_focus.Read().Focus) ? Localizer.Instance["Diag_SecureField"] : null;
    }

    protected override string? TypingBlockedReason()
    {

        if (DiscardBufferIfFocusChanged())
            return Localizer.Instance.Format("Diag_FocusChanged", WindowsFocusProbe.ForegroundWindowName());

        return InputBlockedReason();
    }

    private WindowsClipboard.Snapshot? _savedClipboard;

    private bool _clipboardDirty;

    private Task<WindowsClipboard.PasteOutcome>? _pasteRead;

    protected override async Task<string?> CopySelectionAsync()
    {
        _savedClipboard = await Task.Run(WindowsClipboard.CaptureSnapshot).ConfigureAwait(true);
        _clipboardDirty = false;
        _pasteRead = null;

        var before = WindowsClipboard.SequenceNumber();
        if (!WindowsTextInjection.SendCtrlChord(VK_C))
            return null;

        for (var waited = 0; waited < CopyTimeoutMs; waited += CopyPollMs)
        {

            await Task.Delay(CopyPollMs).ConfigureAwait(true);
            if (WindowsClipboard.SequenceNumber() == before)
                continue;

            _clipboardDirty = true;

            for (var attempt = 0; attempt < ReadAttempts; attempt++)
            {
                if (await Task.Run(WindowsClipboard.GetText).ConfigureAwait(true) is { Length: > 0 } text)
                    return text;

                await Task.Delay(CopyPollMs).ConfigureAwait(true);
            }

            return null;
        }

        return null;
    }

    protected override Task<bool> PasteTextAsync(string text)
    {
        if (WindowsClipboard.Promise.Offer(text, ForegroundProcessId()) is not { } read)
        {
            RaiseDiagnosticFormat("Diag_ClipboardFailed", Marshal.GetLastWin32Error().ToString());
            return Task.FromResult(false);
        }

        _clipboardDirty = true;
        _pasteRead = read;
        if (WindowsTextInjection.SendCtrlChord(VK_V))
            return Task.FromResult(true);

        // Nothing was pasted, so nothing can land late: the old contents may go straight back.
        _pasteRead = null;
        RaiseDiagnosticFormat("Diag_ClipboardFailed", Marshal.GetLastWin32Error().ToString());
        return Task.FromResult(false);
    }

    protected override async Task RestoreClipboardAsync()
    {
        if (!_clipboardDirty)
        {
            _savedClipboard = null;
            return;
        }

        _clipboardDirty = false;
        var saved = _savedClipboard;
        _savedClipboard = null;

        if (_pasteRead is { } read)
        {
            _pasteRead = null;
            await RestoreAfterReadAsync(saved, read).ConfigureAwait(true);
            return;
        }

        // Only the selection was copied; nothing is being pasted that the old contents could replace.
        await Task.Delay(RestoreDelayMs).ConfigureAwait(true);
        await Task.Run(() => WindowsClipboard.RestoreSnapshot(saved)).ConfigureAwait(true);

        var afterRestore = WindowsClipboard.SequenceNumber();
        await Task.Delay(RestoreSettleMs).ConfigureAwait(true);
        if (WindowsClipboard.SequenceNumber() != afterRestore)
            await Task.Run(() => WindowsClipboard.RestoreSnapshot(saved)).ConfigureAwait(true);
    }

    protected override TypingFocus CurrentFocus() => _focus.Read();

    protected override Task<bool> SetClipboardTextAsync(string text) => Task.Run(() => WindowsClipboard.SetText(text));

    protected override bool IsSameContainer(TypingFocus owner, TypingFocus focus)
    {
        return owner.Active == focus.Active;
    }

    protected override bool IsStillFocused(TypingFocus ownerAtStart)
    {
        if (ownerAtStart.IsEmpty)
            return false;

        var focus = _focus.Read();
        if (focus.IsEmpty)
            return false;
        if (_focus.IsTransient(focus.Focus))
            return true;

        return focus.Active == ownerAtStart.Active;
    }

    // Exception across the WH_KEYBOARD_LL callback unwinds into user32; catch, log, pass through.
    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        Volatile.Write(ref _lastHookEventTick, (uint)Environment.TickCount);
        try
        {
            return HookCallbackCore(nCode, wParam, lParam);
        }
        catch (Exception ex)
        {
            CrashLog.Log(ex, "WH_KEYBOARD_LL hook callback");
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }
    }

    private IntPtr HookCallbackCore(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);

        var epoch = Volatile.Read(ref _hookEpoch);
        var msg = (int)wParam;
        var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

        if (data.dwExtraInfo == WindowsTextInjection.Marker)
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);

        var isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        var isUp = msg is WM_KEYUP or WM_SYSKEYUP;
        var vk = data.vkCode;

        _modifiers.Track(vk, isDown, isUp);

        if (IsCapturingHotkey && FeedHotkeyCapture((int)vk, isDown, WindowsModifierKeys.KeyKindOf(vk), _modifiers.Held()))
            return 1;

        var isWin = vk is VK_LWIN or VK_RWIN;
        if (isDown || isUp)
        {
            if (WindowsModifierKeys.ModifierOf(vk) is not null || isWin)
            {
                var held = _modifiers.Held();

                // Win let go after Ctrl+Win would open Start; an unassigned key in between tells Windows it was a chord.
                // Done here, not on the UI thread: by the time a posted job ran, Win could already be up.
                if (CompletesDictationChord(_chordHeldSeen, held) && _modifiers.Win)
                    WindowsTextInjection.MaskStartMenu();
                _chordHeldSeen = held;

                PostFromHook(epoch, () => NoteDictationModifiers(held));
            }
            else if (isDown && _swallowedKeyDown != vk)
            {
                PostFromHook(epoch, NoteDictationOtherKey);
            }
        }

        // A held key repeats its key-down.
        if (isDown && _swallowedKeyDown == vk)
            return 1;

        if (WindowsModifierKeys.ModifierOf(vk) is { } modifier)
        {
            if (isDown || isUp)
            {
                var at = Environment.TickCount64;
                PostFromHook(epoch, () => NoteModifierKey(modifier, isDown, defer: false, at));
            }

            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        if (isDown)
        {
            PostFromHook(epoch, NoteNonModifierInput);

            if (vk == VK_ESCAPE && DictationActive)
            {
                _swallowedKeyDown = vk;
                _pendingHotkeyAction = RaiseDictationCancel;
                return 1;
            }

            if (vk == VK_TAB && WordHintShowing && !_modifiers.IsShortcutDown && !_modifiers.Shift)
            {
                _swallowedKeyDown = vk;
                _pendingHotkeyAction = AcceptWordHint;
                return 1;
            }

            if (TryDispatchHotkey(vk, epoch))
            {
                _swallowedKeyDown = vk;
                return 1;
            }

            // Win alone types nothing; buffering it would wipe the line under Ctrl+Win, the dictation hotkey.
            // Layout and modifiers are read now: by the time the UI thread gets the key they may have moved on.
            if (!isWin)
            {
                var key = new CapturedKey(vk, data.scanCode, ForegroundKeyboardLayout(),
                    _modifiers.Shift, _modifiers.RightAlt, _modifiers.IsShortcutDown);
                PostFromHook(epoch, () => CaptureKey(key));
            }
        }
        else if (isUp && _swallowedKeyDown == vk)
        {

            _swallowedKeyDown = 0;
            var run = _pendingHotkeyAction;
            _pendingHotkeyAction = null;
            if (run is not null)
                PostFromHook(epoch, run);
            return 1;
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        Volatile.Write(ref _lastHookEventTick, (uint)Environment.TickCount);
        try
        {
            if (nCode >= 0 && (int)wParam is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
            {
                PostFromHook(Volatile.Read(ref _hookEpoch), () =>
                {
                    ResetTypingBuffer();
                    NoteNonModifierInput();
                });
            }
        }
        catch (Exception ex)
        {
            CrashLog.Log(ex, "WH_MOUSE_LL hook callback");
        }

        return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    private void OnWinEvent(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        try
        {
            _focus.NoteWinEvent(eventType, hwnd, idObject, idChild);

            DiscardBufferIfFocusChanged();
        }
        catch (Exception ex)
        {
            CrashLog.Log(ex, "WinEvent hook callback");
        }
    }

    private bool TryDispatchHotkey(uint vk, int epoch)
    {
        var held = _modifiers.Held();
        var plainAllowed = !_modifiers.IsShortcutDown;

        Action? run = null;
        Action? dictation = null;
        if (TriggerMatches(HotkeyVirtualKey, (int)vk, held, plainAllowed))
            run = ApplyCorrection;
        else if (SelectionActionForKey((int)vk, held, plainAllowed) is { } action)
            run = () => _ = ApplySelectionActionAsync(action);
        else if (DictationPressFor((int)vk, held, plainAllowed) is { } press)
            (run, dictation) = (() => RaiseDictationReleased(), press);

        if (run is null)
            return false;

        if (IsExcludedApp(out _))
            return false;

        // Dictation starts on key-down so it can be held while speaking.
        if (dictation is not null)
            PostFromHook(epoch, dictation);
        _pendingHotkeyAction = run;
        return true;
    }

    private void CaptureKey(CapturedKey key)
    {
        DiscardBufferIfFocusChanged();
        DropTypingBufferIfIdle();

        EndCorrectionCycle();

        if (IsExcludedApp(out _))
        {
            ResetTypingBuffer();
            return;
        }

        // Not IsPassword: a pending check fails closed and would drop letters in an ordinary field.
        // The hotkey path stays fail-closed; this stops tracking only once the field is confirmed protected.
        if (_focus.IsConfirmedPassword(BufferOwner.Focus))
        {
            ResetTypingBuffer();
            return;
        }

        var layout = key.Layout;
        if (InstalledLayouts.IsImeLanguage(layout))
        {
            ResetTypingBuffer();
            return;
        }

        if (WindowsModifierKeys.IsCaretMovingKey(key.Vk))
        {
            ResetTypingBuffer();
            return;
        }

        if (key.Vk == VK_BACK)
        {

            BackspaceTypingBuffer(key.Shortcut);
            return;
        }

        if (key.Shortcut)
        {
            if (key.Vk == VK_Z && !key.Shift)
                NoteUndoShortcut();
            ResetTypingBuffer();
            return;
        }

        NoteKeystrokeLayout(layout.ToInt64());

        AppendCapturedText(_translator.Translate(key.Vk, key.ScanCode, layout, key.Shift, key.RightAlt));
    }

    private bool DiscardBufferIfFocusChanged()
    {
        var focus = _focus.Read();
        return ApplyFocusSnapshot(focus, !focus.IsEmpty && _focus.IsTransient(focus.Focus));
    }
}
