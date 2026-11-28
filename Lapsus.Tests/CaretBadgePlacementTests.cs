using Avalonia;
using Lapsus.Input;

namespace Lapsus.Tests;

public class CaretBadgePlacementTests
{
    private static readonly PixelRect WorkArea = new(0, 0, 1920, 1040);

    private static readonly PixelSize Badge = new(28, 18);

    private static CaretBounds CaretAt(int x, int y) => new(x, y, x + 2, y + 17);

    [Fact]
    public void Sits_right_of_the_caret_and_below_its_line()
    {
        var position = CaretBadgePlacement.For(CaretAt(500, 400), Badge, WorkArea, 1);

        Assert.Equal(new PixelPoint(510, 419), position);
    }

    [Fact]
    public void The_gaps_are_dips_so_they_survive_a_scaled_display()
    {
        var caret = CaretAt(500, 400);

        var unscaled = CaretBadgePlacement.For(caret, Badge, WorkArea, 1);
        var scaled = CaretBadgePlacement.For(caret, Badge, WorkArea, 2);

        Assert.Equal(8, unscaled.X - caret.Right);
        Assert.Equal(16, scaled.X - caret.Right);
        Assert.Equal(4, scaled.Y - caret.Bottom);
    }

    [Fact]
    public void Near_the_right_edge_it_moves_to_the_other_side_of_the_caret()
    {
        var caret = CaretAt(1910, 400);

        var position = CaretBadgePlacement.For(caret, Badge, WorkArea, 1);

        Assert.Equal(caret.Left - 8 - Badge.Width, position.X);
        Assert.True(position.X + Badge.Width <= WorkArea.Right);
    }

    [Fact]
    public void On_the_last_line_of_the_screen_it_goes_above_the_caret()
    {
        var caret = CaretAt(500, 1030);

        var position = CaretBadgePlacement.For(caret, Badge, WorkArea, 1);

        Assert.Equal(caret.Top - 2 - Badge.Height, position.Y);
        Assert.True(position.Y + Badge.Height <= WorkArea.Bottom);
    }

    [Fact]
    public void A_caret_in_the_far_corner_flips_on_both_axes()
    {
        var position = CaretBadgePlacement.For(CaretAt(1915, 1035), Badge, WorkArea, 1);

        Assert.True(position.X + Badge.Width <= WorkArea.Right);
        Assert.True(position.Y + Badge.Height <= WorkArea.Bottom);
    }

    [Fact]
    public void A_caret_outside_the_work_area_still_leaves_the_badge_on_screen()
    {
        var position = CaretBadgePlacement.For(CaretAt(-300, -300), Badge, WorkArea, 1);

        Assert.True(WorkArea.Contains(new PixelRect(position, Badge)));
    }

    [Fact]
    public void A_second_monitor_is_placed_in_its_own_coordinates()
    {
        var right = new PixelRect(1920, 0, 1920, 1040);

        var position = CaretBadgePlacement.For(CaretAt(3830, 400), Badge, right, 1);

        Assert.True(right.Contains(new PixelRect(position, Badge)));
        Assert.True(position.X >= right.X);
    }

    [Fact]
    public void An_unmeasured_badge_is_anchored_rather_than_clamped_against_a_guess()
    {
        var position = CaretBadgePlacement.For(CaretAt(1910, 1035), default, WorkArea, 1);

        Assert.Equal(new PixelPoint(1920, 1054), position);
    }

    [Fact]
    public void With_no_screen_identified_nothing_is_clamped()
    {
        var position = CaretBadgePlacement.For(CaretAt(500, 400), Badge, default, 1);

        Assert.Equal(new PixelPoint(510, 419), position);
    }

    [Fact]
    public void A_badge_larger_than_the_screen_lands_on_it_anyway()
    {
        var tiny = new PixelRect(0, 0, 20, 10);

        var position = CaretBadgePlacement.For(CaretAt(5, 5), Badge, tiny, 1);

        Assert.Equal(new PixelPoint(0, 0), position);
    }

    [Fact]
    public void A_one_line_field_puts_the_badge_below_the_field_not_on_its_text()
    {
        var field = new CaretBounds(300, 395, 900, 425);

        var position = CaretBadgePlacement.For(CaretAt(500, 400), Badge, WorkArea, 1, field);

        Assert.Equal(new PixelPoint(510, 427), position);
    }

