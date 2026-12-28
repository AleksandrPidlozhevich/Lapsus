using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Lapsus.Neural;
using Lapsus.Speech;
using Lapsus.Startup;
using System;
using System.Runtime.Versioning;
using Velopack;

namespace Lapsus;

internal sealed class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        CrashLog.Install();

        // before Velopack, which may apply an update at start
        if (args is [LlamaWorker.Arg or SpeechWorker.Arg or CorrectionWorker.Arg])
        {
            if (OperatingSystem.IsWindows())
                VcRuntime.Load();
            if (args[0] == SpeechWorker.Arg)
                SpeechWorker.Run();
            else if (args[0] == CorrectionWorker.Arg)
                CorrectionWorker.Run();
            else
                LlamaWorker.Run();
            return 0;
        }

        // before the mutex: Velopack re-invokes this exe with hook args
        var velopack = VelopackApp.Build();

        if (OperatingSystem.IsWindows())
            ClearAutostartOnUninstall(velopack);

        velopack.Run();

        using var instance = SingleInstance.TryAcquire(Array.IndexOf(args, SingleInstance.RestartArg) >= 0);
        if (instance is null)
            return 0;

        if (OperatingSystem.IsWindows())
            VcRuntime.Load();

        CrashLog.BeginSession(typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "?");

        try
        {
            return BuildAvaloniaApp()
                .AfterSetup(_ =>
                {

                    if (OperatingSystem.IsMacOS())
                        MacOsDockVisibility.HideFromDock();

                    if (Application.Current is App app)
                        app.AttachSingleInstance(instance);
                })
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {

            ShutdownGuard.Arm();
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ClearAutostartOnUninstall(VelopackApp velopack)
        => velopack.OnBeforeUninstallFastCallback(_ => new WindowsStartupRegistration().SetEnabled(false));

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Metal can leave a blank strip after SizeToContent resizes (AvaloniaUI/Avalonia#22424)
            .With(new AvaloniaNativePlatformOptions
            {
                RenderingMode = [AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Software]
            })
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithBrandFonts()
            .LogToTrace();
}

internal static class BrandFonts
{
    private const string Collection = "fonts:Lapsus";

    private sealed class LapsusFontCollection() : EmbeddedFontCollection(
        new Uri(Collection, UriKind.Absolute),
        new Uri("avares://Lapsus/Assets/Fonts", UriKind.Absolute));

    public static AppBuilder WithBrandFonts(this AppBuilder builder)
        => builder
            .ConfigureFonts(fonts => fonts.AddFontCollection(new LapsusFontCollection()))
            .With(new FontManagerOptions
            {
                DefaultFamilyName = $"{Collection}#IBM Plex Sans",

                FontFallbacks =
                [
                    new FontFallback { FontFamily = new FontFamily($"{Collection}#IBM Plex Sans Hebrew") },
                    new FontFallback { FontFamily = new FontFamily($"{Collection}#IBM Plex Sans Arabic") },
                    new FontFallback { FontFamily = new FontFamily($"{Collection}#Noto Sans Georgian") },
                    new FontFallback { FontFamily = new FontFamily($"{Collection}#Noto Sans Armenian") },
                ],
            });
}
