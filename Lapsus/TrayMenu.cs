using Avalonia.Controls;
using Avalonia.Threading;
using Lapsus.Input.Dictation;
using Lapsus.Localization;
using Lapsus.ViewModels;
using System;

namespace Lapsus;

internal sealed class TrayMenu
{
    private readonly Localizer _loc = Localizer.Instance;
    private readonly string _exitKey;

    private readonly NativeMenuItem _settings;
    private readonly NativeMenuItem _pause;
    private readonly NativeMenuItem _pause15;
    private readonly NativeMenuItem _pause60;
    private readonly NativeMenuItem _pauseOpen;
    private readonly NativeMenuItem _resume;
    private readonly NativeMenuItem _history;
    private readonly NativeMenuItem _translationHistory;
    private readonly NativeMenuItem _exit;

    public NativeMenu Menu { get; }

    public TrayMenu(
        Action showSettings, Action exit, PauseViewModel? pausing,
        DictationHistory? history, DictationHistory? translations, Action<string> copyDictation)
    {
        _exitKey = OperatingSystem.IsMacOS() ? "Tray_Quit" : "Tray_Exit";

        _settings = new NativeMenuItem(_loc["Tray_Settings"]);
        _settings.Click += (_, _) => showSettings();

        _exit = new NativeMenuItem(_loc[_exitKey]);
        _exit.Click += (_, _) => exit();

        _pause15 = new NativeMenuItem(_loc["Tray_Pause15"]);
        _pause15.Click += (_, _) => pausing?.For(TimeSpan.FromMinutes(15));
        _pause60 = new NativeMenuItem(_loc["Tray_Pause60"]);
        _pause60.Click += (_, _) => pausing?.For(TimeSpan.FromHours(1));
        _pauseOpen = new NativeMenuItem(_loc["Tray_PauseUntil"]);
        _pauseOpen.Click += (_, _) => pausing?.For(null);
        _pause = new NativeMenuItem(_loc["Tray_Pause"])
        {
            Menu = new NativeMenu { Items = { _pause15, _pause60, _pauseOpen } }
        };
        _resume = new NativeMenuItem(_loc["Tray_Resume"]) { IsVisible = false };
        _resume.Click += (_, _) => pausing?.Resume();
        if (pausing is not null)
            pausing.Changed += (_, _) =>
            {
                _resume.IsVisible = pausing.IsPaused;
                _pause.IsVisible = !pausing.IsPaused;
            };

        _history = HistoryItem("Tray_DictationHistory", history, copyDictation);
        _translationHistory = HistoryItem("Tray_TranslationHistory", translations, copyDictation);

        Menu = new NativeMenu { Items = { _settings, _pause, _resume, _history, _translationHistory, _exit } };
    }

    private NativeMenuItem HistoryItem(string key, DictationHistory? history, Action<string> copy)
    {
        var item = new NativeMenuItem(_loc[key]) { Menu = new NativeMenu(), IsVisible = false };
        if (history is null)
            return item;

        void Show()
        {
            var recent = history.Recent();
            item.IsVisible = recent.Count > 0;
            item.Menu!.Items.Clear();
            foreach (var text in recent)
            {
                var line = text.ReplaceLineEndings(" ");
                var entry = new NativeMenuItem(line.Length > 50 ? line[..50] + "…" : line);
                entry.Click += (_, _) => copy(text);
                item.Menu.Items.Add(entry);
            }
        }

        history.Changed += Show;
        _ = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => Show());
        return item;
    }

    public void Relabel()
    {
        _settings.Header = _loc["Tray_Settings"];
        _history.Header = _loc["Tray_DictationHistory"];
        _translationHistory.Header = _loc["Tray_TranslationHistory"];
        _pause.Header = _loc["Tray_Pause"];
        _pause15.Header = _loc["Tray_Pause15"];
        _pause60.Header = _loc["Tray_Pause60"];
        _pauseOpen.Header = _loc["Tray_PauseUntil"];
        _resume.Header = _loc["Tray_Resume"];
        _exit.Header = _loc[_exitKey];
    }
}
