using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using static Lapsus.Input.LinuxNative;

namespace Lapsus.Input;

// Takes the keyboards from the desktop (EVIOCGRAB) and passes their keys on through a virtual one, so a hotkey can be
// swallowed and typed text cannot mix with the user's keys. The kernel gives the keyboards back when the process ends.
[SupportedOSPlatform("linux")]
internal sealed class LinuxKeyDevices
{
    private const string DeviceName = "Lapsus virtual keyboard";
    private const string UinputPath = "/dev/uinput";
    private const string InputDirectory = "/dev/input";
    private const string ActiveTerminalPath = "/sys/class/tty/tty0/active";

    // as a built-in keyboard, so libinput still ignores the touchpad while typing
    private const ushort BuiltInBus = 0x11;

    private const int ButtonLeft = 0x110, ButtonMiddle = 0x112, ButtonTouch = 0x14A;
    private const long TapMicroseconds = 200_000;
    private const int CapsLockLed = 1;

    // the desktop reads a 64-event queue; a burst with no pause overflows it and loses keys
    private const int StrokePauseMs = 2;

    private const int GrabRetryMs = 50;
    private static readonly TimeSpan ThreadJoin = TimeSpan.FromSeconds(2);
    private static readonly int EventSize = Marshal.SizeOf<InputEvent>();

    private sealed class Device(int fd, string path, bool isKeyboard)
    {
        public int Fd { get; } = fd;
        public string Path { get; } = path;
        public bool IsKeyboard { get; } = isKeyboard;
        public bool Grabbed { get; set; }
        public long TouchedAt { get; set; }
    }

    private readonly Func<int, int, bool> _onKey;
    private readonly Action<int, bool> _onSent;
    private readonly Action _onPointer;
    private readonly Action<bool> _onCapsLed;
    private readonly List<Device> _devices = [];
    private readonly HashSet<string> _refused = [];
    private readonly bool[] _down = new bool[LinuxKeys.Count];
    private readonly InputEvent[] _events = new InputEvent[64];

    private int _uinput = -1;
    private int _wake = -1;
    private int _terminal = -1;
    private string _ownTerminal = "";
    private Thread? _thread;
    private FileSystemWatcher? _watcher;
    private volatile bool _stopping;
    private volatile bool _paused;
    private volatile bool _rescan;

    // onKey decides whether a key goes on (value 1 down, 0 up, 2 repeat); onSent sees every key the desktop gets.
    // Both run with the gate held.
    public LinuxKeyDevices(
        Func<int, int, bool> onKey, Action<int, bool> onSent, Action onPointer, Action<bool> onCapsLed)
    {
        (_onKey, _onSent, _onPointer, _onCapsLed) = (onKey, onSent, onPointer, onCapsLed);
    }

    // held while a key is handled and while text is typed
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public bool IsRunning => _thread is { IsAlive: true } && !_stopping;

    // screen locked: the keyboards go back to the desktop
    public bool Paused
    {
        set
        {
            _paused = value;
            Rescan();
        }
    }

    public static bool HasAccess()
    {
        const int readWrite = 6;
        return Access(UinputPath, readWrite) == 0 && DevicePaths().Any(path => Access(path, readWrite) == 0);
    }

