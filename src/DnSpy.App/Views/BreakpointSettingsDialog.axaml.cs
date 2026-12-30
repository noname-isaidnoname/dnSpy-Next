using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Extensions;

namespace DnSpy.App.Views;

/// <summary>
/// Baseline-style breakpoint settings dialog: enabled state, condition, hit count and tracepoint
/// message with live validation. Used both to edit existing breakpoints and create new ones.
/// </summary>
public partial class BreakpointSettingsDialog : Window
{
	private readonly IFileDialogService? _dialogs;

	public BreakpointSettingsDialog()
		: this(BreakpointSettingsViewModel.ForNew(""), null)
	{
	}

	public BreakpointSettingsDialog(BreakpointSettingsViewModel viewModel, IFileDialogService? dialogs = null)
	{
		_viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
		_dialogs = dialogs;
		Localization.EnsureResources();
		InitializeComponent();
		ViewModel = _viewModel;
		DataContext = ViewModel;
		Title = Localization.T("Breakpoint Settings");
		HeadingText.Text = Title;
		HitCountKindCombo.ItemsSource = BreakpointSettingsViewModel.HitCountKinds;
		ConditionKindCombo.ItemsSource = BreakpointSettingsViewModel.ConditionKinds;
		Opened += (_, _) =>
		{
			Dispatcher.UIThread.Post(() =>
			{
				if (ViewModel.IsNew && FilePathBox is not null)
					FilePathBox.Focus();
				else if (ConditionCheckBox is not null)
					ConditionCheckBox.Focus();
			}, DispatcherPriority.Input);
		};
	}

	private readonly BreakpointSettingsViewModel _viewModel;

	public BreakpointSettingsViewModel ViewModel { get; }
	public bool Accepted { get; private set; }
	public DapBreakpointSpec? ResultSpec { get; private set; }
	public DapFunctionBreakpointSpec? ResultFunctionSpec { get; private set; }
	public string? ResultFunctionName { get; private set; }
	public int ResultLine { get; private set; }
	public string ResultFilePath { get; private set; } = "";

	/// <summary>Validates and closes the dialog when valid. Exposed for headless tests.</summary>
	public bool TryAccept()
	{
		if (ViewModel is null)
			return false;
		if (ViewModel.IsFunctionBreakpoint)
		{
			if (!ViewModel.TryGetFunctionBreakpoint(out var functionSpec, out _))
				return false;
			ResultFunctionSpec = functionSpec;
			ResultFunctionName = functionSpec.Name;
			ResultSpec = new DapBreakpointSpec(0, functionSpec.Condition, functionSpec.HitCondition, null, functionSpec.Enabled, null, DapBreakpointConditionKind.IsTrue, true, functionSpec.Labels);
			ResultLine = 0;
			ResultFilePath = "";
			Accepted = true;
			Close(true);
			return true;
		}
		if (!ViewModel.TryGetSpec(out var spec, out int line, out _))
			return false;
		ResultFunctionSpec = null;
		ResultFunctionName = null;
		ResultSpec = spec;
		ResultLine = line;
		ResultFilePath = ViewModel.FilePath;
		Accepted = true;
		Close(true);
		return true;
	}

	private async void BrowseFile_Click(object? sender, RoutedEventArgs e)
	{
		if (_dialogs is null)
			return;
		try
		{
			var files = await _dialogs.OpenAssembliesAsync();
			if (files is { Length: > 0 } && !string.IsNullOrWhiteSpace(files[0]))
				ViewModel.FilePath = files[0];
		}
		catch
		{
			// Picker failures leave the current path untouched.
		}
	}

	private void Ok_Click(object? sender, RoutedEventArgs e) => TryAccept();

	private async void FilterHelp_Click(object? sender, RoutedEventArgs e) => await ShowFilterHelpAsync();

	private async void TraceHelp_Click(object? sender, RoutedEventArgs e) => await ShowTracepointHelpAsync();

	/// <summary>Shows the baseline filter expression help text. Exposed for tests.</summary>
	public Task ShowFilterHelpAsync() => ShowHelpAsync(Localization.T("Filter Expression Help"), BreakpointSettingsViewModel.FilterHelpText);

	/// <summary>Shows the baseline tracepoint/log message help text. Exposed for tests.</summary>
	public Task ShowTracepointHelpAsync() => ShowHelpAsync(Localization.T("Log Message Help"), BreakpointSettingsViewModel.TracepointHelpText);

	private async Task ShowHelpAsync(string title, string message)
	{
		try
		{
			var dialog = new MessageDialog(title, message);
			await dialog.ShowDialog(this);
		}
		catch
		{
			// Help display failures are non-fatal.
		}
	}

	private void Cancel_Click(object? sender, RoutedEventArgs e)
	{
		Accepted = false;
		Close(false);
	}
}
