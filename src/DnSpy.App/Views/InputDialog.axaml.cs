using DnSpy.App.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DnSpy.App.Views;

/// <summary>Small modal prompt used for rename, script arguments, PIDs and similar single-field input.</summary>
public partial class InputDialog : Window
{
    public InputDialog()
    {
        InitializeComponent();
    }

    public InputDialog(string title, string message, string initialValue = "", string? placeholder = null)
        : this()
    {
        Title = title;
        HeadingText.Text = title;
        MessageText.Text = message;
        ValueBox.Text = initialValue;
        if (placeholder is not null)
            ValueBox.PlaceholderText = placeholder;
        Opened += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
    }

    private void Ok_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ValueBox.Text) && !string.IsNullOrWhiteSpace(MessageText.Text) &&
            (MessageText.Text.Contains("New name", StringComparison.OrdinalIgnoreCase) || MessageText.Text.Contains(Localization.T("New name"), StringComparison.OrdinalIgnoreCase)))
        {
            ErrorText.Text = Localization.T("Please enter a value.");
            ErrorText.IsVisible = true;
            return;
        }
        Close(ValueBox.Text ?? "");
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
