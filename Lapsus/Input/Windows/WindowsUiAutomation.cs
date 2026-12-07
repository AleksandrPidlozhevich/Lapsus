using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Input;

// The focused field and its caret as UI Automation sees them. GetGUIThreadInfo only knows windows and the system
// caret: a browser's text box is no window of its own, Chrome keeps no system caret, and Qt (Telegram) puts its
// caret off the drawn text. UIA knows the box and the caret in Chrome, Edge, Electron, Qt, Office and WPF.
[SupportedOSPlatform("windows")]
internal static class WindowsUiAutomation
{
    private static readonly Guid CuiAutomation = new("ff48dba4-60ef-4201-aa87-54103eef594e");

    private const int BoundingRectanglePropertyId = 30001;
    private const int ControlTypePropertyId = 30003;
    private const int DocumentControlType = 50030;
    private const int IsReadOnlyAttributeId = 40015;
    private const int TextPatternId = 10014;
    private const int TextUnitCharacter = 0;
    private const int TextUnitLine = 3;
    private const int EndpointStart = 0;
    private const int EndpointEnd = 1;

    private static IUIAutomation? _automation;
    private static bool _unavailable;

    internal readonly record struct Focused(CaretBounds Field, CaretBounds Caret, bool TextBelow, bool ReadOnly = false);