    private static string[] DevicePaths()
    {
        try
        {
            return Directory.GetFiles(InputDirectory, "event*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void Start()
    {
        _stopping = false;
        _uinput = CreateVirtualKeyboard();
        if (_wake < 0)
            _wake = EventFd(0, NonBlock | CloseOnExec);
        _terminal = Open(ActiveTerminalPath, CloseOnExec);
        _ownTerminal = ActiveTerminal();
        _rescan = true;

        // a plugged keyboard appears first and gets its access rights a moment later
        _watcher = new FileSystemWatcher(InputDirectory, "event*")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.Attributes
        };
        _watcher.Created += OnDevicesChanged;
        _watcher.Changed += OnDevicesChanged;
        _watcher.EnableRaisingEvents = true;

        _thread = new Thread(Run) { IsBackground = true, Name = "Lapsus keyboards" };
        _thread.Start();
    }

    public void Stop()
    {
        _watcher?.Dispose();
        _watcher = null;
        _stopping = true;
        Wake();
        if (_thread is { } thread && !thread.Join(ThreadJoin))
            CrashLog.Log(new TimeoutException("Keyboard thread did not stop."), "LinuxKeyDevices.Stop");
        _thread = null;
    }

    private void OnDevicesChanged(object sender, FileSystemEventArgs e)
    {
        lock (_refused)
            _refused.Remove(e.FullPath);
        Rescan();
    }

    private void Rescan()
    {
        _rescan = true;
        Wake();
    }

    private void Wake()
    {
        if (_wake >= 0)
            EventWrite(_wake, 1);
    }

    private static int CreateVirtualKeyboard()
    {
        var fd = Open(UinputPath, ReadWrite | NonBlock | CloseOnExec);
        if (fd < 0)
            throw new InvalidOperationException($"{UinputPath}: error {Marshal.GetLastPInvokeError()}");

        Control(fd, SetEventBit, EvKey);
        Control(fd, SetEventBit, EvLed);
        for (var code = 1; code < LinuxKeys.Count; code++)
            if (!LinuxKeys.IsButton(code))
                Control(fd, SetKeyBit, code);
        for (var led = 0; led <= 2; led++)
            Control(fd, SetLedBit, led);

        // struct uinput_setup: input_id (bus, vendor, product, version), name[80], ff_effects_max
        var setup = new byte[92];
        BitConverter.TryWriteBytes(setup, BuiltInBus);
        Encoding.ASCII.GetBytes(DeviceName, setup.AsSpan(8));
        if (Control(fd, SetupDevice, setup) >= 0 && Control(fd, CreateDevice, 0) >= 0)
            return fd;

        var error = Marshal.GetLastPInvokeError();
        Close(fd);
        throw new InvalidOperationException($"{UinputPath}: error {error}");
    }

    private void Run()
    {
        try
        {
            while (!_stopping)
                Step();
        }
        catch (Exception ex)
        {
            CrashLog.Log(ex, "Keyboard thread");
        }
        finally
        {
            Locked(() =>
            {
                _stopping = true;
                ReleaseDevices();
                Control(_uinput, DestroyDevice, 0);
                Close(_uinput);
                if (_terminal >= 0)
                    Close(_terminal);
                _uinput = _terminal = -1;
            });
        }
    }

    private void Step()
    {
        // another user's console or session in front: their keys are not ours to read
        var allowed = !_paused && ActiveTerminal() == _ownTerminal;
        if (!allowed && _devices.Count > 0)
        {
            Locked(ReleaseDevices);
            _rescan = true;
        }
        else if (allowed && _rescan)
        {
            _rescan = false;
            OpenNewDevices();
        }

        var waiting = false;
        foreach (var device in _devices)
            if (device is { IsKeyboard: true, Grabbed: false })
                waiting |= !TryGrab(device);

        var devices = _devices.ToArray();
        var fds = new PollFd[3 + devices.Length];
        fds[0] = new PollFd { Fd = _wake, Events = PollIn };
        fds[1] = new PollFd { Fd = _terminal, Events = PollPri | PollErr };
        fds[2] = new PollFd { Fd = _uinput, Events = PollIn };
        for (var i = 0; i < devices.Length; i++)
            fds[3 + i] = new PollFd { Fd = devices[i].Fd, Events = PollIn };

        if (Poll(fds, (nuint)fds.Length, waiting ? GrabRetryMs : -1) < 0)
        {
            if (Marshal.GetLastPInvokeError() == ErrorInterrupted)
                return;
            throw new IOException($"poll: error {Marshal.GetLastPInvokeError()}");
        }

        if (fds[0].Revents != 0)
            EventRead(_wake, out _);
        if (fds[2].Revents != 0)
            PassLedsOn();
        for (var i = 0; i < devices.Length; i++)
            if (fds[3 + i].Revents != 0)
                ReadDevice(devices[i]);
    }

    private string ActiveTerminal()
    {
        if (_terminal < 0)
            return "";

        var buffer = new byte[32];
        Seek(_terminal, 0, 0);
        var length = LinuxNative.Read(_terminal, buffer, (nuint)buffer.Length);
        return length > 0 ? Encoding.ASCII.GetString(buffer, 0, (int)length).Trim() : "";
    }

    private void OpenNewDevices()
    {
        foreach (var path in DevicePaths())
        {
            lock (_refused)
                if (_refused.Contains(path))
                    continue;
            if (_devices.Exists(d => d.Path == path))
                continue;

            var fd = Open(path, ReadWrite | NonBlock | CloseOnExec);
            if (fd < 0)
                continue;

            if (Classify(fd) is { } isKeyboard)
            {
                _devices.Add(new Device(fd, path, isKeyboard));
                continue;
            }

            Close(fd);
            lock (_refused)
                _refused.Add(path);
        }
    }

    // true a keyboard, false a mouse or touchpad, null neither
    private static bool? Classify(int fd)
    {
        var name = new byte[256];
        Control(fd, NameOf(name.Length), name);
        var title = Encoding.UTF8.GetString(name).TrimEnd('\0');
        if (title == DeviceName)
            return null;

        var keys = new byte[LinuxKeys.Count / 8];
        var axes = new byte[2];
        Control(fd, Capabilities(EvKey, keys.Length), keys);
        Control(fd, Capabilities(EvRel, axes.Length), axes);
        if (!IsSet(keys, LinuxKeys.C) || !IsSet(keys, LinuxKeys.Space) || !IsSet(keys, LinuxKeys.Enter))
            return IsSet(keys, ButtonLeft) || IsSet(keys, ButtonTouch) ? false : null;

        if (!IsSet(axes, 0))
            return true;

        // shortcut: grabbing it would stop its pointer; give the virtual device axes if such a keyboard turns up
        CaptureLog.Write($"Keyboard \"{title}\" is also a pointer and is left alone.");
        return null;
    }

    private static bool IsSet(byte[] bits, int index) => (bits[index / 8] & 1 << index % 8) != 0;

    // False: try again in a moment, a key is held; grabbed now, the desktop would never see it released.
    private bool TryGrab(Device device)
    {
        var keys = new byte[LinuxKeys.Count / 8];
        Control(device.Fd, KeysDown(keys.Length), keys);
        if (keys.Any(b => b != 0))
            return false;

        // refused: another remapper (keyd, kanata) has it, and its own virtual keyboard is the one to take
        if (Control(device.Fd, GrabDevice, 1) < 0)
            return true;

        device.Grabbed = true;
        var leds = new byte[1];
        if (Control(device.Fd, LedsOn(leds.Length), leds) >= 0)
            Locked(() => _onCapsLed(IsSet(leds, CapsLockLed)));
        return true;
    }

    private void Locked(Action action)
    {
        Gate.Wait();
        try
        {
            action();
        }
        finally
        {
            Gate.Release();
        }
    }

    private void ReleaseDevices()
    {
        ReleaseKeys();
        foreach (var device in _devices)
            Close(device.Fd);
        _devices.Clear();
    }

    private void ReleaseKeys()
    {
        for (var code = 0; code < _down.Length; code++)
            Send(code, false);
    }

    private void ReadDevice(Device device)
    {
        var bytes = LinuxNative.Read(device.Fd, _events, (nuint)(_events.Length * EventSize));
        if (bytes < 0)
        {
            if (Marshal.GetLastPInvokeError() is ErrorAgain or ErrorInterrupted)
                return;

            // unplugged
            Locked(ReleaseKeys);
            Close(device.Fd);
            _devices.Remove(device);
            return;
        }

        const int eventsDropped = 3;
        for (var i = 0; i < bytes / EventSize; i++)
        {
            var e = _events[i];
            if (e is { Type: EvSyn, Code: eventsDropped } && device.Grabbed)
                Locked(ReleaseKeys);
            else if (e.Type == EvKey && !device.IsKeyboard)
                ReadPointer(device, e);
            else if (e.Type == EvKey && device.Grabbed && e.Code < LinuxKeys.Count && !LinuxKeys.IsButton(e.Code))
                Locked(() => HandleKey(e.Code, e.Value));
        }
    }

    private void HandleKey(int code, int value)
    {
        bool pass;
        try
        {
            pass = _onKey(code, value);
        }
        catch (Exception ex)
        {
            CrashLog.Log(ex, "Key handler");
            pass = true;
        }

        // a release always goes on: without its press it does nothing
        if (value == 0 || (value == 1 && pass))
            Send(code, value == 1);
    }

    private void ReadPointer(Device device, InputEvent e)
    {
        var at = e.Seconds * 1_000_000 + e.Microseconds;
        var clicked = e is { Code: >= ButtonLeft and <= ButtonMiddle, Value: 1 };
        if (e.Code == ButtonTouch)
        {
            // a short touch is a tap-to-click; a longer one only moves the pointer
            clicked = e.Value == 0 && at - device.TouchedAt < TapMicroseconds;
            if (e.Value == 1)
                device.TouchedAt = at;
        }

        if (clicked)
            _onPointer();
    }

    // the desktop switches the lights of the virtual keyboard; the real ones cannot hear it while grabbed
    private void PassLedsOn()
    {
        var bytes = LinuxNative.Read(_uinput, _events, (nuint)(_events.Length * EventSize));
        for (var i = 0; i < bytes / EventSize; i++)
        {
            var led = _events[i];
            if (led.Type != EvLed)
                continue;

            if (led.Code == CapsLockLed)
                Locked(() => _onCapsLed(led.Value != 0));
            foreach (var device in _devices)
                if (device.IsKeyboard)
                    LinuxNative.Write(device.Fd, [led, default], (nuint)(2 * EventSize));
        }
    }

    // The rest is called with the gate held.

    public bool IsDown(int code) => _down[code];

    public bool Send(int code, bool down)
    {
        if (_down[code] == down)
            return true;

        _down[code] = down;
        InputEvent[] events = [new InputEvent { Type = EvKey, Code = (ushort)code, Value = down ? 1 : 0 }, default];
        var sent = LinuxNative.Write(_uinput, events, (nuint)(2 * EventSize)) == 2 * EventSize;
        _onSent(code, down);
        return sent;
    }

    public bool Tap(int code, params int[] held)
    {
        Send(code, false);
        var sent = true;
        foreach (var modifier in held)
            sent &= Send(modifier, true);
        sent &= Send(code, true) & Send(code, false);
        foreach (var modifier in held)
            sent &= Send(modifier, false);
        Thread.Sleep(StrokePauseMs);
        return sent;
    }
}
