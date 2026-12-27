using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Lapsus.Input;

// The labels are read from System Settings itself: macOS can run in another language than Lapsus,
// and the guide has to quote what is on the screen.
[SupportedOSPlatform("macos")]
internal static class MacPrivacyPane
{
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string PanePath = "/System/Library/ExtensionKit/Extensions/SecurityPrivacyExtension.appex";

    public static string? Name { get; } = Label("ACCESSIBILITY");

    public static string RecentlyRequested { get; } =
        Label("ACCESSIBILITY_ADD_MENU_RECENTLY_REQUESTED") ?? "Recently Requested";

    public static string OverrideProtections { get; } =
        Label("ACCESSIBILITY_ADD_BYPASS") ?? "Override System Protections";

    public static string ChooseApps { get; } = Label("ACCESSIBILITY_ADD_CHOOSE_APPS") ?? "Choose Apps";

    public static string AllowOverride { get; } =
        Label("ACCESSIBILITY_BYPASS_ALLOW") ?? "Allow System & App Protection Override";

    // in the order macOS lists them; Used marks what Lapsus really does
    public static IReadOnlyList<(string Title, bool Used)> Warnings { get; } =
    [
        (Label("BYPASS_REVIEW_ALL_DATA") ?? "Read, Change, Delete, and Export All Your Data", false),
        (Label("BYPASS_REVIEW_HIDDEN_PHOTOS") ?? "View Hidden and Recently Deleted Photos", false),
        (Label("BYPASS_REVIEW_WEBSITES") ?? "View History and Browse As You on Websites", false),
        (Label("ACCESSIBILITY_BYPASS_CONTROL_MAC_TITLE") ?? "Control Your Mac, Apps, and Settings", true),
        (Label("ACCESSIBILITY_BYPASS_MONITOR_TITLE") ?? "Read and Monitor Everything", true)
    ];

    private static string? Label(string key)
    {
        // the per-app list, and with it these labels, is new in macOS 27.3
        if (!MacAccessibility.HasPerAppAccess)
            return null;

        var path = Text(PanePath);
        var url = CFURLCreateWithFileSystemPath(IntPtr.Zero, path, 0, true);
        var bundle = CFBundleCreate(IntPtr.Zero, url);
        var name = Text(key);
        var missing = Text(string.Empty);
        var languages = CFLocaleCopyPreferredLanguages();
        var label = bundle == IntPtr.Zero
            ? IntPtr.Zero
            : CFBundleCopyLocalizedStringForLocalizations(bundle, name, missing, IntPtr.Zero, languages);
        try
        {
            return label != IntPtr.Zero && MacOSNativeMethods.ReadCfString(label) is { Length: > 0 } text ? text : null;
        }
        finally
        {
            foreach (var item in new[] { label, languages, missing, name, bundle, url, path })
            {
                if (item != IntPtr.Zero)
                    MacOSNativeMethods.CFRelease(item);
            }
        }
    }

    private static IntPtr Text(string value) => MacOSNativeMethods.CFStringCreateWithCString(
        IntPtr.Zero, value, MacOSNativeMethods.CFStringEncodingUtf8);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFURLCreateWithFileSystemPath(
        IntPtr allocator, IntPtr path, nint pathStyle, [MarshalAs(UnmanagedType.U1)] bool isDirectory);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFBundleCreate(IntPtr allocator, IntPtr url);

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFLocaleCopyPreferredLanguages();

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFBundleCopyLocalizedStringForLocalizations(
        IntPtr bundle, IntPtr key, IntPtr value, IntPtr table, IntPtr localizations);
}
