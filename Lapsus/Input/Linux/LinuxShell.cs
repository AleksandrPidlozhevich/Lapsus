using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace Lapsus.Input;

internal sealed record LinuxShellState(
    ulong Window, uint ProcessId, string App, string SourceType, string SourceId, bool Password)
{
    public static readonly LinuxShellState None = new(0, 0, "", "", "", false);

    public string LayoutId { get; } = $"{SourceType}:{SourceId}";

    public bool IsInputMethod => SourceType == "ibus" && !SourceId.StartsWith("xkb:", StringComparison.Ordinal);
}

// Lapsus's GNOME Shell extension over the session bus: Wayland shows an ordinary program neither the window in front,
// nor the layout, nor the clipboard. The name is gone while the screen is locked.
[SupportedOSPlatform("linux")]
internal sealed class LinuxShell
{
    public const string ExtensionId = "lapsus@getlapsus.com";

    private const string Name = "com.lapsus.Shell";
    private const string ObjectPath = "/com/lapsus/Shell";
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AskTimeout = TimeSpan.FromMilliseconds(300);

    public static LinuxShell Instance { get; } = new();

    private readonly SemaphoreSlim _connecting = new(1, 1);
    private DBusConnection? _connection;
    private volatile LinuxShellState _state = LinuxShellState.None;
    private volatile bool _available;

    private LinuxShell()
    {
    }

    public bool IsAvailable => _available;

    public LinuxShellState State => _state;

    // all three are raised off the UI thread
    public event Action? StateChanged;

    public event Action? KeyboardChanged;

    public event Action? AvailabilityChanged;

    public async Task<bool> ConnectAsync()
    {
        await _connecting.WaitAsync().ConfigureAwait(false);
        try
        {
            _connection ??= await OpenAsync().ConfigureAwait(false);
            if (_connection is not null && !_available)
                await RefreshAsync().ConfigureAwait(false);
            return _available;
        }
        catch (Exception ex) when (IsBusFailure(ex))
        {
            return false;
        }
        finally
        {
            _connecting.Release();
        }
    }

    private static bool IsBusFailure(Exception ex) =>
        ex is DBusExceptionBase or TimeoutException or InvalidOperationException or IOException or SocketException;

