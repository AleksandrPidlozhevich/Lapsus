using Lapsus.Startup;
using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Lapsus.Input;

[SupportedOSPlatform("macos")]
internal static class MacAccessibility
{
    public static bool IsProcessTrusted()
    {
        // since macOS 27.3 the plain check passes once a single app is allowed, but the event tap needs all of them
        return MacOSNativeMethods.AXIsProcessTrusted()
               && (!HasPerAppAccess
                   || MacOSNativeMethods.AXIsProcessTrustedWithOptions(MacOSNativeMethods.AllAppsTrustOptions));
    }

    public static bool HasPerAppAccess => MacOSNativeMethods.AllAppsTrustOptions != IntPtr.Zero;

    private static readonly IntPtr AxValue = MacOSNativeMethods.CFStringCreateWithCString(
        IntPtr.Zero, "AXValue", MacOSNativeMethods.CFStringEncodingUtf8);

    public static bool FocusedIsReadOnly()
    {
        if (!IsProcessTrusted())
            return false;

        var systemWide = MacOSNativeMethods.AXUIElementCreateSystemWide();
        if (systemWide == IntPtr.Zero)
            return false;

        try
        {
            MacOSNativeMethods.AXUIElementSetMessagingTimeout(systemWide, 0.4f);
            if (MacOSNativeMethods.AXUIElementCopyAttributeValue(
                    systemWide, MacOSNativeMethods.AxFocusedUiElementAttribute, out var focused) != 0
                || focused == IntPtr.Zero)
                return false;

            try
            {
                var role = MacOSNativeMethods.ReadStringAttribute(focused, MacOSNativeMethods.AxRoleAttribute);
                bool? settable = AXUIElementIsAttributeSettable(focused, AxValue, out var can) == 0 ? can : null;
                return MacReadOnlyFocus.Decide(role, settable);
            }
            finally
            {
                MacOSNativeMethods.CFRelease(focused);
            }
        }
        finally
        {
            MacOSNativeMethods.CFRelease(systemWide);
        }
    }

    [DllImport("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices")]
    private static extern int AXUIElementIsAttributeSettable(
        IntPtr element, IntPtr attribute, [MarshalAs(UnmanagedType.I1)] out bool settable);

    public static void PromptIfNeeded()
    {
        if (IsProcessTrusted())
            return;

        MacOSNativeMethods.AXIsProcessTrustedWithOptions(MacOSNativeMethods.AccessibilityPromptOptions);
    }

    public static void OpenSettings()
    {
        OpenPrivacyPane("Privacy_Accessibility");
    }

    private static void OpenPrivacyPane(string pane)
    {
        MacWorkspace.OpenUrl($"x-apple.systempreferences:com.apple.preference.security?{pane}");
    }
}
