using Avalonia.Threading;
using Lapsus.Settings;

namespace Lapsus.Tests;

public sealed class StabilityTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "Lapsus.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _log = CrashLog.LogPath;

    public StabilityTests()
    {
        UiThread.BindToThisThread();
        Directory.CreateDirectory(_dir);
        CrashLog.LogPath = Path.Combine(_dir, "crash.log");
    }

    public void Dispose()
    {
        CrashLog.EndSession();
        CrashLog.LogPath = _log;
        Directory.Delete(_dir, true);
    }

    private static string Log => File.Exists(CrashLog.LogPath) ? File.ReadAllText(CrashLog.LogPath) : "";

    [Fact]
    public void A_failure_on_the_UI_thread_is_logged_and_the_next_job_still_runs()
    {
        var ran = false;
        Dispatcher.UIThread.UnhandledException += CrashLog.OnUiException;
        try
        {
            Dispatcher.UIThread.Post(() => throw new InvalidOperationException("broken timer"));
            Dispatcher.UIThread.Post(() => ran = true);
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Dispatcher.UIThread.UnhandledException -= CrashLog.OnUiException;
        }

        Assert.True(ran);
        Assert.Contains("broken timer", Log);
    }

    [Fact]
    public void Only_a_run_that_did_not_close_is_reported_at_the_next_start()
    {
        CrashLog.BeginSession("1.0.0");
        CrashLog.EndSession();
        CrashLog.BeginSession("2.0.0");
        Assert.Equal("", Log);

        CrashLog.BeginSession("3.0.0");
        Assert.Contains("(no clean exit) Lapsus 2.0.0", Log);
    }

    [Fact]
    public void Closing_twice_leaves_the_next_process_its_own_mark()
    {
        var mark = Path.Combine(_dir, "crash.running");
        CrashLog.BeginSession("1.0.0");
        CrashLog.EndSession();
        File.WriteAllText(mark, "the next process");

        CrashLog.EndSession();

        Assert.True(File.Exists(mark));
    }

    [Fact]
    public void The_crash_log_starts_over_once_it_is_large()
    {
        File.WriteAllText(CrashLog.LogPath, new string('x', 600 * 1024));

        CrashLog.Log(new InvalidOperationException("fresh"), "test");

        Assert.True(new FileInfo(CrashLog.LogPath).Length < 10_000);
        Assert.True(File.Exists(CrashLog.LogPath + ".1"));
    }

    [Fact]
    public void Saving_settings_replaces_the_file_whole_and_leaves_nothing_behind()
    {
        var path = Path.Combine(_dir, "settings.json");
        var store = new SettingsStore(path);
        store.Save(new AppSettings { TranslationTarget = "uk" });
        store.Save(new AppSettings { TranslationTarget = "de" });

        Assert.Equal("de", store.Load().TranslationTarget);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Broken_settings_are_kept_aside_before_the_defaults_replace_them()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{ \"TranslationTarget\": \"uk\", ");
        var store = new SettingsStore(path);

        store.Save(store.Load());

        Assert.Contains("\"uk\"", File.ReadAllText(path + ".broken"));
        Assert.Contains("settings.json.broken", Log);
    }
}
