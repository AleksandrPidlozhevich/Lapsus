using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Audio;

// libpulse's blocking API; on Ubuntu PipeWire answers it.
[SupportedOSPlatform("linux")]
internal static class LinuxPulse
{
    private const string Library = "libpulse-simple.so.0";

    private const int Playback = 1, Record = 2;
    private const uint ServerDefault = uint.MaxValue;

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttributes
    {
        public uint MaxLength, TargetLength, Prebuffer, MinRequest, FragmentSize;
    }

    public static nint OpenMicrophone(int rate, int blockBytes) => Open(Record, rate, (uint)blockBytes);

    public static void PlayInBackground(byte[] wav, int rate) => _ = Task.Run(() => Play(wav, rate));

    private static void Play(byte[] wav, int rate)
    {
        const int wavHeader = 44;
        var samples = wav[wavHeader..];
        var stream = Open(Playback, rate, ServerDefault);
        pa_simple_write(stream, samples, (nuint)samples.Length, out _);
        pa_simple_drain(stream, out _);
        pa_simple_free(stream);
    }

    private static nint Open(int direction, int rate, uint fragmentBytes)
    {
        const int signed16LittleEndian = 3;
        var spec = new SampleSpec { Format = signed16LittleEndian, Rate = (uint)rate, Channels = 1 };
        var buffer = new BufferAttributes
        {
            MaxLength = ServerDefault, TargetLength = ServerDefault, Prebuffer = ServerDefault,
            MinRequest = ServerDefault, FragmentSize = fragmentBytes
        };
        var stream = pa_simple_new(null, "Lapsus", direction, null, "Voice typing", spec, 0, buffer, out var error);
        return stream != 0
            ? stream
            : throw new AudioCaptureException(Marshal.PtrToStringUTF8(pa_strerror(error)) ?? $"PulseAudio error {error}");
    }

    [DllImport(Library)]
    private static extern nint pa_simple_new(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? server, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int direction, [MarshalAs(UnmanagedType.LPUTF8Str)] string? device,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string stream, in SampleSpec spec, nint channels,
        in BufferAttributes buffer, out int error);

    [DllImport(Library)]
    internal static extern int pa_simple_read(nint stream, [Out] byte[] data, nuint bytes, out int error);

    [DllImport(Library)]
    private static extern int pa_simple_write(nint stream, byte[] data, nuint bytes, out int error);

    [DllImport(Library)]
    private static extern int pa_simple_drain(nint stream, out int error);

    [DllImport(Library)]
    internal static extern void pa_simple_free(nint stream);

    [DllImport("libpulse.so.0")]
    private static extern nint pa_strerror(int error);
}

// Records from the microphone chosen in GNOME's sound settings.
[SupportedOSPlatform("linux")]
internal sealed class LinuxAudioCapture : IAudioCapture
{
    private const int SampleRate = 16000;
    private const int MaxSamples = SampleRate * 60 * 6;
    private const int BlockBytes = SampleRate / 20 * 2;

    private sealed class Recording
    {
        public volatile bool Stopped;
        public required Thread Thread { get; init; }
    }

    private readonly object _gate = new();
    private readonly List<float> _samples = new(SampleRate * 30);
    private Recording? _recording;

    public bool IsRecording => _recording is { Stopped: false };

    public event Action<float>? Level;

    public void Start()
    {
        if (IsRecording)
            return;

        nint stream;
        try
        {
            stream = LinuxPulse.OpenMicrophone(SampleRate, BlockBytes);
        }
        catch (DllNotFoundException ex)
        {
            throw new AudioCaptureException(ex.Message, ex);
        }

        lock (_gate)
            _samples.Clear();
        Recording? recording = null;
        recording = new Recording
        {
            Thread = new Thread(() => Read(stream, recording!)) { IsBackground = true, Name = "Lapsus microphone" }
        };
        _recording = recording;
        recording.Thread.Start();
    }

    private void Read(nint stream, Recording recording)
    {
        var block = new byte[BlockBytes];
        while (!recording.Stopped && LinuxPulse.pa_simple_read(stream, block, BlockBytes, out _) >= 0)
        {
            double sum = 0;
            lock (_gate)
            {
                // a read that outlived Stop must not end up in the next recording
                if (recording != _recording)
                    break;

                for (var i = 0; i < block.Length; i += 2)
                {
                    var sample = BitConverter.ToInt16(block, i) / 32768f;
                    sum += sample * sample;
                    if (_samples.Count < MaxSamples)
                        _samples.Add(sample);
                }
            }

            Level?.Invoke((float)Math.Sqrt(sum / (block.Length / 2)));
        }

        recording.Stopped = true;
        LinuxPulse.pa_simple_free(stream);
    }

    public float[] Stop()
    {
        if (_recording is { } recording)
        {
            recording.Stopped = true;
            recording.Thread.Join(TimeSpan.FromMilliseconds(500));
        }

        lock (_gate)
        {
            _recording = null;
            return TakeRecorded();
        }
    }

    public float[] TakeRecorded()
    {
        lock (_gate)
        {
            var result = _samples.ToArray();
            _samples.Clear();
            return result;
        }
    }

    public void Dispose() => Stop();
}
