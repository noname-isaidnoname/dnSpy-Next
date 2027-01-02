using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Extensions;

namespace DnSpy.App.Views;

/// <summary>Baseline-style Start Debugging dialog with environment variables and stop-at-entry.</summary>
public partial class DebugProgramDialog : Window
{
	private readonly IFileDialogService? _dialogs;

	public DebugProgramDialog()
		: this(new DebugProgramDialogViewModel(), null)
	{
	}

	public DebugProgramDialog(DebugProgramDialogViewModel viewModel, IFileDialogService? dialogs = null)
	{
		Localization.EnsureResources();
		InitializeComponent();
		ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
		_dialogs = dialogs;
		DataContext = ViewModel;
		BreakAtCombo.ItemsSource = DebugProgramDialogViewModel.BreakAtKinds;
		if (MonoBreakAtCombo is not null)
			MonoBreakAtCombo.ItemsSource = DebugProgramDialogViewModel.BreakAtKinds;
	}

	public DebugProgramDialogViewModel ViewModel { get; }
	public bool Accepted { get; private set; }
	public DapLaunchRequest? ResultRequest { get; private set; }

	public bool TryAccept()
	{
		if (!ViewModel.TryBuildRequest(out var request, out _))
			return false;
		ResultRequest = request;
		Accepted = true;
		Close(true);
		return true;
	}

	private async void BrowseProgram_Click(object? sender, RoutedEventArgs e)
	{
		if (_dialogs is null)
			return;
		try
		{
			var files = await _dialogs.OpenAssembliesAsync();
			if (files is { Length: > 0 } && !string.IsNullOrWhiteSpace(files[0]))
				ViewModel.ProgramPath = files[0];
		}
		catch
		{
			// Picker failures leave the current path untouched.
		}
	}

	private async void BrowseWorkingDirectory_Click(object? sender, RoutedEventArgs e)
	{
		if (_dialogs is null)
			return;
		try
		{
			string? suggested = Directory.Exists(ViewModel.WorkingDirectory) ? ViewModel.WorkingDirectory : null;
			var folder = await _dialogs.PickFolderAsync(Localization.T("Working Directory"), suggested);
			if (!string.IsNullOrWhiteSpace(folder))
				ViewModel.WorkingDirectory = folder!;
		}
		catch
		{
			// Picker failures leave the current path untouched.
		}
	}

	private async void BrowseMono_Click(object? sender, RoutedEventArgs e)
	{
		if (_dialogs is null)
			return;
		try
		{
			var files = await _dialogs.OpenAssembliesAsync();
			if (files is { Length: > 0 } && !string.IsNullOrWhiteSpace(files[0]))
				ViewModel.MonoExecutablePath = files[0];
		}
		catch
		{
			// Picker failures leave the current path untouched.
		}
	}

	private async void BrowseHost_Click(object? sender, RoutedEventArgs e)
	{
		if (_dialogs is null)
			return;
		try
		{
			var files = await _dialogs.OpenAssembliesAsync();
			if (files is { Length: > 0 } && !string.IsNullOrWhiteSpace(files[0]))
				ViewModel.HostPath = files[0];
		}
		catch
		{
			// Picker failures leave the current host path untouched.
		}
	}

	private async void EditEnvironment_Click(object? sender, RoutedEventArgs e)
	{
		try
		{
			var dialog = new EditEnvironmentDialog(ViewModel.Environment);
			bool accepted = await dialog.ShowDialog<bool>(this);
			if (accepted && dialog.Result is not null)
			{
				ViewModel.Environment.CopyFrom(dialog.Result);
				ViewModel.Validate();
			}
		}
		catch
		{
			// Environment edits are best effort if the dialog fails to show.
		}
	}

	private void Start_Click(object? sender, RoutedEventArgs e) => TryAccept();

	private void Cancel_Click(object? sender, RoutedEventArgs e)
	{
		Accepted = false;
		Close(false);
	}
}
