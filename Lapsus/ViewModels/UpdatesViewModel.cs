using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lapsus.Licensing;
using Lapsus.Localization;
using Lapsus.Updates;
using System;
using System.Threading.Tasks;

namespace Lapsus.ViewModels;

public sealed partial class UpdatesViewModel : ObservableObject
{
    private readonly AppUpdater _updater;
    private readonly Action<string> _report;

    public UpdatesViewModel(AppUpdater updater, Action<string> report)
    {
        _updater = updater;
        _report = report;
        _updater.UpdateReadyToInstall += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            UpdateAvailable = true;
            UpdateVersion = _updater.PendingVersion;
        });
        _updater.DownloadProgress += p => Dispatcher.UIThread.Post(() => DownloadPercent = p);
    }

    private static Localizer L => Localizer.Instance;

    public bool CanSelfUpdate => AppUpdater.CanSelfUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBanner), nameof(ShowPill), nameof(BannerText), nameof(ShowCheckLink))]
    private bool _updateAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BannerText))]
    private string? _updateVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateLabel))]
    private bool _isCheckingForUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateLabel))]
    private bool _upToDate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateLabel))]
    private int? _downloadPercent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBanner), nameof(ShowPill))]
    private bool _bannerDismissed;

    public string UpdateLabel =>
        DownloadPercent is { } percent ? $"{L["Update_Checking"]} {percent}%"
        : IsCheckingForUpdate ? L["Update_Checking"]
        : UpToDate ? L["Update_UpToDate"]
        : L["Update_CheckTooltip"];

    public bool ShowCheckLink => CanSelfUpdate && !UpdateAvailable;

    public bool ShowBanner => UpdateAvailable && !BannerDismissed;
    public bool ShowPill => UpdateAvailable && BannerDismissed;

    public string BannerText => L.Format("Notify_UpdateReadyTitle", UpdateVersion ?? "");

    [RelayCommand]
    private void DismissBanner() => BannerDismissed = true;

    [RelayCommand]
    private void OpenReleaseNotes() => LicenseViewModel.OpenLink(UpdateVersion is { } version
        ? $"{LicenseLinks.Repo}/releases/tag/v{version}"
        : $"{LicenseLinks.Repo}/releases/latest");

    [RelayCommand]
    private async Task CheckOrInstallUpdateAsync()
    {
        if (UpdateAvailable)
        {
            _updater.ApplyAndRestart();
            return;
        }

        if (IsCheckingForUpdate)
            return;

        IsCheckingForUpdate = true;
        try
        {
            switch (await _updater.CheckNowAsync().ConfigureAwait(true))
            {
                case UpdateCheckResult.UpToDate:
                    UpToDate = true;
                    _report(L["Status_UpToDate"]);
                    break;
                case UpdateCheckResult.NotSupported:
                    _report(L["Status_UpdateNotSupported"]);
                    break;

            }
        }
        catch (Exception ex)
        {
            _report(L.Format("Status_UpdateCheckFailed", ex.Message));
        }
        finally
        {
            IsCheckingForUpdate = false;
        }
    }

    public void RefreshLabels()
    {
        OnPropertyChanged(nameof(UpdateLabel));
        OnPropertyChanged(nameof(BannerText));
    }
}
