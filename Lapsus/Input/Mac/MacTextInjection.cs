using Lapsus.Startup;
using System;
using System.Runtime.Versioning;

namespace Lapsus.Input;

[SupportedOSPlatform("macos")]
internal static class MacTextInjection
{
    private const float AxTimeoutSeconds = 0.15f;

    internal readonly record struct AccessibilityReplacement(AxReplace Result, MacCaretProbe.WebEngineKind Engine);

    public static AccessibilityReplacement ReplaceTrailing(int count, string text)
    {
        return TryReplaceViaAccessibility(count, text);
    }

    public static bool TypeOver(int count, string text)
    {
        return SendBackspaces(count) && SendUnicode(text);
    }

    private static AccessibilityReplacement TryReplaceViaAccessibility(int count, string text)
    {
        // sandbox denies AX calls into other apps; the key window's app picks typing or pasting
        if (MacSandbox.IsSandboxed)
            return new AccessibilityReplacement(
                AxReplace.Miss, MacCaretProbe.PrepareWebEngine(MacFrontmost.ProcessId()));

        if (!MacAccessibility.IsProcessTrusted())
            return new AccessibilityReplacement(AxReplace.Miss, MacCaretProbe.WebEngineKind.None);

        var systemWide = MacOSNativeMethods.AXUIElementCreateSystemWide();
        if (systemWide == IntPtr.Zero)
            return new AccessibilityReplacement(AxReplace.Miss, MacCaretProbe.WebEngineKind.None);

        try
        {
            MacOSNativeMethods.AXUIElementSetMessagingTimeout(systemWide, AxTimeoutSeconds);
            if (MacOSNativeMethods.AXUIElementCopyAttributeValue(
                    systemWide, MacOSNativeMethods.AxFocusedUiElementAttribute, out var focused) != 0
                || focused == IntPtr.Zero)
            {
                if (focused != IntPtr.Zero)
                    MacOSNativeMethods.CFRelease(focused);

                // Electron hides the focused element until its accessibility tree is on
                return new AccessibilityReplacement(
                    AxReplace.Miss, MacCaretProbe.PrepareWebEngine(MacFrontmost.ProcessId()));
            }

            try
            {
                var engine = MacCaretProbe.PrepareWebEngine(focused);
                // Chromium reports success for a selected-text write that changed nothing
                if (engine == MacCaretProbe.WebEngineKind.Chromium)
                    return new AccessibilityReplacement(AxReplace.Miss, engine);

                if (engine != MacCaretProbe.WebEngineKind.None)
                {
                    var copied = MacOSNativeMethods.AXUIElementCopyAttributeValue(
                        systemWide, MacOSNativeMethods.AxFocusedUiElementAttribute, out var refreshed);
                    if (copied == 0 && refreshed != IntPtr.Zero)
                    {
                        MacOSNativeMethods.CFRelease(focused);
                        focused = refreshed;
                    }
                    else if (refreshed != IntPtr.Zero)
                    {
                        MacOSNativeMethods.CFRelease(refreshed);
                    }
                }

                var timeout = engine == MacCaretProbe.WebEngineKind.None ? AxTimeoutSeconds : 0.6f;
                MacOSNativeMethods.AXUIElementSetMessagingTimeout(focused, timeout);
                var result = ReplaceFocusedTrailing(focused, count, text);
                if (result == AxReplace.Miss && engine == MacCaretProbe.WebEngineKind.WebKit)
                    result = ReplaceNestedField(focused, count, text);

                return new AccessibilityReplacement(result, engine);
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

    private static AxReplace ReplaceNestedField(IntPtr focused, int count, string text)
    {
        var nested = MacCaretProbe.CopyNestedTextField(focused);
        if (nested == IntPtr.Zero)
            return AxReplace.Miss;

        try
        {
            MacOSNativeMethods.AXUIElementSetMessagingTimeout(nested, 0.6f);
            return ReplaceFocusedTrailing(nested, count, text);
        }
        finally
        {
            MacOSNativeMethods.CFRelease(nested);
        }
    }

    private static AxReplace ReplaceFocusedTrailing(IntPtr focused, int count, string text)
    {
        if (!TryReadRange(focused, out var range))
            return AxReplace.Miss;

        if (range.Length != 0 || count < 0)
            return AxReplace.Miss;

        if (count == 0)
            return SetSelectedText(focused, text) ? AxReplace.Replaced : AxReplace.Miss;

        if (range.Location < count)
            return AxReplace.Miss;

        var select = new MacOSNativeMethods.CFRange
        {
            Location = range.Location - count,
            Length = count
        };
        if (!TrySetRange(focused, select) || !TryReadRange(focused, out var actual))
            return AxReplace.Miss;

        // with an empty selection the text write inserts instead of replacing
        if (!MacTrailingSelection.Confirmed(
                actual.Location, actual.Length, select.Location, select.Length, ReadSelectedTextLength(focused)))
            return AxReplace.Miss;

        return SetSelectedText(focused, text) ? AxReplace.Replaced : AxReplace.Selected;
    }

    private static bool TryReadRange(IntPtr focused, out MacOSNativeMethods.CFRange range)
    {
        range = default;
        if (MacOSNativeMethods.AXUIElementCopyAttributeValue(
                focused, MacOSNativeMethods.AxSelectedTextRangeAttribute, out var value) != 0
            || value == IntPtr.Zero)
            return false;

        try
        {
            return MacOSNativeMethods.AXValueGetCFRange(value, MacOSNativeMethods.AxValueTypeCfRange, out range);
        }
        finally
        {
            MacOSNativeMethods.CFRelease(value);
        }
    }

    private static bool TrySetRange(IntPtr focused, MacOSNativeMethods.CFRange range)
    {
        var value = MacOSNativeMethods.AXValueCreate(MacOSNativeMethods.AxValueTypeCfRange, ref range);
        if (value == IntPtr.Zero)
            return false;

        try
        {
            return MacOSNativeMethods.AXUIElementSetAttributeValue(
                       focused, MacOSNativeMethods.AxSelectedTextRangeAttribute, value) == 0;
        }
        finally
        {
            MacOSNativeMethods.CFRelease(value);
        }
    }

    private static int? ReadSelectedTextLength(IntPtr focused)
    {
        if (MacOSNativeMethods.AXUIElementCopyAttributeValue(
                focused, MacOSNativeMethods.AxSelectedTextAttribute, out var value) != 0
            || value == IntPtr.Zero)
            return null;

        try
        {
            var length = MacOSNativeMethods.CFStringGetLength(value);
            return length < 0 || length > int.MaxValue ? null : (int)length;
        }
        finally
        {
            MacOSNativeMethods.CFRelease(value);
        }
    }

    private static bool SetSelectedText(IntPtr focused, string text)
    {
        var cfText = MacOSNativeMethods.CFStringCreateWithCString(
            IntPtr.Zero, text ?? string.Empty, MacOSNativeMethods.CFStringEncodingUtf8);
        if (cfText == IntPtr.Zero)
            return false;

        try
        {
            return MacOSNativeMethods.AXUIElementSetAttributeValue(
                       focused, MacOSNativeMethods.AxSelectedTextAttribute, cfText) == 0;
        }
        finally
        {
            MacOSNativeMethods.CFRelease(cfText);
        }
    }

    // Electron drops a Delete posted to a pid without HID source but still honors Cmd+V
    public static bool SendBackspaces(int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (!PostKey(MacOSNativeMethods.DeleteKeyCode, true, 0, pid: 0, hidSource: true)
                || !PostKey(MacOSNativeMethods.DeleteKeyCode, false, 0, pid: 0, hidSource: true))
                return false;
        }

        return true;
    }

    // one keyboard event carries at most 20 UTF-16 units, apps drop the rest
    private const int MaxUnitsPerEvent = 20;

    public static bool SendUnicode(string text)
    {
        if (string.IsNullOrEmpty(text))
            return true;

        for (var at = 0; at < text.Length;)
        {
            var take = Math.Min(MaxUnitsPerEvent, text.Length - at);
            if (take < text.Length - at && char.IsHighSurrogate(text[at + take - 1]))
                take--;
            if (!SendUnicodeEvent(text.AsSpan(at, take)))
                return false;
            at += take;
        }

        return true;
    }

    private static bool SendUnicodeEvent(ReadOnlySpan<char> text)
    {
        var ev = MacOSNativeMethods.CGEventCreateKeyboardEvent(IntPtr.Zero, 0, true);
        if (ev == IntPtr.Zero)
            return false;

        MacOSNativeMethods.CGEventSetFlags(ev, 0);
        MacOSNativeMethods.CGEventKeyboardSetUnicodeString(ev, text.Length, text);
        Deliver(ev, pid: 0);
        return true;
    }

    // Electron reads modifiers only from flagsChanged on the modifier key itself
    public static bool SendCommandChord(ushort keyCode, int pid = 0)
    {
        const ushort command = MacOSNativeMethods.CommandKeyCode;
        const ulong flags = MacOSNativeMethods.EventFlagMaskCommand;
        return PostFlagsChanged(command, flags, pid)
               && PostKey(keyCode, true, flags, pid, hidSource: true)
               && PostKey(keyCode, false, flags, pid, hidSource: true)
               && PostFlagsChanged(command, 0, pid);
    }

    private static bool PostKey(ushort keyCode, bool keyDown, ulong flags, int pid, bool hidSource)
    {
        var ev = MacOSNativeMethods.CGEventCreateKeyboardEvent(hidSource ? HidSource() : IntPtr.Zero, keyCode, keyDown);
        if (ev == IntPtr.Zero)
            return false;

        MacOSNativeMethods.CGEventSetFlags(ev, flags);
        if (hidSource)
            StampHidSource(ev);
        Deliver(ev, pid);
        return true;
    }

    private static bool PostFlagsChanged(ushort keyCode, ulong flags, int pid)
    {
        var ev = MacOSNativeMethods.CGEventCreateKeyboardEvent(HidSource(), keyCode, flags != 0);
        if (ev == IntPtr.Zero)
            return false;

        MacOSNativeMethods.CGEventSetType(ev, MacOSNativeMethods.EventFlagsChanged);
        MacOSNativeMethods.CGEventSetFlags(ev, flags);
        StampHidSource(ev);
        Deliver(ev, pid);
        return true;
    }

    private static IntPtr _hidSource;

    private static IntPtr HidSource()
    {
        var current = System.Threading.Volatile.Read(ref _hidSource);
        if (current != IntPtr.Zero)
            return current;

        var created = MacOSNativeMethods.CGEventSourceCreate(MacOSNativeMethods.EventSourceStateHidSystem);
        if (created == IntPtr.Zero)
            return IntPtr.Zero;

        var existing = System.Threading.Interlocked.CompareExchange(ref _hidSource, created, IntPtr.Zero);
        if (existing != IntPtr.Zero)
        {
            MacOSNativeMethods.CFRelease(created);
            return existing;
        }

        return created;
    }

    private static void StampHidSource(IntPtr ev)
    {
        MacOSNativeMethods.CGEventSetIntegerValueField(
            ev, MacOSNativeMethods.EventSourceStateId, MacOSNativeMethods.EventSourceStateHidSystem);
    }

    private static ulong _lastStamp;

    // WebKit and Chromium ignore keys that only reach the session tap; a key posted to a pid bypasses our tap and its marker
    private static void Deliver(IntPtr ev, int pid)
    {
        MacOSNativeMethods.CGEventSetTimestamp(ev, NextStamp());

        if (pid > 0)
        {
            MacOSNativeMethods.CGEventPostToPid(pid, ev);
        }
        else
        {
            MarkInjected(ev);
            MacOSNativeMethods.CGEventPost(MacOSNativeMethods.HidEventTap, ev);
        }

        MacOSNativeMethods.CFRelease(ev);
    }

    private static ulong NextStamp()
    {
        var now = MacOSNativeMethods.clock_gettime_nsec_np(MacOSNativeMethods.ClockUptimeRaw);
        ulong previous, stamp;
        do
        {
            previous = System.Threading.Volatile.Read(ref _lastStamp);
            var cursor = previous;
            stamp = InjectedEventTime.Next(now, ref cursor);
        }
        while (System.Threading.Interlocked.CompareExchange(ref _lastStamp, stamp, previous) != previous);

        return stamp;
    }

    private static void MarkInjected(IntPtr ev)
    {
        MacOSNativeMethods.CGEventSetIntegerValueField(
            ev, MacOSNativeMethods.EventSourceUserData, MacOSNativeMethods.InjectedMarker);
    }

    internal enum AxReplace
    {
        Miss,
        Replaced,
        Selected
    }
}
