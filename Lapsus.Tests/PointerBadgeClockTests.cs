using Lapsus.Input;

namespace Lapsus.Tests;

public class PointerBadgeClockTests
{
    [Fact]
    public void The_badge_shows_for_a_moment_when_the_layout_changes()
    {
        var clock = new PointerBadgeClock();

        clock.Note("EN", 0);
        Assert.False(clock.IsShowing(0));

        clock.Note("EN", 100);
        Assert.False(clock.IsShowing(100));

        clock.Note("UK", 200);
        Assert.True(clock.IsShowing(200));
        Assert.True(clock.IsShowing(200 + PointerBadgeClock.ShowMilliseconds - 1));
        Assert.False(clock.IsShowing(200 + PointerBadgeClock.ShowMilliseconds));
    }

    [Fact]
    public void A_sample_that_could_not_read_the_layout_is_not_a_change()
    {
        var clock = new PointerBadgeClock();

        clock.Note("EN", 0);
        clock.Note(null, 100);
        clock.Note("EN", 200);

        Assert.False(clock.IsShowing(200));
    }

    [Fact]
    public void A_mark_asked_for_shows_for_as_long_as_asked_and_never_cuts_a_longer_one_short()
    {
        var clock = new PointerBadgeClock();
        clock.Note("EN", 0);
        clock.Note("UK", 0);

        clock.ShowFor(700, 100);

        Assert.True(clock.IsShowing(PointerBadgeClock.ShowMilliseconds - 1));
    }
}

public class LayoutIndicatorIdleTests
{
    private static readonly uint Active = (uint)LayoutIndicator.ActiveAfterInput.TotalMilliseconds;
    private static readonly long Resample = (long)LayoutIndicator.IdleResample.TotalMilliseconds;

    [Fact]
    public void Every_tick_samples_while_the_user_types_or_clicks()
    {
        Assert.True(LayoutIndicator.ShouldSample(0, false, false, 0));
        Assert.True(LayoutIndicator.ShouldSample(Active - 1, false, false, 0));
    }

    [Fact]
    public void An_idle_tick_skips_the_sample_until_the_resample_is_due()
    {
        Assert.False(LayoutIndicator.ShouldSample(Active, false, false, Resample - 1));
        Assert.True(LayoutIndicator.ShouldSample(Active, false, false, Resample));
    }

    [Fact]
    public void A_new_foreground_window_or_a_moving_one_samples_even_when_idle()
    {
        Assert.True(LayoutIndicator.ShouldSample(Active, ownerChanged: true, hostMoving: false, 0));
        Assert.True(LayoutIndicator.ShouldSample(Active, ownerChanged: false, hostMoving: true, 0));
    }
}
