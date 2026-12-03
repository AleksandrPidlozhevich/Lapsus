using Lapsus.Core.Input;

namespace Lapsus.Core.Tests.Input;

public class CaptureWatchdogPolicyTests
{
    private const long Period = CaptureWatchdogPolicy.PeriodMs;

    private static WatchdogObservation Observe(
        bool want = true, bool running = false, bool granted = true, long gap = Period,
        long now = 100_000, long notBefore = 0, bool inFlight = false, int armedPeriodMs = (int)Period) =>
        new(want, running, granted, gap, now, notBefore, inFlight, armedPeriodMs);

    [Theory]
    [InlineData(10_000u, 10_000u, false)]
    [InlineData(11_900u, 10_000u, false)]
    [InlineData(12_100u, 10_000u, true)]
    [InlineData(10_000u, 12_000u, false)] // the hook saw an event the system had not counted yet
    [InlineData(1_000u, uint.MaxValue - 500, false)] // wrapped, 1.5 s apart
    [InlineData(3_000u, uint.MaxValue - 500, true)] // wrapped, 3.5 s apart
    public void A_hook_is_suspect_once_the_system_saw_input_it_did_not(uint lastInput, uint lastHookEvent, bool missed)
    {
        Assert.Equal(missed, CaptureWatchdogPolicy.HookMissedInput(lastInput, lastHookEvent));
    }

    [Fact]
    public void Nothing_happens_when_the_user_does_not_want_capture()
    {
        Assert.Equal(WatchdogAction.Nothing,
            CaptureWatchdogPolicy.Decide(Observe(want: false, running: true, granted: false, gap: 999_999)));
    }

    [Fact]
    public void A_running_capture_with_permissions_and_no_gap_is_left_alone()
    {
        Assert.Equal(WatchdogAction.Nothing, CaptureWatchdogPolicy.Decide(Observe(running: true)));
    }

    [Fact]
    public void A_running_capture_stops_when_a_permission_is_revoked()
    {
        Assert.Equal(WatchdogAction.StopForRevoke,
            CaptureWatchdogPolicy.Decide(Observe(running: true, granted: false)));
    }

    [Fact]
    public void A_long_gap_while_running_means_sleep_and_stops_for_a_restart()
    {
        Assert.Equal(WatchdogAction.StopForSleep,
            CaptureWatchdogPolicy.Decide(Observe(running: true, gap: Period * 3 + 1)));
    }

    [Fact]
    public void A_gap_of_exactly_three_periods_is_not_treated_as_sleep()
    {
        Assert.Equal(WatchdogAction.Nothing,
            CaptureWatchdogPolicy.Decide(Observe(running: true, gap: Period * 3)));
    }

    [Fact]
    public void A_stopped_capture_restarts_once_permissions_are_granted()
    {
        Assert.Equal(WatchdogAction.Restart, CaptureWatchdogPolicy.Decide(Observe()));
    }

    [Fact]
    public void A_stopped_capture_waits_while_permissions_are_still_missing()
    {
        Assert.Equal(WatchdogAction.Nothing, CaptureWatchdogPolicy.Decide(Observe(granted: false)));
    }

    [Fact]
    public void A_stopped_capture_respects_the_restart_backoff()
    {
        Assert.Equal(WatchdogAction.Nothing,
            CaptureWatchdogPolicy.Decide(Observe(now: 1_000, notBefore: 1_001)));
    }

    [Fact]
    public void A_restart_already_in_flight_is_not_repeated()
    {
        Assert.Equal(WatchdogAction.Nothing, CaptureWatchdogPolicy.Decide(Observe(inFlight: true)));
    }

    [Fact]
    public void A_healthy_slow_tick_is_not_treated_as_sleep()
    {
        var period = CaptureWatchdogPolicy.HealthyPeriodMs;
        Assert.Equal(WatchdogAction.Nothing,
            CaptureWatchdogPolicy.Decide(Observe(running: true, gap: period, armedPeriodMs: period)));
    }

    [Fact]
    public void A_gap_beyond_three_slow_periods_is_still_sleep()
    {
        var period = CaptureWatchdogPolicy.HealthyPeriodMs;
        Assert.Equal(WatchdogAction.StopForSleep,
            CaptureWatchdogPolicy.Decide(Observe(running: true, gap: (long)period * 3 + 1, armedPeriodMs: period)));
    }

    [Fact]
    public void The_watchdog_polls_slowly_only_while_capture_is_healthy()
    {
        Assert.Equal(CaptureWatchdogPolicy.HealthyPeriodMs,
            CaptureWatchdogPolicy.NextPeriodMs(running: true, permissionsGranted: true));
        Assert.Equal(CaptureWatchdogPolicy.PeriodMs,
            CaptureWatchdogPolicy.NextPeriodMs(running: true, permissionsGranted: false));
        Assert.Equal(CaptureWatchdogPolicy.PeriodMs,
            CaptureWatchdogPolicy.NextPeriodMs(running: false, permissionsGranted: true));
    }
}
