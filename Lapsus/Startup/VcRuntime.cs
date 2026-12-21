using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Lapsus.Startup;

internal static class VcRuntime
{
    // Natives under runtimes\ do not look for their dependencies next to the exe, but use what is already loaded.
    // Dependencies first; the files come from scripts/add-vc-runtime.ps1 and are absent in a dev build.
    public static void Load()
    {
        foreach (var name in (string[])
                 ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_1.dll", "vcomp140.dll"])
            NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, name), out _);
    }
}
