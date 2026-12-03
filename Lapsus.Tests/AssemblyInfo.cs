// Dispatcher.UIThread is process-wide; parallel RunJobs would drain another class's posts.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Lapsus.Tests;

internal static class TestLogs
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void KeepOutOfTheUsersProfile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Lapsus.Tests");
        CaptureLog.LogPath = Path.Combine(dir, "capture.log");
        CrashLog.LogPath = Path.Combine(dir, "crash.log");
    }
}
