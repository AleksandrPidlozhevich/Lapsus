using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Input;

[SupportedOSPlatform("windows")]
internal static class WindowsClipboard
{

    private const int OpenAttempts = 8;

    private const int OpenRetryDelayMs = 15;

    private const int MaxSnapshotBytes = 256 * 1024 * 1024;

    private const uint CfBitmap = 2;
    private const uint CfMetafilePict = 3;
    private const uint CfPalette = 9;
    private const uint CfEnhMetafile = 14;
    private const uint CfPrivateFirst = 0x0200;
    private const uint CfGdiObjLast = 0x03FF;

    private const uint CfOwnerDisplay = 0x0080;

    private const uint CfDspText = 0x0081;
    private const uint CfDspBitmap = 0x0082;
    private const uint CfDspMetafilePict = 0x0083;
    private const uint CfDspEnhMetafile = 0x008E;

    internal sealed class Snapshot
    {
        // restoring must leave the clipboard alone, not clear it
        public static Snapshot Unreadable { get; } = new() { Complete = false };

        public bool Complete { get; private init; } = true;

        public List<(uint Format, byte[] Data)> Formats { get; } = [];
    }

    public static uint SequenceNumber()
    {
        return GetClipboardSequenceNumber();
    }

    public static Snapshot? CaptureSnapshot()
    {
        if (!TryOpen())
            return Snapshot.Unreadable;

        try
        {
            var snapshot = new Snapshot();
            var total = 0L;
            for (var format = EnumClipboardFormats(0); format != 0; format = EnumClipboardFormats(format))
            {
                if (IsSyntheticFormat(format) || !IsMemoryFormat(format))
                    continue;

                var handle = GetClipboardData(format);
                if (handle == IntPtr.Zero)
                    continue;

                var size = (int)GlobalSize(handle);
                if (size <= 0)
                    continue;

                total += size;
                if (total > MaxSnapshotBytes)
                    return Snapshot.Unreadable;

                var pointer = GlobalLock(handle);
                if (pointer == IntPtr.Zero)
                    continue;

                try
                {
                    var bytes = new byte[size];
                    Marshal.Copy(pointer, bytes, 0, size);
                    snapshot.Formats.Add((format, bytes));
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }

            return snapshot.Formats.Count > 0 ? snapshot : null;
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static bool RestoreSnapshot(Snapshot? snapshot)
    {
        if (snapshot is null)
        {
            Clear();
            return true;
        }

        if (!snapshot.Complete)
            return false;

        if (!TryOpen())
            return false;

        try
        {
            EmptyClipboard();
            foreach (var (format, data) in snapshot.Formats)
            {
                var block = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)data.Length);
                if (block == IntPtr.Zero)
                    return false;

                var pointer = GlobalLock(block);
                if (pointer == IntPtr.Zero)
                {
                    GlobalFree(block);
                    return false;
                }

                try
                {
                    Marshal.Copy(data, 0, pointer, data.Length);
                }
                finally
                {
                    GlobalUnlock(block);
                }

                if (SetClipboardData(format, block) == IntPtr.Zero)
                {
                    GlobalFree(block);
                    return false;
                }
            }

            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static string? GetText()
    {
        if (!TryOpen())
            return null;

        try
        {
            var handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == IntPtr.Zero)
                return null;

            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero)
                return null;

            try
            {

                return Marshal.PtrToStringUni(pointer);
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static IntPtr AllocText(string text)
    {
        var block = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)((text.Length + 1) * sizeof(char)));
        if (block == IntPtr.Zero)
            return IntPtr.Zero;

        var pointer = GlobalLock(block);
        if (pointer == IntPtr.Zero)
        {
            GlobalFree(block);
            return IntPtr.Zero;
        }

        try
        {
            Marshal.Copy(text.ToCharArray(), 0, pointer, text.Length);
            Marshal.WriteInt16(pointer, text.Length * sizeof(char), 0);
        }
        finally
        {
            GlobalUnlock(block);
        }

        return block;
    }

    public static bool SetText(string text)
    {
        var block = AllocText(text);
        if (block == IntPtr.Zero)
            return false;

        var owned = false;
        try
        {
            if (!TryOpen())
                return false;

            try
            {
                EmptyClipboard();
                if (SetClipboardData(CF_UNICODETEXT, block) == IntPtr.Zero)
                    return false;

                owned = true;
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }
        finally
        {
            if (!owned)
                GlobalFree(block);
        }
    }

    public static void Clear()
    {
        if (!TryOpen())
            return;

        try
        {
            EmptyClipboard();
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static bool IsSyntheticFormat(uint format)
    {
        return format is CfOwnerDisplay or CfDspText or CfDspBitmap or CfDspMetafilePict or CfDspEnhMetafile;
    }

    // GDI handles and private formats aren't HGLOBALs: GlobalSize on them kills the process with heap corruption
    internal static bool IsMemoryFormat(uint format) =>
        format is not (CfBitmap or CfMetafilePict or CfPalette or CfEnhMetafile)
            and not (>= CfPrivateFirst and <= CfGdiObjLast);

    private static bool TryOpen(IntPtr owner = default)
    {
        for (var attempt = 0; attempt < OpenAttempts; attempt++)
        {
            if (OpenClipboard(owner))
                return true;

            Thread.Sleep(OpenRetryDelayMs);
        }

        return false;
    }

    [DllImport("user32.dll")]
    private static extern uint EnumClipboardFormats(uint format);

    internal enum PasteOutcome { Read, Replaced }

    internal enum RenderFor { Nobody, Ourselves, Target }

    // an unknown reader (opened with no window) counts as the target; a clipboard manager gets nothing
    internal static RenderFor Decide(uint reader, uint ourselves, uint target) =>
        reader == ourselves && reader != 0 ? RenderFor.Ourselves
        : reader == 0 || reader == target ? RenderFor.Target
        : RenderFor.Nobody;

    // delayed rendering; UI thread only, the window's messages arrive on the thread that made it
    internal static class Promise
    {
        private const uint WmRenderFormat = 0x0305;
        private const uint WmRenderAllFormats = 0x0306;
        private const uint WmDestroyClipboard = 0x0307;
        private static readonly IntPtr HwndMessage = new(-3);

        private static readonly string[] HistoryOptOuts =
            ["ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard"];

        private static WndProc? _proc;
        private static IntPtr _window;
        private static string? _text;
        private static uint _target;
        private static TaskCompletionSource<PasteOutcome>? _outcome;

        public static bool IsOwner => _window != IntPtr.Zero && GetClipboardOwner() == _window;

        public static long LastRequestAt { get; private set; }

        public static Task<PasteOutcome>? Offer(string text, uint targetPid)
        {
            if (!EnsureWindow() || !TryOpen(_window))
                return null;

            try
            {
                // sends us WM_DESTROYCLIPBOARD if an earlier promise is still up
                if (!EmptyClipboard())
                    return null;

                SetClipboardData(CF_UNICODETEXT, IntPtr.Zero);
                foreach (var name in HistoryOptOuts)
                    PlaceZeroDword(RegisterClipboardFormat(name));

                _text = text;
                _target = targetPid;
                _outcome = new TaskCompletionSource<PasteOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                return _outcome.Task;
            }
            finally
            {
                CloseClipboard();
            }
        }

        private static bool EnsureWindow()
        {
            if (_window != IntPtr.Zero)
                return true;

            _proc ??= WindowProc;
            var module = GetModuleHandle(null);
            var windowClass = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = module,
                lpszClassName = "LapsusClipboardPromise"
            };
            RegisterClassEx(ref windowClass);
            _window = CreateWindowEx(0, windowClass.lpszClassName, "", 0, 0, 0, 0, 0,
                HwndMessage, IntPtr.Zero, module, IntPtr.Zero);
            return _window != IntPtr.Zero;
        }

        private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                switch (msg)
                {
                    case WmRenderFormat when (uint)wParam == CF_UNICODETEXT && _text is { } text:
                        LastRequestAt = Environment.TickCount64;
                        var self = (uint)Environment.ProcessId;
                        var decision = Decide(ReaderProcess(), self, _target);
                        if (decision != RenderFor.Nobody && Place(text)
                            && (decision == RenderFor.Target || _target == self))
                            _outcome?.TrySetResult(PasteOutcome.Read);
                        return IntPtr.Zero;

                    case WmRenderAllFormats when _text is { } all:
                        if (OpenClipboard(hwnd))
                        {
                            try
                            {
                                if (GetClipboardOwner() == hwnd)
                                    Place(all);
                            }
                            finally
                            {
                                CloseClipboard();
                            }
                        }

                        return IntPtr.Zero;

                    case WmDestroyClipboard:
                        _text = null;
                        _outcome?.TrySetResult(PasteOutcome.Replaced);
                        return IntPtr.Zero;
                }
            }
            catch (Exception ex)
            {
                CrashLog.Log(ex, "Clipboard promise");
            }

            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static uint ReaderProcess()
        {
            var window = GetOpenClipboardWindow();
            if (window == IntPtr.Zero)
                return 0;

            GetWindowThreadProcessId(window, out var pid);
            return pid;
        }

        private static bool Place(string text)
        {
            var block = AllocText(text);
            if (block == IntPtr.Zero)
                return false;

            if (SetClipboardData(CF_UNICODETEXT, block) != IntPtr.Zero)
                return true;

            GlobalFree(block);
            return false;
        }

        private static void PlaceZeroDword(uint format)
        {
            if (format == 0)
                return;

            var block = GlobalAlloc(GMEM_MOVEABLE | GMEM_ZEROINIT, (UIntPtr)sizeof(uint));
            if (block != IntPtr.Zero && SetClipboardData(format, block) == IntPtr.Zero)
                GlobalFree(block);
        }

        private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const uint GMEM_ZEROINIT = 0x0040;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterClipboardFormat(string format);

        [DllImport("user32.dll")]
        private static extern IntPtr GetOpenClipboardWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetClipboardOwner();
    }
}
