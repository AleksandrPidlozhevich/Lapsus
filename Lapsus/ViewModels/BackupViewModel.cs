using CommunityToolkit.Mvvm.ComponentModel;
using Lapsus.Localization;
using Lapsus.Settings;
using Lapsus.Startup;
using System;

namespace Lapsus.ViewModels;

public sealed partial class BackupViewModel(SettingsStore store, AppSettings settings) : ObservableObject
{
    private static Localizer L => Localizer.Instance;

    public bool IsSupported => !OperatingSystem.IsMacOS() || !MacSandbox.IsSandboxed;

    [ObservableProperty] private string _status = "";

    public void Export(string path)
    {
        Status = L[store.Export(settings, path) ? "Backup_Exported" : "Backup_ExportFailed"];
    }

    public bool Import(string path)
    {
        var imported = store.Import(path, settings);
        Status = L[imported ? "Backup_Imported" : "Backup_ImportFailed"];
        return imported;
    }
}
