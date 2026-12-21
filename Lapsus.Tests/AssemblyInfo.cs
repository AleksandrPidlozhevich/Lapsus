using Avalonia.Threading;
using System.Runtime.CompilerServices;

// Dispatcher.UIThread is process-wide; parallel RunJobs would drain another class's posts.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Lapsus.Tests;

internal static class TestLogs
{
    [ModuleInitializer]
    internal static void KeepOutOfTheUsersProfile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Lapsus.Tests");
        CaptureLog.LogPath = Path.Combine(dir, "capture.log");
        CrashLog.LogPath = Path.Combine(dir, "crash.log");
    }
}

internal static class UiThread
{
    // Avalonia ties UIThread to the first thread that touches it, but xunit moves between pool threads.
    internal static bool BindToThisThread()
    {
        if (!Dispatcher.UIThread.CheckAccess())
            ResetBeforeUnitTests(null);
        return Dispatcher.UIThread.CheckAccess();
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod)]
    private static extern void ResetBeforeUnitTests(Dispatcher? _);
}
