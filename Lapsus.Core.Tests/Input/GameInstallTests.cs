using Lapsus.Core.Input;

namespace Lapsus.Core.Tests.Input;

public class GameInstallTests
{
    [Theory]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Hades\Hades.exe")]
    [InlineData(@"C:\Program Files\Epic Games\Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe")]
    [InlineData(@"C:\Program Files (x86)\GOG Galaxy\Games\Witcher 3\bin\x64\witcher3.exe")]
    [InlineData(@"C:\XboxGames\Forza Horizon 5\Content\ForzaHorizon5.exe")]
    [InlineData("/Users/a/Library/Application Support/Steam/steamapps/common/Celeste/Celeste.app")]
    public void Store_installed_games_are_recognised(string path) => Assert.True(GameInstall.IsGamePath(path));

    [Theory]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe")]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe")]
    [InlineData(@"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe")]
    [InlineData(@"C:\Riot Games\Riot Client\RiotClientServices.exe")]
    [InlineData(null)]
    public void Other_apps_and_launchers_are_not(string? path) => Assert.False(GameInstall.IsGamePath(path));

    [Theory]
    [InlineData("public.app-category.games", true)]
    [InlineData("public.app-category.action-games", true)]
    [InlineData("public.app-category.productivity", false)]
    [InlineData(null, false)]
    public void Mac_game_categories(string? category, bool game) => Assert.Equal(game, GameInstall.IsGameCategory(category));
}
