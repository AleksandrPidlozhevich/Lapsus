using Lapsus.Startup;
using System;
using System.Collections.Generic;
using System.Runtime.Versioning;

namespace Lapsus.Input;

[SupportedOSPlatform("macos")]
internal static class MacCaretProbe
{

    private const float AxTimeoutSeconds = 0.12f;

    private const float ChromiumAxTimeoutSeconds = 0.6f;

    private static readonly IntPtr SystemWideElement = CreateTimedOutSystemWide();

    private static IntPtr CreateTimedOutSystemWide()
    {
        var element = MacOSNativeMethods.AXUIElementCreateSystemWide();
        if (element != IntPtr.Zero)
            MacOSNativeMethods.AXUIElementSetMessagingTimeout(element, AxTimeoutSeconds);

        return element;
    }

    public static CaretBounds Read() => Read(out _);

    public static CaretBounds Read(out CaretBounds field)
    {
        field = default;
        if (!MacAccessibility.IsProcessTrusted())
            return default;

        if (!TryCopyFocused(out var focused) && !TryCopyFrontmostFocused(out focused))
            return default;

        try
        {
            // The badge has to show from the first keystroke, so a sample switches the browser's accessibility
            // tree on (once per process). It costs the browser CPU, which is why only a shown badge or a
            // correction asks. Electron fills its document tree in only after that, so the element is read again.
            var chromium = PrepareWebEngine(focused, out var switchedOn) == WebEngineKind.Chromium;
            if (switchedOn && chromium && TryCopyFocused(out var refreshed))
            {
                MacOSNativeMethods.CFRelease(focused);
                focused = refreshed;
            }

            MacOSNativeMethods.AXUIElementSetMessagingTimeout(
                focused, chromium ? ChromiumAxTimeoutSeconds : AxTimeoutSeconds);
            var caret = CaretOf(focused);
            if (caret.IsEmpty && chromium)
                caret = CaretInTextDescendants(focused);
            if (!caret.IsEmpty)
                field = FrameOf(focused);
            return caret;
        }
        finally
        {
            MacOSNativeMethods.CFRelease(focused);
        }
    }

    private static bool TryCopyFocused(out IntPtr focused)
    {
        focused = IntPtr.Zero;
        var systemWide = SystemWideElement;
        if (systemWide == IntPtr.Zero)
            return false;

        if (MacOSNativeMethods.AXUIElementCopyAttributeValue(
                systemWide, MacOSNativeMethods.AxFocusedUiElementAttribute, out focused) != 0
            || focused == IntPtr.Zero)
        {
            if (focused != IntPtr.Zero)
                MacOSNativeMethods.CFRelease(focused);

            focused = IntPtr.Zero;
            return false;
        }

        return true;
    }

    // Electron reports no focused element at all until its accessibility tree is on, so the request cannot
    // wait for an element to read the pid from. The tree is built after the flag is set: the first read here
    // usually still fails and the next sample succeeds.
    private static bool TryCopyFrontmostFocused(out IntPtr focused)
    {
        focused = IntPtr.Zero;
        var pid = MacFrontmost.ProcessId();
        if (PrepareWebEngine(pid) == WebEngineKind.None)
            return false;

        var app = MacOSNativeMethods.AXUIElementCreateApplication(pid);
        if (app == IntPtr.Zero)
            return false;

        try
        {
            MacOSNativeMethods.AXUIElementSetMessagingTimeout(app, AxTimeoutSeconds);
            if (MacOSNativeMethods.AXUIElementCopyAttributeValue(
                    app, MacOSNativeMethods.AxFocusedUiElementAttribute, out focused) == 0
                && focused != IntPtr.Zero)
                return true;

            if (focused != IntPtr.Zero)
                MacOSNativeMethods.CFRelease(focused);

            focused = IntPtr.Zero;
            return false;
        }
        finally
        {
            MacOSNativeMethods.CFRelease(app);
        }
    }

    private static readonly HashSet<int> EnhancedPids = new();

    private static readonly object EnhancedGate = new();

    internal static WebEngineKind PrepareWebEngine(IntPtr focused) => PrepareWebEngine(focused, out _);

    internal static WebEngineKind PrepareWebEngine(int pid) => PrepareWebEngine(pid, out _);

    private static WebEngineKind PrepareWebEngine(IntPtr focused, out bool switchedOn)
    {
        switchedOn = false;
        if (MacOSNativeMethods.AXUIElementGetPid(focused, out var pid) != 0 || pid <= 0)
            return WebEngineKind.None;

        return PrepareWebEngine(pid, out switchedOn);
    }

