namespace Lapsus;

internal static class AppEdition
{
#if MAS
    public const bool IsAppStore = true;
#else
    public const bool IsAppStore = false;
#endif

    public const bool HasPaidModules = !IsAppStore;
}
