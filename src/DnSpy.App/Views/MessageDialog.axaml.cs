using DnSpy.App.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Media;

namespace DnSpy.App.Views;

public partial class MessageDialog : Window
{
    public MessageDialog()
    {
        InitializeComponent();
    }

    public MessageDialog(string title, string message, bool isError = false, bool confirm = false)
        : this()
    {
        Title = title;
        HeadingText.Text = title;
        MessageText.Text = message;
        CancelButton.IsVisible = confirm;
        OkButton.Content = confirm ? Localization.T("Continue") : Localization.T("OK");
        IconImage.Source = LoadIcon(isError ? "StatusError" : confirm ? "StatusWarning" : "StatusInformation");
        IconImage.IsVisible = IconImage.Source is not null;
    }

    private static Bitmap? LoadIcon(string name)
    {
        try
        {
            return new Bitmap(AssetLoader.Open(new Uri($"avares://dnSpy/Assets/Icons/{name}.16.16.png")));
        }
        catch
        {
            return null;
        }
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) => Close(true);
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