    // switchedOn: this call is the one that turned the engine's accessibility tree on.
    private static WebEngineKind PrepareWebEngine(int pid, out bool switchedOn)
    {
        switchedOn = false;
        if (pid <= 0)
            return WebEngineKind.None;

        var path = MacProcessNames.ExecutablePath(pid);
        var kind = WebEngineKindOf(path);
        // Switching on the engine's accessibility tree only helps the paths the sandbox denies.
        if (kind == WebEngineKind.None || MacSandbox.IsSandboxed)
            return kind;

        lock (EnhancedGate)
        {
            if (!EnhancedPids.Add(pid))
                return kind;

            if (EnhancedPids.Count > 512)
            {
                EnhancedPids.Clear();
                EnhancedPids.Add(pid);
            }
        }

        var enabled = kind switch
        {
            WebEngineKind.Chromium => SetAppFlag(pid, MacOSNativeMethods.AxManualAccessibilityAttribute),
            WebEngineKind.WebKit => SetAppFlag(pid, MacOSNativeMethods.AxEnhancedUserInterfaceAttribute),
            _ => false
        };
        if (!enabled)
        {
            lock (EnhancedGate)
                EnhancedPids.Remove(pid);
        }

        switchedOn = enabled;
        return kind;
    }

    internal enum WebEngineKind
    {
        None,
        Chromium,
        WebKit
    }

    private static WebEngineKind WebEngineKindOf(string? path)
    {
        if (ChromiumApps.IsChromiumExecutable(path))
            return WebEngineKind.Chromium;

        return MacAppIdentity.IsWebKitHost(path) ? WebEngineKind.WebKit : WebEngineKind.None;
    }

    private static bool SetAppFlag(int pid, IntPtr attribute)
    {
        var app = MacOSNativeMethods.AXUIElementCreateApplication(pid);
        if (app == IntPtr.Zero)
            return false;

        try
        {
            return MacOSNativeMethods.AXUIElementSetAttributeValue(
                       app, attribute, MacOSNativeMethods.CFBooleanTrue) == 0;
        }
        finally
        {
            MacOSNativeMethods.CFRelease(app);
        }
    }

    public static string? ForegroundProcessName()
    {
        var pid = FocusedPid();
        return pid > 0 ? MacProcessNames.Read(pid) : null;
    }

    private static int FocusedPid()
    {
        var focus = MacTypingFocusWatcher.ReadFocusUncached(out _);
        return focus.IsEmpty ? 0 : focus.Pid;
    }

    private static CaretBounds FrameOf(IntPtr element)
    {
        if (MacOSNativeMethods.AXUIElementCopyAttributeValue(
                element, MacOSNativeMethods.AxFrameAttribute, out var value) != 0
            || value == IntPtr.Zero)
            return default;

        try
        {
            if (!MacOSNativeMethods.AXValueGetCGRect(value, MacOSNativeMethods.AxValueTypeCgRect, out var rect))
                return default;
            return new CaretBounds(
                (int)Math.Round(rect.Origin.X), (int)Math.Round(rect.Origin.Y),
                (int)Math.Round(rect.Origin.X + rect.Size.Width), (int)Math.Round(rect.Origin.Y + rect.Size.Height));
        }
        finally
        {
            MacOSNativeMethods.CFRelease(value);
        }
    }

    private static CaretBounds CaretOf(IntPtr focused)
    {
        if (MacOSNativeMethods.AXUIElementCopyAttributeValue(
                focused, MacOSNativeMethods.AxSelectedTextRangeAttribute, out var rangeValue) != 0
            || rangeValue == IntPtr.Zero)
            return default;

        try
        {
            if (!MacOSNativeMethods.AXValueGetCFRange(
                    rangeValue, MacOSNativeMethods.AxValueTypeCfRange, out var range))
                return default;

            if (range.Length == 0)
                return InsertionPoint(focused, range);

            if (!TryBoundsForRange(focused, range, out var rect))
                return default;

            return Sliver(rect, atRight: true);
        }
        finally
        {
            MacOSNativeMethods.CFRelease(rangeValue);
        }
    }

    private static CaretBounds InsertionPoint(IntPtr focused, MacOSNativeMethods.CFRange range)
    {
        var next = new MacOSNativeMethods.CFRange { Location = range.Location, Length = 1 };
        if (TryBoundsForRange(focused, next, out var after))
            return Sliver(after, atRight: false);

        // An empty field has no character on either side; AppKit answers the empty range with the caret itself.
        if (TryBoundsForRange(focused, range, out var caret))
            return Sliver(caret, atRight: false);

        if (range.Location <= 0)
            return default;

        var prev = new MacOSNativeMethods.CFRange { Location = range.Location - 1, Length = 1 };
        return TryBoundsForRange(focused, prev, out var before)
            ? Sliver(before, atRight: true)
            : default;
    }

    private static bool TryBoundsForRange(
        IntPtr focused, MacOSNativeMethods.CFRange range, out MacOSNativeMethods.CGRect rect)
    {
        rect = default;
        var rangeValue = MacOSNativeMethods.AXValueCreate(MacOSNativeMethods.AxValueTypeCfRange, ref range);
        if (rangeValue == IntPtr.Zero)
            return false;

        try
        {
            if (MacOSNativeMethods.AXUIElementCopyParameterizedAttributeValue(
                    focused,
                    MacOSNativeMethods.AxBoundsForRangeParameterizedAttribute,
                    rangeValue,
                    out var boundsValue) != 0
                || boundsValue == IntPtr.Zero)
                return false;

            try
            {
                return MacOSNativeMethods.AXValueGetCGRect(
                           boundsValue, MacOSNativeMethods.AxValueTypeCgRect, out rect)
                       && rect.Size.Height > 0;
            }
            finally
            {
                MacOSNativeMethods.CFRelease(boundsValue);
            }
        }
        finally
        {
            MacOSNativeMethods.CFRelease(rangeValue);
        }
    }

