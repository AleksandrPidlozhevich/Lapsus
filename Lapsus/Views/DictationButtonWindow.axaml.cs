using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Lapsus.Localization;
using System;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Views;

public partial class DictationButtonWindow : Window
{
    private const int BottomGap = 10;

    private readonly Border _pill;
    private readonly Border _micDisc;
    private readonly Border _cancel;
    private readonly Border _done;
    private readonly VoiceWave _wave;
    private readonly TextBlock _elapsed;
    private readonly TextBlock _label;
    private string _idleText = "";

    public DictationButtonWindow()
    {
        AvaloniaXamlLoader.Load(this);
        _pill = this.FindControl<Border>("Pill")!;
        _micDisc = this.FindControl<Border>("MicDisc")!;
        _cancel = this.FindControl<Border>("CancelButton")!;
        _done = this.FindControl<Border>("DoneButton")!;
        _wave = this.FindControl<VoiceWave>("Wave")!;
        _elapsed = this.FindControl<TextBlock>("Elapsed")!;
        _label = this.FindControl<TextBlock>("Label")!;
        _wave.Clock = _elapsed;
        if (OperatingSystem.IsWindows())
        {
            Win32Properties.AddWndProcHookCallback(this, WndProc);
        }
        else
        {
            _pill.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Left)
                    Click(e.GetPosition(this));
            };
        }

        SizeChanged += (_, _) => Place();
    }

    private const uint WmMouseActivate = 0x0021;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmMouseMove = 0x0200;
    private const uint WmCaptureChanged = 0x0215;
    private const int MaNoActivate = 3;
    private const int DragThreshold = 4;

    private bool _pressed;
    private bool _dragging;
    private POINT _pressCursor;
    private PixelPoint _pressPosition;

    // WS_EX_NOACTIVATE isn't enough: Avalonia focuses its window on a button press, so clicks are handled here
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmMouseActivate:
                handled = true;
                return MaNoActivate;
            case WmLButtonDown:
                handled = true;
                if (GetCursorPos(out _pressCursor))
                {
                    _pressed = true;
                    _dragging = false;
                    _pressPosition = Position;
                    SetCapture(hwnd);
                }
                return IntPtr.Zero;
            case WmMouseMove when _pressed && GetCursorPos(out var cursor):
                int dx = cursor.x - _pressCursor.x, dy = cursor.y - _pressCursor.y;
                var threshold = DragThreshold * (Screens.ScreenFromWindow(this)?.Scaling ?? 1);
                _dragging |= Math.Abs(dx) > threshold || Math.Abs(dy) > threshold;
                if (_dragging)
                    Position = new PixelPoint(_pressPosition.X + dx, _pressPosition.Y + dy);
                return IntPtr.Zero;
            case WmLButtonUp:
                handled = true;
                var dragged = _dragging;
                _pressed = _dragging = false;
                ReleaseCapture();
                if (!dragged)
                {
                    if (GetCursorPos(out var at))
                        Click(this.PointToClient(new PixelPoint(at.x, at.y)));
                }
                else if (Bounds.Width > 0)
                {
                    var size = PixelSize.FromSize(Bounds.Size, Scaling());
                    Spot = new PixelPoint(Position.X + size.Width / 2, Position.Y + size.Height / 2);
                    Place();
                    Moved?.Invoke(Spot.Value);
                }
                return IntPtr.Zero;
            case WmCaptureChanged when _pressed:
                _pressed = _dragging = false;
                return IntPtr.Zero;
            default:
                return IntPtr.Zero;
        }
    }

    public event Action? Clicked;

    public event Action? CancelClicked;

    // the cross cancels; anywhere else, the tick included, does what the hotkey does
    private void Click(Point at)
    {
        if (_cancel.IsVisible && _cancel.TranslatePoint(default, this) is { } origin
                              && new Rect(origin, _cancel.Bounds.Size).Contains(at))
            CancelClicked?.Invoke();
        else
            Clicked?.Invoke();
    }

    public event Action<PixelPoint>? Moved;

    public PixelPoint? Spot { get; set; }

    public void Describe(string hotkey, string tip)
    {
        _idleText = hotkey;
        ToolTip.SetTip(_pill, tip);
        ShowState(_state, _text, _dictating);
    }

    private VoiceWaveMode _state;
    private bool _dictating;
    private string? _text;

    // dictating: there is something to cancel, unlike a translation of the selection
    public void ShowState(VoiceWaveMode state, string? text, bool dictating)
    {
        _state = state;
        _text = text;
        _dictating = dictating;
        var busy = state != VoiceWaveMode.Off;
        var listening = state == VoiceWaveMode.Listening;
        _pill.Classes.Set("active", dictating);
        _pill.Classes.Set("waveOnly", busy && !dictating);
        _micDisc.IsVisible = !busy;
        _cancel.IsVisible = dictating;
        _wave.IsVisible = busy;
        _done.IsVisible = _elapsed.IsVisible = listening;
        _wave.Mode = state;
        _label.Text = text is { Length: > 0 } ? text
            : listening ? Localizer.Instance["Voice_Listening"]
            : busy ? "" : _idleText;
        _label.IsVisible = _label.Text.Length > 0;
    }

    public void ShowLevel(float level) => _wave.Push(level);

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Place();

        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == IntPtr.Zero)
            return;

        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    private double Scaling() => Screens.ScreenFromWindow(this)?.Scaling ?? Screens.Primary?.Scaling ?? 1;

    private void Place()
    {
        if (_dragging || Bounds.Width <= 0)
            return;
        var screen = Spot is { } spot ? Screens.ScreenFromPoint(spot) ?? Screens.Primary : Screens.Primary;
        if (screen is null)
            return;

        var area = screen.WorkingArea;
        var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
        var gap = (int)(BottomGap * screen.Scaling);
        var x = Spot?.X - size.Width / 2 ?? area.X + (area.Width - size.Width) / 2;
        var y = Spot?.Y - size.Height / 2 ?? area.Bottom - size.Height - gap;
        Position = new PixelPoint(
            Math.Clamp(x, area.X, Math.Max(area.X, area.Right - size.Width)),
            Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - size.Height)));
    }
}
