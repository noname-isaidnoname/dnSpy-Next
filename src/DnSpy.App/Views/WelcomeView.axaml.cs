using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using DnSpy.App.Services;

namespace DnSpy.App.Views;

public partial class WelcomeView : UserControl
{
    public WelcomeView()
    {
        Localization.EnsureResources();
        InitializeComponent();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
