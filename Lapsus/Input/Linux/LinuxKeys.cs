namespace Lapsus.Input;

// Kernel key codes. Hotkeys are stored as Windows virtual keys everywhere but on a Mac, so the codes are turned into those.
internal static class LinuxKeys
{
    internal const int Backspace = 14, Tab = 15, Enter = 28, LeftCtrl = 29, LeftShift = 42, C = 46, V = 47;
    internal const int RightShift = 54, LeftAlt = 56, Space = 57, CapsLock = 58, RightCtrl = 97, RightAlt = 100;
    internal const int LeftMeta = 125, RightMeta = 126;

    // no layout gives it a meaning; tapped while Super or Alt is held it keeps their release from opening the overview or a menu
    internal const int Unknown = 240;

    // as meaningless, and on no keyboard; tapped during a layout switch one tells the extension that all the keys before it
    // have arrived, and taking turns keeps a late one from passing for the next
    internal const int MarkerA = 198, MarkerB = 199;

    internal const int Count = 0x300;

    private static readonly int[] Table = Build();

    public static int ToVirtualKey(int code) => code >= 0 && code < Table.Length ? Table[code] : 0;

    public static bool IsModifier(int code) => code is LeftCtrl or RightCtrl or LeftShift or RightShift
        or LeftAlt or RightAlt or LeftMeta or RightMeta;

    // mouse and joystick buttons share the key codes
    public static bool IsButton(int code) => code is >= 0x100 and < 0x160 or >= 0x220 and <= 0x223 or >= 0x2C0;

    // the keys a layout puts characters on
    public static bool IsTyping(int code) => code is >= 2 and <= 13 or >= 16 and <= 27 or >= 30 and <= 41
        or >= 43 and <= 53 or Space or 86;

    private static int[] Build()
    {
        var keys = new int[256];
        void Row(int first, string letters)
        {
            for (var i = 0; i < letters.Length; i++)
                keys[first + i] = letters[i];
        }

        Row(2, "1234567890");
        Row(16, "QWERTYUIOP");
        Row(30, "ASDFGHJKL");
        Row(44, "ZXCVBNM");

        for (var i = 0; i < 10; i++)
            keys[59 + i] = 0x70 + i;
        (keys[87], keys[88]) = (0x7A, 0x7B);
        for (var i = 0; i < 12; i++)
            keys[183 + i] = 0x7C + i;

        foreach (var (code, key) in new[]
                 {
                     (1, 0x1B), (12, 0xBD), (13, 0xBB), (Backspace, 0x08), (Tab, 0x09), (26, 0xDB), (27, 0xDD),
                     (Enter, 0x0D), (96, 0x0D), (39, 0xBA), (40, 0xDE), (41, 0xC0), (43, 0xDC), (51, 0xBC), (52, 0xBE),
                     (53, 0xBF), (86, 0xE2), (Space, 0x20), (CapsLock, 0x14), (69, 0x90), (70, 0x91), (119, 0x13),
                     (LeftCtrl, 0xA2), (RightCtrl, 0xA3), (LeftShift, 0xA0), (RightShift, 0xA1), (LeftAlt, 0xA4),
                     (RightAlt, 0xA5), (LeftMeta, 0x5B), (RightMeta, 0x5C),
                     (102, 0x24), (103, 0x26), (104, 0x21), (105, 0x25), (106, 0x27), (107, 0x23), (108, 0x28),
                     (109, 0x22), (110, 0x2D), (111, 0x2E),
                     (55, 0x6A), (74, 0x6D), (78, 0x6B), (83, 0x6E), (98, 0x6F),
                     (71, 0x67), (72, 0x68), (73, 0x69), (75, 0x64), (76, 0x65), (77, 0x66), (79, 0x61), (80, 0x62),
                     (81, 0x63), (82, 0x60)
                 })
            keys[code] = key;

        return keys;
    }
}
