using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Lapsus.Input;

// The kernel's input devices (evdev, uinput) and libxkbcommon. The ioctl numbers are those of x86-64 and arm64.
[SupportedOSPlatform("linux")]
internal static class LinuxNative
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct InputEvent
    {
        public long Seconds;
        public long Microseconds;
        public ushort Type;
        public ushort Code;
        public int Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    internal const short PollIn = 0x1, PollPri = 0x2, PollErr = 0x8;

    internal const ushort EvSyn = 0, EvKey = 1, EvRel = 2, EvLed = 0x11;

    internal const int ReadWrite = 2, NonBlock = 0x800, CloseOnExec = 0x80000;

    internal const int ErrorAgain = 11, ErrorInterrupted = 4;

    internal const uint GrabDevice = 0x40044590;
    internal const uint SetEventBit = 0x40045564, SetKeyBit = 0x40045565, SetLedBit = 0x40045569;
    internal const uint SetupDevice = 0x405C5503, CreateDevice = 0x5501, DestroyDevice = 0x5502;

    internal static uint NameOf(int length) => ReadRequest(0x06, length);

    internal static uint KeysDown(int length) => ReadRequest(0x18, length);

    internal static uint LedsOn(int length) => ReadRequest(0x19, length);

    internal static uint Capabilities(int eventType, int length) => ReadRequest(0x20 + eventType, length);

    private static uint ReadRequest(int number, int length) =>
        0x80000000u | (uint)length << 16 | (uint)'E' << 8 | (uint)number;

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "close")]
    internal static extern int Close(int fd);

    [DllImport("libc", EntryPoint = "access")]
    internal static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
    internal static extern int Poll([In, Out] PollFd[] fds, nuint count, int timeoutMs);

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    internal static extern nint Read(int fd, [Out] InputEvent[] events, nuint bytes);

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    internal static extern nint Read(int fd, [Out] byte[] buffer, nuint bytes);

    [DllImport("libc", EntryPoint = "lseek")]
    internal static extern long Seek(int fd, long offset, int whence);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    internal static extern nint Write(int fd, [In] InputEvent[] events, nuint bytes);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    internal static extern int Control(int fd, nuint request, nint value);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    internal static extern int Control(int fd, nuint request, [In, Out] byte[] buffer);

    [DllImport("libc", EntryPoint = "eventfd", SetLastError = true)]
    internal static extern int EventFd(uint initial, int flags);

    [DllImport("libc", EntryPoint = "eventfd_write")]
    internal static extern int EventWrite(int fd, ulong value);

    [DllImport("libc", EntryPoint = "eventfd_read")]
    internal static extern int EventRead(int fd, out ulong value);

    private const string Xkb = "libxkbcommon.so.0";

    [StructLayout(LayoutKind.Sequential)]
    internal struct RuleNames
    {
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string? Rules;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string? Model;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string? Layout;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string? Variant;
        [MarshalAs(UnmanagedType.LPUTF8Str)] public string? Options;
    }

    [DllImport(Xkb)]
    internal static extern nint xkb_context_new(int flags);

    [DllImport(Xkb)]
    internal static extern nint xkb_keymap_new_from_names(nint context, in RuleNames names, int flags);

    [DllImport(Xkb)]
    internal static extern void xkb_keymap_unref(nint keymap);

    [DllImport(Xkb)]
    internal static extern nint xkb_state_new(nint keymap);

    [DllImport(Xkb)]
    internal static extern void xkb_state_unref(nint state);

    [DllImport(Xkb)]
    internal static extern int xkb_state_update_key(nint state, uint key, int direction);

    [DllImport(Xkb)]
    internal static extern uint xkb_state_key_get_one_sym(nint state, uint key);

    [DllImport(Xkb)]
    internal static extern int xkb_state_mod_name_is_active(
        nint state, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int type);

    [DllImport(Xkb)]
    internal static extern uint xkb_keysym_to_utf32(uint symbol);

    [DllImport(Xkb)]
    internal static extern nint xkb_compose_table_new_from_locale(
        nint context, [MarshalAs(UnmanagedType.LPUTF8Str)] string locale, int flags);

    [DllImport(Xkb)]
    internal static extern nint xkb_compose_state_new(nint table, int flags);

    [DllImport(Xkb)]
    internal static extern int xkb_compose_state_feed(nint state, uint symbol);

    [DllImport(Xkb)]
    internal static extern int xkb_compose_state_get_status(nint state);

    [DllImport(Xkb)]
    internal static extern void xkb_compose_state_reset(nint state);

    [DllImport(Xkb)]
    internal static extern int xkb_compose_state_get_utf8(nint state, [Out] byte[] buffer, nuint size);
}
