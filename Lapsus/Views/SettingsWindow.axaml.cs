using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Lapsus.Localization;
using Lapsus.ViewModels;
using System;
using System.Linq;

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
        GlideSegmentPills();
        Tabs.TemplateApplied += (_, e) =>
        {
            _indicator = e.NameScope.Find<Border>("PART_Indicator");
            if (e.NameScope.Find<ScrollViewer>("PART_SectionsScroll") is { } sections)
                FadeWhileMoreBelow(sections);
            if (e.NameScope.Find<TextBox>("PART_Search") is { } search)
                search.TextChanged += (_, _) => FilterSections(search);
        };
        // "Saved" shows only for the user's own change, not for saves the app makes in the background.
        AddHandler(PointerReleasedEvent, (_, _) => _lastInput = DateTime.UtcNow, RoutingStrategies.Tunnel, true);
        AddHandler(KeyUpEvent, (_, _) => _lastInput = DateTime.UtcNow, RoutingStrategies.Tunnel, true);
        Tabs.LayoutUpdated += (_, _) => MoveIndicator();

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
            if (ViewModel is { } viewModel)
                viewModel.SettingsSaved -= OnSettingsSaved;
        };

        Deactivated += (_, _) => ViewModel?.CancelHotkeyRecording();
    }

    private readonly double _designWidth;
    private readonly double _designHeight;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ApplyScale();
        ViewModel?.OnWindowReopened();
        if (ViewModel is { } viewModel)
        {
            // Opened comes again each time the hidden window is shown.
            viewModel.SettingsSaved -= OnSettingsSaved;
            viewModel.SettingsSaved += OnSettingsSaved;
        }
    }

    private DateTime _lastInput;

    private void OnSettingsSaved() => Dispatcher.UIThread.Post(() =>
    {
        if (IsActive && DateTime.UtcNow - _lastInput < TimeSpan.FromSeconds(1.5))
            ViewModel?.FlashSaved();
    });

    // Keeps only the sections whose words contain the query and opens the first of them.
    private void FilterSections(TextBox search)
    {
        var query = search.Text?.Trim() ?? "";
        var sections = Tabs.Items.OfType<TabItem>().ToList();
        var found = query.Length == 0
            ? sections
            : sections.Where(s => s.IsVisible && Mentions(s, query)).ToList();

        search.Classes.Set("nomatch", found.Count == 0);
        foreach (var section in sections)
            section.Classes.Set("filteredOut", found.Count > 0 && !found.Contains(section));
        if (found.Count > 0 && !found.Contains(Tabs.SelectedItem))
            Tabs.SelectedItem = found[0];
    }

    private static bool Mentions(TabItem section, string query) =>
        section.GetLogicalDescendants().Prepend(section).Any(node => node switch
        {
            TextBlock text => Contains(text.Text, query),
            ContentControl { Content: string content } => Contains(content, query),
            TextBox box => Contains(box.PlaceholderText, query),
            _ => false
        });

    private static bool Contains(string? text, string query) =>
        text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;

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
        // Only taller: the layout is designed for this width, a taller window just scrolls less.
        MinWidth = MaxWidth = Width;
        MinHeight = Height;
        MaxHeight = double.IsFinite(usableHeight) ? Math.Max(usableHeight, Height) : double.PositiveInfinity;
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

    // Each switch track gets one raised pill behind its options that slides to the checked one.
    private void GlideSegmentPills()
    {
        foreach (var track in this.GetLogicalDescendants().OfType<Border>().Where(b => b.Classes.Contains("track")).ToList())
        {
            if (track.Child is not Panel options)
                continue;
            var pill = new Border
            {
                Classes = { "pill" },
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                RenderTransform = new TranslateTransform()
            };
            track.Child = null;
            track.Child = new Panel { Children = { pill, options } };

            options.LayoutUpdated += (_, _) => PlacePill(pill, options);
            foreach (var option in options.Children.OfType<ToggleButton>())
                option.IsCheckedChanged += (_, _) => Dispatcher.UIThread.Post(() => PlacePill(pill, options));
        }
    }

    private static void PlacePill(Border pill, Panel options)
    {
        var on = options.Children.OfType<ToggleButton>().FirstOrDefault(o => o.IsChecked == true);
        pill.IsVisible = on is not null;
        if (on is null || on.Bounds.Width <= 0 || pill.RenderTransform is not TranslateTransform shift)
            return;
        if (shift.X == on.Bounds.X && pill.Width == on.Bounds.Width && pill.Height == on.Bounds.Height)
            return;

        shift.X = on.Bounds.X;
        pill.Width = on.Bounds.Width;
        pill.Height = on.Bounds.Height;
        // Added after the first placement, so a page opens with its pills already in place.
        if (shift.Transitions is null)
        {
            var glide = TimeSpan.FromMilliseconds(220);
            var ease = new Avalonia.Animation.Easings.CubicEaseOut();
            shift.Transitions = new Transitions { new DoubleTransition { Property = TranslateTransform.XProperty, Duration = glide, Easing = ease } };
            pill.Transitions = new Transitions { new DoubleTransition { Property = WidthProperty, Duration = glide, Easing = ease } };
        }
    }

    private Border? _indicator;

    private void MoveIndicator()
    {
        if (_indicator is not { Parent: Visual host, RenderTransform: TranslateTransform shift }
            || Tabs.ContainerFromIndex(Tabs.SelectedIndex) is not Control item
            || item.TranslatePoint(default, host) is not { } at)
            return;

        _indicator.IsVisible = item.IsVisible;
        if (shift.Y == at.Y && _indicator.Height == item.Bounds.Height)
            return;

        _indicator.Height = item.Bounds.Height;
        shift.Y = at.Y;
        // Added after the first placement, so the window opens with the highlight already in place.
        shift.Transitions ??= new Transitions
        {
            new DoubleTransition
            {
                Property = TranslateTransform.YProperty,
                Duration = TimeSpan.FromMilliseconds(220),
                Easing = new Avalonia.Animation.Easings.CubicEaseOut()
            }
        };
    }

    private void OnAddModelClick(object? sender, RoutedEventArgs e) => AiTab.IsSelected = true;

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
        // Keep the XAML top/bottom margin so the page lines up with the sidebar.
        scroll.Margin = new Thickness(0, scroll.Margin.Top, -PageScrollBarGutter, scroll.Margin.Bottom);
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
