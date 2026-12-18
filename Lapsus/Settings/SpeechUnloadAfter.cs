using System;

namespace Lapsus.Settings;

public enum SpeechUnloadAfter
{
    Immediately,
    Min2,
    Min5,
    Min15,
    Hour1,
    Never
}

public static class SpeechUnloadAfterExtensions
{
    public static TimeSpan? Delay(this SpeechUnloadAfter value) => value switch
    {
        SpeechUnloadAfter.Immediately => TimeSpan.Zero,
        SpeechUnloadAfter.Min2 => TimeSpan.FromMinutes(2),
        SpeechUnloadAfter.Min5 => TimeSpan.FromMinutes(5),
        SpeechUnloadAfter.Min15 => TimeSpan.FromMinutes(15),
        SpeechUnloadAfter.Hour1 => TimeSpan.FromHours(1),
        _ => null
    };

    private static readonly TimeSpan WhenTight = TimeSpan.FromMinutes(1);

    // "Never" holds even when memory is tight
    public static TimeSpan? Delay(this SpeechUnloadAfter value, bool memoryTight) =>
        value.Delay() is { } delay && memoryTight && delay > WhenTight ? WhenTight : value.Delay();
}
