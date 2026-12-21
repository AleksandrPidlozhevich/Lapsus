using Avalonia.Threading;
using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using Lapsus.Core.Layout;
using Lapsus.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Input;

internal readonly record struct LinuxFocus(ulong Window) : ITypingFocus
{
    public bool IsEmpty => Window == 0;
}

[SupportedOSPlatform("linux")]
internal sealed class LinuxInputBackend : InputBackendBase<LinuxFocus>
{
    private const int VkBack = 0x08, VkTab = 0x09, VkEnter = 0x0D, VkPause = 0x13, VkEscape = 0x1B, VkSpace = 0x20;
    private const int VkZ = 0x5A, VkNumpad0 = 0x60, VkDecimal = 0x6E;

    private const int ConnectWaitMs = 3000;
    private const int PasteFromChars = 200;
    private const int CopyTimeoutMs = 500;
    private const int CopyPollMs = 10;
    private const int RestoreDelayMs = 500;
    private const int MarkerPauseMs = 5;

    // a key held nearly as long as the desktop's repeat delay may have repeated there any number of times
    private const uint RepeatMarginMs = 100;

    private readonly record struct CapturedKey(
        int Number, int Vk, string Text, long Layout, bool Shift, bool Meta, bool Shortcut);

    private readonly LinuxShell _shell = LinuxShell.Instance;
    private readonly LinuxKeyDevices _devices;
    private readonly WindowsModifierKeys _modifiers = new();
    private readonly Lazy<LinuxKeymap.Composer> _composer = new(() => new LinuxKeymap.Composer());

    private volatile List<LinuxKeymap> _keymaps = [];
    private volatile List<InstalledLayout> _inputMethods = [];
    private (string Sources, string Options) _loadedKeyboard;
    private uint _repeatDelay = 500;
    private readonly SemaphoreSlim _loading = new(1, 1);

    private int _epoch;
    private int _swallowedKey;
    private Action? _pendingHotkeyAction;
    private HotkeyModifiers _chordHeldSeen;
    private (int Code, long At) _lastDown;

    // the last keys the desktop got, and how many of all of them the UI thread has heard of
    private readonly CapturedKey[] _recentKeys = new CapturedKey[64];
    private int _keyCount;
    private int _keysSeen;

    private Task _jobs = Task.CompletedTask;
    private string? _switchTo;
    private int _marker;
    private bool _clipboardSaved;
    private uint _clipboardSerial;

    public LinuxInputBackend(IPhraseCorrector corrector, AppExclusions? excludedApps = null)
        : base(corrector, excludedApps)
    {
        HotkeyVirtualKey = VkPause;
        _devices = new LinuxKeyDevices(OnKey, OnSent,
            () => PostFromHook(() =>
            {
                ResetTypingBuffer();
                NoteNonModifierInput();
            }), OnCapsLed);
    }

    public override bool IsRunning => _devices.IsRunning;

    public override bool SkipPasswordFields { get; set; } = true;

    public override void Start()
    {
        if (IsRunning)
            return;

        _modifiers.Reset();
        _swallowedKey = 0;
        _pendingHotkeyAction = null;
        _chordHeldSeen = HotkeyModifiers.None;
        _keysSeen = _keyCount;
        _shell.StateChanged += OnShellState;
        _shell.KeyboardChanged += OnShellKeyboard;
        _shell.AvailabilityChanged += OnShellAvailability;
        try
        {
            // subscribed first, so a change of layouts meanwhile is not missed
            var loaded = TryLoadKeyboard();
            if (!LinuxKeyDevices.HasAccess())
                throw new InvalidOperationException(Localizer.Instance["Status_LinuxKeyboardAccess"]);
            if (!loaded)
                throw new InvalidOperationException(Localizer.Instance["Status_LinuxExtension"]);

            _devices.Paused = !_shell.IsAvailable;
            _devices.Start();
        }
        catch (Exception ex)
        {
            Unsubscribe();
            CaptureLog.Write($"Capture did not start (keyboard access: {LinuxKeyDevices.HasAccess()}, " +
                             $"GNOME extension: {_shell.IsAvailable}): {ex.Message}");
            throw;
        }

        ClearTypingContext(CurrentFocus());
        CaptureLog.Write("Capture running.");
    }

    public override void Stop()
    {
        // also after the keyboard thread died on its own: the subscriptions are still there
        Interlocked.Increment(ref _epoch);
        Unsubscribe();
        _devices.Stop();
        ClearTypingContext(default);
    }

