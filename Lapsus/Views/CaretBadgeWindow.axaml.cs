using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using System;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Views;

public partial class CaretBadgeWindow : Window
{
    private readonly TextBlock _label;
    private readonly Border _card;
    private readonly StackPanel _voice;
    private readonly VoiceWave _wave;
    private readonly TextBlock _elapsed;

    public CaretBadgeWindow()
    {
        AvaloniaXamlLoader.Load(this);
        _label = this.FindControl<TextBlock>("Label")
                 ?? throw new InvalidOperationException("CaretBadgeWindow.axaml has no Label.");
        _card = this.FindControl<Border>("Card")!;
        _voice = this.FindControl<StackPanel>("Voice")!;
        _wave = this.FindControl<VoiceWave>("Wave")!;
        _elapsed = this.FindControl<TextBlock>("Elapsed")!;
        _wave.Clock = _elapsed;
    }

    public string Text
    {
        get => _label.Text ?? string.Empty;
        set
        {
            _label.Text = value;
            _label.IsVisible = value.Length > 0;
        }
    }

    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#2F6FED"));

    public bool Highlighted
    {
        set
        {
            if (value)
                _label.Foreground = Accent;
            else
                _label.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    // true: recording; false: working the words out; null: not dictating
    public bool? Microphone
    {
        set
        {
            _card.Classes.Set("voice", value is not null);
            _voice.IsVisible = value is not null;
            _elapsed.IsVisible = value == true;
            _wave.Mode = value switch
            {
                true => VoiceWaveMode.Listening,
                false => VoiceWaveMode.Working,
                null => VoiceWaveMode.Off,
            };
        }
    }

    public void ShowLevel(float level) => _wave.Push(level);

    public PixelPoint NativePosition
    {
        get
        {
            if (OperatingSystem.IsWindows()
                && TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero
                && GetWindowRect(hwnd, out var rect))
                return new PixelPoint(rect.left, rect.top);

            return Position;
        }
    }

    public void MoveTo(PixelPoint position)
    {
        Position = position;
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } hwnd
                                         || hwnd == IntPtr.Zero)
            return;

        // Avalonia sets Topmost once and other topmost apps can bury the badge, so reassert on every move
        SetWindowPos(hwnd, HWND_TOPMOST, position.X, position.Y, 0, 0,
            SWP_NOSIZE | SWP_NOACTIVATE);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (OperatingSystem.IsMacOS())
        {
            MacOverlayWindow.Apply(this);
            return;
        }

        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } hwnd
                                         || hwnd == IntPtr.Zero)
            return;

        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr(hwnd, GWL_EXSTYLE,
            new IntPtr(style | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));

        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }
}
