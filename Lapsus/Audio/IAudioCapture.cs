using System;

namespace Lapsus.Audio;

// 16 kHz mono samples in [-1, 1]
internal interface IAudioCapture : IDisposable
{
    void Start();

    float[] Stop();

    float[] TakeRecorded();

    bool IsRecording { get; }

    event Action<float>? Level;

    MicrophoneAccess Access => MicrophoneAccess.Granted;

    void RequestAccess()
    {
    }

    void OpenAccessSettings()
    {
    }
}

internal enum MicrophoneAccess
{
    Granted,
    NotAsked,
    Denied
}

internal sealed class AudioCaptureException(string message, Exception? inner = null) : Exception(message, inner);

internal static class AudioCaptureFactory
{
    public static IAudioCapture CreateForCurrentPlatform(Func<string?>? device = null)
    {
#if WINDOWS_AUDIO
        if (OperatingSystem.IsWindows())
            return new WindowsAudioCapture(device ?? (() => null));
#endif
        if (OperatingSystem.IsMacOS())
            return new MacAudioCapture();
        if (OperatingSystem.IsLinux())
            return new LinuxAudioCapture();
        return new NullAudioCapture();
    }

    public static System.Collections.Generic.IReadOnlyList<string> Microphones()
    {
#if WINDOWS_AUDIO
        if (OperatingSystem.IsWindows())
            return WindowsAudioCapture.Microphones();
#endif
        return [];
    }
}

internal sealed class NullAudioCapture : IAudioCapture
{
    public bool IsRecording => false;

#pragma warning disable CS0067
    public event Action<float>? Level;
#pragma warning restore CS0067

    public void Start() => throw new AudioCaptureException("No microphone support on this platform.");

    public float[] Stop() => [];

    public float[] TakeRecorded() => [];

    public void Dispose()
    {
    }
}
