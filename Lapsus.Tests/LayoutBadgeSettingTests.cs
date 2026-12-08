using System.Text.Json;
using Lapsus.Settings;

namespace Lapsus.Tests;

public class LayoutBadgeSettingTests
{
    [Fact]
    public void A_choice_saved_before_the_rename_still_shows_the_badge()
    {
        var settings = JsonSerializer.Deserialize("""{ "ShowLayoutIndicator": true }""",
            SettingsJsonContext.Default.AppSettings);

        Assert.True(settings!.ShowLayoutBadge);
    }

    [Fact]
    public void The_badge_choice_is_written_under_the_key_older_versions_read()
    {
        var json = JsonSerializer.Serialize(new AppSettings { ShowLayoutBadge = true },
            SettingsJsonContext.Default.AppSettings);

        Assert.Contains("\"ShowLayoutIndicator\": true", json);
    }
}
