using Lapsus.Audio;
using Lapsus.Localization;
using System;
using System.Runtime.Versioning;
using System.Threading.Tasks;

namespace Lapsus.Input;

public enum PermissionKind
{
    Accessibility,
    Microphone
}

public enum PermissionState
{
    Granted,
    NotAsked,
    SomeApps,
    Denied
}

internal static class SystemPermissions
{
    public static bool AccessibilityGranted => State(PermissionKind.Accessibility) == PermissionState.Granted;

    public static bool MacHasPerAppAccess => OperatingSystem.IsMacOS() && MacAccessibility.HasPerAppAccess;

    // the name System Settings shows, which Apple changed in macOS 27 and again in 27.3
    public static string MacAccessName =>
        (OperatingSystem.IsMacOS() ? MacPrivacyPane.Name : null) ?? Localizer.Instance[
        MacHasPerAppAccess ? "Perm_ProtectionOverride"
        : OperatingSystem.IsMacOSVersionAtLeast(27) ? "Perm_DeviceControl"
        : "Perm_Accessibility"];

    public static string MacAccessRequired =>
        Localizer.Instance.Format("Status_AccessibilityRequired", MacAccessName);

    public static PermissionState State(PermissionKind kind)
    {
        if (OperatingSystem.IsLinux() && kind == PermissionKind.Accessibility)
            return LinuxKeyDevices.HasAccess() && LinuxShell.Instance.IsAvailable
                ? PermissionState.Granted
                : PermissionState.NotAsked;

        if (!OperatingSystem.IsMacOS())
            return PermissionState.Granted;

        return kind switch
        {
            PermissionKind.Accessibility => MacAccess(
                MacOSNativeMethods.AXIsProcessTrusted(), MacAccessibility.IsProcessTrusted()),
            _ => MacMicrophone.Access() switch
            {
                MicrophoneAccess.Granted => PermissionState.Granted,
                MicrophoneAccess.NotAsked => PermissionState.NotAsked,
                _ => PermissionState.Denied
            }
        };
    }

    internal static PermissionState MacAccess(bool anyApp, bool allApps) =>
        allApps ? PermissionState.Granted
        : anyApp ? PermissionState.SomeApps
        : PermissionState.NotAsked;

    public static string? LinuxProblem =>
        !OperatingSystem.IsLinux() ? null
        : !LinuxKeyDevices.HasAccess() ? Localizer.Instance["Status_LinuxKeyboardAccess"]
        : !LinuxShell.Instance.IsAvailable ? Localizer.Instance["Status_LinuxExtension"]
        : null;

    // once asked, macOS never shows its dialog again, so System Settings opens instead
    public static Task Request(PermissionKind kind)
    {
        return Task.Run(() =>
        {
            if (OperatingSystem.IsMacOS())
                RequestOnMac(kind);
            else if (OperatingSystem.IsLinux())
                LinuxShell.EnableExtension();
        });
    }

    [SupportedOSPlatform("macos")]
    private static void RequestOnMac(PermissionKind kind)
    {
        var asked = State(kind) != PermissionState.NotAsked;
        switch (kind)
        {
            case PermissionKind.Accessibility:
                // asking first puts Lapsus into the list
                MacAccessibility.PromptIfNeeded();
                MacAccessibility.OpenSettings();
                break;
            case PermissionKind.Microphone when asked:
                MacMicrophone.OpenSettings();
                break;
            case PermissionKind.Microphone:
                MacMicrophone.RequestAccess();
                break;
        }
    }

    public static void PromptForPermissionsIfNeeded()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        // a filtering tap needs only Accessibility; Input Monitoring is for listen-only taps
        MacAccessibility.PromptIfNeeded();
    }
}
