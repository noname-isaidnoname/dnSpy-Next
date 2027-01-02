using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using System.Globalization;
using Avalonia.Interactivity;
using DnSpy.App.Services;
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
		Localization.EnsureResources();
		InitializeComponent();
		DataContext = ViewModel;
		LocalizeContextMenus();
		Opened += (_, _) => LocalizeContextMenus();
		CultureService.Changed += OnCultureChanged;
		Closed += (_, _) =>
		{
			CultureService.Changed -= OnCultureChanged;
			_viewModel.Dispose();
		};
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

	private void OnCultureChanged(object? sender, EventArgs e) => LocalizeContextMenus();

	private void LocalizeContextMenus()
	{
		if (ModulesList?.ContextMenu is { } menu)
			LocalizeMenuItems(menu.Items);
	}

	private static void LocalizeMenuItems(Avalonia.Controls.ItemCollection items)
	{
		foreach (var item in items.OfType<MenuItem>())
		{
			if (item.Tag is string spec && spec.Length > 0)
			{
				var parts = spec.Split('|');
				item.Header = Localization.KeyText(parts[0], parts[0]);
				if (parts.Length > 1)
					ToolTip.SetTip(item, Localization.KeyText(parts[1], parts[1]));
			}
			if (item.Items.Count > 0)
				LocalizeMenuItems(item.Items);
		}
	}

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
		ViewModel.StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Loaded {0} module(s) into the workspace."), count);
	}

	private async void SaveModule_Click(object? sender, RoutedEventArgs e) => ViewModel.StatusText = await ViewModel.SaveModuleAsync(GetModuleRow(sender));

	private async void OpenModuleFromMemory_Click(object? sender, RoutedEventArgs e) => ViewModel.StatusText = await ViewModel.OpenModuleFromMemoryAsync(GetModuleRow(sender));

	private async void ShowInMemory_Click(object? sender, RoutedEventArgs e) => ViewModel.StatusText = await ViewModel.ShowInMemoryAsync(ViewModel.SelectedItem);

	private async void ShowInMemoryMenu_Click(object? sender, RoutedEventArgs e)
	{
		int windowIndex = 0;
		if (sender is MenuItem { CommandParameter: string tag } && int.TryParse(tag, out int parsed))
			windowIndex = Math.Clamp(parsed, 0, 3);
		ViewModel.StatusText = await ViewModel.ShowInMemoryAsync(ViewModel.SelectedItem, windowIndex);
	}

	private void ModulesList_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		LocalizeContextMenus();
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
			var dialog = new MessageDialog(Localization.T("Search Help"), ViewModel.SearchHelpText);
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
			ViewModel.StatusText = Localization.T("Workspace file dialogs are not available in this window.");
			return;
		}
		try
		{
			var files = await main.Dialogs.PickFilesAsync(Localization.T("Import Module Breakpoints"));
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
			ViewModel.StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Imported {0} module breakpoint(s)."), count);
		}
		catch (Exception ex)
		{
			ViewModel.StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Import failed: {0}"), ex.Message);
		}
	}

	private async void ExportModuleBreakpoints_Click(object? sender, RoutedEventArgs e)
	{
		var main = ViewModel.Main;
		if (main is null)
		{
			ViewModel.StatusText = Localization.T("Workspace file dialogs are not available in this window.");
			return;
		}
		try
		{
			string? path = await main.Dialogs.PickSaveFileAsync(Localization.T("Export Module Breakpoints"), "ModuleBreakpoints.xml", ".xml");
			if (string.IsNullOrWhiteSpace(path))
				return;
			string xml = DebugBreakpointXml.SerializeModuleBreakpoints(ViewModel.ModuleBreakpoints.ExportSaved());
			await File.WriteAllTextAsync(path, xml);
			ViewModel.StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Exported {0} module breakpoint(s) to {1}."), ViewModel.ModuleBreakpoints.ExportSaved().Count, path);
		}
		catch (Exception ex)
		{
			ViewModel.StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Export failed: {0}"), ex.Message);
		}
	}

	private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