    private void Unsubscribe()
    {
        _shell.StateChanged -= OnShellState;
        _shell.KeyboardChanged -= OnShellKeyboard;
        _shell.AvailabilityChanged -= OnShellAvailability;
    }

    private void PostFromHook(Action action)
    {
        var epoch = Volatile.Read(ref _epoch);
        Dispatcher.UIThread.Post(() =>
        {
            if (TapUiGate.Accept(epoch, Volatile.Read(ref _epoch), IsRunning))
                action();
        });
    }

    private void OnShellState() => PostFromHook(() => ApplyFocusSnapshot(CurrentFocus(), false));

    private void OnShellKeyboard() => _ = ReloadKeyboardAsync();

    private void OnShellAvailability()
    {
        _devices.Paused = !_shell.IsAvailable;
        if (_shell.IsAvailable)
            OnShellKeyboard();
    }

    private async Task ReloadKeyboardAsync()
    {
        try
        {
            await LoadKeyboardAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            CrashLog.Log(ex, "Reading the keyboard layouts");
        }
    }

    private bool TryLoadKeyboard()
    {
        try
        {
            return Task.Run(async () =>
            {
                if (!await _shell.ConnectAsync().ConfigureAwait(false))
                    return false;
                await LoadKeyboardAsync().ConfigureAwait(false);
                return true;
            }).WaitAsync(TimeSpan.FromMilliseconds(ConnectWaitMs)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            CaptureLog.Write($"The keyboard layouts could not be read: {ex.Message}");
            return false;
        }
    }

    private async Task LoadKeyboardAsync()
    {
        // one at a time: an older answer must not replace a newer one
        await _loading.WaitAsync().ConfigureAwait(false);
        try
        {
            await LoadKeyboardCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _loading.Release();
        }
    }

    private async Task LoadKeyboardCoreAsync()
    {
        var (sources, options, repeatDelay) = await _shell.GetKeyboardAsync().ConfigureAwait(false);
        await _devices.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _repeatDelay = repeatDelay;
            // GNOME reloads its sources each time a password field gets or loses the focus
            var loaded = (string.Join('\n', sources), options);
            if (loaded == _loadedKeyboard)
                return;

            var old = _keymaps;
            var caps = old.Exists(map => map.CapsLocked);
            _keymaps = [.. sources.Select(s => LinuxKeymap.Create(s.Type, s.Id, options)).OfType<LinuxKeymap>()];
            _inputMethods =
            [
                .. sources.Where(s => s.Type == "ibus" && s.Id.StartsWith("hangul", StringComparison.Ordinal))
                    .Select(s => new InstalledLayout(LinuxKeymap.LayoutIdOf(s.Type, s.Id), 0, Script.Hangul, "ko",
                        KeyboardLayout.Ko, BundledKeyboardMaps.Ko))
            ];
            _loadedKeyboard = loaded;
            OnCapsLed(caps);
            foreach (var map in old)
                map.Dispose();
        }
        finally
        {
            _devices.Gate.Release();
        }

        Dispatcher.UIThread.Post(() => Layouts = null);
    }

    protected override List<InstalledLayout> EnumerateLayouts()
    {
        if (_keymaps.Count == 0)
            TryLoadKeyboard();
        return [.. _keymaps.Select(map => map.Layout), .. _inputMethods];
    }

    protected override InstalledLayout? FindActiveLayout(IReadOnlyList<InstalledLayout> layouts)
    {
        var active = _shell.State.LayoutId;
        return layouts.FirstOrDefault(l => l.LayoutId == active);
    }

    private LinuxKeymap? KeymapOf(string layoutId) => _keymaps.Find(map => map.LayoutId == layoutId);

    protected override LinuxFocus CurrentFocus() => new(_shell.State.Window);

    protected override bool IsSameContainer(LinuxFocus owner, LinuxFocus focus) => owner == focus;

    protected override bool IsStillFocused(LinuxFocus ownerAtStart) =>
        !ownerAtStart.IsEmpty && ownerAtStart == CurrentFocus();

    protected override string ForegroundAppName() => ForegroundProcessName() ?? "?";

    protected override string? ForegroundProcessName() => _shell.State.App is { Length: > 0 } app ? app : null;

