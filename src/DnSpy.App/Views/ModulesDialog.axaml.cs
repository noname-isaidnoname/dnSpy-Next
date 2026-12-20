using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;
using DnSpy.Extensions;

namespace DnSpy.App.Views;

/// <summary>Modules window populated from DAP module events (netcoredbg has no DAP modules request).</summary>
public partial class ModulesDialog : Window
{
	private readonly ModulesDialogViewModel _viewModel;

	public ModulesDialog()
		: this(new ModulesDialogViewModel(null, subscribe: false))
	{
	}

	public ModulesDialog(ModulesDialogViewModel viewModel)
	{
		_viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
		ViewModel = _viewModel;
		InitializeComponent();
		DataContext = ViewModel;
		Closed += (_, _) => _viewModel.Dispose();
	}

	public ModulesDialog(IDapModuleDebuggerService? service)
		: this(new ModulesDialogViewModel(service))
	{
	}

	public ModulesDialogViewModel ViewModel { get; }

	private async void SearchHelp_Click(object? sender, RoutedEventArgs e)
	{
		try
		{
			var dialog = new MessageDialog("Search Help", ViewModel.SearchHelpText);
			await dialog.ShowDialog(this);
		}
		catch
		{
			// Help display failures are non-fatal.
		}
	}

	private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