    private static CaretBounds Sliver(MacOSNativeMethods.CGRect rect, bool atRight)
    {
        var left = (int)Math.Round(rect.Origin.X);
        var top = (int)Math.Round(rect.Origin.Y);
        var right = (int)Math.Round(rect.Origin.X + rect.Size.Width);
        var bottom = (int)Math.Round(rect.Origin.Y + rect.Size.Height);
        var x = atRight ? right : left;
        var caret = new CaretBounds(x, top, x + 1, bottom);
        return CaretScreenMapping.IsPlausibleSliver(caret) ? caret : default;
    }

    // Monaco keeps the editable text below the focused group. A native field already answered above.
    // Depth-first into the document, not across the first children: those are the sidebar.
    private static CaretBounds CaretInTextDescendants(IntPtr root)
    {
        var seen = 0;
        return SearchDescendants(root, 1, ref seen);
    }

    internal static IntPtr CopyNestedTextField(IntPtr root)
    {
        var seen = 0;
        return FindTextField(root, 1, ref seen);
    }

    private const int MaxCaretNodes = 48;

    private const int MaxCaretDepth = 8;

    private const int MaxChildrenPerNode = 48;

    private readonly record struct RankedChild(int Rank, int Index, IntPtr Child, string Role);

    private static CaretBounds SearchDescendants(IntPtr element, int depth, ref int seen)
    {
        var children = CopyRankedChildren(element);
        try
        {
            foreach (var child in children)
            {
                if (seen >= MaxCaretNodes)
                    return default;

                seen++;
                MacOSNativeMethods.AXUIElementSetMessagingTimeout(child.Child, 0.15f);
                if (CaretSearchOrder.IsText(child.Role))
                {
                    var caret = CaretOf(child.Child);
                    if (!caret.IsEmpty)
                        return caret;
                }

                if (depth < MaxCaretDepth && CaretSearchOrder.IsContainer(child.Role))
                {
                    var nested = SearchDescendants(child.Child, depth + 1, ref seen);
                    if (!nested.IsEmpty)
                        return nested;
                }
            }

            return default;
        }
        finally
        {
            foreach (var child in children)
                MacOSNativeMethods.CFRelease(child.Child);
        }
    }

    private static IntPtr FindTextField(IntPtr element, int depth, ref int seen)
    {
        var children = CopyRankedChildren(element);
        try
        {
            foreach (var child in children)
            {
                if (seen >= MaxCaretNodes)
                    return IntPtr.Zero;

                seen++;
                if (child.Role is "AXTextArea" or "AXTextField" or "AXComboBox" or "AXSearchField")
                {
                    MacOSNativeMethods.CFRetain(child.Child);
                    return child.Child;
                }

                if (depth < MaxCaretDepth && CaretSearchOrder.IsContainer(child.Role))
                {
                    var nested = FindTextField(child.Child, depth + 1, ref seen);
                    if (nested != IntPtr.Zero)
                        return nested;
                }
            }

            return IntPtr.Zero;
        }
        finally
        {
            foreach (var child in children)
                MacOSNativeMethods.CFRelease(child.Child);
        }
    }

    private static List<RankedChild> CopyRankedChildren(IntPtr element)
    {
        var ranked = new List<RankedChild>();
        if (MacOSNativeMethods.AXUIElementCopyAttributeValue(
                element, MacOSNativeMethods.AxChildrenAttribute, out var children) != 0
            || children == IntPtr.Zero)
            return ranked;

        try
        {
            var count = MacOSNativeMethods.CFArrayGetCount(children);
            if (count > MaxChildrenPerNode)
                count = MaxChildrenPerNode;

            for (long i = 0; i < count; i++)
            {
                var child = MacOSNativeMethods.CFArrayGetValueAtIndex(children, i);
                if (child == IntPtr.Zero)
                    continue;

                MacOSNativeMethods.CFRetain(child);
                MacOSNativeMethods.AXUIElementSetMessagingTimeout(child, 0.05f);
                var role = ReadRole(child);
                if (!CaretSearchOrder.IsText(role) && !CaretSearchOrder.IsContainer(role))
                {
                    MacOSNativeMethods.CFRelease(child);
                    continue;
                }

                ranked.Add(new RankedChild(CaretSearchOrder.Rank(role), (int)i, child, role));
            }
        }
        finally
        {
            MacOSNativeMethods.CFRelease(children);
        }

        ranked.Sort(static (a, b) =>
        {
            var rank = a.Rank.CompareTo(b.Rank);
            return rank != 0 ? rank : a.Index.CompareTo(b.Index);
        });
        return ranked;
    }

    private static string ReadRole(IntPtr element) =>
        MacOSNativeMethods.ReadStringAttribute(element, MacOSNativeMethods.AxRoleAttribute) ?? string.Empty;
}
