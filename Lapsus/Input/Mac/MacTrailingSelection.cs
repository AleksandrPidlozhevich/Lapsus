namespace Lapsus.Input;

internal static class MacTrailingSelection
{
    public static bool Confirmed(
        nint location, nint length, nint expectedLocation, nint expectedLength, int? selectedTextLength)
    {
        if (expectedLength <= 0)
            return false;

        if (location != expectedLocation || length != expectedLength)
            return false;

        return selectedTextLength is null || selectedTextLength.Value == expectedLength;
    }
}
