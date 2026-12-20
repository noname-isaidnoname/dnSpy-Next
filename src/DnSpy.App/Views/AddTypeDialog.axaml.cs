using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>
/// Baseline-style Add Type dialog shown before opening the Edit Code window for
/// Add Class / Add Type (C#). Accepting raises <see cref="Accepted"/> with the validated options.
/// </summary>
public partial class AddTypeDialog : Window
{
    public AddTypeDialog()
        : this(new AddTypeDialogViewModel())
    {
    }

    public AddTypeDialog(AddTypeDialogViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        Opened += (_, _) =>
        {
            if (string.IsNullOrEmpty(ViewModel.Name))
                NameBox.Focus();
            else
                NameBox.SelectAll();
        };
    }

    public AddTypeDialogViewModel ViewModel { get; }
    public bool AcceptedByUser { get; private set; }

    public event EventHandler? Accepted;

    /// <summary>Validates and accepts the dialog (returns false and keeps it open on validation errors).</summary>
    public bool Accept()
    {
        ViewModel.Revalidate();
        if (ViewModel.HasError)
            return false;
        AcceptedByUser = true;
        Accepted?.Invoke(this, EventArgs.Empty);
        Close();
        return true;
    }

    public void Cancel() => Close();

    private void Ok_Click(object? sender, RoutedEventArgs e) => Accept();

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Cancel();
}
