using System;
using System.Runtime.Versioning;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Input;

internal static class PointerAnchor
{
    public static CaretBounds? Read()
    {
        if (OperatingSystem.IsWindows())
            return GetCursorPos(out var point) ? At(point.x, point.y) : null;

        if (OperatingSystem.IsLinux())
            return ReadLinux();

        return OperatingSystem.IsMacOS() && MacPointer.Location() is { } at ? At(at.X, at.Y) : null;
    }

    [SupportedOSPlatform("linux")]
    private static CaretBounds? ReadLinux() =>
        LinuxShell.Ask<CaretBounds?>(async shell =>
        {
            var (x, y) = await shell.GetPointerAsync().ConfigureAwait(false);
            return At(x, y);
        });

    private static CaretBounds At(int x, int y) => new(x, y, x + 1, y + 18);
}
