using Lapsus.Licensing;
using Lapsus.Startup;
using System;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;

namespace Lapsus.Updates;

public enum UpdateCheckResult
{

    Ready,

    UpToDate,

    NotSupported
}

public sealed class AppUpdater
{

    private readonly UpdateManager? _manager = TryCreate();

    private UpdateInfo? _pending;

    public static bool CanSelfUpdate => !PackageIdentity.IsPackaged && !OperatingSystem.IsLinux();

    private static UpdateManager? TryCreate()
    {
        if (!CanSelfUpdate)
            return null;

        try
        {

            return new UpdateManager(new GithubSource(LicenseLinks.Repo, null, false));
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public event EventHandler? UpdateReadyToInstall;

    public string? PendingVersion => _pending?.TargetFullRelease.Version.ToString();

    public async Task<bool> CheckSilentlyAsync()
    {
        try
        {
            await CheckNowAsync().ConfigureAwait(true);
            return true;
        }
        catch (Exception ex)
        {

            CrashLog.Log(ex, "update check");
            return false;
        }
    }

    private Task<UpdateCheckResult>? _check;
    public event Action<int?>? DownloadProgress;
    public Task<UpdateCheckResult> CheckNowAsync() =>
        _check is { IsCompleted: false } running ? running : _check = CheckCoreAsync();

    private async Task<UpdateCheckResult> CheckCoreAsync()
    {

        if (_manager is not { IsInstalled: true } manager)
            return UpdateCheckResult.NotSupported;

        if (_pending is not null)
            return UpdateCheckResult.Ready;

        var update = await manager.CheckForUpdatesAsync().ConfigureAwait(true);
        if (update is null)
            return UpdateCheckResult.UpToDate;

        try
        {
            await manager.DownloadUpdatesAsync(update, p => DownloadProgress?.Invoke(p)).ConfigureAwait(true);
        }
        finally
        {
            DownloadProgress?.Invoke(null);
        }
        _pending = update;
        UpdateReadyToInstall?.Invoke(this, EventArgs.Empty);
        return UpdateCheckResult.Ready;
    }

    public void ApplyAndRestart()
    {
        if (_pending is { } update && _manager is { } manager)
            manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
    }
}
