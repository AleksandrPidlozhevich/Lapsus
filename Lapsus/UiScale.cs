using Avalonia.Controls;
using Avalonia.Media;
using System;
using System.Linq;

namespace Lapsus;

// Avalonia has no app-wide zoom, so each window scales its own content through a LayoutTransform.
internal static class UiScale
{
    public static readonly double[] Steps = [0.8, 0.9, 1, 1.1, 1.25, 1.5];

    public static double Current { get; private set; } = 1;

    public static event EventHandler? Changed;

    // Snaps to the nearest offered step, so a hand-edited settings file cannot make the windows unusable.
    public static double Snap(double value) => Steps.MinBy(step => Math.Abs(step - value));

    public static void Set(double value)
    {
        value = Snap(value);
        if (value == Current)
            return;
        Current = value;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static ScaleTransform? Transform(double scale) => scale == 1 ? null : new ScaleTransform(scale, scale);

    // For fixed-width, height-to-content windows: wraps the content in a scaling layer and keeps the width in step.
    public static void Attach(Window window)
    {
        var designWidth = window.Width;
        var content = window.Content as Control;
        window.Content = null;
        var layer = new LayoutTransformControl { Child = content };
        window.Content = layer;

        void Apply()
        {
            layer.LayoutTransform = Transform(Current);
            window.Width = designWidth * Current;
        }

        Apply();
        EventHandler onChanged = (_, _) => Apply();
        Changed += onChanged;
        window.Closed += (_, _) => Changed -= onChanged;
    }
}
