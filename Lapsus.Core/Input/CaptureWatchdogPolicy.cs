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

    // While capture is up and permissions hold, the timer can sleep longer. Recovery stays on PeriodMs.
    public const int HealthyPeriodMs = 10_000;

    // A tick arriving more than this many armed periods late means the machine slept or the session was locked.
    public const int SleepGapFactor = 3;

    // Windows drops a low-level hook that times out, and says nothing. Input the system saw this long after
    // the hook's last event means the hook is probably gone. Ticks are 32-bit and wrap, hence the unchecked difference.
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
