using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapsus.Input;
using Lapsus.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Lapsus.ViewModels;

public sealed partial class PermissionItem : ObservableObject
{
    private readonly string _key;
    private readonly Action _asked;
    private bool _requestFailed;

    internal PermissionItem(PermissionKind kind, string key, Action asked)
    {
        Kind = kind;
        _key = key;
        _asked = asked;
    }

    internal PermissionKind Kind { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGranted), nameof(IsMissing), nameof(StatusText), nameof(ActionText), nameof(Why))]
    private PermissionState _state = PermissionState.Granted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMissing))]
    private bool _isWanted;

    public bool IsGranted => State == PermissionState.Granted;

    public bool IsMissing => IsWanted && !IsGranted;

    private bool IsMacAccess => _key == "Accessibility";

    public string Title => IsMacAccess ? SystemPermissions.MacAccessName : Localizer.Instance[$"Perm_{_key}"];

    public string Why =>
        (_requestFailed ? SystemPermissions.LinuxProblem : null)
        ?? (State == PermissionState.SomeApps ? Localizer.Instance["Guide_Partial"] : null)
        ?? Localizer.Instance[$"Perm_{_key}_Why"];

    public string StatusText => Localizer.Instance[State switch
    {
        PermissionState.Granted => "Perm_Granted",
        PermissionState.SomeApps => "Perm_SomeApps",
        PermissionState.Denied => "Perm_Denied",
        _ => "Perm_NotGranted"
    }];

    public string ActionText => Localizer.Instance[State == PermissionState.NotAsked ? "Perm_Allow" : "Perm_OpenSettings"];

    internal void RefreshText() => OnPropertyChanged(string.Empty);

    [RelayCommand]
    private async Task AllowAsync()
    {
        var request = SystemPermissions.Request(Kind);
        _asked();
        if (!OperatingSystem.IsLinux())
            return;

        await request.ConfigureAwait(true);
        // the shell starts the extension a moment after the command returns
        await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        _asked();
        _requestFailed = !IsGranted;
        if (_requestFailed)
            CaptureLog.Write($"Still not allowed after the request: {SystemPermissions.LinuxProblem}");
        OnPropertyChanged(nameof(Why));
    }
}

public sealed record GuideWarning(string Title, bool IsUsed)
{
    public string StatusText => Localizer.Instance[IsUsed ? "Guide_Used" : "Guide_NotUsed"];
}

public sealed partial class PermissionsViewModel : ObservableObject
{
    // System Settings doesn't tell us when a permission changes, so poll while one is missing
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);

    private readonly Func<bool> _microphoneWanted;
    private readonly DispatcherTimer _timer;

    public PermissionsViewModel(Func<bool> microphoneWanted)
    {
        _microphoneWanted = microphoneWanted;
        Items =
        [
            new PermissionItem(PermissionKind.Accessibility,
                OperatingSystem.IsLinux() ? "LinuxExtension" : "Accessibility", OnCaptureAsked),
            new PermissionItem(PermissionKind.Microphone, "Microphone", Refresh)
        ];
        _timer = new DispatcherTimer { Interval = Poll };
        _timer.Tick += (_, _) => Refresh();
        Localizer.Instance.LanguageChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            foreach (var item in Items)
                item.RefreshText();
            OnPropertyChanged(string.Empty);
        });
        Refresh();
    }

    public IReadOnlyList<PermissionItem> Items { get; }

    public string Explanation => Localizer.Instance[
        !OperatingSystem.IsLinux() ? "Perm_Explain"
        : LinuxKeyDevices.HasAccess() ? "Perm_Explain_Linux"
        : "Status_LinuxKeyboardAccess"];

    public bool AnyMissing => Items.Any(i => i.IsMissing);

    public bool CaptureGranted => Item(PermissionKind.Accessibility).IsGranted;

    public bool CaptureIsPartial => Item(PermissionKind.Accessibility).State == PermissionState.SomeApps;

    public Localizer L => Localizer.Instance;

    public FlowDirection FlowDirection =>
        Localizer.Instance.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public event Action? CaptureBecameGranted;

    public event Action? GuideNeeded;

    public string GuideStep1 => OperatingSystem.IsMacOS()
        ? GuideStep("Guide_Step1", MacPrivacyPane.RecentlyRequested)
        : string.Empty;

    public string GuideStep2 => OperatingSystem.IsMacOS()
        ? GuideStep("Guide_Step2", MacPrivacyPane.OverrideProtections, MacPrivacyPane.ChooseApps)
        : string.Empty;

    public string GuideStep4 => OperatingSystem.IsMacOS()
        ? GuideStep("Guide_Step4", MacPrivacyPane.AllowOverride)
        : string.Empty;

    public IReadOnlyList<GuideWarning> GuideWarnings =>
        OperatingSystem.IsMacOS()
            ? [.. MacPrivacyPane.Warnings.Select(w => new GuideWarning(w.Title, w.Used))]
            : [];

    private static string GuideStep(string key, params string[] labels) =>
        Localizer.Instance.Format(key, [.. labels.Select(KeepQuotes)]);

    // a left-to-right label would otherwise drag the quotes around it to the wrong side;
    // Avalonia ignores the Unicode isolates, so these are plain right-to-left marks
    private static string KeepQuotes(string label) =>
        Localizer.Instance.IsRightToLeft ? $"\u200F{label}\u200F" : label;

    private void OnCaptureAsked()
    {
        Refresh();
        GuideIfNeeded();
    }

    internal void GuideIfNeeded()
    {
        // before macOS 27.3 it is a single switch, so there is nothing to guide through
        if (SystemPermissions.MacHasPerAppAccess && !CaptureGranted)
            GuideNeeded?.Invoke();
    }

    [RelayCommand]
    private void OpenCaptureSettings() => _ = SystemPermissions.Request(PermissionKind.Accessibility);

    public void Refresh()
    {
        var hadCapture = CaptureGranted;
        var wasMissing = AnyMissing;
        foreach (var item in Items)
        {
            item.IsWanted = item.Kind == PermissionKind.Microphone
                ? OperatingSystem.IsMacOS() && _microphoneWanted()
                : OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();
            item.State = SystemPermissions.State(item.Kind);
        }

        OnPropertyChanged(nameof(CaptureGranted));
        OnPropertyChanged(nameof(CaptureIsPartial));
        if (wasMissing != AnyMissing)
            OnPropertyChanged(nameof(AnyMissing));
        if (OperatingSystem.IsLinux())
            OnPropertyChanged(nameof(Explanation));

        if (AnyMissing)
            _timer.Start();
        else
            _timer.Stop();

        if (!hadCapture && CaptureGranted)
            CaptureBecameGranted?.Invoke();
    }

    private PermissionItem Item(PermissionKind kind) => Items.First(i => i.Kind == kind);
}
