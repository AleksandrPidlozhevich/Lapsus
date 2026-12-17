namespace Lapsus.Input;

internal static class MacFocusFallback
{
    public static (int Pid, nint ElementHash) Resolve(int focusedPid, nint focusedHash, int frontmostPid)
    {
        if (focusedPid > 0)
            return (focusedPid, focusedHash);

        return frontmostPid > 0 ? (frontmostPid, 0) : (0, 0);
    }
}
