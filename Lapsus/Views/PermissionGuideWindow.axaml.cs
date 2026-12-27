using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Lapsus.ViewModels;
using System;

namespace Lapsus.Views;

public partial class PermissionGuideWindow : Window
{
    private static readonly TimeSpan DoneShownFor = TimeSpan.FromSeconds(12);

    public PermissionGuideWindow()
    {
        InitializeComponent();
        UiScale.Attach(this);
        Opened += (_, _) => MoveToCorner();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not PermissionsViewModel permissions)
            return;

        void CloseSoon() => DispatcherTimer.RunOnce(Close, DoneShownFor);
        permissions.CaptureBecameGranted += CloseSoon;
        Closed += (_, _) => permissions.CaptureBecameGranted -= CloseSoon;
    }

    // System Settings opens near the middle, so the corner keeps both in view
    private void MoveToCorner()
    {
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen)
            return;

        var size = PixelSize.FromSize(FrameSize ?? ClientSize, screen.Scaling);
        var margin = (int)(16 * screen.Scaling);
        Position = new PixelPoint(
            screen.WorkingArea.Right - size.Width - margin,
            screen.WorkingArea.Bottom - size.Height - margin);
    }
}
