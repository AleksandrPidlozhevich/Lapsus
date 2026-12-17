using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Input;

internal readonly record struct TypingFocus(IntPtr Active, IntPtr Focus) : ITypingFocus
{
    public bool IsEmpty => Active == IntPtr.Zero;
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsFocusProbe
{
    private readonly StringBuilder _classNameBuffer = new(256);

    // until a worker check finishes the field counts as protected; the hook never waits on another process
    private IntPtr _passwordCheckedFocus = IntPtr.Zero;
    private Task<bool>? _focusCheck;
    private Task<bool>? _eventCheck;
    private (IntPtr Hwnd, int Object, int Child) _eventKey;

    private readonly Lock _processGate = new();
    private IntPtr _processCheckedWindow = IntPtr.Zero;
    private string? _processName;

    public bool SkipPasswordFields { get; set; } = true;

    public void Reset()
    {
        _eventKey = default;
        _eventCheck = null;
        _passwordCheckedFocus = IntPtr.Zero;
        _focusCheck = null;
        lock (_processGate)
        {
            _processCheckedWindow = IntPtr.Zero;
            _processName = null;
        }
    }

    public TypingFocus Read()
    {
        var active = GetForegroundWindow();
        if (active == IntPtr.Zero)
            return default;

        var threadId = GetWindowThreadProcessId(active, out _);
        var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        var focus = active;
        if (threadId != 0 && GetGUIThreadInfo(threadId, ref info) && info.hwndFocus != IntPtr.Zero)
            focus = info.hwndFocus;

        return new TypingFocus(active, focus);
    }

    private IntPtr _transientCheckedWindow;
    private bool _transient;

    public bool IsTransient(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return true;

        if (hwnd == _transientCheckedWindow)
            return _transient;

        _classNameBuffer.Clear();
        var transient = GetClassName(hwnd, _classNameBuffer, _classNameBuffer.Capacity) > 0
                        && _classNameBuffer.ToString() is "#32768" or "tooltips_class32" or "IME" or "MSCTFIME UI";
        (_transientCheckedWindow, _transient) = (hwnd, transient);
        return transient;
    }

    public void NoteWinEvent(uint eventType, IntPtr hwnd, int idObject, int idChild)
    {
        if (eventType == EVENT_OBJECT_FOCUS)
        {
            // focus events repeat for the same element; rechecking would make it pending and clear the buffer mid-word
            var key = (hwnd, idObject, idChild);
            if (key == _eventKey && _eventCheck is not null)
                return;

            _eventKey = key;
            _eventCheck = SkipPasswordFields
                ? WindowsSecureInput.IsProtectedAccessibleObject(hwnd, idObject, idChild)
                : null;
            return;
        }

        if (eventType != EVENT_SYSTEM_FOREGROUND)
            return;

        _eventKey = default;
        _eventCheck = null;
        _passwordCheckedFocus = IntPtr.Zero;
        _focusCheck = null;
    }

    public bool IsPassword(IntPtr focus)
    {
        if (!SkipPasswordFields)
            return false;

        EnsureFocusCheckStarted(focus);

        if (_eventCheck is { } eventCheck && (!eventCheck.IsCompleted || eventCheck.Result))
            return true;

        return !_focusCheck!.IsCompleted || _focusCheck.Result;
    }

    // pending is not confirmed: failing closed would drop letters before a slow MSAA check resolves
    public bool IsConfirmedPassword(IntPtr focus)
    {
        if (!SkipPasswordFields)
            return false;

        EnsureFocusCheckStarted(focus);

        if (_eventCheck is { IsCompleted: true, Result: true })
            return true;

        return _focusCheck is { IsCompleted: true, Result: true };
    }

    public Task PasswordChecksDone(IntPtr focus)
    {
        if (!SkipPasswordFields)
            return Task.CompletedTask;

        EnsureFocusCheckStarted(focus);
        return Task.WhenAll(_eventCheck ?? Task.CompletedTask, _focusCheck!);
    }

    private void EnsureFocusCheckStarted(IntPtr focus)
    {
        if (_focusCheck is not null && focus == _passwordCheckedFocus)
            return;

        _passwordCheckedFocus = focus;
        _focusCheck = WindowsSecureInput.IsPasswordField(focus)
            ? Task.FromResult(true)
            : WindowsSecureInput.IsProtectedFocusedElement(focus);
    }

    public string? ForegroundProcessName()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return null;

        lock (_processGate)
        {
            if (hwnd == _processCheckedWindow)
                return _processName;

            _processCheckedWindow = hwnd;
            _processName = ReadProcessName(hwnd);
            return _processName;
        }
    }

    private static string? ReadProcessName(IntPtr hwnd)
    {
        var name = Path.GetFileNameWithoutExtension(ProcessPath(hwnd));
        return string.IsNullOrEmpty(name) ? null : name;
    }

    internal static string? ProcessPath(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
            return null;

        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero)
            return null;

        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            if (!QueryFullProcessImageName(process, 0, buffer, ref size) || size <= 0)
                return null;

            return buffer.ToString(0, size);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static readonly bool SelfElevated = IsElevated(GetCurrentProcess());

    private static (IntPtr Window, bool Outranks) _elevationChecked;

    // Windows drops keys a normal process sends to an elevated window, and says nothing about it
    public static bool ForegroundOutranksUs()
    {
        if (SelfElevated)
            return false;

        var window = GetForegroundWindow();
        if (_elevationChecked is var (checkedWindow, outranks) && checkedWindow == window && window != IntPtr.Zero)
            return outranks;

        outranks = WindowIsElevated(window);
        _elevationChecked = (window, outranks);
        return outranks;
    }

    private static bool WindowIsElevated(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var pid);
        if (pid == 0)
            return false;

        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero)
            return false;

        try
        {
            return IsElevated(process);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static bool IsElevated(IntPtr process)
    {
        const uint tokenQuery = 0x0008;
        const int tokenElevation = 20;
        if (!OpenProcessToken(process, tokenQuery, out var token))
            return false;

        try
        {
            return GetTokenInformation(token, tokenElevation, out var elevated, sizeof(int), out _) && elevated != 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    public static string ForegroundWindowName()
    {
        var sb = new StringBuilder(256);
        GetClassName(GetForegroundWindow(), sb, sb.Capacity);
        return sb.Length == 0 ? "?" : sb.ToString();
    }
}
