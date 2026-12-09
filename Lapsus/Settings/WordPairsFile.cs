using Lapsus.Core.Correction;
using System;
using System.IO;

namespace Lapsus.Settings;

internal static class WordPairsFile
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lapsus", "pairs.tsv");

    public static WordPairs Load()
    {
        return WordPairs.Load(FilePath);
    }

    public static void Save(WordPairs? pairs)
    {
        try
        {
            pairs?.SaveIfChanged(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void Forget(WordPairs? pairs)
    {
        pairs?.Clear();
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
