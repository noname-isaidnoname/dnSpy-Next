using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>
/// Baseline-style Export to Project dialog. Shown non-modally (Show/ShowDialog) and testable via
/// the public <see cref="ViewModel"/> and <see cref="ExportAsync"/> method.
/// </summary>
public partial class ExportToProjectDialog : Window
{
    public ExportToProjectDialog()
    {
        InitializeComponent();
        Closed += (_, _) =>
        {
            if (ViewModel?.IsExporting == true)
                ViewModel.Cancel();
        };
    }

    public ExportToProjectDialog(ExportToProjectViewModel viewModel) : this()
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = viewModel;
        Opened += (_, _) =>
        {
            FolderBox?.Focus();
            FolderBox?.SelectAll();
        };
    }

    public ExportToProjectViewModel? ViewModel { get; }

    /// <summary>Runs the export; closes the dialog automatically only when there are no errors and no warnings.</summary>
    public async Task<ProjectExportResult?> ExportAsync(CancellationToken cancellationToken = default)
    {
        if (ViewModel is null)
            return null;
        var result = await ViewModel.ExportAsync(cancellationToken);
        if (result is not null && ViewModel.ShouldAutoClose && IsVisible)
            Close(true);
        return result;
    }

    private async void BrowseFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
            await ViewModel.PickDestDirAsync();
    }

    private void NewGuid_Click(object? sender, RoutedEventArgs e) => ViewModel?.GenerateNewProjectGuid();

    private async void Export_Click(object? sender, RoutedEventArgs e) => await ExportAsync();

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.Cancel();
        Close(false);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close(false);
}
