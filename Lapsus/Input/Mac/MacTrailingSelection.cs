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

internal static class MacReadOnlyFocus
{
    // unknown answers count as editable, so the paste is still tried
    public static bool Decide(string? role, bool? valueSettable) => role switch
    {
        "AXWebArea" or "AXStaticText" or "AXHeading" or "AXLink" => true,
        "AXTextArea" or "AXTextField" => valueSettable == false,
        _ => false,
    };
}
