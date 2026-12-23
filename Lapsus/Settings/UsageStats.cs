using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Lapsus.Settings;

// counts only, never what was typed
public sealed class UsageCounts
{
    public Dictionary<string, int> Layout { get; set; } = [];

    public Dictionary<string, int> Typos { get; set; } = [];

    public int TotalLayout { get; set; }

    public int TotalTypos { get; set; }

    public Dictionary<string, int> Dictations { get; set; } = [];

    public Dictionary<string, int> Words { get; set; } = [];

    public int TotalDictations { get; set; }

    public int TotalWords { get; set; }

    public Dictionary<string, int> Translations { get; set; } = [];

    public int TotalTranslations { get; set; }

    public SortedDictionary<string, int> FixOutcomes { get; set; } = [];
}

public readonly record struct DayCount(
    DateOnly Date, int Layout, int Typos, int Dictations = 0, int Words = 0, int Translations = 0);

public sealed class UsageStats
{
    private const int DaysKept = 366;

    private readonly string _path;
    private readonly Func<DateOnly> _today;
    private UsageCounts? _counts;
    private bool? _lastWasLayout;

    public UsageStats()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lapsus", "stats.json"),
            () => DateOnly.FromDateTime(DateTime.Now))
    {
    }

    internal UsageStats(string path, Func<DateOnly> today)
    {
        _path = path;
        _today = today;
    }

    private UsageCounts Counts => _counts ??= Load();

    public int Total => Counts.TotalLayout + Counts.TotalTypos;

    public DayCount AllTime => new(default, Counts.TotalLayout, Counts.TotalTypos, Counts.TotalDictations, Counts.TotalWords,
        Counts.TotalTranslations);

    public void NoteTranslation()
    {
        var counts = Counts;
        Bump(counts.Translations, 1);
        counts.TotalTranslations++;
        Save(counts);
    }

    public void NoteFixOutcome(string outcome)
    {
        var counts = Counts;
        counts.FixOutcomes[outcome] = counts.FixOutcomes.GetValueOrDefault(outcome) + 1;
        Save(counts);
    }

    public void NoteDictation(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        if (words == 0)
            return;

        var counts = Counts;
        Bump(counts.Dictations, 1);
        Bump(counts.Words, words);
        counts.TotalDictations++;
        counts.TotalWords += words;
        Save(counts);
    }

    public void Note(bool switchedLayout)
    {
        Add(switchedLayout, 1);
        _lastWasLayout = switchedLayout;
    }

    public void Undo()
    {
        if (_lastWasLayout is not { } layout)
            return;

        Add(layout, -1);
        _lastWasLayout = null;
    }

    public (int Layout, int Typos) LastDays(int days)
    {
        var layout = 0;
        var typos = 0;
        foreach (var day in Days(days))
        {
            layout += day.Layout;
            typos += day.Typos;
        }

        return (layout, typos);
    }

    public IReadOnlyList<DayCount> Days(int days)
    {
        var counts = Counts;
        var today = _today();
        var list = new List<DayCount>(days);
        for (var i = days - 1; i >= 0; i--)
        {
            var date = today.AddDays(-i);
            var key = Key(date);
            list.Add(new DayCount(date, counts.Layout.GetValueOrDefault(key), counts.Typos.GetValueOrDefault(key),
                counts.Dictations.GetValueOrDefault(key), counts.Words.GetValueOrDefault(key),
                counts.Translations.GetValueOrDefault(key)));
        }

        return list;
    }

    public IReadOnlyList<DayCount> Months(int months)
    {
        var today = _today();
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(1 - months);
        var list = new List<DayCount>(months);
        foreach (var day in Days(today.DayNumber - first.DayNumber + 1))
        {
            var month = new DateOnly(day.Date.Year, day.Date.Month, 1);
            var sum = list.Count > 0 && list[^1].Date == month ? list[^1] : new DayCount(month, 0, 0);
            sum = new DayCount(month, sum.Layout + day.Layout, sum.Typos + day.Typos,
                sum.Dictations + day.Dictations, sum.Words + day.Words, sum.Translations + day.Translations);
            if (list.Count > 0 && list[^1].Date == month)
                list[^1] = sum;
            else
                list.Add(sum);
        }

        return list;
    }

    private void Add(bool layout, int by)
    {
        var counts = Counts;
        Bump(layout ? counts.Layout : counts.Typos, by);
        if (layout)
            counts.TotalLayout = Math.Max(0, counts.TotalLayout + by);
        else
            counts.TotalTypos = Math.Max(0, counts.TotalTypos + by);

        Save(counts);
    }

    private void Bump(Dictionary<string, int> days, int by)
    {
        var day = Key(_today());
        days[day] = Math.Max(0, days.GetValueOrDefault(day) + by);
    }

    private void Prune(Dictionary<string, int> days)
    {
        var oldest = Key(_today().AddDays(-DaysKept));
        foreach (var day in new List<string>(days.Keys))
            if (string.CompareOrdinal(day, oldest) < 0)
                days.Remove(day);
    }

    private static string Key(DateOnly day)
    {
        return day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    private UsageCounts Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize(File.ReadAllText(_path), SettingsJsonContext.Default.UsageCounts)
                       ?? new UsageCounts();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // a broken file just restarts the count
        }

        return new UsageCounts();
    }

    private void Save(UsageCounts counts)
    {
        Prune(counts.Layout);
        Prune(counts.Typos);
        Prune(counts.Dictations);
        Prune(counts.Words);
        Prune(counts.Translations);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(counts, SettingsJsonContext.Default.UsageCounts));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