    protected override string? PlatformInputBlockedReason(bool passwords, bool ime)
    {
        var state = _shell.State;
        if (passwords && IsSkippedPassword(state))
            return Localizer.Instance["Diag_SecureField"];

        return ime && state.IsInputMethod ? Localizer.Instance["Diag_ImeActive"] : null;
    }

    private bool IsSkippedPassword(LinuxShellState state) => SkipPasswordFields && state.Password;

    // From here to TextOf: the keyboard thread, with the gate held.

    private void OnSent(int code, bool down)
    {
        // the devices let go of a held key themselves when the screen locks (Super+L) or a keyboard is unplugged
        if (LinuxKeys.IsModifier(code))
            _modifiers.Track((uint)LinuxKeys.ToVirtualKey(code), down, !down);
        foreach (var map in _keymaps)
            map.Update(code, down);
    }

    private void OnCapsLed(bool on)
    {
        foreach (var map in _keymaps)
            if (map.CapsLocked != on)
            {
                map.Update(LinuxKeys.CapsLock, true);
                map.Update(LinuxKeys.CapsLock, false);
            }
    }

    private bool OnKey(int code, int value)
    {
        if (value == 2)
        {
            NoteRepeat(code);
            return false;
        }

        var vk = LinuxKeys.ToVirtualKey(code);
        var isDown = value == 1;
        _modifiers.Track((uint)vk, isDown, !isDown);

        if (IsCapturingHotkey && vk != 0 &&
            FeedHotkeyCapture(vk, isDown, WindowsModifierKeys.KeyKindOf((uint)vk), _modifiers.Held()))
            return false;

        if (LinuxKeys.IsModifier(code))
        {
            NoteModifier(vk, isDown);
            return true;
        }

        if (!isDown)
            return OnKeyUp(code);

        _lastDown = (code, Environment.TickCount64);
        PostFromHook(NoteDictationOtherKey);
        PostFromHook(NoteNonModifierInput);

        if (HotkeyActionFor(vk) is { } action)
        {
            _swallowedKey = code;
            _pendingHotkeyAction = action;
            if (_modifiers.Win || _modifiers.Held().HasFlag(HotkeyModifiers.Alt))
                _devices.Tap(LinuxKeys.Unknown);
            return false;
        }

        var state = _shell.State;
        var shortcut = _modifiers.IsShortcutDown;
        var text = shortcut || IsSkippedPassword(state) ? "" : TextOf(code, vk, state);
        var key = new CapturedKey(
            ++_keyCount, vk, text, state.LayoutId.GetHashCode(), _modifiers.Shift, _modifiers.Win, shortcut);
        _recentKeys[key.Number % _recentKeys.Length] = key;
        PostFromHook(() => CaptureKey(key));
        return true;
    }

    private bool OnKeyUp(int code)
    {
        if (_swallowedKey != code)
            return true;

        _swallowedKey = 0;
        var run = _pendingHotkeyAction;
        _pendingHotkeyAction = null;
        if (run is not null)
            PostFromHook(run);
        return false;
    }

    private void NoteRepeat(int code)
    {
        if (_lastDown.Code != code || _swallowedKey == code ||
            Environment.TickCount64 - _lastDown.At + RepeatMarginMs < _repeatDelay)
            return;

        _lastDown = default;
        PostFromHook(ResetTypingBuffer);
    }

    private void NoteModifier(int vk, bool isDown)
    {
        var held = _modifiers.Held();
        // Super let go on its own opens the overview
        if (CompletesDictationChord(_chordHeldSeen, held) && _modifiers.Win)
            _devices.Tap(LinuxKeys.Unknown);
        _chordHeldSeen = held;
        PostFromHook(() => NoteDictationModifiers(held));

        if (WindowsModifierKeys.ModifierOf((uint)vk) is not { } modifier)
            return;

        var at = Environment.TickCount64;
        PostFromHook(() => NoteModifierKey(modifier, isDown, defer: false, at));
    }

    private Action? HotkeyActionFor(int vk)
    {
        if (vk == VkEscape && DictationActive)
            return RaiseDictationCancel;

        if (vk == VkTab && WordHintShowing && !_modifiers.IsShortcutDown && !_modifiers.Shift)
            return AcceptWordHint;

        var held = _modifiers.Held();
        var plainAllowed = !_modifiers.IsShortcutDown;
        Action? run = null;
        Action? dictation = null;
        if (TriggerMatches(HotkeyVirtualKey, vk, held, plainAllowed))
            run = ApplyCorrection;
        else if (SelectionActionForKey(vk, held, plainAllowed) is { } action)
            run = () => _ = ApplySelectionActionAsync(action);
        else if (DictationPressFor(vk, held, plainAllowed) is { } press)
            (run, dictation) = (() => RaiseDictationReleased(), press);

        if (run is null || vk == 0 || IsExcludedApp(out _))
            return null;

        if (dictation is not null)
            PostFromHook(dictation);
        return run;
    }

