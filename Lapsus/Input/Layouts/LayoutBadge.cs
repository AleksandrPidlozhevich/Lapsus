using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Lapsus.Startup;
using Lapsus.Views;
using System;
using System.Globalization;
using System.Threading.Tasks;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Input;

public sealed class LayoutBadge : IDisposable
{

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(120);

    private static readonly TimeSpan MovingInterval = TimeSpan.FromMilliseconds(16);

    private static readonly TimeSpan MacIdleInterval = TimeSpan.FromMilliseconds(500);

    private const int MacIdleAfterEmpty = 4;

    private const double MaxBadgeDip = 240;

    private readonly AppExclusions _excludedApps;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _refreshRetry;
    private readonly WinEventDelegate _winEventProc;

    private CaretBadgeWindow? _window;

    private WindowsFocusProbe? _focus;

    private IntPtr _moveSizeHook;
    private bool _enabled;
    private bool _hostIsMoving;
    private string? _shownText;
    private bool _macSampleInFlight;
    private int _macEmptySamples;

    public LayoutBadge(AppExclusions excludedApps)
    {
        _excludedApps = excludedApps;

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
        _timer.Tick += (_, _) => TimerTick();
        _refreshRetry = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        _refreshRetry.Tick += OnRefreshRetry;

        _flashEnd = new DispatcherTimer(DispatcherPriority.Background) { Interval = FlashTime };
        _flashEnd.Tick += (_, _) => EndFlash();

        _winEventProc = OnHostMoved;
    }

    private static readonly TimeSpan FlashTime = TimeSpan.FromMilliseconds(700);

    private readonly DispatcherTimer _flashEnd;

    private bool _flashing;

    // The badge at the caret for a moment, its text in the accent colour: a word was just fixed unasked.
    // Shows whether or not the badge itself is switched on.
    public void Flash()
    {
        if (!IsSupported || _suspended)
            return;

        _flashing = true;
        _flashEnd.Stop();
        _flashEnd.Start();
        // Without a caret the same mark shows by the mouse pointer.
        _pointerBadge.ShowFor((int)FlashTime.TotalMilliseconds, Environment.TickCount64);

        // The caret has not moved to the end of the fixed word yet; the retry places the badge there.
        Tick();
        _refreshRetry.Stop();
        _refreshRetry.Start();
    }

    private string? _hint;

    // Shows even while the badge itself is switched off.
    public void ShowHint(string? hint)
    {
        if (!IsSupported || hint == _hint)
            return;

        _hint = hint;
        if (_suspended)
            return;

        if (hint is null && !_enabled && !_flashing)
        {
            Hide();
            return;
        }

        Tick();
        _refreshRetry.Stop();
        _refreshRetry.Start();
    }

    private void EndFlash()
    {
        _flashEnd.Stop();
        _flashing = false;
        if (_window is not null)
            _window.Highlighted = false;

        if (_enabled || _hint is not null)
            Tick();
        else
            Hide();
    }

    // The sandbox has no Accessibility, and without it there is no caret to place the badge at.
    public static bool IsSupported =>
        OperatingSystem.IsWindows() || (OperatingSystem.IsMacOS() && !MacSandbox.IsSandboxed);

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
                return;