    private async Task<DBusConnection?> OpenAsync()
    {
        if (DBusAddress.Session is not { } address)
            return null;

        var connection = new DBusConnection(address);
        try
        {
            await connection.ConnectAsync().ConfigureAwait(false);
            await connection.AddMatchAsync(
                new MatchRule
                {
                    Type = MessageType.Signal, Sender = "org.freedesktop.DBus", Interface = "org.freedesktop.DBus",
                    Member = "NameOwnerChanged", Arg0 = Name
                },
                static (message, _) =>
                {
                    var reader = message.GetBodyReader();
                    reader.ReadString();
                    reader.ReadString();
                    return reader.ReadString();
                },
                (Notification<string> owner) =>
                {
                    if (owner.HasValue)
                        _ = OwnerChangedAsync(owner.Value.Length > 0);
                }, emitOnCapturedContext: false).ConfigureAwait(false);
            await connection.AddMatchAsync(SignalRule("StateChanged"), static (message, _) => ReadState(message),
                (Notification<LinuxShellState> state) =>
                {
                    if (state.HasValue)
                        SetState(state.Value);
                }, emitOnCapturedContext: false).ConfigureAwait(false);
            await connection.AddMatchAsync(SignalRule("KeyboardChanged"),
                (Notification _) => KeyboardChanged?.Invoke(), emitOnCapturedContext: false).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static MatchRule SignalRule(string member) =>
        new() { Type = MessageType.Signal, Sender = Name, Path = ObjectPath, Interface = Name, Member = member };

    private async Task OwnerChangedAsync(bool present)
    {
        try
        {
            if (present)
            {
                await RefreshAsync().ConfigureAwait(false);
            }
            else
            {
                _available = false;
                SetState(LinuxShellState.None);
            }
        }
        catch (Exception ex) when (IsBusFailure(ex))
        {
            CaptureLog.Write($"The GNOME extension did not answer: {ex.Message}");
        }

        AvailabilityChanged?.Invoke();
    }

    private async Task RefreshAsync()
    {
        var state = await CallAsync("GetState", static (message, _) => ReadState(message)).ConfigureAwait(false);
        _available = true;
        SetState(state);
    }

    private void SetState(LinuxShellState state)
    {
        if (_state == state)
            return;

        _state = state;
        StateChanged?.Invoke();
    }

    private static LinuxShellState ReadState(Message message)
    {
        var reader = message.GetBodyReader();
        return new LinuxShellState(reader.ReadUInt64(), reader.ReadUInt32(), reader.ReadString(),
            reader.ReadString(), reader.ReadString(), reader.ReadBool());
    }

    public Task<(List<(string Type, string Id)> Sources, string Options, uint RepeatDelay)> GetKeyboardAsync() =>
        CallAsync("GetKeyboard", static (message, _) =>
        {
            var reader = message.GetBodyReader();
            return (ReadPairs(ref reader), reader.ReadString(), reader.ReadUInt32());
        });

    public async Task<bool> ActivateSourceAsync(string type, string id, int marker)
    {
        var found = await CallAsync("ActivateSource",
            static (message, _) => message.GetBodyReader().ReadBool(), type, id, marker.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        // the signal may come after the reply, and the next word must not be read with the old layout
        if (found)
            SetState(_state with { SourceType = type, SourceId = id });
        return found;
    }

    public Task<List<(string Id, string Title)>> ListAppsAsync() => CallAsync("ListApps", static (message, _) =>
    {
        var reader = message.GetBodyReader();
        return ReadPairs(ref reader);
    });

    public Task<(int X, int Y)> GetPointerAsync() => CallAsync("GetPointer", static (message, _) =>
    {
        var reader = message.GetBodyReader();
        return (reader.ReadInt32(), reader.ReadInt32());
    });

    public Task<(uint Serial, string Text)> GetClipboardAsync() => CallAsync("GetClipboard", static (message, _) =>
    {
        var reader = message.GetBodyReader();
        return (reader.ReadUInt32(), reader.ReadString());
    });

    public Task SetClipboardAsync(string text) => CallAsync("SetClipboard", static (_, _) => true, text);

    public Task SaveClipboardAsync() => CallAsync("SaveClipboard", static (_, _) => true);

    public Task RestoreClipboardAsync() => CallAsync("RestoreClipboard", static (_, _) => true);

    private static List<(string, string)> ReadPairs(ref Reader reader)
    {
        var pairs = new List<(string, string)>();
        var end = reader.ReadArrayStart(DBusType.Struct);
        while (reader.HasNext(end))
        {
            reader.AlignStruct();
            pairs.Add((reader.ReadString(), reader.ReadString()));
        }

        return pairs;
    }

    private async Task<T> CallAsync<T>(string member, MessageValueReader<T> read, params string[] arguments)
    {
        var connection = _connection ?? throw new InvalidOperationException("Not connected to the session bus.");
        return await connection.CallMethodAsync(Request(), read).WaitAsync(CallTimeout).ConfigureAwait(false);

        MessageBuffer Request()
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader(Name, ObjectPath, Name, member,
                arguments.Length == 0 ? null : new string('s', arguments.Length), MessageFlags.NoAutoStart);
            foreach (var argument in arguments)
                writer.WriteString(argument);
            return writer.CreateMessage();
        }
    }

    // for the UI thread: null when the shell does not answer at once
    public static T? Ask<T>(Func<LinuxShell, Task<T>> question)
    {
        try
        {
            return Instance.IsAvailable
                ? Task.Run(() => question(Instance)).WaitAsync(AskTimeout).GetAwaiter().GetResult()
                : default;
        }
        catch (Exception ex) when (IsBusFailure(ex))
        {
            return default;
        }
    }

    // A running shell sees a newly installed extension only after the next login; the setting then switches it on.
    public static void EnableExtension()
    {
        if (Run("gnome-extensions", "enable", ExtensionId) is not null)
            return;

        var enabled = Run("gsettings", "get", "org.gnome.shell", "enabled-extensions")?.Trim();
        if (enabled is null || enabled.Contains($"'{ExtensionId}'", StringComparison.Ordinal))
            return;

        Run("gsettings", "set", "org.gnome.shell", "enabled-extensions", WithExtension(enabled));
    }

    // GVariant text: "['a', 'b']", or "@as []" when empty
    internal static string WithExtension(string list) => list.EndsWith("[]", StringComparison.Ordinal)
        ? $"['{ExtensionId}']"
        : $"{list[..^1]}, '{ExtensionId}']";

    private static string? Run(string tool, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(tool, arguments)
            {
                RedirectStandardOutput = true, RedirectStandardError = true
            });
            var output = process?.StandardOutput.ReadToEnd();
            if (process is not null && process.WaitForExit(3000) && process.ExitCode == 0)
                return output;

            CaptureLog.Write($"{tool} {arguments[0]} failed: {process?.StandardError.ReadToEnd().Trim()}");
            return null;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            CaptureLog.Write($"{tool} could not be run: {ex.Message}");
            return null;
        }
    }
}
