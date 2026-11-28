using Avalonia;
using System;

namespace Lapsus.Input;

internal static class CaretBadgePlacement
{

    private const double GapXDip = 8;

    private const double GapYDip = 2;

    private const int NearLines = 4;

    public static PixelPoint For(CaretBounds caret, PixelSize badge, PixelRect workArea, double scale,
        CaretBounds field = default, bool textBelow = false)
    {
        var gapX = ToPixels(GapXDip, scale);
        var gapY = ToPixels(GapYDip, scale);

        var x = caret.Right + gapX;
        var y = caret.Bottom + gapY;

        if (badge.Width <= 0 || badge.Height <= 0 || workArea.Width <= 0 || workArea.Height <= 0)
            return new PixelPoint(x, y);

        if (x + badge.Width > workArea.Right)
            x = caret.Left - gapX - badge.Width;

        bool Fits(int top) => top >= workArea.Y && top + badge.Height <= workArea.Bottom;
        bool FitsAcross(int left) => left >= workArea.X && left + badge.Width <= workArea.Right;
        var near = NearLines * (caret.Bottom - caret.Top);
        var holdsCaret = Holds(field, caret);

        if (holdsCaret && field.Bottom - caret.Bottom <= near && Fits(field.Bottom + gapY))
            y = field.Bottom + gapY;
        else if (holdsCaret && caret.Top - field.Top <= near && Fits(field.Top - gapY - badge.Height))
            y = field.Top - gapY - badge.Height;
        else if (holdsCaret && textBelow && FitsAcross(field.Right + gapX))
            (x, y) = (field.Right + gapX, caret.Top);
        else if (holdsCaret && textBelow && FitsAcross(field.Left - gapX - badge.Width))
            (x, y) = (field.Left - gapX - badge.Width, caret.Top);
        else if (y + badge.Height > workArea.Bottom)
            y = caret.Top - gapY - badge.Height;

        return new PixelPoint(
            Clamp(x, workArea.X, workArea.Right - badge.Width),
            Clamp(y, workArea.Y, workArea.Bottom - badge.Height));
    }

    public static CaretBounds Pick(CaretBounds system, CaretBounds uia)
    {
        if (uia.IsEmpty)
            return system;
        if (system.IsEmpty)
            return uia;
        var line = uia.Bottom - uia.Top;
        return Math.Abs(system.Top - uia.Top) * 2 > line || Math.Abs(system.Bottom - uia.Bottom) * 2 > line
            ? uia
            : system;
    }

    public static bool Holds(CaretBounds field, CaretBounds caret) =>
        !field.IsEmpty && field.Top <= caret.Top && field.Bottom >= caret.Bottom
        && field.Left <= caret.Left && field.Right >= caret.Right;

    public static bool Settled(CaretBounds placedFor, CaretBounds caret, int badgeWidth)
    {
        var line = Math.Max(1, placedFor.Bottom - placedFor.Top);
        return Math.Abs(caret.Top - placedFor.Top) * 2 < line
               && Math.Abs(caret.Left - placedFor.Left) <= Math.Max(badgeWidth, StayLines * line);
    }

    private const int StayLines = 6;

    private static int ToPixels(double dip, double scale)
    {
        return (int)Math.Round(dip * (scale > 0 ? scale : 1));
    }

    private static int Clamp(int value, int min, int max)
    {
        return max <= min ? min : Math.Clamp(value, min, max);
    }
}
