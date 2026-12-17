using Lapsus.Core.Input;
using Microsoft.Win32;
using System;
using System.Runtime.Versioning;

namespace Lapsus.Input;

[SupportedOSPlatform("windows")]
internal static class WindowsGames
{
    public static bool ExclusiveFullScreen() =>
        NativeMethods.SHQueryUserNotificationState(out var state) == 0
        && state == NativeMethods.QUNS_RUNNING_D3D_FULL_SCREEN;

    public static bool IsGame(IntPtr hwnd) =>
        WindowsFocusProbe.ProcessPath(hwnd) is { } path && (GameInstall.IsGamePath(path) || KnownToWindows(path));

    // Game Bar and Game Mode record here every executable Windows recognised as a game.
    private static bool KnownToWindows(string path)
    {
        try
        {
            using var children = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            if (children is null)
                return false;

            foreach (var name in children.GetSubKeyNames())
            {
                using var child = children.OpenSubKey(name);
                if (child?.GetValue("MatchedExeFullPath") is string exe
                    && string.Equals(exe, path, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (Exception)
        {
            // No access to the store reads as "not a game"; the path check still stands.
        }

        return false;
    }
}
