using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Lapsus.Input;
using Lapsus.Settings;
using System;

namespace Lapsus.ViewModels;

public sealed partial class PauseViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly Action _onChanged;
    private readonly CapturePause _pause = new(() => DateTime.Now);

    private bool _applied;

    public PauseViewModel(AppSettings settings, SettingsStore store, Action onChanged)
    {
        _settings = settings;
        _store = store;
        _onChanged = onChanged;
        _inGames = settings.PauseInGames;

        _ = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => Check());
    }

    public bool IsPaused => _pause.IsPaused;

    public event EventHandler? Changed;

    public bool GameRunning => _pause.GameRunning;

    public event Action? GameChanged;

    public bool IsGameSupported => GameDetector.IsSupported;

    [ObservableProperty] private bool _inGames;

    partial void OnInGamesChanged(bool value)
    {
        _settings.PauseInGames = value;
        _store.Save(_settings);
        Check();
    }

    public void For(TimeSpan? duration)
    {
        _pause.For(duration);
        Check();
    }

    public void Resume()
    {
        _pause.Resume();
        Check();
    }

    private void Check()
    {
        var game = InGames && GameDetector.GameInFront();
        var gameChanged = game != _pause.GameRunning;
        _pause.GameRunning = game;
        ApplyPause();
        if (gameChanged)
            GameChanged?.Invoke();
    }

    private void ApplyPause()
    {
        if (_pause.IsPaused == _applied)
            return;

        _applied = _pause.IsPaused;
        OnPropertyChanged(nameof(IsPaused));
        _onChanged();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
