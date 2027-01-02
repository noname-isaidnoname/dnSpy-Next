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

    private readonly Func<string, string?>? _verifier;

    public InputDialog(string title, string message, string initialValue = "", string? placeholder = null, Func<string, string?>? verifier = null)
        : this()
    {
        _verifier = verifier;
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
        var value = ValueBox.Text ?? "";
        if (_verifier is not null)
        {
            string? error = null;
            try { error = _verifier(value); } catch (Exception ex) { error = ex.Message; }
            if (!string.IsNullOrEmpty(error))
            {
                ErrorText.Text = error;
                ErrorText.IsVisible = true;
                return;
            }
        }
        if (string.IsNullOrWhiteSpace(value) && !string.IsNullOrWhiteSpace(MessageText.Text) &&
            (MessageText.Text.Contains("New name", StringComparison.OrdinalIgnoreCase) ||
             MessageText.Text.Contains(Localization.T("New name"), StringComparison.OrdinalIgnoreCase)))
        {
            ErrorText.Text = Localization.T("Please enter a value.");
            ErrorText.IsVisible = true;
            return;
        }
        Close(value);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
