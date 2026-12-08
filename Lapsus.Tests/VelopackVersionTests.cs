using System.Text.Json;
using System.Xml.Linq;

namespace Lapsus.Tests;

// The packaging scripts run the vpk pinned in dotnet-tools.json; the app updates itself with the Velopack
// library Lapsus.csproj references. Of two different versions, one may write a feed the other cannot read.
public class VelopackVersionTests
{
    [Fact]
    public void The_packaging_tool_is_the_version_of_the_library_the_app_updates_with()
    {
        var root = RepositoryRoot();

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "dotnet-tools.json")));
        var tool = manifest.RootElement.GetProperty("tools").GetProperty("vpk").GetProperty("version").GetString();

        var library = XDocument.Load(Path.Combine(root, "Lapsus", "Lapsus.csproj"))
            .Descendants("PackageReference")
            .Single(p => (string?)p.Attribute("Include") == "Velopack")
            .Attribute("Version")?.Value;

        Assert.Equal(library, tool);
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Lapsus.slnx")))
                return dir.FullName;

        throw new DirectoryNotFoundException("Lapsus.slnx not found above " + AppContext.BaseDirectory);
    }
}