    public static Focused? Read()
    {
        if (_unavailable)
            return null;

        var previousDpi = SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            var automation = _automation ??= Create();
            if (automation is null)
                return null;

            var element = automation.GetFocusedElement();
            if (element.GetCurrentPropertyValue(BoundingRectanglePropertyId) is not double[] { Length: 4 } r
                || r[2] <= 0 || r[3] <= 0)
                return null;

            var field = Bounds(r, 0);
            if (element.GetCurrentPattern(TextPatternId) is not IUIAutomationTextPattern text)
                return new Focused(field, default, false);

            var selection = text.GetSelection();
            if (selection.Length == 0)
                return new Focused(field, default, false);

            var range = selection.GetElement(0);
            if (element.GetCurrentPropertyValue(ControlTypePropertyId) is DocumentControlType
                && range.GetAttributeValue(IsReadOnlyAttributeId) is true)
                return new Focused(field, default, false, ReadOnly: true);
            return new Focused(field, CaretOf(range), HasTextBelow(range));
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private static IUIAutomation? Create()
    {
        try
        {
            return Type.GetTypeFromCLSID(CuiAutomation) is { } type
                ? Activator.CreateInstance(type) as IUIAutomation
                : null;
        }
        catch (Exception)
        {
            _unavailable = true;
            return null;
        }
    }

    private static CaretBounds Bounds(double[] rects, int at) => new(
        (int)Math.Round(rects[at]), (int)Math.Round(rects[at + 1]),
        (int)Math.Round(rects[at] + rects[at + 2]), (int)Math.Round(rects[at + 1] + rects[at + 3]));

    private static CaretBounds CaretOf(IUIAutomationTextRange range)
    {
        var empty = range.CompareEndpoints(EndpointStart, range, EndpointEnd) == 0;
        var caret = Sliver(range.GetBoundingRectangles(), atRight: !empty);
        if (!caret.IsEmpty || !empty)
            return caret;

        var after = range.Clone();
        if (after.MoveEndpointByUnit(EndpointEnd, TextUnitCharacter, 1) != 0)
        {
            caret = Sliver(after.GetBoundingRectangles(), atRight: false);
            if (!caret.IsEmpty)
                return caret;
        }

        var before = range.Clone();
        return before.MoveEndpointByUnit(EndpointStart, TextUnitCharacter, -1) != 0
            ? Sliver(before.GetBoundingRectangles(), atRight: true)
            : default;
    }

    private static CaretBounds Sliver(double[]? rects, bool atRight)
    {
        if (rects is not { Length: >= 4 })
            return default;
        var line = Bounds(rects, atRight ? rects.Length - 4 : 0);
        var x = atRight ? line.Right : line.Left;
        var caret = new CaretBounds(x, line.Top, x + 1, line.Bottom);
        return CaretScreenMapping.IsPlausibleSliver(caret) ? caret : default;
    }

    private static bool HasTextBelow(IUIAutomationTextRange caret)
    {
        var line = caret.Clone();
        line.ExpandToEnclosingUnit(TextUnitLine);

        var next = caret.Clone();
        if (next.Move(TextUnitLine, 1) == 0)
            return false;
        next.ExpandToEnclosingUnit(TextUnitLine);
        if (next.Compare(line))
            return false;

        return next.GetText(256).Trim().Length > 0;
    }

    private static Focused? ReadSystemCaretObject()
    {
        var previousDpi = SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
            if (!GetGUIThreadInfo(0, ref info) || info.hwndFocus == IntPtr.Zero)
                return null;

            var iid = IidAccessible;
            if (AccessibleObjectFromWindow(info.hwndFocus, ObjidCaret, ref iid, out var caretObject) != 0
                || caretObject is null
                || caretObject.accLocation(out var x, out var y, out var w, out var h, 0) != 0)
                return null;

            var field = GetWindowRect(info.hwndFocus, out var rect)
                ? new CaretBounds(rect.left, rect.top, rect.right, rect.bottom)
                : default;
            var caret = new CaretBounds(x, y, x + Math.Max(w, 1), y + h);
            return new Focused(field, CaretScreenMapping.IsPlausibleSliver(caret) ? caret : default, false);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private const uint ObjidCaret = 0xFFFFFFF8;
    private static readonly Guid IidAccessible = new("618736e0-3c3d-11cf-810c-00aa00389b71");

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(
        IntPtr hwnd, uint dwId, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IAccessible? ppvObject);

    [ComImport]
    [Guid("618736e0-3c3d-11cf-810c-00aa00389b71")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IAccessible
    {
        void get_accParent();
        void get_accChildCount();
        void get_accChild();
        void get_accName();
        void get_accValue();
        void get_accDescription();
        void get_accRole();
        void get_accState();
        void get_accHelp();
        void get_accHelpTopic();
        void get_accKeyboardShortcut();
        void get_accFocus();
        void get_accSelection();
        void get_accDefaultAction();
        void accSelect();

        [PreserveSig]
        int accLocation(out int left, out int top, out int width, out int height,
            [MarshalAs(UnmanagedType.Struct)] object child);
    }

    internal sealed class Sampler
    {
        private readonly Lock _gate = new();
        private nint _owner;
        private Focused? _focused;
        private long _inFlightSince;
        private nint _inFlightOwner;

        // A query into a hung app may never return. Once the user is in another window, a new one is allowed so
        // the badge recovers; the same hung window is not asked again, so blocked pool threads cannot pile up.
        private const long AbandonAfterMs = 3000;

        public Focused? For(nint owner)
        {
            lock (_gate)
                return owner == _owner ? _focused : null;
        }

        public void Request(nint owner)
        {
            var now = Environment.TickCount64;
            var since = Interlocked.Read(ref _inFlightSince);
            if (since != 0 && (owner == _inFlightOwner || now - since < AbandonAfterMs))
                return;
            if (Interlocked.CompareExchange(ref _inFlightSince, now, since) != since)
                return;
            _inFlightOwner = owner;

            _ = Task.Run(() =>
            {
                try
                {
                    var focused = BuildsTreeForUia(owner) ? ReadSystemCaretObject() : Read();
                    lock (_gate)
                        (_owner, _focused) = (owner, focused);
                }
                finally
                {
                    Interlocked.CompareExchange(ref _inFlightSince, 0, now);
                }
            });
        }

        public void Clear()
        {
            lock (_gate)
                _focused = null;
        }


        private static bool BuildsTreeForUia(nint owner)
        {
            if (IsBrowserEngineWindow(owner))
                return true;
            var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
            var thread = GetWindowThreadProcessId(owner, out _);
            return thread != 0 && GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero
                   && IsBrowserEngineWindow(info.hwndFocus);
        }
    }

    // An MSAA or UIA client query makes Chromium and Firefox switch their accessibility engine on for the session.
    internal static bool IsBrowserEngineWindow(nint hwnd) => IsBrowserEngine(ClassOf(hwnd));

    private static bool IsBrowserEngine(string className) =>
        className.StartsWith("Chrome_", StringComparison.Ordinal) || className.StartsWith("Mozilla", StringComparison.Ordinal);

    private static string ClassOf(nint hwnd)
    {
        var name = new System.Text.StringBuilder(64);
        return GetClassName(hwnd, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    [ComImport]
    [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void CompareElements();
        void CompareRuntimeIds();
        void GetRootElement();
        void ElementFromHandle();
        void ElementFromPoint();
        IUIAutomationElement GetFocusedElement();
    }

    [ComImport]
    [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus();
        void GetRuntimeId();
        void FindFirst();
        void FindAll();
        void FindFirstBuildCache();
        void FindAllBuildCache();
        void BuildUpdatedCache();

        [return: MarshalAs(UnmanagedType.Struct)]
        object? GetCurrentPropertyValue(int propertyId);

        void GetCurrentPropertyValueEx();
        void GetCachedPropertyValue();
        void GetCachedPropertyValueEx();
        void GetCurrentPatternAs();
        void GetCachedPatternAs();

        [return: MarshalAs(UnmanagedType.IUnknown)]
        object? GetCurrentPattern(int patternId);
    }

    [ComImport]
    [Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextPattern
    {
        void RangeFromPoint();
        void RangeFromChild();
        IUIAutomationTextRangeArray GetSelection();
    }

    [ComImport]
    [Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextRangeArray
    {
        int Length { get; }
        IUIAutomationTextRange GetElement(int index);
    }

    [ComImport]
    [Guid("a543cc6a-f4ae-494b-8239-c814481187a8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTextRange
    {
        IUIAutomationTextRange Clone();

        [return: MarshalAs(UnmanagedType.Bool)]
        bool Compare(IUIAutomationTextRange range);

        int CompareEndpoints(int srcEndPoint, IUIAutomationTextRange range, int targetEndPoint);
        void ExpandToEnclosingUnit(int textUnit);
        void FindAttribute();
        void FindText();

        [return: MarshalAs(UnmanagedType.Struct)]
        object? GetAttributeValue(int attributeId);

        [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)]
        double[]? GetBoundingRectangles();

        void GetEnclosingElement();

        [return: MarshalAs(UnmanagedType.BStr)]
        string GetText(int maxLength);

        int Move(int unit, int count);
        int MoveEndpointByUnit(int endpoint, int unit, int count);
    }
}
