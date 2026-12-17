using Lapsus.Core.Input;
using Lapsus.Localization;
using System;
using System.Text;
using System.Threading;

namespace Lapsus.Input;

internal sealed partial class MacOSInputBackend
{
    private readonly Lock _procNameGate = new();
    private readonly StringBuilder _procNameBuffer = new(256);
    private int _procNameCachedPid;
    private string _procNameCached = "?";

    protected override string ForegroundAppName()
    {
        return ProcessName(ResolveForegroundPid());
    }

    private string ProcessName(int pid)
    {
        if (pid <= 0)
            return "?";

        lock (_procNameGate)
        {
            if (pid == _procNameCachedPid)
                return _procNameCached;

            _procNameCached = MacProcessNames.Read(pid, _procNameBuffer) ?? "?";
            _procNameCachedPid = pid;
            return _procNameCached;
        }
    }

    private int ResolveForegroundPid()
    {
        var known = Volatile.Read(ref _lastForegroundPid);
        if (known > 0)
            return known;

        var pid = MacTypingFocusWatcher.ReadFocus(out _).Pid;
        if (pid > 0)
            Interlocked.Exchange(ref _lastForegroundPid, pid);

        return pid;
    }

    private void RememberExclusion(int pid)
    {
        if (pid <= 0)
            return;

        var name = ProcessName(pid);
        if (name == "?")
            return;

        var packed = ((long)pid << 32) | (ExcludedApps.Contains(name) ? 1L : 0L);
        Volatile.Write(ref _excludedSnapshot, packed);
    }

    private bool ShouldSwallowHotkey(int eventPid)
    {
        if (ExcludedApps.IsEmpty)
            return true;

        var packed = Volatile.Read(ref _excludedSnapshot);
        var snapshotPid = (int)(packed >> 32);
        var excluded = (packed & 1L) != 0;
        return TapUiGate.SwallowHotkey(eventPid, snapshotPid, excluded);
    }

    protected override string? ForegroundProcessName()
    {
        var name = ForegroundAppName();
        return name == "?" ? null : name;
    }

    protected override string? PlatformInputBlockedReason(bool passwords, bool ime)
    {
        if (passwords && SkipPasswordFields && IsSecureInputEnabled())
            return Localizer.Instance["Diag_SecureField"];

        if (ime && MacInstalledLayouts.CurrentSourceIsInputMethod())
            return Localizer.Instance["Diag_ImeActive"];

        return null;
    }

    private const int SecureInputCacheMs = 200;

    private long _secureInputCheckedAt;

    private bool _secureInputEnabled;

    // Secure Event Input only flips on focus changes, so a short cache is enough
    private bool IsSecureInputEnabled()
    {
        var now = Environment.TickCount64;
        if (now - _secureInputCheckedAt < SecureInputCacheMs)
            return _secureInputEnabled;

        _secureInputEnabled = MacOSNativeMethods.IsSecureEventInputEnabled();
        _secureInputCheckedAt = now;
        return _secureInputEnabled;
    }

    protected override string? TypingBlockedReason()
    {
        if (DiscardBufferIfFocusChanged(Volatile.Read(ref _lastEventSourcePid)))
        {
            _deadKeyState = 0;
            return Localizer.Instance.Format("Diag_FocusChanged", ForegroundAppName());
        }

        // the app holds the accent as marked text; no known safe way to replace around it
        if (_deadKeyState != 0)
            return Localizer.Instance["Diag_DeadKeyPending"];

        return InputBlockedReason();
    }
}
