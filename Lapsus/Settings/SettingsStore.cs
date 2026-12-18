using Lapsus.Core.Models;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lapsus.Settings;

public sealed class SettingsStore
{
    private readonly string _path;

    public SettingsStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lapsus");
        _path = Path.Combine(dir, "settings.json");
    }

    internal SettingsStore(string path)
    {
        _path = path;
    }

    public bool Exists => File.Exists(_path);

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var json = File.ReadAllText(_path);
                return JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings)
                       ?? new AppSettings();
            }
        }
        catch (JsonException ex)
        {
            CrashLog.Log(ex, "reading settings.json; defaults used, the file is kept as settings.json.broken");
            try
            {
                File.Copy(_path, _path + ".broken", overwrite: true);
            }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException)
            {
            }
        }
        catch
        {

        }

        return new AppSettings();
    }

    // after an import this copy is stale; saving it would overwrite the imported file
    private bool _imported;

    public bool Export(AppSettings settings, string path)
    {
        try
        {
            var copy = JsonSerializer.Deserialize(
                JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings),
                SettingsJsonContext.Default.AppSettings)!;
            copy.NeuralServer.Key = "";
            copy.DictationServer.Key = "";
            File.WriteAllText(path, JsonSerializer.Serialize(copy, SettingsJsonContext.Default.AppSettings));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool Import(string path, AppSettings current)
    {
        AppSettings? incoming;
        try
        {
            var json = File.ReadAllText(path);
            // any JSON object deserializes into defaults; ours always has the main hotkey
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty(nameof(AppSettings.HotkeyVirtualKey), out _))
                return false;

            incoming = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (incoming is null)
            return false;

        incoming.OrganizationDetectedOn = current.OrganizationDetectedOn;
        incoming.OnboardingDone = current.OnboardingDone;
        incoming.UiScale = current.UiScale;
        incoming.AnnouncedUpdateVersion = current.AnnouncedUpdateVersion;
        incoming.MicrophoneName = current.MicrophoneName;
        incoming.SuggestedDictionaries = current.SuggestedDictionaries;
        incoming.NeuralServer.Key = current.NeuralServer.Key;
        incoming.DictationServer.Key = current.DictationServer.Key;

        Save(incoming);
        _imported = true;
        return true;
    }

    private const string SealedPrefix = "dpapi:";
    private const string KeychainPrefix = "keychain:";

    public static string SealKey(string key, string account)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (key.Length == 0)
            {
                MacKeychain.Delete(account);
                return key;
            }

            return MacKeychain.Set(account, key) ? $"{KeychainPrefix}{account}#{Guid.NewGuid():N}" : key;
        }

        if (key.Length == 0 || !OperatingSystem.IsWindows())
            return key;

        return SealedPrefix + Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
    }

    public static string UnsealKey(string stored)
    {
        if (stored.StartsWith(KeychainPrefix, StringComparison.Ordinal))
            return OperatingSystem.IsMacOS()
                ? MacKeychain.Get(stored[KeychainPrefix.Length..].Split('#')[0]) ?? ""
                : "";

        if (!stored.StartsWith(SealedPrefix, StringComparison.Ordinal))
            return stored;

        if (!OperatingSystem.IsWindows())
            return "";

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(stored[SealedPrefix.Length..]), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return "";
        }
    }

    public event Action? Saved;

    public void Save(AppSettings settings)
    {
        if (_imported)
            return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings);
            // swapped in whole, so a power cut cannot leave half a file
            var fresh = _path + ".tmp";
            using (var file = File.Create(fresh))
            {
                file.Write(Encoding.UTF8.GetBytes(json));
                file.Flush(flushToDisk: true);
            }
            File.Move(fresh, _path, overwrite: true);
            Saved?.Invoke();
        }
        catch
        {
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ModelManifest))]
[JsonSerializable(typeof(UsageCounts))]
internal partial class SettingsJsonContext : JsonSerializerContext;
