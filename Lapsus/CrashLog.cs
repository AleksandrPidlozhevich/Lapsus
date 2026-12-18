using Avalonia.Threading;
using System;
using System.IO;
using System.Threading;

namespace Lapsus;

internal static class CrashLog
{
    internal static string LogPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lapsus", "crash.log");

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Write(e.ExceptionObject as Exception, e.IsTerminating ? "fatal" : "non-terminating");
            if (e.IsTerminating)
                EndSession();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => EndSession();

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write(e.Exception, "unobserved task");
            e.SetObserved();
        };
    }

    public static void Log(Exception ex, string context)
    {
        Write(ex, context);
    }

    private static string? _lastUiError;

    public static void OnUiException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;

        var text = e.Exception.ToString();
        if (Interlocked.Exchange(ref _lastUiError, text) != text)
            Write(e.Exception, "UI thread");
    }

    private static string SessionPath => Path.ChangeExtension(LogPath, ".running");

    private static int _inSession;

    // the file left behind is the only trace of a native crash
    public static void BeginSession(string version)
    {
        try
        {
            if (File.Exists(SessionPath))
                CaptureLog.Append(LogPath,
                    $"[{DateTimeOffset.Now:u}] (no clean exit) {File.ReadAllText(SessionPath)} ended without closing: " +
                    "a native crash (see the Windows event log), a killed process or a power loss\n\n");

            Directory.CreateDirectory(Path.GetDirectoryName(SessionPath)!);
            File.WriteAllText(SessionPath, $"Lapsus {version}, started {DateTimeOffset.Now:u},");
            Volatile.Write(ref _inSession, 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // once only: after a restart the file belongs to the next process
    public static void EndSession()
    {
        if (Interlocked.Exchange(ref _inSession, 0) == 0)
            return;

        try
        {
            File.Delete(SessionPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Write(Exception? ex, string kind) =>
        CaptureLog.Append(LogPath, $"[{DateTimeOffset.Now:u}] ({kind}) {ex}\n\n");
}
