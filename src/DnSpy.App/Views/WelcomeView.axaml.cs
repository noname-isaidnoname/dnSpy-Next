using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace DnSpy.App.Views;

public partial class WelcomeView : UserControl
{
    public WelcomeView()
    {
        InitializeComponent();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
