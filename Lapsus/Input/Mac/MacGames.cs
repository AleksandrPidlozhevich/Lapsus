using Lapsus.Core.Input;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Lapsus.Input;

[SupportedOSPlatform("macos")]
internal static class MacGames
{
    private static readonly IntPtr RunningApplication = ObjC.Class("NSRunningApplication");
    private static readonly IntPtr WithProcessIdentifier = ObjC.Selector("runningApplicationWithProcessIdentifier:");
    private static readonly IntPtr BundleUrl = ObjC.Selector("bundleURL");
    private static readonly IntPtr UrlPath = ObjC.Selector("path");
    private static readonly IntPtr Bundle = ObjC.Class("NSBundle");
    private static readonly IntPtr BundleWithUrl = ObjC.Selector("bundleWithURL:");
    private static readonly IntPtr InfoValue = ObjC.Selector("objectForInfoDictionaryKey:");
    private static readonly IntPtr NsString = ObjC.Class("NSString");
    private static readonly IntPtr WithUtf8 = ObjC.Selector("stringWithUTF8String:");
    private static readonly IntPtr Utf8 = ObjC.Selector("UTF8String");

    public static bool IsGame(nint pid)
    {
        var pool = ObjC.PushPool();
        try
        {
            // pid_t travels in the low half of the argument register on arm64 and x86_64 alike.
            var app = ObjC.Send(RunningApplication, WithProcessIdentifier, pid);
            var url = app == IntPtr.Zero ? IntPtr.Zero : ObjC.Send(app, BundleUrl);
            if (url == IntPtr.Zero)
                return false;

            return GameInstall.IsGamePath(Read(ObjC.Send(url, UrlPath)))
                   || GameInstall.IsGameCategory(Category(url));
        }
        finally
        {
            ObjC.PopPool(pool);
        }
    }

    // The same Info.plist key macOS Game Mode goes by.
    private static string? Category(IntPtr url)
    {
        var bundle = ObjC.Send(Bundle, BundleWithUrl, url);
        return bundle == IntPtr.Zero
            ? null
            : Read(ObjC.Send(bundle, InfoValue, ObjC.Send(NsString, WithUtf8, "LSApplicationCategoryType")));
    }

    private static string? Read(IntPtr nsString) =>
        nsString == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(ObjC.Send(nsString, Utf8));

    // A full-screen app has a Space of its own, and its window there is the display's whole size.
    public static bool CoversDisplay(nint pid)
    {
        if (MacOSNativeMethods.CgWindowOwnerPid == IntPtr.Zero || MacOSNativeMethods.CgWindowBounds == IntPtr.Zero)
            return false;

        var displays = new uint[16];
        if (CGGetActiveDisplayList((uint)displays.Length, displays, out var count) != 0)
            return false;

        var screens = new List<MacOSNativeMethods.CGRect>();
        for (var i = 0; i < count; i++)
            screens.Add(CGDisplayBounds(displays[i]));

        var list = MacOSNativeMethods.CGWindowListCopyWindowInfo(
            MacOSNativeMethods.CgWindowListOptionOnScreenOnly | MacOSNativeMethods.CgWindowListExcludeDesktopElements, 0);
        if (list == IntPtr.Zero)
            return false;

        try
        {
            for (long i = 0, n = MacOSNativeMethods.CFArrayGetCount(list); i < n; i++)
            {
                var window = MacOSNativeMethods.CFArrayGetValueAtIndex(list, i);
                if (window == IntPtr.Zero || OwnerOf(window) != pid)
                    continue;

                var dict = MacOSNativeMethods.CFDictionaryGetValue(window, MacOSNativeMethods.CgWindowBounds);
                if (dict != IntPtr.Zero && CGRectMakeWithDictionaryRepresentation(dict, out var bounds)
                    && screens.Exists(screen => Covers(bounds, screen)))
                    return true;
            }
        }
        finally
        {
            MacOSNativeMethods.CFRelease(list);
        }

        return false;
    }

    private static int OwnerOf(IntPtr window)
    {
        var owner = MacOSNativeMethods.CFDictionaryGetValue(window, MacOSNativeMethods.CgWindowOwnerPid);
        return owner != IntPtr.Zero
               && MacOSNativeMethods.CFNumberGetValue(owner, MacOSNativeMethods.CfNumberIntType, out var pid)
            ? pid
            : 0;
    }

    private static bool Covers(MacOSNativeMethods.CGRect window, MacOSNativeMethods.CGRect screen) =>
        window.Origin.X <= screen.Origin.X && window.Origin.Y <= screen.Origin.Y
        && window.Origin.X + window.Size.Width >= screen.Origin.X + screen.Size.Width
        && window.Origin.Y + window.Size.Height >= screen.Origin.Y + screen.Size.Height;

    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [DllImport(CoreGraphics)]
    private static extern int CGGetActiveDisplayList(uint maxDisplays, [Out] uint[] displays, out uint count);

    [DllImport(CoreGraphics)]
    private static extern MacOSNativeMethods.CGRect CGDisplayBounds(uint display);

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CGRectMakeWithDictionaryRepresentation(IntPtr dict, out MacOSNativeMethods.CGRect rect);
}
