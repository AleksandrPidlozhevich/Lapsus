using System;
using System.Runtime.Versioning;

namespace Lapsus.Startup;

internal static class MacSandbox
{
    private const string ContainerVariable = "APP_SANDBOX_CONTAINER_ID";

    [SupportedOSPlatformGuard("macos")]
    public static bool IsSandboxed { get; } =
        Detect(OperatingSystem.IsMacOS(), Environment.GetEnvironmentVariable(ContainerVariable));

    internal static bool Detect(bool isMacOS, string? containerId)
    {
        return isMacOS && !string.IsNullOrEmpty(containerId);
    }
}
