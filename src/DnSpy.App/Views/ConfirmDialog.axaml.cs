// Adapted from dnSpy AsmEditor (Copyright (C) 2014-2019 de4dot@gmail.com, GPLv3); rewritten for Avalonia/.NET 11.
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace DnSpy.App.Views;

/// <summary>Theme-aware Yes/No confirmation dialog used for destructive metadata operations.</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public ConfirmDialog(string title, string message)
        : this()
    {
        Title = title;
        HeadingText.Text = title;
        MessageText.Text = message;
        try
        {
            IconImage.Source = new Bitmap(AssetLoader.Open(new Uri("avares://dnSpy/Assets/Icons/StatusWarning.16.16.png")));
        }
        catch
        {
            IconImage.IsVisible = false;
        }
    }

    public string TitleText => HeadingText.Text ?? "";
    public string Message => MessageText.Text ?? "";

    public void Confirm() => Close(true);

    private void Yes_Click(object? sender, RoutedEventArgs e) => Close(true);
    private void No_Click(object? sender, RoutedEventArgs e) => Close(false);
}