    [Fact]
    public void A_field_at_the_bottom_of_the_screen_puts_the_badge_above_it()
    {
        var field = new CaretBounds(300, 1000, 900, 1040);

        var position = CaretBadgePlacement.For(CaretAt(500, 1010), Badge, WorkArea, 1, field);

        Assert.Equal(1000 - 2 - Badge.Height, position.Y);
    }

    [Fact]
    public void In_the_middle_of_a_long_text_the_badge_stays_by_the_caret()
    {
        var page = new CaretBounds(0, 80, 1920, 1000);

        var position = CaretBadgePlacement.For(CaretAt(500, 400), Badge, WorkArea, 1, page);

        Assert.Equal(new PixelPoint(510, 419), position);
    }

    [Fact]
    public void A_field_that_does_not_hold_the_caret_is_ignored()
    {
        var elsewhere = new CaretBounds(1000, 600, 1400, 630);

        var position = CaretBadgePlacement.For(CaretAt(500, 400), Badge, WorkArea, 1, elsewhere);

        Assert.Equal(new PixelPoint(510, 419), position);
    }

    [Fact]
    public void Words_typed_along_the_line_leave_the_badge_where_it_is()
    {
        Assert.True(CaretBadgePlacement.Settled(CaretAt(500, 400), CaretAt(560, 400), 28));
    }

    [Fact]
    public void The_badge_follows_a_caret_that_went_far_along_the_line_or_to_another_one()
    {
        Assert.False(CaretBadgePlacement.Settled(CaretAt(500, 400), CaretAt(700, 400), 28));
        Assert.False(CaretBadgePlacement.Settled(CaretAt(500, 400), CaretAt(500, 417), 28));
    }

    [Fact]
    public void A_wide_badge_stays_until_the_caret_passes_its_width()
    {
        Assert.True(CaretBadgePlacement.Settled(CaretAt(500, 400), CaretAt(700, 400), 240));
    }

    [Fact]
    public void With_text_under_the_caret_the_badge_goes_beside_the_field_on_the_caret_line()
    {
        var textArea = new CaretBounds(300, 100, 1200, 900);

        var position = CaretBadgePlacement.For(CaretAt(500, 400), Badge, WorkArea, 1, textArea, textBelow: true);

        Assert.Equal(new PixelPoint(1208, 400), position);
    }

    [Fact]
    public void A_field_as_wide_as_the_screen_takes_its_left_side_or_else_the_line_below()
    {
        var left = new CaretBounds(100, 100, 1920, 900);
        var full = new CaretBounds(0, 100, 1920, 900);

        Assert.Equal(new PixelPoint(100 - 8 - Badge.Width, 400),
            CaretBadgePlacement.For(CaretAt(500, 400), Badge, WorkArea, 1, left, textBelow: true));
        Assert.Equal(new PixelPoint(510, 419),
            CaretBadgePlacement.For(CaretAt(500, 400), Badge, WorkArea, 1, full, textBelow: true));
    }

    [Fact]
    public void A_field_whose_edge_is_near_is_left_through_that_edge_even_with_text_below()
    {
        var chatBox = new CaretBounds(300, 380, 1200, 460);

        var position = CaretBadgePlacement.For(CaretAt(500, 400), Badge, WorkArea, 1, chatBox, textBelow: true);

        Assert.Equal(new PixelPoint(510, 462), position);
    }

    [Fact]
    public void Ui_automation_gives_the_caret_where_the_system_has_none()
    {
        Assert.Equal(CaretAt(500, 400), CaretBadgePlacement.Pick(default, CaretAt(500, 400)));
        Assert.Equal(CaretAt(500, 400), CaretBadgePlacement.Pick(CaretAt(500, 400), default));
    }

    [Fact]
    public void A_system_caret_off_the_drawn_line_gives_way_to_ui_automation()
    {
        Assert.Equal(CaretAt(500, 400), CaretBadgePlacement.Pick(CaretAt(500, 380), CaretAt(500, 400)));
    }

    [Fact]
    public void On_the_same_line_the_system_caret_wins_it_is_not_a_read_behind()
    {
        Assert.Equal(CaretAt(530, 400), CaretBadgePlacement.Pick(CaretAt(530, 400), CaretAt(500, 401)));
    }
}
