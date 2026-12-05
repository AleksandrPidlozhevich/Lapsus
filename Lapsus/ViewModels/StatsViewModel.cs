using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapsus.Localization;
using Lapsus.Settings;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Lapsus.ViewModels;

// The Statistics tab: fixes or dictated words, this week by day or since installing by month.
public sealed partial class StatsViewModel(AppSettings settings, Action save, Func<bool> hasVoice) : ObservableObject
{
    private readonly UsageStats _stats = new();

    public bool ShowVoice => settings.StatsShowVoice && hasVoice();

    public bool ShowFixes => !ShowVoice;

    public bool AllTime { get; private set; } = settings.StatsAllTime;

    public bool ThisWeek => !AllTime;

    public DayCount Shown
    {
        get
        {
            if (AllTime)
                return _stats.AllTime;

            DayCount sum = default;
            foreach (var d in _stats.Days(7))
                sum = new DayCount(default, sum.Layout + d.Layout, sum.Typos + d.Typos,
                    sum.Dictations + d.Dictations, sum.Words + d.Words, sum.Translations + d.Translations);
            return sum;
        }
    }

    public int ShownFixes => Shown.Layout + Shown.Typos;

    public bool HasTranslations => Shown.Translations > 0;

    public bool IsEmpty => (ShowVoice ? Shown.Words : ShownFixes) == 0;

    public string EmptyText => Localizer.Instance[ShowVoice ? "Stats_EmptyVoice" : "Stats_EmptyFixes"];

    public IReadOnlyList<StatBar> Bars
    {
        get
        {
            IReadOnlyList<DayCount> days = AllTime ? _stats.Months(12) : _stats.Days(7);
            var skip = 0;
            while (AllTime && days.Count - skip > 6 && Count(days[skip]) == 0)
                skip++;
            days = days.Skip(skip).ToList();
            var peak = 1;
            foreach (var day in days)
                peak = Math.Max(peak, Count(day));

            var current = days[^1].Date;
            var bars = new StatBar[days.Count];
            for (var i = 0; i < days.Count; i++)
            {
                var day = days[i];
                var lower = ShowVoice ? day.Words : day.Layout;
                var upper = ShowVoice ? 0 : day.Typos;
                bars[i] = new StatBar(day.Date, lower, upper,
                    BarHeight(lower, peak), BarHeight(upper, peak), day.Date == current, ShowVoice, AllTime);
            }

            return bars;
        }
    }

    private int Count(DayCount day) => ShowVoice ? day.Words : day.Layout + day.Typos;

    private static double BarHeight(int count, int peak) =>
        count == 0 ? 0 : Math.Max(4, count * StatBar.Plot / peak);

    [RelayCommand]
    private void ShowSection(string section)
    {
        settings.StatsShowVoice = section == "Voice";
        save();
        Refresh();
    }

    [RelayCommand]
    private void ShowPeriod(string period)
    {
        AllTime = settings.StatsAllTime = period == "All";
        save();
        Refresh();
    }

    public void NoteDictation(string text)
    {
        _stats.NoteDictation(text);
        Refresh();
    }

    public void NoteTranslation()
    {
        _stats.NoteTranslation();
        Refresh();
    }

    public void Note(bool switchedLayout)
    {
        _stats.Note(switchedLayout);
        Refresh();
    }

    // The fix just counted was taken back with Backspace.
    public void Undo()
    {
        _stats.Undo();
        Refresh();
    }

    public void Refresh()
    {
        foreach (var name in new[]
                 {
                     nameof(ShowVoice), nameof(ShowFixes), nameof(AllTime), nameof(ThisWeek),
                     nameof(Shown), nameof(ShownFixes), nameof(HasTranslations), nameof(Bars), nameof(IsEmpty), nameof(EmptyText),
                 })
            OnPropertyChanged(name);
    }
}
