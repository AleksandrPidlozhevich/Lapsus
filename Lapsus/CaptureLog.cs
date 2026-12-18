using System;
using System.IO;

namespace Lapsus;

internal static class CaptureLog
{
    private const long MaxBytes = 512 * 1024;

    private static readonly object Gate = new();

    internal static string LogPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lapsus", "capture.log");

    public static void Write(string message) =>
        Append(LogPath, $"[{DateTimeOffset.Now:u}] {message}{Environment.NewLine}");

    internal static void Append(string path, string text)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(path, path + ".1", overwrite: true);

                File.AppendAllText(path, text);
            }
        }
        catch
        {
        }
    }
}
