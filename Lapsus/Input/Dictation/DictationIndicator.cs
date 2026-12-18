using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Lapsus.Audio;
using Lapsus.Views;
using System;
using System.Threading;

namespace Lapsus.Input.Dictation;

internal sealed class DictationIndicator : IDictationIndicator, IDisposable
{
    private static readonly TimeSpan MessageTime = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan HintTime = TimeSpan.FromSeconds(3);

    private const double MaxBadgeDip = 480;

    private const double QuietOpacity = 0.7;

    private static readonly TimeSpan FollowInterval = TimeSpan.FromMilliseconds(120);

    private const int MissesToHide = 3;


    private readonly LayoutBadge? _layoutBadge;
    private readonly Func<string> _listeningHint;
    private readonly Func<bool> _sounds;
    private readonly DispatcherTimer _hideMessage;
    private readonly DispatcherTimer _hideHint;
    private readonly DispatcherTimer _follow;
    private CaretBadgeWindow? _window;
    private DictationButtonWindow? _button;
    private int _levelPosted;
    private float _level;
    private bool _listening;

    public DictationIndicator(LayoutBadge? layoutBadge, Func<string> listeningHint, Func<bool> sounds)
    {
        _layoutBadge = layoutBadge;
        _listeningHint = listeningHint;
        _sounds = sounds;
        _hideMessage = new DispatcherTimer { Interval = MessageTime };
        _hideMessage.Tick += (_, _) => Hide();
        _hideHint = new DispatcherTimer { Interval = HintTime };
        _hideHint.Tick += (_, _) =>
        {
            _hideHint.Stop();
            if (_listening)
                Show(VoiceWaveMode.Listening, "");
        };
        _follow = new DispatcherTimer(DispatcherPriority.Background) { Interval = FollowInterval };
        _follow.Tick += (_, _) => Follow();
    }

    public Action? ButtonClicked { get; set; }
    public Action? ButtonCancelled { get; set; }
    public PixelPoint? ButtonSpot { get; set; }
    public Action<PixelPoint>? ButtonMoved { get; set; }

    public void SetButton(bool visible, string hotkey, string tip)
    {
        if (!visible)
        {
            _button?.Hide();
            return;
        }

        if (_button is null)
        {
            _button = new DictationButtonWindow { Spot = ButtonSpot };
            _button.Clicked += () => ButtonClicked?.Invoke();
            _button.CancelClicked += () => ButtonCancelled?.Invoke();
            _button.Moved += spot => ButtonMoved?.Invoke(spot);
        }

        _button.Describe(hotkey, tip);
        if (!_button.IsVisible)
            _button.Show();
    }

    public void ShowListening()
    {
        _listening = true;
        _translating = false;
        if (_sounds())
            DictationSounds.Play(start: true);
        Show(VoiceWaveMode.Listening, _listeningHint());
        _hideHint.Start();
    }

