using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;

namespace Lapsus.Input;

internal static class ChromiumApps
{
    private static readonly string[] FrameworkMarkers =
    [
        "Electron", "Chromium", "Chrome", "Brave", "Edge", "Vivaldi", "Opera"
    ];

    public static bool IsChromiumFrameworkName(string frameworkDirectoryName)
    {
        if (!frameworkDirectoryName.EndsWith(" Framework.framework", StringComparison.Ordinal))
            return false;

        return FrameworkMarkers.Any(marker =>
            frameworkDirectoryName.Contains(marker, StringComparison.Ordinal));
    }

    // Path.Combine uses '\' on Windows, so a bundle laid out in a test must match either separator
    public static string? AppBundleFrameworks(string executablePath) =>
        MacAppIdentity.BundleRoot(executablePath) is { } appRoot
            ? Path.Combine(appRoot, "Contents", "Frameworks")
            : null;

    private static readonly ConcurrentDictionary<string, bool> ByFrameworksDirectory = new(StringComparer.Ordinal);

    public static bool IsChromiumExecutable(string? executablePath)
    {
        if (string.IsNullOrEmpty(executablePath))
            return false;

        var frameworks = AppBundleFrameworks(executablePath);
        if (frameworks is null)
            return false;

        if (ByFrameworksDirectory.Count > 256)
            ByFrameworksDirectory.Clear();

        return ByFrameworksDirectory.GetOrAdd(frameworks, HasChromiumFramework);
    }

    private static bool HasChromiumFramework(string frameworks)
    {
        try
        {
            return Directory.Exists(frameworks)
                   && Directory.EnumerateDirectories(frameworks)
                       .Select(Path.GetFileName)
                       .Any(name => name is not null && IsChromiumFrameworkName(name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
