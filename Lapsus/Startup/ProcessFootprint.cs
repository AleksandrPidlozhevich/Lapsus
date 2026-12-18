using Lapsus.Input;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Lapsus.Startup;

internal static class ProcessFootprint
{
    // stops every thread for ~0.1 s, the key hook's too
    public static void Compact() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);

    // Windows only: macOS needs root to raise the priority back
    public static void StepAside(bool aside)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            using var process = Process.GetCurrentProcess();
            process.PriorityClass = aside ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;

            var mask = aside ? NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0;
            var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = mask, StateMask = mask };
            NativeMethods.SetProcessInformation(process.Handle, NativeMethods.ProcessPowerThrottling,
                ref state, (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>());
        }
        catch (Exception ex)
        {
            CrashLog.Log(ex, "changing the process priority");
        }
    }

    private const uint TightLoadPercent = 90;

    public static bool MemoryIsTight()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new NativeMethods.MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
            return NativeMethods.GlobalMemoryStatusEx(ref status) && status.MemoryLoad >= TightLoadPercent;
        }

        // 1 normal, 2 warning, 4 critical
        nint size = sizeof(int);
        return OperatingSystem.IsMacOS()
               && MacOSNativeMethods.sysctlbyname("kern.memorystatus_vm_pressure_level", out var level, ref size, 0, 0) == 0
               && level >= 2;
    }

    public static void ReleaseWorkingSet()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var process = Process.GetCurrentProcess();
        NativeMethods.K32EmptyWorkingSet(process.Handle);
    }
}