    public void SetLevel(float level)
    {
        Volatile.Write(ref _level, level);
        if (Interlocked.Exchange(ref _levelPosted, 1) == 1)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _levelPosted, 0);
            if (!_listening)
                return;
            var level = Volatile.Read(ref _level);
            if (_window is { IsVisible: true } window)
                window.ShowLevel(level);
            if (_button is { IsVisible: true } button)
                button.ShowLevel(level);
        }, DispatcherPriority.Background);
    }

    public void ShowHeard(string text)
    {
        if (!_listening || !_hideHint.IsEnabled)
            return;
        _hideHint.Stop();
        Show(VoiceWaveMode.Listening, "");
    }

    public void ShowWorking()
    {
        _listening = false;
        _hideHint.Stop();
        _translating = false;
        if (_sounds())
            DictationSounds.Play(start: false);
        Show(VoiceWaveMode.Working, "");
    }

    public void ShowTranslating() => Show(VoiceWaveMode.Translating, "");

    // a translation of the selection, not of dictated words: nothing on the button to cancel
    private bool _translating;

    public void ShowBusy()
    {
        _listening = false;
        _translating = true;
        _hideHint.Stop();
        Show(VoiceWaveMode.Translating, "");
    }

    public void ShowMessage(string message)
    {
        _listening = false;
        _translating = false;
        _hideHint.Stop();
        if (_button is { IsVisible: true })
        {
            _onButton = true;
            _follow.Stop();
            _away = false;
            if (_window is { IsVisible: true })
                _window.Hide();
        }
        Show(VoiceWaveMode.Off, message);
        _hideMessage.Start();
    }

    public void Hide()
    {
        _listening = false;
        _translating = false;
        _onButton = false;
        _hideHint.Stop();
        _hideMessage.Stop();
        _follow.Stop();
        _away = false;
        _overFullScreen = false;
        _placement++;
        _button?.ShowState(VoiceWaveMode.Off, null, dictating: false);
        if (_window is { } window)
        {
            window.Mode = VoiceWaveMode.Off;
            if (window.IsVisible)
                window.Hide();
        }
        if (_layoutBadge is not null)
            _layoutBadge.Suspended = false;
    }

    private void Show(VoiceWaveMode wave, string text)
    {
        _hideMessage.Stop();
        if (_layoutBadge is not null)
            _layoutBadge.Suspended = true;

        var window = _window ??= new CaretBadgeWindow();
        if (!_onButton && !_away && !_overFullScreen && !window.IsVisible)
        {
            if (OperatingSystem.IsWindows() && FullScreenOwnsDisplay())
                _overFullScreen = true;
            else if (Anchor())
            {
                window.Show();
                _placement++;
                _follow.Start();
                Follow();
            }
            else
            {
                _onButton = true;
                _placement++;
                _follow.Start();
                Follow();
            }
        }

        _state = (wave, text);
        if (_onButton)
        {
            _button?.ShowState(wave, text, dictating: wave != VoiceWaveMode.Off && !_translating);
            return;
        }

        if (_overFullScreen)
            return;

        Render(window);
        if (!_away)
            Place(window, resized: true);
    }

    private (VoiceWaveMode Wave, string Text) _state;

    private void Render(CaretBadgeWindow window)
    {
        var (wave, text) = _state;
        window.Mode = wave;
        window.Text = text;
        window.Opacity = wave == VoiceWaveMode.Listening && text.Length == 0 ? QuietOpacity : 1;
        var onButton = _translating ? VoiceWaveMode.Off : wave;
        _button?.ShowState(onButton, null, dictating: onButton != VoiceWaveMode.Off);
    }

    private CaretBounds _anchor;
    private CaretBounds _field;
    private bool _textBelow;
    private PixelPoint? _placed;
    private Size _placedSize;
    private int _placedWidth;
    private int _placement;
    private bool _onButton;

    private nint _owner;

    private bool _onCaret;

    private bool _away;

    private int _misses;
    private bool _overFullScreen;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool FullScreenOwnsDisplay() =>
        GameDetector.GameInFront()
        || (NativeMethods.SHQueryUserNotificationState(out var state) == 0 && state == NativeMethods.QUNS_PRESENTATION_MODE);
    private bool _sampling;

    private void Place(CaretBadgeWindow window, bool resized = false)
    {
        var screen = window.Screens?.ScreenFromPoint(new PixelPoint(_anchor.Left, _anchor.Top)) ?? window.Screens?.Primary;
        var scale = screen?.Scaling ?? 1;
        var size = window.Bounds.Size;
        var badge = size.Width > 0 && size.Height > 0
            ? PixelSize.FromSize(new Size(Math.Min(size.Width, MaxBadgeDip), Math.Min(size.Height, MaxBadgeDip)), scale)
            : default;
        var workArea = screen?.WorkingArea ?? default;
        var position = CaretBadgePlacement.For(_anchor, badge, workArea, scale, _field, _textBelow);
        if (resized && _placed is { } placed && badge.Width > 0 && workArea.Width > 0)
            position = new PixelPoint(Math.Max(workArea.X, Math.Min(placed.X, workArea.Right - badge.Width)), position.Y);
        (_placed, _placedSize, _placedWidth) = (position, size, badge.Width);
        window.MoveTo(position);
    }

    private bool Anchor()
    {
        _owner = Owner();
        _placed = null;
        _misses = 0;
        _field = default;
        _textBelow = false;
        _onCaret = false;
        if (OperatingSystem.IsWindows())
        {
            _uia?.Clear();
            var caret = WindowsCaretProbe.Read(out var field);
            if (!caret.IsEmpty)
            {
                (_anchor, _field, _onCaret) = (caret, field, true);
                return true;
            }
            if (_button is { IsVisible: true })
                return false;
        }

        _anchor = PointerAnchor.Read() ?? new CaretBounds(0, 0, 1, 18);
        return true;
    }

    private static nint Owner()
    {
        if (OperatingSystem.IsWindows())
            return NativeMethods.GetForegroundWindow();
        return OperatingSystem.IsMacOS() ? MacFrontmost.ProcessId() : 0;
    }

    private WindowsUiAutomation.Sampler? _uia;

    private void Follow()
    {
        if (OperatingSystem.IsWindows())
        {
            var caret = WindowsCaretProbe.Read(out var field);
            var owner = Owner();
            var textBelow = false;
            _uia ??= new WindowsUiAutomation.Sampler();
            if (_uia.For(owner) is { } uia)
            {
                caret = uia.ReadOnly ? default : CaretBadgePlacement.Pick(caret, uia.Caret);
                if (CaretBadgePlacement.Holds(uia.Field, caret))
                    (field, textBelow) = (uia.Field, uia.TextBelow);
            }
            Apply(owner, caret, field, textBelow);
            _uia.Request(owner);
            return;
        }

        if (!OperatingSystem.IsMacOS() || !LayoutBadge.IsSupported || _sampling)
            return;

        _sampling = true;
        var placement = _placement;
        _ = System.Threading.Tasks.Task.Run(ReadMac).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _sampling = false;
            if (placement == _placement && t.IsCompletedSuccessfully)
                Apply(t.Result.Owner, t.Result.Caret, t.Result.Field, textBelow: false);
        }), System.Threading.Tasks.TaskScheduler.Default);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static (nint Owner, CaretBounds Caret, CaretBounds Field) ReadMac()
    {
        var caret = MacCaretProbe.Read(out var field);
        return (MacFrontmost.ProcessId(), caret, field);
    }

    private void Apply(nint owner, CaretBounds caret, CaretBounds field, bool textBelow)
    {
        if (!_follow.IsEnabled || _window is not { } window)
            return;

        if (!caret.IsEmpty && owner == _owner)
        {
            _misses = 0;
            _onCaret = true;
            if (_onButton)
            {
                _onButton = false;
                _away = false;
                _placed = null;
                window.Show();
                Render(window);
            }
            else if (_away)
            {
                _away = false;
                window.Show();
            }
            else if (field == _field && textBelow == _textBelow
                     && CaretBadgePlacement.Settled(_anchor, caret, _placedWidth))
            {
                if (window.Bounds.Size != _placedSize)
                    Place(window, resized: true);
                return;
            }

            (_anchor, _field, _textBelow) = (caret, field, textBelow);
            Place(window);
            return;
        }

        if (_onButton || !_onCaret || _away || ++_misses < MissesToHide)
            return;

        _away = true;
        window.Hide();
    }

    public void Dispose()
    {
        _hideMessage.Stop();
        _hideHint.Stop();
        _follow.Stop();
        _window?.Close();
        _window = null;
        _button?.Close();
        _button = null;
    }
}
