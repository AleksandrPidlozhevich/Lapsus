using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Lapsus.Localization;
using Lapsus.ViewModels;
using System;

namespace Lapsus.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        _designWidth = Width;
        _designHeight = Height;
        ApplyThemedAssets();
        PinToViewport(GeneralScroll, GeneralList);
        PinToViewport(HotkeysScroll, HotkeysList);
        PinToViewport(AppsScroll, AppsList);
        PinToViewport(LibraryScroll, LibraryList);
        PinToViewport(AiScroll, AiList);
        PinToViewport(VoiceScroll, VoiceList);
        PinToViewport(StatsScroll, StatsList);
        PinToViewport(AppearanceScroll, AppearanceList);
        PinToViewport(LicenseScroll, LicenseList);

        KeyDown += (_, e) =>
        {

            var isMacCloseChord = OperatingSystem.IsMacOS()
                                  && e.Key == Key.W && e.KeyModifiers == KeyModifiers.Meta;
            if (e.Key != Key.Escape && !isMacCloseChord)
                return;

            e.Handled = true;
            Close();
        };
        if (Application.Current is { } app)
            app.ActualThemeVariantChanged += OnThemeChanged;
        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        UiScale.Changed += OnScaleChanged;
        SizeChanged += (_, _) => KeepOnScreen();
        Closed += (_, _) =>
        {
            UiScale.Changed -= OnScaleChanged;
            if (Application.Current is { } application)
                application.ActualThemeVariantChanged -= OnThemeChanged;
            Localizer.Instance.LanguageChanged -= OnLanguageChanged;
        };

        // A recording swallows key presses system-wide, so it ends as soon as the window stops being the active one.
        Deactivated += (_, _) => ViewModel?.CancelHotkeyRecording();
    }

    private readonly double _designWidth;
    private readonly double _designHeight;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ApplyScale();
        ViewModel?.OnWindowReopened();
    }

    private void ApplyScale()
    {
        var scale = UiScale.Current;
        var usableHeight = double.PositiveInfinity;
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is { } screen)
        {
            usableHeight = screen.WorkingArea.Height / screen.Scaling - 64;
            scale = Math.Min(scale, (screen.WorkingArea.Width / screen.Scaling - 48) / _designWidth);
        }

        Root.LayoutTransform = UiScale.Transform(scale);
        Width = _designWidth * scale;
        Height = Math.Min(_designHeight * scale, usableHeight);
    }

    private void KeepOnScreen()
    {
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen)
            return;

        var area = screen.WorkingArea;
        var frame = FrameSize ?? Bounds.Size;
        var width = (int)Math.Ceiling(frame.Width * screen.Scaling);
        var height = (int)Math.Ceiling(frame.Height * screen.Scaling);
        var x = Math.Clamp(Position.X, area.X, Math.Max(area.X, area.Right - width));
        var y = Math.Clamp(Position.Y, area.Y, Math.Max(area.Y, area.Bottom - height));
        if (x != Position.X || y != Position.Y)
            Position = new PixelPoint(x, y);
    }

    public void ShowLicensePage()
    {
        Tabs.SelectedIndex = Tabs.ItemCount - 1;
    }

    private SettingsViewModel? ViewModel => DataContext as SettingsViewModel;

    private void OnRunningAppsDropDownOpened(object? sender, EventArgs e)
    {
        ViewModel?.RefreshRunningApps();
    }

    private void OnTranslationAppsDropDownOpened(object? sender, EventArgs e)
    {
        ViewModel?.Translation?.RefreshRunningApps();
    }

    private AboutWindow? _about;

    private void OnAboutClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;

        if (_about is not null)
        {
            _about.Activate();
            return;
        }

        _about = new AboutWindow
        {
            DataContext = new AboutViewModel(viewModel.AppVersion, viewModel.License)
        };
        _about.Closed += (_, _) => _about = null;
        _about.Show(this);
    }

    private static readonly FilePickerFileType SettingsFile = new("JSON") { Patterns = ["*.json"] };

    private async void OnExportSettingsClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "lapsus-settings.json",
            DefaultExtension = "json",
            FileTypeChoices = [SettingsFile]
        });
        if (file?.TryGetLocalPath() is { } path)
            ViewModel?.Backup.Export(path);
    }

    private async void OnImportSettingsClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [SettingsFile]
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path && ViewModel?.Backup.Import(path) == true)
            (Application.Current as App)?.Restart();
    }

    private void OnShowIntroductionClick(object? sender, RoutedEventArgs e)
    {
        (Application.Current as App)?.ShowOnboarding();
    }
    private const double PageScrollBarGutter = 12;

    private static void PinToViewport(ScrollViewer scroll, Control content)
    {
        scroll.Margin = new Thickness(0, 0, -PageScrollBarGutter, 0);
        content.HorizontalAlignment = HorizontalAlignment.Left;
        scroll.SizeChanged += (_, e) =>
        {
            var inset = scroll.Padding.Left + scroll.Padding.Right
                        + content.Margin.Left + content.Margin.Right
                        + PageScrollBarGutter;
            var width = Math.Max(0, e.NewSize.Width - inset);
            if (double.IsNaN(content.Width) || Math.Abs(content.Width - width) > 0.5)
                content.Width = width;
        };
        FadeWhileMoreBelow(scroll);
    }

    private const double FadeHeight = 48;

    private static void FadeWhileMoreBelow(ScrollViewer scroll)
    {
        void Update()
        {
            var height = scroll.Bounds.Height;
            var more = scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y > 1;
            scroll.OpacityMask = more && height > FadeHeight * 2
                ? new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, height - FadeHeight, RelativeUnit.Absolute),
                    EndPoint = new RelativePoint(0, height, RelativeUnit.Absolute),
                    GradientStops = { new GradientStop(Colors.Black, 0), new GradientStop(Color.FromArgb(24, 0, 0, 0), 1) }
                }
                : null;
        }

        scroll.ScrollChanged += (_, _) => Update();
        scroll.SizeChanged += (_, _) => Update();
    }

    private void OnScaleChanged(object? sender, EventArgs e) => ApplyScale();

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        ApplyThemedAssets();
    }

    private void ApplyThemedAssets()
    {
        var variant = Application.Current?.ActualThemeVariant ?? ThemeVariant.Dark;
        AppLogo.Path = AppIcons.BannerPathForTheme(variant);
        Icon = AppIcons.CreateWindowIcon(AppIcons.PathForTheme(variant));
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {

        Dispatcher.UIThread.Post(() =>
        {
            var context = DataContext;
            DataContext = null;
            DataContext = context;
        });
    }
}
