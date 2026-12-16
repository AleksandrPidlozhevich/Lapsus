using System;

namespace Lapsus.Input;

// A game in front taking the whole screen. A full-screen browser, player or editor is not one.
internal static class GameDetector
{
    private static nint _checkedApp;
    private static bool _isGame;

    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    public static bool GameInFront()
    {
        if (OperatingSystem.IsWindows())
            return WindowsGames.ExclusiveFullScreen()
                   || InFront(NativeMethods.GetForegroundWindow(), WindowsGames.IsGame, NativeMethods.CoversItsMonitor);

        return OperatingSystem.IsMacOS()
               && InFront(MacFrontmost.ProcessId(), MacGames.IsGame, MacGames.CoversDisplay);
    }

    // Whether an app is a game never changes, so it is asked once per foreground window (Windows) or process (macOS).
    private static bool InFront(nint app, Func<nint, bool> isGame, Func<nint, bool> coversScreen)
    {
        if (app == 0)
            return false;

        if (app != _checkedApp)
            (_checkedApp, _isGame) = (app, isGame(app));
        return _isGame && coversScreen(app);
    }
}
