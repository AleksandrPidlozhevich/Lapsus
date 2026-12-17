namespace Lapsus.Core.Input;

public enum WatchdogAction
{
    Nothing,
    StopForSleep,
    StopForRevoke,
    Restart
}

public static class CaptureWatchdogPolicy
{
    public const int PeriodMs = 2000;

    public const int HealthyPeriodMs = 10_000;

    public const int SleepGapFactor = 3;

    public const int HookMissedInputGraceMs = 2000;

    public static bool HookMissedInput(uint lastInputTick, uint lastHookEventTick)
        => unchecked((int)(lastInputTick - lastHookEventTick)) > HookMissedInputGraceMs;

    public static int NextPeriodMs(bool running, bool permissionsGranted)
        => running && permissionsGranted ? HealthyPeriodMs : PeriodMs;

    public static WatchdogAction Decide(in WatchdogObservation observed)
    {
        if (!observed.WantCapture)
            return WatchdogAction.Nothing;

        if (observed.Running)
        {
            var period = observed.ArmedPeriodMs > 0 ? observed.ArmedPeriodMs : PeriodMs;
            if (observed.GapMs > (long)period * SleepGapFactor)
                return WatchdogAction.StopForSleep;

            return observed.PermissionsGranted ? WatchdogAction.Nothing : WatchdogAction.StopForRevoke;
        }

        if (!observed.PermissionsGranted
            || observed.NowMs < observed.RestartNotBeforeMs
            || observed.RestartInFlight)
            return WatchdogAction.Nothing;

        return WatchdogAction.Restart;
    }
}

public readonly record struct WatchdogObservation(
    bool WantCapture,
    bool Running,
    bool PermissionsGranted,
    long GapMs,
    long NowMs,
    long RestartNotBeforeMs,
    bool RestartInFlight,
    int ArmedPeriodMs = CaptureWatchdogPolicy.PeriodMs);
