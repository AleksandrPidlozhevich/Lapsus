using Lapsus.Input;
using Lapsus.Settings;
using System.Runtime.Versioning;

namespace Lapsus.Tests;

// Calls the real macOS APIs the capture path depends on, so a wrong signature or a crash shows up in
// the test run instead of on a user's machine. On other systems these tests return immediately.
[SupportedOSPlatform("macos")]
public class MacNativeSmokeTests
{
    [Fact]
    public void The_app_activity_token_can_be_begun_and_ended_repeatedly()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        MacActivity.Begin();
        Assert.True(MacActivity.IsActive);

        MacActivity.Begin();
        Assert.True(MacActivity.IsActive);

        MacActivity.End();
        Assert.False(MacActivity.IsActive);

        MacActivity.End();
        Assert.False(MacActivity.IsActive);
    }

    [Fact]
    public void Display_reconfiguration_can_be_subscribed_and_removed_repeatedly()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        MacDisplayChanges.Subscribe(() => { });
        Assert.True(MacDisplayChanges.IsSubscribed);

        MacDisplayChanges.Subscribe(() => { });
        Assert.True(MacDisplayChanges.IsSubscribed);

        MacDisplayChanges.Unsubscribe();
        Assert.False(MacDisplayChanges.IsSubscribed);

        MacDisplayChanges.Unsubscribe();
        Assert.False(MacDisplayChanges.IsSubscribed);
    }

    [Fact]
    public void The_executable_of_this_process_resolves_through_libproc()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var path = MacProcessNames.ExecutablePath(Environment.ProcessId);

        Assert.False(string.IsNullOrEmpty(path));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void The_frontmost_app_can_be_asked_from_a_thread_without_an_autorelease_pool()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        // A plain thread, joined: an awaited task would resume the test run on another thread, and
        // every later test would then be off the thread that owns Dispatcher.UIThread.
        var pids = new List<int>();
        var worker = new Thread(() =>
        {
            for (var i = 0; i < 50; i++)
                pids.Add(MacFrontmost.ProcessId());
        });
        worker.Start();
        worker.Join();

        Assert.Equal(50, pids.Count);

        Assert.All(pids, pid => Assert.True(pid >= 0));
    }

    [Fact]
    public void An_accessibility_element_can_be_created_for_this_process()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var app = MacOSNativeMethods.AXUIElementCreateApplication(Environment.ProcessId);
        Assert.NotEqual(IntPtr.Zero, app);
        MacOSNativeMethods.CFRelease(app);
    }

    [Fact]
    public void Caret_sampling_does_not_throw_when_accessibility_is_not_granted()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        _ = MacCaretProbe.Read();
        _ = MacCaretProbe.ForegroundProcessName();
    }

    [Fact]
    public void Installed_apps_are_classified_by_their_real_bundle_layout()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        // Electron (Cursor) must be recognized; a native Apple app (Safari) must not. A missing app
        // is skipped rather than failing, since the test machine decides what is installed.
        const string electron = "/Applications/Cursor.app/Contents/MacOS/Cursor";
        const string native = "/Applications/Safari.app/Contents/MacOS/Safari";

        if (File.Exists(electron))
            Assert.True(ChromiumApps.IsChromiumExecutable(electron));

        if (File.Exists(native))
            Assert.False(ChromiumApps.IsChromiumExecutable(native));
    }

    [Fact]
    public void A_synthesized_key_accepts_an_uptime_timestamp()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var ev = MacOSNativeMethods.CGEventCreateKeyboardEvent(IntPtr.Zero, 0x33, true);
        Assert.NotEqual(IntPtr.Zero, ev);

        try
        {
            var now = MacOSNativeMethods.clock_gettime_nsec_np(MacOSNativeMethods.ClockUptimeRaw);
            Assert.True(now > 0);

            MacOSNativeMethods.CGEventSetTimestamp(ev, now);
            Assert.Equal(now, MacOSNativeMethods.CGEventGetTimestamp(ev));
        }
        finally
        {
            MacOSNativeMethods.CFRelease(ev);
        }
    }

    // The store build reads the same platform UUID through IOKit that earlier versions read from
    // ioreg; an empty fingerprint would make every activation fail.
    [Fact]
    public void The_machine_fingerprint_is_read_in_process()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        Assert.NotEqual(string.Empty, Lapsus.Licensing.MachineFingerprint.Current);
    }

    [Fact]
    public void Post_event_access_can_be_checked_without_prompting()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        _ = MacOSNativeMethods.CGPreflightPostEventAccess();
    }

    // Only reads the login item state: registering one from a test would add a real login item.
    [Fact]
    public void The_sandboxed_login_item_state_can_be_read()
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(13))
            return;

        var registration = new Lapsus.Startup.MacOsSandboxStartupRegistration();

        Assert.True(registration.IsSupported);
        _ = registration.IsEnabled;
    }

    [Fact]
    public void Key_translation_through_the_current_layout_reports_a_sane_length()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var buffer = new char[4];
        using var source = MacKeyboardSource.Current();
        for (ushort key = 0; key < 0x33; key++)
        {
            uint deadKeyState = 0;
            if (!source.TranslateKeyDown(key, 0, false, ref deadKeyState, buffer, out var length))
                return;

            Assert.InRange(length, 0, buffer.Length);
        }
    }

    [Fact]
    public void Installed_layouts_enumerate_through_key_translation()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var layouts = MacInstalledLayouts.Enumerate();

        Assert.All(layouts, layout => Assert.False(string.IsNullOrEmpty(layout.LayoutId)));
    }

    [Fact]
    public void A_clipboard_that_could_not_be_saved_is_never_cleared_on_restore()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        Assert.False(MacClipboard.Snapshot.Unreadable.Complete);
        Assert.False(MacClipboard.RestoreSnapshot(MacClipboard.Snapshot.Unreadable));
        Assert.False(MacClipboard.RestoreSnapshot(null));
    }

    [Fact]
    public void A_secret_goes_into_the_keychain_and_out_again()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        const string account = "lapsus-tests-smoke";
        // A runner without an unlocked login keychain refuses; the callers keep a file copy then.
        if (!MacKeychain.Set(account, "first"))
            return;

        try
        {
            Assert.Equal("first", MacKeychain.Get(account));
            Assert.True(MacKeychain.Set(account, "второй ключ"));
            Assert.Equal("второй ключ", MacKeychain.Get(account));
        }
        finally
        {
            Assert.True(MacKeychain.Delete(account));
        }

        Assert.Null(MacKeychain.Get(account));
        Assert.True(MacKeychain.Delete(account));
    }
}
