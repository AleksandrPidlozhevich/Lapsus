using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using System;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Views;

public partial class DictationButtonWindow : Window
{
    private static readonly IBrush Idle = new SolidColorBrush(Color.Parse("#8B8D98"));
    private static readonly IBrush Listening = new SolidColorBrush(Color.Parse("#E5484D"));

    private const int BottomGap = 10;

    private readonly Border _pill;
    private readonly Canvas _mic;
    private readonly Path _micHead;
    private readonly Path _micStand;
    private readonly TextBlock _label;
    private string _idleText = "";

    public DictationButtonWindow()
    {
        AvaloniaXamlLoader.Load(this);
        _pill = this.FindControl<Border>("Pill")!;
        _mic = this.FindControl<Canvas>("Mic")!;
        _micHead = this.FindControl<Path>("MicHead")!;
        _micStand = this.FindControl<Path>("MicStand")!;
        _label = this.FindControl<TextBlock>("Label")!;
        if (OperatingSystem.IsWindows())
        {
            Win32Properties.AddWndProcHookCallback(this, WndProc);
        }
        else
        {
            _pill.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Left)
                    Clicked?.Invoke();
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

    // WS_EX_NOACTIVATE alone is not enough: Avalonia focuses its window on a button press, which took focus away
    // from the field being dictated into (the desktop ended up active). The clicks are handled here instead.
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
                    Clicked?.Invoke();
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

    public event Action<PixelPoint>? Moved;

    public PixelPoint? Spot { get; set; }

    public void Describe(string hotkey, string tip)
    {
        _idleText = hotkey;
        ToolTip.SetTip(_pill, tip);
        ShowState(_state, _text);
    }

    private bool? _state;
    private string? _text;

    // Where there is no caret, this button stands in for the caret badge.
    public void ShowState(bool? listening, string? text)
    {
        _state = listening;
        _text = text;
        var brush = listening == true ? Listening : Idle;
        _micHead.Fill = brush;
        _micStand.Stroke = brush;
        _mic.Opacity = 1;
        _label.Text = text is { Length: > 0 }
            ? text
            : listening switch
            {
                null => _idleText,
                true => "",
                false => "…"
            };
        _label.IsVisible = _label.Text.Length > 0;
    }

    public void ShowLevel(float level)
    {
        _mic.Opacity = 0.45 + 0.55 * Math.Clamp(level * 12, 0, 1);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Place();

        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == IntPtr.Zero)
            return;

        // Clickable, but never activated: focus stays in the app being dictated into.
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
