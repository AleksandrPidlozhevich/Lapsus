using Avalonia.Threading;
using Lapsus.Input;
using Lapsus.Licensing;
using Lapsus.Settings;
using System.Net;
using System.Runtime.Versioning;
using System.Text;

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
    public void Settings_that_could_not_be_read_are_not_overwritten_with_defaults()
    {
        var path = Path.Combine(_dir, "settings.json");
        new SettingsStore(path).Save(new AppSettings { TranslationTarget = "uk" });
        var store = new SettingsStore(path);

        AppSettings loaded;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            loaded = store.Load();
        store.Save(loaded);

        Assert.Equal("uk", new SettingsStore(path).Load().TranslationTarget);
        Assert.Contains("settings.json", Log);
    }

    [Fact]
    public async Task Settings_held_only_for_a_moment_are_read_and_saved_as_usual()
    {
        var path = Path.Combine(_dir, "settings.json");
        new SettingsStore(path).Save(new AppSettings { TranslationTarget = "uk" });
        var store = new SettingsStore(path);

        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var loading = Task.Run(store.Load);
        await Task.Delay(150);
        held.Dispose();
        var loaded = await loading;
        Assert.Equal("uk", loaded.TranslationTarget);

        loaded.TranslationTarget = "de";
        store.Save(loaded);
        Assert.Equal("de", new SettingsStore(path).Load().TranslationTarget);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(403)]
    public async Task A_web_page_in_place_of_the_licence_server_reads_as_unreachable(int status)
    {
        var client = new ActivationClient("https://example.invalid/", new HttpClient(new WebPage(status)));

        var result = await client.ActivateAsync("key", "machine");

        Assert.Equal(ActivationError.Unreachable, result.Error);
    }

    private sealed class WebPage(int status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent("<html>sign in</html>", Encoding.UTF8, "text/html")
            });
    }

    [Theory]
    [InlineData("org.wezfurlong.wezterm", "wezterm-gui", true)]
    [InlineData("PuTTY", "PUTTY", true)]
    [InlineData("ConsoleWindowClass", null, true)]
    [InlineData("Notepad", "notepad", false)]
    [InlineData("Notepad", null, false)]
    [SupportedOSPlatform("windows")]
    public void Terminals_are_known_by_window_or_program(string windowClass, string? process, bool terminal)
    {
        Assert.Equal(terminal, WindowsInputBackend.IsTerminal(windowClass, process));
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
