using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Input;

[SupportedOSPlatform("windows")]
internal static class WindowsTextInjection
{

    internal static readonly UIntPtr Marker = unchecked((UIntPtr)0x4C50_5355);

    public static bool ReplaceTrailing(int count, string text)
    {
        if (count <= 0)
            return SendUnicodeAccepted(text);

        var inputs = new INPUT[count * 2 + text.Length * 2];
        for (var i = 0; i < count; i++)
        {
            inputs[i * 2] = KeyboardInput((ushort)VK_BACK, '\0', false);
            inputs[i * 2 + 1] = KeyboardInput((ushort)VK_BACK, '\0', true);
        }

        for (var i = 0; i < text.Length; i++)
        {
            inputs[count * 2 + i * 2] = KeyboardInput(0, text[i], false, true);
            inputs[count * 2 + i * 2 + 1] = KeyboardInput(0, text[i], true, true);
        }

        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == (uint)inputs.Length;
    }

    // WinUI editors (new Notepad) drop keys from a burst; one key at a time they keep up
    public static bool ReplaceTrailingPaced(int count, string text, IntPtr editor = default)
    {
        lock (Held)
            _holdUntil = Environment.TickCount64 + MaxHoldMs;
        _ = timeBeginPeriod(1);
        try
        {
            var caret = SettledCaret(editor);
            for (var i = 0; i < count + text.Length; i++)
            {
                var (vk, ch, unicode) = i < count ? ((ushort)VK_BACK, '\0', false) : ((ushort)0, text[i - count], true);
                INPUT[] press = [KeyboardInput(vk, ch, false, unicode), KeyboardInput(vk, ch, true, unicode)];
                var before = caret;
                for (var tries = 0; tries < 2 && (tries == 0 || (caret is not null && caret == before)); tries++)
                {
                    if (SendInput(2, press, Marshal.SizeOf<INPUT>()) != 2)
                        return false;
                    Thread.Sleep(PauseMs);
                    caret = MovedCaret(editor, before);
                }
            }

            return true;
        }
        finally
        {
            _ = timeEndPeriod(1);
            // after the caller has switched the layout: the next word is typed on the new one
            Dispatcher.UIThread.Post(ReleaseHeldKeys);
        }
    }

    private const int PauseMs = 5;

    private const int SettleMs = 25;

    private const int MaxWaitMs = 100;

    // The space that called for the fix may still be on its way to the editor.
    private static int? SettledCaret(IntPtr editor)
    {
        var caret = CaretOf(editor);
        var start = Environment.TickCount64;
        for (var since = start; caret is not null && Environment.TickCount64 - since < SettleMs && Environment.TickCount64 - start < MaxWaitMs;)
        {
            Thread.Sleep(1);
            if (CaretOf(editor) is var now && now != caret)
                (caret, since) = (now, Environment.TickCount64);
        }

        return caret;
    }

    private static int? MovedCaret(IntPtr editor, int? before)
    {
        var start = Environment.TickCount64;
        var caret = before is null ? null : CaretOf(editor);
        while (caret is not null && caret == before && Environment.TickCount64 - start < MaxWaitMs)
        {
            Thread.Sleep(1);
            caret = CaretOf(editor);
        }

        return caret;
    }

    // Null past 65,535 characters, where the message has no answer: then the pause alone paces the keys.
    private static int? CaretOf(IntPtr editor)
    {
        return editor != IntPtr.Zero &&
               SendMessageTimeout(editor, EM_GETSEL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, MaxWaitMs, out var range) != IntPtr.Zero &&
               unchecked((int)range.ToInt64()) is var both and not -1
            ? both
            : null;
    }

    private static readonly UIntPtr ReleasedMarker = Marker + 1;

    private static readonly Queue<INPUT> Held = [];

    private const int MaxHoldMs = 3000;

    private static long _holdUntil;