    private string TextOf(int code, int vk, LinuxShellState state)
    {
        if (vk is not (VkEnter or VkBack) && !WindowsModifierKeys.IsCaretMovingKey((uint)vk))
            return KeymapOf(state.LayoutId) is { } map ? _composer.Value.Feed(map.Symbol(code)) : "";

        _composer.Value.Reset();
        return vk == VkEnter ? "\r" : "";
    }

    private void CaptureKey(CapturedKey key)
    {
        _keysSeen = key.Number;
        ApplyFocusSnapshot(CurrentFocus(), false);
        DropTypingBufferIfIdle();
        EndCorrectionCycle();

        // Super+Space is GNOME's own layout switch; the line typed so far stays
        if (key is { Meta: true, Vk: VkSpace })
            return;

        var state = _shell.State;
        var keypadMovesCaret = key is { Vk: >= VkNumpad0 and <= VkDecimal, Text: "" };
        if (state.Window == 0 || state.IsInputMethod || IsSkippedPassword(state) || IsExcludedApp(out _) ||
            keypadMovesCaret || WindowsModifierKeys.IsCaretMovingKey((uint)key.Vk))
        {
            ResetTypingBuffer();
            return;
        }

        if (key.Vk == VkBack)
        {
            BackspaceTypingBuffer(key.Shortcut);
            return;
        }

        if (key.Shortcut)
        {
            if (key is { Vk: VkZ, Shift: false })
                NoteUndoShortcut();
            ResetTypingBuffer();
            return;
        }

        NoteKeystrokeLayout(key.Layout);
        AppendCapturedText(key.Text);
    }