            _enabled = value;
            if (value && IsSupported)
            {
                HookMoveSize();
                if (OperatingSystem.IsMacOS())
                    MacDisplayChanges.Subscribe(OnDisplaysChanged);
                _timer.Start();
            }
            else
            {
                UnhookMoveSize();
                if (OperatingSystem.IsMacOS())
                    MacDisplayChanges.Unsubscribe();
                _timer.Stop();
                _refreshRetry.Stop();
                _timer.Interval = Interval;
                _macEmptySamples = 0;
                _hostIsMoving = false;
                Hide();
            }
        }
    }

    private bool _suspended;

    // While dictation's microphone badge shows in the same place, this one keeps out of its way.
    public bool Suspended
    {
        get => _suspended;
        set
        {
            if (_suspended == value)
                return;

            _suspended = value;
            if (value)
                Hide();
            else
                Refresh();
        }
    }

    public void Dispose()
    {
        Enabled = false;
        _refreshRetry.Stop();
        _flashEnd.Stop();
        _flashing = false;
        _window?.Close();
        _window = null;
    }

    private void HookMoveSize()
    {
        if (!OperatingSystem.IsWindows() || _moveSizeHook != IntPtr.Zero)
            return;

        _moveSizeHook = SetWinEventHook(
            EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND,
            IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
    }

    private void UnhookMoveSize()
    {
        if (!OperatingSystem.IsWindows() || _moveSizeHook == IntPtr.Zero)
            return;

        UnhookWinEvent(_moveSizeHook);
        _moveSizeHook = IntPtr.Zero;
    }

    private void OnHostMoved(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_enabled)
                return;

            _hostIsMoving = eventType == EVENT_SYSTEM_MOVESIZESTART;
            _timer.Interval = _hostIsMoving ? MovingInterval : Interval;
            Tick();
        });
    }

    public void Refresh()
    {
        if (!_enabled)
            return;

        Tick();
        _refreshRetry.Stop();
        _refreshRetry.Start();
    }

    private void OnDisplaysChanged()
    {
        if (!_enabled)
            return;

        _shownText = null;
        Refresh();
    }

    private void OnRefreshRetry(object? sender, EventArgs e)
    {
        _refreshRetry.Stop();
        if (_enabled || _flashing || _hint is not null)
            Tick();
    }

    internal static readonly TimeSpan ActiveAfterInput = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan IdleResample = TimeSpan.FromSeconds(1);

    private nint _sampledOwner;
    private long _sampledAt;

    internal static bool ShouldSample(uint msSinceInput, bool ownerChanged, bool hostMoving, long msSinceSample) =>
        ownerChanged || hostMoving || msSinceInput < ActiveAfterInput.TotalMilliseconds
        || msSinceSample >= IdleResample.TotalMilliseconds;

    // Every sample is a cross-process query into the focused app; while the user is idle a slow resample is enough.
    private void TimerTick()
    {
        if (!ShouldSample(MsSinceInput(), SampleOwner() != _sampledOwner, _hostIsMoving,
                Environment.TickCount64 - _sampledAt))
            return;

        Tick();
    }

    private static nint SampleOwner() =>
        OperatingSystem.IsWindows() ? NativeMethods.GetForegroundWindow()
        : OperatingSystem.IsMacOS() ? MacFrontmost.ProcessId()
        : 0;

    private static uint MsSinceInput() =>
        OperatingSystem.IsWindows() ? MillisecondsSinceInput()
        : OperatingSystem.IsMacOS() ? MacOSNativeMethods.MillisecondsSinceInput()
        : 0;

    private void Tick()
    {
        if (!IsSupported)
            return;

        (_sampledOwner, _sampledAt) = (SampleOwner(), Environment.TickCount64);

        if (OperatingSystem.IsMacOS())
        {
            SampleMacOffThread();
            return;
        }

        var caret = ReadCaret(out var field);
        if (OperatingSystem.IsWindows())
        {
            var owner = NativeMethods.GetForegroundWindow();
            _uia ??= new WindowsUiAutomation.Sampler();
            if (_uia.For(owner) is { } uia)
            {
                caret = uia.ReadOnly ? default : CaretBadgePlacement.Pick(caret, uia.Caret);
                if (CaretBadgePlacement.Holds(uia.Field, caret))
                    field = uia.Field;
            }
            _uia.Request(owner);
        }
        Apply(ForegroundProcessName(), caret, field);
    }

    private WindowsUiAutomation.Sampler? _uia;

    // Accessibility calls can block for up to their timeout when the target app is busy, so on macOS
    // they run on a worker and the UI thread only applies the result. One sample is in flight at a time.
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private void SampleMacOffThread()
    {
        if (_macSampleInFlight)
            return;

        _macSampleInFlight = true;
        _ = Task.Run(() => new MacSample(MacCaretProbe.ForegroundProcessName(), MacCaretProbe.Read(out var field), field))
            .ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                _macSampleInFlight = false;
                if ((_enabled || _flashing || _hint is not null) && t.IsCompletedSuccessfully)
                    Apply(t.Result.ProcessName, t.Result.Caret, t.Result.Field);
            }), TaskScheduler.Default);
    }

    private void Apply(string? processName, CaretBounds caret, CaretBounds field)
    {
        if (_suspended)
            return;

        if (OperatingSystem.IsMacOS())
            NoteMacCaret(!caret.IsEmpty);

        if (_excludedApps.Contains(processName))
        {
            Hide();
            return;
        }

        var text = LayoutCode();
        var now = Environment.TickCount64;
        _pointerBadge.Note(text, now);

        if (_hint is { } hint && !caret.IsEmpty)
        {
            Show(hint + " ⇥", caret, field);
            return;
        }

        if (!_enabled && !_flashing)
        {
            Hide();
            return;
        }

        if (caret.IsEmpty)
        {

            if (_hostIsMoving)
                return;

            if (text is not null && _pointerBadge.IsShowing(now) && PointerAnchor.Read() is { } pointer)
                Show(text, pointer);
            else
                Hide();
            return;
        }

        if (text is null)
        {
            Hide();
            return;
        }

        Show(text, caret, field);
    }

    private PointerBadgeClock _pointerBadge;

    // Empty carets are the common case (no focused field). After a few of them, poll slower until one appears.
    private void NoteMacCaret(bool found)
    {
        if (found)
        {
            _macEmptySamples = 0;
            if (_timer.Interval != Interval)
                _timer.Interval = Interval;
            return;
        }

        if (_macEmptySamples < MacIdleAfterEmpty)
            _macEmptySamples++;

        if (_macEmptySamples >= MacIdleAfterEmpty && _timer.Interval != MacIdleInterval)
            _timer.Interval = MacIdleInterval;
    }

    private readonly record struct MacSample(string? ProcessName, CaretBounds Caret, CaretBounds Field);

    private string? ForegroundProcessName()
    {
        if (OperatingSystem.IsWindows())
        {
            _focus ??= new WindowsFocusProbe();
            return _focus.ForegroundProcessName();
        }

        return OperatingSystem.IsMacOS() ? MacCaretProbe.ForegroundProcessName() : null;
    }

    private static CaretBounds ReadCaret(out CaretBounds field)
    {
        field = default;
        if (OperatingSystem.IsWindows())
            return WindowsCaretProbe.Read(out field);

        return OperatingSystem.IsMacOS() ? MacCaretProbe.Read(out field) : default;
    }

    private static string? LayoutCode()
    {
        if (OperatingSystem.IsWindows())
            return WindowsLayoutCode(ForegroundKeyboardLayout());

        if (OperatingSystem.IsMacOS())
            return MacLayoutCode();

        return null;
    }

    private static string? WindowsLayoutCode(IntPtr hkl)
    {
        if (LayoutLanguageResolver.FromWindowsLangId(hkl) is { } known)
            return known.ToUpperInvariant();

        try
        {
            var name = new CultureInfo((int)(hkl.ToInt64() & 0xFFFF)).TwoLetterISOLanguageName;

            return name is { Length: 2 } and not "iv" ? name.ToUpperInvariant() : null;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    private static string? MacLayoutCode()
    {
        if (!OperatingSystem.IsMacOS())
            return null;

        var code = MacInstalledLayouts.CurrentLanguageCode();
        return code is { Length: 2 } and not "iv" ? code.ToUpperInvariant() : null;
    }

    private void Show(string text, CaretBounds caret, CaretBounds field = default)
    {
        var window = _window ??= new CaretBadgeWindow();
        window.Text = text;
        window.Highlighted = _flashing;

        var screen = ScreenAt(window, caret);
        var scale = screen?.Scaling ?? 1;
        var workArea = screen?.WorkingArea ?? default;
        var position = CaretBadgePlacement.For(caret, PixelSizeOf(window, scale), workArea, scale, field);

        if (_shownText == text && window.IsVisible && window.NativePosition == position)
            return;

        _shownText = text;
        window.MoveTo(position);

        if (window.IsVisible)
            return;

        window.Show();

        window.MoveTo(CaretBadgePlacement.For(caret, PixelSizeOf(window, scale), workArea, scale, field));
    }

    private static Screen? ScreenAt(Window window, CaretBounds caret)
    {
        var screens = window.Screens;
        return screens?.ScreenFromPoint(new PixelPoint(caret.Left, caret.Top)) ?? screens?.Primary;
    }

    private static PixelSize PixelSizeOf(Window window, double scale)
    {
        var size = window.Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0)
            return default;

        return PixelSize.FromSize(
            new Size(Math.Min(size.Width, MaxBadgeDip), Math.Min(size.Height, MaxBadgeDip)),
            scale);
    }

    private void Hide()
    {
        if (_window is { IsVisible: true })
            _window.Hide();

        _shownText = null;
    }
}