    // The user's keys wait out a paced replacement, or they would land in the middle of it.
    public static bool HoldKey(in KBDLLHOOKSTRUCT key, bool isUp)
    {
        lock (Held)
        {
            if (Environment.TickCount64 >= _holdUntil || key.dwExtraInfo == ReleasedMarker)
                return false;

            var input = ScanInput((ushort)key.vkCode, (ushort)key.scanCode, isUp);
            input.u.ki.dwFlags |= key.flags & KEYEVENTF_EXTENDEDKEY;
            input.u.ki.dwExtraInfo = ReleasedMarker;
            Held.Enqueue(input);
            return true;
        }
    }

    private static void ReleaseHeldKeys()
    {
        while (true)
        {
            INPUT key;
            lock (Held)
            {
                if (!Held.TryDequeue(out key))
                {
                    _holdUntil = 0;
                    return;
                }
            }

            SendInput(1, [key], Marshal.SizeOf<INPUT>());
            Thread.Sleep(PauseMs);
        }
    }

    private static bool SendUnicodeAccepted(string text)
    {
        if (string.IsNullOrEmpty(text))
            return true;

        return SendUnicode(text) == (uint)(text.Length * 2);
    }

    public static uint SendUnicode(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        var inputs = new INPUT[text.Length * 2];
        for (var i = 0; i < text.Length; i++)
        {
            inputs[i * 2] = KeyboardInput(0, text[i], false, true);
            inputs[i * 2 + 1] = KeyboardInput(0, text[i], true, true);
        }

        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static bool SendCtrlChord(byte vk)
    {
        // a stray Alt release opens WinUI access keys and eats the chord, so only held modifiers are released
        var inputs = new List<INPUT>();
        var masked = false;
        foreach (var modifier in (byte[])[VK_SHIFT, VK_MENU, VK_LWIN, VK_RWIN])
        {
            if (GetAsyncKeyState(modifier) >= 0)
                continue;
            if (modifier != VK_SHIFT && !masked)
            {
                inputs.Add(KeyboardInput(UnassignedKey, '\0', false));
                inputs.Add(KeyboardInput(UnassignedKey, '\0', true));
                masked = true;
            }
            inputs.Add(KeyboardInput(modifier, '\0', true));
        }
        inputs.Add(KeyboardInput(VK_CONTROL, '\0', false));
        inputs.Add(KeyboardInput(vk, '\0', false));
        inputs.Add(KeyboardInput(vk, '\0', true));
        inputs.Add(KeyboardInput(VK_CONTROL, '\0', true));

        return SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<INPUT>()) == (uint)inputs.Count;
    }

    // vkE8 is unassigned: pressed while Win is down it makes Win's release a chord, not a Start menu tap.
    private const ushort UnassignedKey = 0xE8;

    public static void MaskStartMenu()
    {
        INPUT[] inputs = [KeyboardInput(UnassignedKey, '\0', false), KeyboardInput(UnassignedKey, '\0', true)];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static void SendLanguageHotkey(ushort modifier)
    {
        var modifierScan = modifier == VK_LCONTROL ? (ushort)0x1D : (ushort)0x38;
        INPUT[] inputs =
        [
            ScanInput(modifier, modifierScan, false),
            ScanInput((ushort)VK_LSHIFT, 0x2A, false),
            ScanInput((ushort)VK_LSHIFT, 0x2A, true),
            ScanInput(modifier, modifierScan, true)
        ];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT ScanInput(ushort vk, ushort scan, bool keyUp)
    {
        var input = KeyboardInput(vk, '\0', keyUp);
        input.u.ki.wScan = scan;
        return input;
    }

    private static INPUT KeyboardInput(ushort vk, char scan, bool keyUp, bool unicode = false)
    {
        uint flags = 0;
        if (unicode) flags |= KEYEVENTF_UNICODE;
        if (keyUp) flags |= KEYEVENTF_KEYUP;

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = unicode ? (ushort)0 : vk,
                    wScan = unicode ? scan : (ushort)0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = Marker
                }
            }
        };
    }
}