    // One queue: a fix, the layout switch after it and the next fix never overlap.
    private Task<bool> Enqueue(Func<Task<bool>> work)
    {
        var job = RunAfter(_jobs);
        _jobs = job;
        return job;

        async Task<bool> RunAfter(Task previous)
        {
            await previous.ConfigureAwait(false);
            return await Task.Run(RunAsync).ConfigureAwait(false);
        }

        async Task<bool> RunAsync()
        {
            await _devices.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                return _devices.IsRunning && await work().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                CrashLog.Log(ex, "Typing a correction");
                return false;
            }
            finally
            {
                _devices.Gate.Release();
            }
        }
    }

    protected override bool TryInject(int backspaces, string text)
    {
        if (!IsRunning)
            return false;

        _ = ReplaceTypedAsync(backspaces, text);
        return true;
    }

    protected override async Task<bool> ReplaceTypedAsync(int backspaces, string text)
    {
        var pasted = false;
        var keysSeen = _keysSeen;
        var done = await Enqueue(async () =>
        {
            // what was typed while this was being decided stands after it, and goes back there
            var since = "";
            if (backspaces > 0)
            {
                if (TypedSince(keysSeen) is not { } typed)
                {
                    PostFromHook(ResetTypingBuffer);
                    return false;
                }

                since = typed;
                backspaces += since.Length;
            }

            var held = LetGoOfModifiers();
            var before = _shell.State.LayoutId;
            bool sent;
            if (text.Length > 0 && TypingLayout(text) is { } map)
            {
                sent = await TypeAsync(map, backspaces, text).ConfigureAwait(false);
                if (sent && since.Length > 0 && KeymapOf(before) is { } typedIn)
                    sent = await TypeAsync(typedIn, 0, since).ConfigureAwait(false);
                // a switch asked for meanwhile wins over going back to the layout before
                await ActivateAsync(Interlocked.Exchange(ref _switchTo, null) ?? before).ConfigureAwait(false);
            }
            else
            {
                sent = Erase(backspaces);
                if (text.Length + since.Length > 0)
                {
                    pasted = true;
                    await _shell.SaveClipboardAsync().ConfigureAwait(false);
                    sent &= await PasteAsync(text + since).ConfigureAwait(false);
                }
            }

            HoldAgain(held);
            return sent;
        }).ConfigureAwait(true);

        if (!done)
            RaiseDiagnosticFormat("Diag_InjectFailed", ForegroundAppName());
        if (pasted)
        {
            _clipboardSaved = true;
            await RestoreClipboardAsync().ConfigureAwait(true);
        }

        return done;
    }

    // null: not only letters, so the caret may be anywhere
    private string? TypedSince(int keysSeen)
    {
        if (_keyCount - keysSeen > _recentKeys.Length)
            return null;

        var typed = new StringBuilder();
        for (var number = keysSeen + 1; number <= _keyCount; number++)
        {
            var key = _recentKeys[number % _recentKeys.Length];
            if (key.Shortcut || key.Text is "" or "\r")
                return null;
            typed.Append(key.Text);
        }

        return typed.ToString();
    }

    // null: no installed layout has every character, or the text is long, and a paste is one edit
    private LinuxKeymap? TypingLayout(string text)
    {
        if (text.Length >= PasteFromChars)
            return null;

        return KeymapOf(_shell.State.LayoutId) is { } current && current.CanType(text)
            ? current
            : _keymaps.Find(map => map.CanType(text));
    }

    private bool Erase(int backspaces)
    {
        var sent = true;
        for (var i = 0; i < backspaces; i++)
            sent &= _devices.Tap(LinuxKeys.Backspace);
        return sent;
    }

    private async Task<bool> TypeAsync(LinuxKeymap map, int backspaces, string text)
    {
        if (!await ActivateAsync(map.LayoutId).ConfigureAwait(false))
            return false;

        var sent = Erase(backspaces);
        var caps = map.CapsLocked;
        if (caps)
            _devices.Tap(LinuxKeys.CapsLock);

        foreach (var ch in text)
        {
            map.TryStroke(ch, out var stroke);
            sent &= (stroke.Shift, stroke.AltGr) switch
            {
                (true, true) => _devices.Tap(stroke.Code, LinuxKeys.LeftShift, LinuxKeys.RightAlt),
                (true, false) => _devices.Tap(stroke.Code, LinuxKeys.LeftShift),
                (false, true) => _devices.Tap(stroke.Code, LinuxKeys.RightAlt),
                _ => _devices.Tap(stroke.Code)
            };
        }

        if (caps)
            _devices.Tap(LinuxKeys.CapsLock);

        return sent;
    }

    private async Task<bool> ActivateAsync(string layoutId)
    {
        if (_shell.State.LayoutId == layoutId)
            return true;

        // the keys and a layout switch reach GNOME by different roads, and the switch must not overtake the last letters
        var parts = layoutId.Split(':', 2);
        _marker = _marker == LinuxKeys.MarkerA ? LinuxKeys.MarkerB : LinuxKeys.MarkerA;
        var switched = _shell.ActivateSourceAsync(parts[0], parts[1], _marker);
        while (!switched.IsCompleted)
        {
            // again and again, because the extension may start listening after the first one
            _devices.Tap(_marker);
            await Task.WhenAny(switched, Task.Delay(MarkerPauseMs)).ConfigureAwait(false);
        }

        return await switched.ConfigureAwait(false);
    }

    private static readonly int[] Modifiers =
    [
        LinuxKeys.LeftShift, LinuxKeys.RightShift, LinuxKeys.LeftCtrl, LinuxKeys.RightCtrl,
        LinuxKeys.LeftAlt, LinuxKeys.RightAlt, LinuxKeys.LeftMeta, LinuxKeys.RightMeta
    ];

    private int[] LetGoOfModifiers()
    {
        var held = Array.FindAll(Modifiers, _devices.IsDown);
        if (held.Length > 0)
            _devices.Tap(LinuxKeys.Unknown);
        foreach (var code in held)
            _devices.Send(code, false);
        return held;
    }

    private void HoldAgain(int[] modifiers)
    {
        foreach (var code in modifiers)
            _devices.Send(code, true);
        if (modifiers.Length > 0)
            _devices.Tap(LinuxKeys.Unknown);
    }

    protected override void ApplyLayoutSwitch(KeyboardLayout? target, string? layoutId)
    {
        var layouts = Layouts ??= EnumerateLayouts();
        var active = _shell.State.LayoutId;
        var language = target is { } wanted ? LayoutLanguage.FromKeyboardLayout(wanted) : null;
        bool Matches(InstalledLayout l) =>
            target is not null && (l.Target == target || (language is not null && l.LanguageCode == language));

        var match = layouts.Find(l => l.LayoutId == layoutId)
                    ?? layouts.Find(l => l.LayoutId != active && Matches(l))
                    ?? layouts.Find(Matches);
        if (match is null)
        {
            RaiseDiagnosticFormat("Diag_LayoutNotInstalled", target?.ToString() ?? layoutId ?? "?",
                string.Join(", ", layouts.Select(l => l.LanguageCode).OfType<string>()));
            return;
        }

        Interlocked.Exchange(ref _switchTo, match.LayoutId);
        _ = Enqueue(() =>
            Interlocked.Exchange(ref _switchTo, null) is { } id ? ActivateAsync(id) : Task.FromResult(true));
    }

    private static readonly string[] Terminals =
    [
        "ptyxis", "terminal", "org.gnome.console", "konsole", "kitty", "alacritty", "ghostty", "wezterm", "tilix",
        "terminator", "xterm", "guake", "tilda"
    ];

    // Ctrl+C stops the running program there
    private bool InTerminal()
    {
        var app = _shell.State.App;
        return Array.Exists(Terminals, name => app.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    protected override Task<bool> SelectionIsReadOnlyAsync() => Task.FromResult(InTerminal());

    // a shortcut goes by the letter on the key, which Dvorak moves
    private bool SendChord(char letter, int usual)
    {
        var map = KeymapOf(_shell.State.LayoutId);
        if (map is null || !map.TryStroke(letter, out var stroke))
            stroke = _keymaps.Find(m => m.TryStroke(letter, out _)) is { } latin && latin.TryStroke(letter, out var found)
                ? found
                : new LinuxStroke(usual, false, false);
        return InTerminal()
            ? _devices.Tap(stroke.Code, LinuxKeys.LeftCtrl, LinuxKeys.LeftShift)
            : _devices.Tap(stroke.Code, LinuxKeys.LeftCtrl);
    }

    private async Task<bool> PasteAsync(string text)
    {
        await _shell.SetClipboardAsync(text).ConfigureAwait(false);
        _clipboardSerial = (await _shell.GetClipboardAsync().ConfigureAwait(false)).Serial;
        return SendChord('v', LinuxKeys.V);
    }

    protected override async Task<string?> CopySelectionAsync()
    {
        uint before = 0;
        _clipboardSaved = false;
        var sent = await Enqueue(async () =>
        {
            await _shell.SaveClipboardAsync().ConfigureAwait(false);
            before = (await _shell.GetClipboardAsync().ConfigureAwait(false)).Serial;
            var held = LetGoOfModifiers();
            var copied = SendChord('c', LinuxKeys.C);
            HoldAgain(held);
            return copied;
        }).ConfigureAwait(true);
        if (!sent)
            return null;

        for (var waited = 0; waited < CopyTimeoutMs; waited += CopyPollMs)
        {
            await Task.Delay(CopyPollMs).ConfigureAwait(true);
            var (serial, text) = await _shell.GetClipboardAsync().ConfigureAwait(true);
            if (serial == before)
                continue;

            (_clipboardSaved, _clipboardSerial) = (true, serial);
            return text;
        }

        return null;
    }

    protected override async Task<bool> PasteTextAsync(string text)
    {
        var pasted = await Enqueue(async () =>
        {
            var held = LetGoOfModifiers();
            var sent = await PasteAsync(text).ConfigureAwait(false);
            HoldAgain(held);
            return sent;
        }).ConfigureAwait(true);
        if (!pasted)
            RaiseDiagnosticFormat("Diag_ClipboardFailed", ForegroundAppName());
        return pasted;
    }

    protected override async Task RestoreClipboardAsync()
    {
        if (!_clipboardSaved)
            return;

        _clipboardSaved = false;
        await Task.Delay(RestoreDelayMs).ConfigureAwait(true);
        try
        {
            // something newer was copied meanwhile: that one stays
            if ((await _shell.GetClipboardAsync().ConfigureAwait(true)).Serial == _clipboardSerial)
                await _shell.RestoreClipboardAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            RaiseDiagnosticFormat("Diag_ClipboardFailed", ex.Message);
        }
    }

    protected override async Task<bool> SetClipboardTextAsync(string text)
    {
        try
        {
            await _shell.SetClipboardAsync(text).ConfigureAwait(true);
            return true;
        }
        catch (Exception ex)
        {
            RaiseDiagnosticFormat("Diag_ClipboardFailed", ex.Message);
            return false;
        }
    }
}
