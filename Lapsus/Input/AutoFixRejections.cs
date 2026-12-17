using Lapsus.Core.Correction;
using Lapsus.Settings;
using System.Collections.Generic;

namespace Lapsus.Input;

internal sealed class AutoFixRejections(AppSettings settings, SettingsStore store, WordExceptions exceptions)
{
    public const int Limit = 3;

    private const int MaxTracked = 200;

    public void Note(string word)
    {
        var counts = settings.RejectedAutoFixes;
        var count = counts.GetValueOrDefault(word) + 1;
        if (count >= Limit)
        {
            counts.Remove(word);
            exceptions.Add(word);
        }
        else
        {
            if (counts.Count >= MaxTracked)
                counts.Clear();
            counts[word] = count;
        }

        store.Save(settings);
    }
}
