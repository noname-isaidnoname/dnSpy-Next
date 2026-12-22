using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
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

	public ModulesDialog(IDapModuleDebuggerService? service, MainWindowViewModel? main, ModuleBreakpointsViewModel? moduleBreakpoints = null)
		: this(new ModulesDialogViewModel(service, subscribe: true, main, moduleBreakpoints))
	{
	}

	public ModulesDialogViewModel ViewModel { get; }

	private ModuleRowViewModel? GetModuleRow(object? sender) =>
		(sender as Control)?.DataContext as ModuleRowViewModel ?? ViewModel.SelectedItem;

	private async Task CopyTextAsync(string? text)
	{
		if (string.IsNullOrEmpty(text))
			return;
		try
		{
			var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
			if (clipboard is not null)
				await clipboard.SetTextAsync(text);
		}
		catch
		{
		}
	}

	private async void CopyModule_Click(object? sender, RoutedEventArgs e)
	{
		var row = GetModuleRow(sender);
		await CopyTextAsync(ViewModel.GetCopyText(row));
	}

	private async void CopyAllModules_Click(object? sender, RoutedEventArgs e) => await CopyTextAsync(ViewModel.GetAllText());

	private async void CopyFilename_Click(object? sender, RoutedEventArgs e) => await CopyTextAsync(ViewModel.GetCopyFilenameText(GetModuleRow(sender)));

	private void SelectAllModules_Click(object? sender, RoutedEventArgs e) => ModulesList?.SelectAll();

	private void OpenFolder_Click(object? sender, RoutedEventArgs e) => ViewModel.StatusText = ViewModel.OpenContainingFolder(GetModuleRow(sender));

	private async void GoToModule_Click(object? sender, RoutedEventArgs e) => ViewModel.StatusText = await ViewModel.GoToModuleAsync(GetModuleRow(sender));

	private async void LoadModule_Click(object? sender, RoutedEventArgs e) => ViewModel.StatusText = await ViewModel.LoadModuleAsync(GetModuleRow(sender));

	private async void LoadAllModules_Click(object? sender, RoutedEventArgs e)
	{
		int count = await ViewModel.LoadAllAsync();
		ViewModel.StatusText = $"Loaded {count} module(s) into the workspace.";
	}

	private async void SaveModule_Click(object? sender, RoutedEventArgs e) => ViewModel.StatusText = await ViewModel.SaveModuleAsync(GetModuleRow(sender));

	private void ModulesList_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if ((e.Source as Control)?.DataContext is ModuleRowViewModel row)
			ViewModel.SelectedItem = row;
	}

	private void ModulesList_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (ViewModel.SelectedItem is { } row)
			ViewModel.StatusText = ViewModel.OpenContainingFolder(row);
	}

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
