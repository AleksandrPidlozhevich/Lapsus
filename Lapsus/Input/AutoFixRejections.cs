using Lapsus.Core.Correction;
using Lapsus.Settings;
using System.Collections.Generic;

namespace Lapsus.Input;

// A word whose auto fix the user takes back is not a slip. Once, and the fix is only offered from then on; at the
// Limit it goes on the leave-alone list, where the Apps tab shows it and it can be removed. A reading picked in
// the hotkey's circle twice becomes the word's own.
internal sealed class AutoFixRejections(AppSettings settings, SettingsStore store, WordExceptions exceptions)
    : ICorrectionMemory
{
    public const int Limit = 3;

    public const int ChoicesToHabit = 2;

    // shortcut: the counts are dropped wholesale at this size, evict the oldest instead if it ever matters.
    private const int MaxTracked = 200;

    public bool Doubts(string word)
    {
        return settings.RejectedAutoFixes.GetValueOrDefault(word) > 0;
    }

    public void Rejected(string word)
    {
        var counts = settings.RejectedAutoFixes;
        var count = counts.GetValueOrDefault(word) + 1;
        if (count >= Limit)
        {
            counts.Remove(word);
            settings.ChosenReadings.Remove(word);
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

    // An offered fix taken with Tab: one doubt fewer, so a fix wanted again is made unasked again.
    public void Accepted(string word)
    {
        var counts = settings.RejectedAutoFixes;
        var count = counts.GetValueOrDefault(word) - 1;
        if (count > 0)
            counts[word] = count;
        else if (!counts.Remove(word))
            return;

        store.Save(settings);
    }

    public ChosenReading? ChoiceFor(string word)
    {
        return settings.ChosenReadings.TryGetValue(word, out var chosen) && chosen.Count >= ChoicesToHabit
            ? new ChosenReading(chosen.Text, chosen.LayoutId)
            : null;
    }

    public void Chose(string word, ChosenReading reading)
    {
        var choices = settings.ChosenReadings;
        if (choices.TryGetValue(word, out var chosen) && chosen.Text == reading.Text && chosen.LayoutId == reading.LayoutId)
        {
            chosen.Count++;
        }
        else
        {
            if (!choices.ContainsKey(word) && choices.Count >= MaxTracked)
                choices.Clear();
            choices[word] = new ChosenReadingSetting { Text = reading.Text, LayoutId = reading.LayoutId, Count = 1 };
        }

        store.Save(settings);
    }
}
