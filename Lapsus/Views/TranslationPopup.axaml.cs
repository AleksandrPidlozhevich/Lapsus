using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Lapsus.Input;
using Lapsus.Localization;
using System;

namespace Lapsus.Views;

public partial class TranslationPopup : Window
{
    private readonly SelectableTextBlock _translation;
    private readonly DispatcherTimer _autoClose = new();

    private static TranslationPopup? _current;

    public TranslationPopup()
    {
        AvaloniaXamlLoader.Load(this);
        _translation = this.FindControl<SelectableTextBlock>("TranslationText")!;
        var copy = this.FindControl<Button>("CopyButton")!;
        copy.Content = Localizer.Instance["Translation_Copy"];
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard)
                await clipboard.SetTextAsync(_translation.Text ?? "");
            Close();
        };
        this.FindControl<Button>("CloseButton")!.Click += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
        Deactivated += (_, _) => Close();
        _autoClose.Tick += (_, _) => Close();
        PointerEntered += (_, _) => _autoClose.Stop();
        PointerExited += (_, _) => _autoClose.Start();
        Closed += (_, _) =>
        {
            _autoClose.Stop();
            if (_current == this)
                _current = null;
        };
    }

    public static TranslationPopup ShowNearPointer(string translation)
    {
        _current?.Close();
        var popup = _current = new TranslationPopup();
        popup._translation.Text = translation;
        popup._autoClose.Interval = TimeSpan.FromSeconds(Math.Clamp(6 + translation.Length / 20.0, 6, 60));
        popup._autoClose.Start();
        if (PointerAnchor.Read() is { } at)
        {
            popup.Position = new PixelPoint(at.Left + 12, at.Bottom + 8);
            // on Opened SizeToContent has not shrunk the window yet, so place it again once it has its real size
            popup.Opened += (_, _) => Place();
            popup.SizeChanged += (_, _) => Place();

            void Place()
            {
                var screen = popup.Screens.ScreenFromPoint(new PixelPoint(at.Left, at.Top)) ?? popup.Screens.Primary;
                var area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
                var size = PixelSize.FromSize(popup.Bounds.Size, popup.RenderScaling);
                var x = Math.Clamp(at.Left + 12, area.X, Math.Max(area.X, area.Right - size.Width));
                var y = at.Bottom + 8 + size.Height > area.Bottom ? at.Top - 8 - size.Height : at.Bottom + 8;
                popup.Position = new PixelPoint(x, Math.Max(area.Y, y));
            }
        }
        popup.Show();
        popup.Activate();
        return popup;
    }
}
