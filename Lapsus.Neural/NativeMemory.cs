using System.Runtime.InteropServices;

namespace Lapsus.Neural;

public static class NativeMemory
{
    // whisper.cpp and llama.cpp end the whole process when an allocation fails; asking for the memory first throws instead.
    public static void Require(long bytes) => Marshal.FreeHGlobal(Marshal.AllocHGlobal((nint)bytes));
}
