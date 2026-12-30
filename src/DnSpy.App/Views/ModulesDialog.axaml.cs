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

	private async void OpenModuleFromMemory_Click(object? sender, RoutedEventArgs e) => ViewModel.StatusText = await ViewModel.OpenModuleFromMemoryAsync(GetModuleRow(sender));

	private async void ShowInMemory_Click(object? sender, RoutedEventArgs e) => ViewModel.StatusText = await ViewModel.ShowInMemoryAsync(ViewModel.SelectedItem);

	private async void ShowInMemoryMenu_Click(object? sender, RoutedEventArgs e)
	{
		int windowIndex = 0;
		if (sender is Control { Tag: string tag } && int.TryParse(tag, out int parsed))
			windowIndex = Math.Clamp(parsed, 0, 3);
		ViewModel.StatusText = await ViewModel.ShowInMemoryAsync(ViewModel.SelectedItem, windowIndex);
	}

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

	private async void ImportModuleBreakpoints_Click(object? sender, RoutedEventArgs e)
	{
		var main = ViewModel.Main;
		if (main is null)
		{
			ViewModel.StatusText = "Workspace file dialogs are not available in this window.";
			return;
		}
		try
		{
			var files = await main.Dialogs.PickFilesAsync("Import Module Breakpoints");
			if (files is null || files.Length == 0)
				return;
			int count = 0;
			foreach (string file in files)
			{
				if (!File.Exists(file))
					continue;
				var result = DebugBreakpointXml.Deserialize(await File.ReadAllTextAsync(file));
				count += ViewModel.ModuleBreakpoints.ImportSaved(result.ModuleBreakpoints);
				if (result.ModuleBreakpoints.Count == 0 && result.CodeBreakpoints.Count > 0)
					count += ViewModel.ModuleBreakpoints.ImportSaved(result.CodeBreakpoints.Select(b =>
					{
						var spec = b.ToSpec();
						return new SavedDebuggerModuleBreakpoint
						{
							NamePattern = Path.GetFileName(b.FilePath),
							PathPattern = null,
							Enabled = b.Enabled,
						};
					}).Where(s => !string.IsNullOrWhiteSpace(s.NamePattern)));
			}
			ViewModel.StatusText = $"Imported {count} module breakpoint(s).";
		}
		catch (Exception ex)
		{
			ViewModel.StatusText = $"Import failed: {ex.Message}";
		}
	}

	private async void ExportModuleBreakpoints_Click(object? sender, RoutedEventArgs e)
	{
		var main = ViewModel.Main;
		if (main is null)
		{
			ViewModel.StatusText = "Workspace file dialogs are not available in this window.";
			return;
		}
		try
		{
			string? path = await main.Dialogs.PickSaveFileAsync("Export Module Breakpoints", "ModuleBreakpoints.xml", ".xml");
			if (string.IsNullOrWhiteSpace(path))
				return;
			string xml = DebugBreakpointXml.SerializeModuleBreakpoints(ViewModel.ModuleBreakpoints.ExportSaved());
			await File.WriteAllTextAsync(path, xml);
			ViewModel.StatusText = $"Exported {ViewModel.ModuleBreakpoints.ExportSaved().Count} module breakpoint(s) to {path}.";
		}
		catch (Exception ex)
		{
			ViewModel.StatusText = $"Export failed: {ex.Message}";
		}
	}

	private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
