using Avalonia.Controls;

namespace Lapsus.Views;

public partial class OnboardingWindow : Window
{
    public OnboardingWindow()
    {
        InitializeComponent();
        UiScale.Attach(this);
    }
}
