using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using System;
using System.Diagnostics;
using System.Threading;

namespace Lapsus.Views;

public enum VoiceWaveMode { Off, Listening, Working, Translating }

public sealed class VoiceWave : Control
{
    private const int Dots = 11;
    private const double Pitch = 7.5;
    private const double MinRadius = 1.5;
    private const double MaxRadius = 4;
    private const double WaveHeight = 16;
    private const double StepSeconds = 0.07;
    private const int Shades = 11;

    private const double IconSize = 16;
    private const double WordsFrom = 22;
    private const double WordGap = 4;
    private const double WordHeight = 6;
    private const double PassSeconds = 1.3;
    private const double FlipSeconds = 0.45;
    private const double FlipDelay = 0.18;
    private static readonly double[] Words = [17, 10, 14, 8];
    private static readonly Geometry TranslateIcon = Geometry.Parse(
        "M12.87 15.07l-2.54-2.51.03-.03c1.74-1.94 2.98-4.17 3.71-6.53H17V4h-7V2H8v2H1v1.99h11.17C11.5 7.92 10.44 9.75 9 11.35 8.07 10.32 7.3 9.19 6.69 8h-2c.73 1.63 1.73 3.17 2.98 4.56l-5.09 5.02L4 19l5-5 3.11 3.11.76-2.04zM18.5 10h-2L12 22h2l1.12-3h4.75L21 22h2l-4.5-12zm-2.62 7l1.62-4.33L19.12 17h-3.24z");

    private readonly double[] _history = new double[Dots];
    private float _level;
    private double _smoothed;
    private double _sinceStep;
    private double _lastFrame;
    private double _clock;
    private double _modeFrom;
    private int _shownSeconds;
    private VoiceWaveMode _mode;
    private readonly Stopwatch _time = Stopwatch.StartNew();
    private readonly DispatcherTimer _frames = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };

    // the text colour in a few strengths, cached so a frame allocates nothing
    private readonly IBrush[] _shades = new IBrush[Shades];
    private Color? _shadesOf;

    public VoiceWave()
    {
        _frames.Tick += (_, _) => OnFrame();
    }

    public TextBlock? Clock { get; set; }

    public VoiceWaveMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value)
                return;
            _mode = value;
            Array.Clear(_history);
            _smoothed = 0;
            _lastFrame = _clock = _modeFrom = _time.Elapsed.TotalSeconds;
            _shownSeconds = -1;
            ShowClock(_lastFrame);
            Animate();
            InvalidateVisual();
        }
    }

    // from the audio thread; read on the next frame
    public void Push(float level) => Volatile.Write(ref _level, level);

    protected override Size MeasureOverride(Size availableSize) => new((Dots - 1) * Pitch + 2 * MaxRadius, WaveHeight);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Animate();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _frames.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void Animate()
    {
        if (_mode != VoiceWaveMode.Off && VisualRoot is not null)
            _frames.Start();
        else
            _frames.Stop();
    }

    private void OnFrame()
    {
        if (!IsEffectivelyVisible)
            return;

        var now = _time.Elapsed.TotalSeconds;
        if (_mode == VoiceWaveMode.Listening)
            Advance(now - _lastFrame);
        ShowClock(now);
        _lastFrame = now;
        _clock = now;
        InvalidateVisual();
    }

    private void ShowClock(double now)
    {
        var seconds = (int)(now - _modeFrom);
        if (_mode != VoiceWaveMode.Listening || Clock is null || seconds == _shownSeconds)
            return;
        _shownSeconds = seconds;
        Clock.Text = $"{seconds / 60}:{seconds % 60:00}";
    }

    // speech sits around 0.02–0.08 of full scale
    private void Advance(double elapsed)
    {
        var target = Math.Clamp(Volatile.Read(ref _level) * 12, 0, 1);
        var rate = target > _smoothed ? 18 : 5;
        _smoothed += (target - _smoothed) * Math.Min(1, elapsed * rate);

        _sinceStep += elapsed;
        if (_sinceStep < StepSeconds)
            return;
        _sinceStep = 0;
        Array.Copy(_history, 1, _history, 0, Dots - 1);
        _history[^1] = _smoothed;
    }

    private IBrush Shade(double strength)
    {
        var color = (TextElement.GetForeground(this) as ISolidColorBrush)?.Color ?? Colors.Gray;
        if (_shadesOf != color)
        {
            for (var i = 0; i < Shades; i++)
                _shades[i] = new ImmutableSolidColorBrush(color, 0.25 + 0.75 * i / (Shades - 1));
            _shadesOf = color;
        }
        return _shades[(int)Math.Round(Math.Clamp(strength, 0, 1) * (Shades - 1))];
    }

    public override void Render(DrawingContext context)
    {
        if (_mode == VoiceWaveMode.Off)
            return;
        if (_mode == VoiceWaveMode.Translating)
        {
            RenderTranslating(context);
            return;
        }

        var mid = Bounds.Height / 2;
        for (var i = 0; i < Dots; i++)
        {
            var centre = new Point(MaxRadius + i * Pitch, mid);
            double value, strength;
            if (_mode == VoiceWaveMode.Working)
            {
                value = 0.5 + 0.5 * Math.Sin(_clock * 6 - i * 0.7);
                strength = value;
            }
            else
            {
                // newest sample in the middle, older ones outwards: reads as a voice, not a ticker
                var fromCentre = Math.Abs(i - (Dots - 1) / 2.0) / ((Dots - 1) / 2.0);
                var sample = _history[(int)Math.Round((Dots - 1) * (1 - fromCentre))];
                var breathing = 0.06 + 0.05 * Math.Sin(_clock * 3.2 + i * 0.9);
                value = Math.Max(sample * (1 - 0.3 * fromCentre), breathing);
                strength = 0.45 + 0.55 * value;
            }

            var radius = MinRadius + (MaxRadius - MinRadius) * value;
            context.DrawEllipse(Shade(strength), null, centre, radius, radius);
        }
    }

    // words turn over one after another, faint to solid on one pass and back on the next
    private void RenderTranslating(DrawingContext context)
    {
        var mid = Bounds.Height / 2;
        using (context.PushTransform(Matrix.CreateScale(IconSize / 24, IconSize / 24)
                                     * Matrix.CreateTranslation(0, mid - IconSize / 2)))
            context.DrawGeometry(Shade(1), null, TranslateIcon);

        var time = _clock - _modeFrom;
        var solid = (int)(time / PassSeconds) % 2 == 1;
        var x = WordsFrom;
        for (var i = 0; i < Words.Length; i++)
        {
            var turn = Math.Clamp((time % PassSeconds - i * FlipDelay) / FlipSeconds, 0, 1);
            var height = Math.Max(1, WordHeight * Math.Abs(Math.Cos(turn * Math.PI)));
            context.DrawRectangle(Shade(turn >= 0.5 != solid ? 1 : 0.15), null,
                new Rect(x, mid - height / 2, Words[i], height), height / 2, height / 2);
            x += Words[i] + WordGap;
        }
    }
}
