using Lapsus.Core.Correction;
using Lapsus.Core.Input;
using System;

namespace Lapsus.Input;

internal static class InputBackendFactory
{
    public static IInputBackend CreateForCurrentPlatform(
        IPhraseCorrector corrector, AppExclusions? excludedApps = null)
    {
        if (OperatingSystem.IsWindows())
            return new WindowsInputBackend(corrector, excludedApps);
        if (OperatingSystem.IsMacOS())
            return new MacOSInputBackend(corrector, excludedApps);
        if (OperatingSystem.IsLinux())
            return new LinuxInputBackend(corrector, excludedApps);
        return new NullInputBackend();
    }

    public static bool IsSupported(IInputBackend backend)
    {
        return backend is not NullInputBackend;
    }
}
