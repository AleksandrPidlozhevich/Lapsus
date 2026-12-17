using System;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Input;

internal static class PointerAnchor
{
    public static CaretBounds? Read()
    {
        if (OperatingSystem.IsWindows())
            return GetCursorPos(out var point) ? At(point.x, point.y) : null;

        return OperatingSystem.IsMacOS() && MacPointer.Location() is { } at ? At(at.X, at.Y) : null;
    }

    private static CaretBounds At(int x, int y) => new(x, y, x + 1, y + 18);
}
