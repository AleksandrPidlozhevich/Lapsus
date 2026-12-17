using Lapsus.Core.Layout;
using Lapsus.Localization;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using static Lapsus.Input.NativeMethods;

namespace Lapsus.Input;

[SupportedOSPlatform("windows")]
internal static class WindowsLayoutSwitch
{

    public static string? Apply(
        KeyboardLayout? target, string? layoutId, ref List<InstalledLayout>? layouts)
    {
        var active = ForegroundKeyboardLayout();
        if (TryFindTarget(layouts, target, active, layoutId, out var hkl))
        {
            SwitchTo(hkl);
            return null;
        }

        layouts = InstalledLayouts.Enumerate().ToList();
        if (TryFindTarget(layouts, target, active, layoutId, out hkl))
        {
            SwitchTo(hkl);
            return null;
        }

        return Localizer.Instance.Format(
            "Diag_LayoutNotInstalled", target?.ToString() ?? layoutId ?? "?", Describe(layouts));
    }

    private static bool TryFindTarget(
        List<InstalledLayout>? layouts, KeyboardLayout? target, IntPtr active, string? layoutId, out IntPtr hkl)
    {
        if (!string.IsNullOrEmpty(layoutId))
        {
            var exact = layouts?.FirstOrDefault(l => l.LayoutId == layoutId);
            if (exact is not null)
            {
                hkl = exact.Hkl;
                return true;
            }
        }

        if (target is null)
        {
            hkl = IntPtr.Zero;
            return false;
        }

        var wantedCode = LayoutLanguage.FromKeyboardLayout(target.Value);
        bool Matches(InstalledLayout l) =>
            l.Target == target || (wantedCode is not null && l.LanguageCode == wantedCode);

        var match = layouts?.FirstOrDefault(l => l.Hkl != active && Matches(l))
                     ?? layouts?.FirstOrDefault(Matches);
        if (match is null)
        {
            hkl = IntPtr.Zero;
            return false;
        }

        hkl = match.Hkl;
        return true;
    }

    private static void SwitchTo(IntPtr hkl)
    {
        var hwnd = GetForegroundWindow();
        if (HasStalledWgpuGlWindow(hwnd))
        {
            PressLanguageHotkey(hkl);
            return;
        }

        var thread = GetWindowThreadProcessId(hwnd, out _);
        var focus = IntPtr.Zero;
        var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        if (thread != 0 && GetGUIThreadInfo(thread, ref info))
            focus = info.hwndFocus;

        if (focus == IntPtr.Zero)
            focus = hwnd;

        RequestLayoutChange(focus, hkl);
        if (hwnd != IntPtr.Zero && hwnd != focus)
            RequestLayoutChange(hwnd, hkl);
    }

    private static void RequestLayoutChange(IntPtr hwnd, IntPtr hkl)
    {
        if (hwnd != IntPtr.Zero)
            PostMessage(hwnd, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);
    }

    private const string WgpuGlWindowClass = "wgpu Device Class";

    private const uint StalledWindowProbeMs = 50;

    private static (IntPtr Window, bool Stalled) _wgpuGlProbe;

    // wgpu's GL backend before 31 parks a hidden window on a thread that never pumps messages, so a requested
    // input-language change hangs the whole app; the system hotkey does not
    private static bool HasStalledWgpuGlWindow(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
            return false;

        var found = IntPtr.Zero;
        var name = new StringBuilder(64);
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner != pid)
                return true;

            name.Clear();
            if (GetClassName(window, name, name.Capacity) == 0 ||
                !name.ToString().StartsWith(WgpuGlWindowClass, StringComparison.Ordinal))
                return true;

            found = window;
            return false;
        }, IntPtr.Zero);

        if (found == IntPtr.Zero)
            return false;

        if (_wgpuGlProbe.Window != found)
            _wgpuGlProbe = (found, SendMessageTimeout(found, WM_NULL, IntPtr.Zero, IntPtr.Zero,
                SMTO_ABORTIFHUNG, StalledWindowProbeMs, out _) == IntPtr.Zero);

        return _wgpuGlProbe.Stalled;
    }

    private const int LanguageHotkeyGapMs = 50;

    private static void PressLanguageHotkey(IntPtr hkl)
    {
        var steps = LanguageSteps(ForegroundKeyboardLayout(), hkl);
        if (steps == 0 || LanguageHotkeyModifier() is not { } modifier)
            return;

        _ = Task.Run(async () =>
        {
            for (var i = 0; i < steps; i++)
            {
                if (i > 0)
                    await Task.Delay(LanguageHotkeyGapMs).ConfigureAwait(false);
                WindowsTextInjection.SendLanguageHotkey(modifier);
            }
        });
    }

    // shortcut: the hotkey lands on a language's last-used layout, so two layouts of the target language may pick the other one
    private static int LanguageSteps(IntPtr from, IntPtr to)
    {
        var count = (int)GetKeyboardLayoutList(0, null);
        var hkls = new IntPtr[count];
        GetKeyboardLayoutList(count, hkls);
        var languages = hkls.Select(h => (long)h & 0xFFFF).Distinct().ToList();
        var at = languages.IndexOf((long)from & 0xFFFF);
        var target = languages.IndexOf((long)to & 0xFFFF);
        return at < 0 || target < 0 ? 0 : (target - at + languages.Count) % languages.Count;
    }

    private static ushort? LanguageHotkeyModifier()
    {
        using var toggle = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Toggle");
        var value = toggle?.GetValue("Language Hotkey") as string ?? toggle?.GetValue("Hotkey") as string ?? "1";
        return value switch
        {
            "1" => (ushort)VK_LMENU,
            "2" => (ushort)VK_LCONTROL,
            _ => null
        };
    }

    private static string Describe(IReadOnlyList<InstalledLayout>? layouts)
    {
        if (layouts is not { Count: > 0 })
            return "?";

        var sb = new StringBuilder();
        foreach (var layout in layouts)
        {
            if (layout.Target is null && layout.LanguageCode is null)
                continue;

            if (sb.Length > 0)
                sb.Append(", ");
            sb.Append(layout.LanguageCode ?? layout.Target?.ToString() ?? "?");
        }

        return sb.Length == 0 ? "?" : sb.ToString();
    }
}
