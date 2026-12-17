using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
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
    public static bool SendBackspacesPaced(int count, int pauseMs)
    {
        INPUT[] press = [KeyboardInput((ushort)VK_BACK, '\0', false), KeyboardInput((ushort)VK_BACK, '\0', true)];
        for (var i = 0; i < count; i++)
        {
            if (SendInput(2, press, Marshal.SizeOf<INPUT>()) != 2)
                return false;
            System.Threading.Thread.Sleep(pauseMs);
        }

        return true;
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
        var inputs = new System.Collections.Generic.List<INPUT>();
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
