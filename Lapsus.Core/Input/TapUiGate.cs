namespace Lapsus.Core.Input;

public static class TapUiGate
{
    public static bool Accept(int postedEpoch, int currentEpoch, bool capturing)
        => capturing && postedEpoch == currentEpoch;

    // Fail open: an unknown pid goes to the app so the tap never blocks on Accessibility.
    public static bool SwallowHotkey(int eventPid, int snapshotPid, bool snapshotExcluded)
        => eventPid > 0 && eventPid == snapshotPid && !snapshotExcluded;

    // A fresh press of a swallowed key means its key-up never reached the tap.
    public static HeldKeyDown ClassifyKeyDown(int? swallowedKey, int key, bool autoRepeat)
    {
        if (swallowedKey != key)
            return HeldKeyDown.Unrelated;

        return autoRepeat ? HeldKeyDown.Repeat : HeldKeyDown.LostKeyUp;
    }
}

public enum HeldKeyDown
{
    Unrelated,
    Repeat,
    LostKeyUp
}
