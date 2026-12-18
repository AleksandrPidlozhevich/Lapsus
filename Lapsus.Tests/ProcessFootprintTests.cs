using System.Diagnostics;
using Lapsus.Startup;

namespace Lapsus.Tests;

public sealed class ProcessFootprintTests
{
    [Fact]
    public void Stepping_aside_lowers_the_priority_and_coming_back_restores_it()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            ProcessFootprint.StepAside(true);
            Assert.Equal(ProcessPriorityClass.BelowNormal, Process.GetCurrentProcess().PriorityClass);
        }
        finally
        {
            ProcessFootprint.StepAside(false);
        }

        Assert.Equal(ProcessPriorityClass.Normal, Process.GetCurrentProcess().PriorityClass);
    }

    [Fact]
    public void Releasing_memory_shrinks_the_working_set()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var held = new byte[64 << 20];
        Array.Fill(held, (byte)1);
        var before = Process.GetCurrentProcess().WorkingSet64;

        ProcessFootprint.ReleaseWorkingSet();

        Assert.True(Process.GetCurrentProcess().WorkingSet64 < before - (32 << 20));
        GC.KeepAlive(held);
    }
}
