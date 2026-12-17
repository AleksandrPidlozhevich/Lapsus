namespace Lapsus.Core.Input;

public static class GameInstall
{
    // Folders store launchers install games into, on Windows and macOS alike.
    private static readonly string[] Folders =
    [
        "/steamapps/common/", "/epic games/", "/gog galaxy/games/", "/gog games/", "/xboxgames/",
        "/riot games/", "/ea games/", "/ubisoft game launcher/games/",
    ];

    // Launchers that live beside their games; a full-screen launcher is not a game.
    private static readonly string[] Launchers = ["/epic games/launcher/", "/riot games/riot client/"];

    public static bool IsGamePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        var p = path.Replace('\\', '/').ToLowerInvariant();
        return Folders.Any(p.Contains) && !Launchers.Any(p.Contains);
    }

    // macOS Info.plist LSApplicationCategoryType: "public.app-category.games" or one of its "-games" kinds.
    public static bool IsGameCategory(string? category) =>
        category is not null
        && category.StartsWith("public.app-category.", StringComparison.Ordinal)
        && category.EndsWith("games", StringComparison.Ordinal);
}
