using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.Views;

/// <summary>
/// Top-level interactive debugger window backed by the netcoredbg DAP service
/// (<see cref="IDapDebuggerService"/>). Provides launch/attach, breakpoints with options,
/// exception settings, stepping, threads, call stack, scopes/variables actions, expression
/// evaluation/watches, categorized output and debugger dialogs.
/// </summary>
public partial class DebuggerWindow : Window
{
	private readonly MainWindowViewModel _main;
	private bool _uiReady;
	private bool _isClosed;
	private bool _cleanedUp;

	public DebuggerWindow(MainWindowViewModel main, LoadedAssembly? selectedAssembly = null)
		: this(main, selectedAssembly, options: null, debuggingService: null, debuggerExtension: null)
	{
	}

	public DebuggerWindow(
		MainWindowViewModel main,
		LoadedAssembly? selectedAssembly,
		DebuggerWindowOptions? options,
		IDapDebuggerService? debuggingService = null,
		IFullDebuggerExtension? debuggerExtension = null,
		DebuggerSettingsOptions? settings = null)
	{
		_main = main ?? throw new ArgumentNullException(nameof(main));
		ViewModel = new DebuggerWindowViewModel(main, selectedAssembly, options, debuggingService, debuggerExtension, settings);
		InitializeComponent();
		DataContext = ViewModel;
		_uiReady = true;

		ViewModel.PropertyChanged += OnViewModelPropertyChanged;
		ViewModel.CopyTextRequested += OnCopyTextRequested;
		AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
		Closed += OnWindowClosed;
	}

	public DebuggerWindowViewModel ViewModel { get; }

	/// <summary>The Start Debugging (Debug Program) dialog currently shown from this window, if any.</summary>
	public DebugProgramDialog? ActiveStartDebuggingDialog { get; private set; }

	/// <summary>The Exception Settings dialog currently shown from this window, if any.</summary>
	public ExceptionSettingsDialog? ActiveExceptionSettingsDialog { get; private set; }

	/// <summary>The Breakpoint Settings dialog currently shown from this window, if any.</summary>
	public BreakpointSettingsDialog? ActiveBreakpointSettingsDialog { get; private set; }

	/// <summary>The window has no asynchronous initialization work; the task is always completed.</summary>
	public Task InitializationTask => Task.CompletedTask;

	// ---------------------------------------------------------------------
	// Automation / test helpers
	// ---------------------------------------------------------------------

	public Task<bool> LaunchAsync(string programPath, string? arguments = null, bool stopAtEntry = false) =>
		RunGuardedAsync(() => ViewModel.LaunchAsync(programPath, arguments, stopAtEntry));

	public Task<bool> LaunchAsync(DapLaunchRequest request) =>
		RunGuardedAsync(() => ViewModel.LaunchRequestAsync(request));

	public Task<bool> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines) =>
		RunGuardedAsync(() => ViewModel.SetBreakpointsAsync(filePath, lines));

	public Task<bool> SetBreakpointSpecsAsync(string filePath, IReadOnlyList<DapBreakpointSpec> specs) =>
		RunGuardedAsync(() => ViewModel.SetBreakpointSpecsAsync(filePath, specs));

	public Task<bool> AddBreakpointAsync(string filePath, int line, DapBreakpointSpec? options = null) =>
		RunGuardedAsync(() => ViewModel.AddBreakpointAsync(filePath, line, options));

	public Task<bool> UpdateBreakpointOptionsAsync(BreakpointItemViewModel breakpoint, DapBreakpointSpec spec) =>
		RunGuardedAsync(() => ViewModel.UpdateBreakpointOptionsAsync(breakpoint, spec));

	public Task<bool> ContinueAsync() => RunGuardedAsync(() => ViewModel.ContinueAsync());
	public Task<bool> PauseAsync() => RunGuardedAsync(() => ViewModel.PauseAsync());
	public Task<bool> StepOverAsync() => RunGuardedAsync(() => ViewModel.StepOverAsync());
	public Task<bool> StepIntoAsync() => RunGuardedAsync(() => ViewModel.StepIntoAsync());
	public Task<bool> StepOutAsync() => RunGuardedAsync(() => ViewModel.StepOutAsync());
	public Task<bool> StopAsync() => RunGuardedAsync(() => ViewModel.StopAsync());
	public Task<bool> DetachAsync() => RunGuardedAsync(() => ViewModel.DetachAsync());
	public Task<bool> RestartAsync() => RunGuardedAsync(() => ViewModel.RestartAsync());

	public Task<bool> StartWithoutDebuggingAsync(
		string programPath,
		string? arguments = null,
		string? workingDirectory = null,
		IReadOnlyDictionary<string, string>? environment = null) =>
		RunGuardedAsync(() => ViewModel.StartWithoutDebuggingAsync(programPath, arguments, workingDirectory, environment));

	public Task<bool> ToggleBreakpointAsync(string filePath, int line) =>
		RunGuardedAsync(() => ViewModel.ToggleBreakpointAsync(filePath, line));

	public Task<bool> AttachAsync(int processId) =>
		RunGuardedAsync(() => ViewModel.AttachAsync(processId));

	public Task<bool> WaitForStoppedAsync(int timeoutMs = 15000) =>
		ViewModel.WaitForStoppedAsync(timeoutMs);

	public Task<bool> WaitForExitAsync(int timeoutMs = 15000) =>
		ViewModel.WaitForExitAsync(timeoutMs);

	public async Task<DebugEvaluateResult?> EvaluateAsync(string expression)
	{
		try
		{
			return await ViewModel.EvaluateAsync(expression).ConfigureAwait(true);
		}
		catch
		{
			return null;
		}
	}

	private static async Task<bool> RunGuardedAsync(Func<Task<bool>> action)
	{
		try
		{
			return await action().ConfigureAwait(true);
		}
		catch
		{
			return false;
		}
	}

	public void CloseWindow()
	{
		if (_isClosed)
			return;
		_isClosed = true;
		try
		{
			Close();
		}
		catch
		{
			CleanupWindow();
		}
	}

	// ---------------------------------------------------------------------
	// Window / view model events
	// ---------------------------------------------------------------------

	private void OnWindowClosed(object? sender, EventArgs e)
	{
		CleanupWindow();
	}

	private void CleanupWindow()
	{
		if (_cleanedUp)
			return;
		_cleanedUp = true;
		_isClosed = true;
		ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
		ViewModel.CopyTextRequested -= OnCopyTextRequested;
		ViewModel.Dispose();
	}

	private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
	{
		if (!_uiReady || _isClosed)
			return;
		if (e.PropertyName == nameof(DebuggerWindowViewModel.OutputText))
		{
			Dispatcher.UIThread.Post(() =>
			{
				if (_isClosed || OutputScroll is null)
					return;
				try
				{
					OutputScroll.ScrollToEnd();
				}
				catch
				{
					// Auto-scroll is best effort.
				}
			}, DispatcherPriority.Background);
		}
	}

	private void OnCopyTextRequested(object? sender, string text) =>
		_ = CopyToClipboardAsync(text);

	private async Task CopyToClipboardAsync(string? text)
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
			// Clipboard failures are non-fatal.
		}
	}

	// ---------------------------------------------------------------------
	// Launch / attach bar
	// ---------------------------------------------------------------------

	private async void BrowseProgram_Click(object? sender, RoutedEventArgs e)
	{
		try
		{
			var files = await _main.Dialogs.OpenAssembliesAsync();
			if (files is { Length: > 0 } && !string.IsNullOrWhiteSpace(files[0]))
				ViewModel.ProgramPath = files[0];
		}
		catch
		{
			// Picker failures leave the current path untouched.
		}
	}

	private async void BrowseSource_Click(object? sender, RoutedEventArgs e)
	{
		try
		{
			var files = await _main.Dialogs.OpenAssembliesAsync();
			if (files is { Length: > 0 } && !string.IsNullOrWhiteSpace(files[0]))
				ViewModel.SourceFilePath = files[0];
		}
		catch
		{
			// Picker failures leave the current path untouched.
		}
	}

	private async void StartDebuggingDialog_Click(object? sender, RoutedEventArgs e) =>
		await ShowStartDebuggingDialogAsync();

	public async Task ShowStartDebuggingDialogAsync()
	{
		try
		{
			Dictionary<string, string>? env = null;
			if (ViewModel.LaunchEnvironment.Items.Count > 0 && ViewModel.LaunchEnvironment.TryGetVariables(out var vars, out _))
				env = vars;
			var vm = new DebugProgramDialogViewModel(
				ViewModel.ProgramPath,
				ViewModel.Arguments,
				ViewModel.WorkingDirectory,
				ViewModel.StopAtEntry,
				env,
				ViewModel.RecentPrograms.ToArray(),
				optionsCache: ViewModel.DebugProgramOptionsCache);
			var dialog = new DebugProgramDialog(vm, _main.Dialogs);
			ActiveStartDebuggingDialog = dialog;
			try
			{
				bool accepted = await dialog.ShowDialog<bool>(this);
				if (accepted && dialog.ResultRequest is { } request)
					await ViewModel.LaunchRequestAsync(request);
			}
			finally
			{
				if (ReferenceEquals(ActiveStartDebuggingDialog, dialog))
					ActiveStartDebuggingDialog = null;
			}
		}
		catch
		{
			// Dialog failures leave the debugger usable.
		}
	}

	private async void EditEnvironment_Click(object? sender, RoutedEventArgs e) =>
		await ShowEditEnvironmentDialogAsync();

	public async Task ShowEditEnvironmentDialogAsync()
	{
		try
		{
			var dialog = new EditEnvironmentDialog(ViewModel.LaunchEnvironment);
			bool accepted = await dialog.ShowDialog<bool>(this);
			if (accepted && dialog.Result is not null)
			{
				ViewModel.LaunchEnvironment.CopyFrom(dialog.Result);
				ViewModel.SetStatusForUi($"Environment updated ({ViewModel.EnvironmentSummaryText}).");
			}
		}
		catch
		{
			// Dialog failures are non-fatal.
		}
	}

	private async void AttachToProcess_Click(object? sender, RoutedEventArgs e) =>
		await ShowAttachToProcessDialogAsync();

	public async Task ShowAttachToProcessDialogAsync()
	{
		try
		{
			var extension = _main.Extensions?.Get<IFullDebuggerExtension>();
			AttachToProcessDialogViewModel vm;
			if (extension is IDebuggerProcessDetailsProvider detailsProvider)
			{
				vm = new AttachToProcessDialogViewModel(() => detailsProvider.GetProcessDetails());
			}
			else
			{
				IReadOnlyList<ProcessSummary> Provider() =>
					extension?.GetProcesses() ?? Array.Empty<ProcessSummary>();
				vm = new AttachToProcessDialogViewModel(Provider);
			}
			var dialog = new AttachToProcessDialog(vm);
			bool accepted = await dialog.ShowDialog<bool>(this);
			if (accepted && dialog.ResultProcessId > 0)
			{
				ViewModel.AttachPidText = dialog.ResultProcessId.ToString(CultureInfo.InvariantCulture);
				await ViewModel.AttachAsync(dialog.ResultProcessId);
			}
		}
		catch
		{
			// Dialog failures leave the debugger usable.
		}
	}

	private async void ExceptionSettings_Click(object? sender, RoutedEventArgs e) =>
		await ShowExceptionSettingsDialogAsync();

	public async Task ShowExceptionSettingsDialogAsync()
	{
		try
		{
			var dialog = new ExceptionSettingsDialog(ViewModel.ExceptionSettings);
			ActiveExceptionSettingsDialog = dialog;
			try
			{
				await dialog.ShowDialog(this);
			}
			finally
			{
				if (ReferenceEquals(ActiveExceptionSettingsDialog, dialog))
					ActiveExceptionSettingsDialog = null;
			}
		}
		catch
		{
			// Dialog failures are non-fatal.
		}
	}

	private async void Modules_Click(object? sender, RoutedEventArgs e) => await ShowModulesDialogAsync();

	/// <summary>Opens the Modules window fed by DAP module events (netcoredbg has no DAP modules request).</summary>
	public async Task ShowModulesDialogAsync()
	{
		try
		{
			var dialog = new ModulesDialog(ViewModel.ModuleDebugging);
			await dialog.ShowDialog(this);
		}
		catch
		{
			// Dialog failures are non-fatal.
		}
	}

	// ---------------------------------------------------------------------
	// Breakpoints panel
	// ---------------------------------------------------------------------

	private void BreakpointItem_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (sender is Control { DataContext: BreakpointItemViewModel breakpoint })
			ViewModel.SelectedBreakpoint = breakpoint;
	}

	private void VariableItem_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (sender is Control { DataContext: VariableNodeViewModel variable })
			ViewModel.SelectedVariable = variable;
	}

	private void WatchItem_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (sender is Control { DataContext: WatchItemViewModel watch } && WatchesList is not null)
			WatchesList.SelectedItem = watch;
	}

	private BreakpointItemViewModel? GetBreakpointFromMenu(object? sender)
	{
		if (sender is Control { DataContext: BreakpointItemViewModel fromData })
			return fromData;
		return ViewModel.SelectedBreakpoint;
	}

	private void RemoveBreakpoint_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: BreakpointItemViewModel breakpoint })
			_ = ViewModel.RemoveBreakpointAsync(breakpoint);
	}

	private async void BreakpointsList_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (ViewModel.SelectedBreakpoint is { } breakpoint)
		{
			e.Handled = true;
			await OpenBreakpointEditorAsync(breakpoint);
		}
	}

	private async void EditSelectedBreakpoint_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel.SelectedBreakpoint is { } breakpoint)
			await OpenBreakpointEditorAsync(breakpoint);
	}

	private async void EditBreakpointMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetBreakpointFromMenu(sender) is { } breakpoint)
			await OpenBreakpointEditorAsync(breakpoint);
	}

	private async void ToggleBreakpointMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetBreakpointFromMenu(sender) is { } breakpoint)
			await ViewModel.SetBreakpointEnabledAsync(breakpoint, !breakpoint.Enabled);
	}

	private async void RemoveBreakpointMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetBreakpointFromMenu(sender) is { } breakpoint)
			await ViewModel.RemoveBreakpointAsync(breakpoint);
	}

	public Task ShowEditBreakpointDialogAsync(BreakpointItemViewModel breakpoint) =>
		OpenBreakpointEditorAsync(breakpoint);

	private async Task OpenBreakpointEditorAsync(BreakpointItemViewModel breakpoint)
	{
		try
		{
			var vm = BreakpointSettingsViewModel.ForEdit(breakpoint.FilePath, breakpoint.Line, breakpoint.ToSpec());
			var dialog = new BreakpointSettingsDialog(vm, _main.Dialogs);
			ActiveBreakpointSettingsDialog = dialog;
			try
			{
				bool accepted = await dialog.ShowDialog<bool>(this);
				if (accepted && dialog.ResultSpec is { } spec)
					await ViewModel.UpdateBreakpointOptionsAsync(breakpoint, spec);
			}
			finally
			{
				if (ReferenceEquals(ActiveBreakpointSettingsDialog, dialog))
					ActiveBreakpointSettingsDialog = null;
			}
		}
		catch
		{
			// Dialog failures leave the current breakpoint untouched.
		}
	}

	private async void NewBreakpoint_Click(object? sender, RoutedEventArgs e) =>
		await ShowNewBreakpointDialogAsync();

	public async Task ShowNewBreakpointDialogAsync()
	{
		try
		{
			int? line = null;
			var lines = DebuggerWindowViewModel.ParseBreakpointLines(ViewModel.BreakpointLinesText);
			if (lines.Count == 1)
				line = lines[0];
			var vm = BreakpointSettingsViewModel.ForNew(ViewModel.SourceFilePath, line);
			var dialog = new BreakpointSettingsDialog(vm, _main.Dialogs);
			bool accepted = await dialog.ShowDialog<bool>(this);
			if (accepted && dialog.ResultSpec is { } spec)
				await ViewModel.AddBreakpointAsync(dialog.ResultFilePath, dialog.ResultLine, spec);
		}
		catch
		{
			// Dialog failures leave the debugger usable.
		}
	}

	// ---------------------------------------------------------------------
	// Evaluate / watch panel
	// ---------------------------------------------------------------------

	private void EvaluateBox_KeyDown(object? sender, KeyEventArgs e)
	{
		if (e.Key != Key.Enter)
			return;
		if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
			return;
		e.Handled = true;
		if (EvaluateBox is not null)
			ViewModel.EvaluateExpression = EvaluateBox.Text ?? "";
		_ = ViewModel.EvaluateAsync(ViewModel.EvaluateExpression);
	}

	private void WatchesList_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (WatchesList?.SelectedItem is WatchItemViewModel watch)
			_ = ViewModel.EvaluateWatchAsync(watch);
	}

	private WatchItemViewModel? GetWatchFromControl(object? sender) =>
		(sender as Control)?.DataContext as WatchItemViewModel ?? WatchesList?.SelectedItem as WatchItemViewModel;

	private async void ReevaluateWatches_Click(object? sender, RoutedEventArgs e) =>
		await ViewModel.ReevaluateAllWatchesAsync();

	private async void ReevaluateWatchMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetWatchFromControl(sender) is { } watch)
			await ViewModel.EvaluateWatchAsync(watch);
	}

	private async void EditWatchRow_Click(object? sender, RoutedEventArgs e)
	{
		if (GetWatchFromControl(sender) is { } watch)
			await EditWatchAsync(watch);
	}

	private async void EditWatchMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetWatchFromControl(sender) is { } watch)
			await EditWatchAsync(watch);
	}

	private void CopyWatchValueMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetWatchFromControl(sender) is { } watch)
			ViewModel.CopyWatchValue(watch);
	}

	private void RemoveWatchRow_Click(object? sender, RoutedEventArgs e)
	{
		if (GetWatchFromControl(sender) is { } watch)
			ViewModel.RemoveWatch(watch);
	}

	private void RemoveWatchMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetWatchFromControl(sender) is { } watch)
			ViewModel.RemoveWatch(watch);
	}

	private async Task EditWatchAsync(WatchItemViewModel watch)
	{
		try
		{
			var dialog = new InputDialog("Edit Watch Expression", $"Expression for watch '{watch.Expression}':", watch.Expression, "expression");
			var result = await dialog.ShowDialog<string?>(this);
			if (result is not null)
				await ViewModel.EditWatchAsync(watch, result);
		}
		catch
		{
			// Prompt failures leave the watch unchanged.
		}
	}

	// ---------------------------------------------------------------------
	// Variable tree actions
	// ---------------------------------------------------------------------

	private VariableNodeViewModel? GetVariableFromMenu(object? sender)
	{
		if (sender is Control { DataContext: VariableNodeViewModel fromData })
			return fromData;
		return ViewModel.SelectedVariable;
	}

	private void CopyVariableValueMenu_Click(object? sender, RoutedEventArgs e) =>
		ViewModel.CopyVariableValue(GetVariableFromMenu(sender));

	private void CopyVariableNameMenu_Click(object? sender, RoutedEventArgs e) =>
		ViewModel.CopyVariableName(GetVariableFromMenu(sender));

	private async void AddVariableWatchMenu_Click(object? sender, RoutedEventArgs e) =>
		await ViewModel.AddVariableToWatchAsync(GetVariableFromMenu(sender));

	private async void EditVariableValueMenu_Click(object? sender, RoutedEventArgs e) =>
		await EditVariableAsync(GetVariableFromMenu(sender));

	private void ExpandVariableMenu_Click(object? sender, RoutedEventArgs e) =>
		ViewModel.ExpandVariable(GetVariableFromMenu(sender));

	private void CollapseVariableMenu_Click(object? sender, RoutedEventArgs e) =>
		ViewModel.CollapseVariable(GetVariableFromMenu(sender));

	private async Task EditVariableAsync(VariableNodeViewModel? node)
	{
		if (node is null || !node.IsEditable)
			return;
		try
		{
			var dialog = new InputDialog(
				"Edit Value",
				$"New value for {node.Name} (current: {node.Value}):",
				node.Value,
				node.Type.Length > 0 ? node.Type : "value");
			var result = await dialog.ShowDialog<string?>(this);
			if (result is not null)
				await ViewModel.EditVariableAsync(node, result);
		}
		catch
		{
			// Prompt failures leave the variable unchanged.
		}
	}

	// ---------------------------------------------------------------------
	// Keyboard shortcuts (tunnel so function keys work while typing)
	// ---------------------------------------------------------------------

	private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
	{
		if (!_uiReady || _isClosed)
			return;
		bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
		bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

		if (control && alt)
		{
			// Ctrl+Alt+Break / Pause breaks into the debugger while running.
			if (e.Key is Key.Pause or Key.Cancel)
			{
				e.Handled = true;
				if (ViewModel.CanPause)
					_ = ViewModel.PauseAsync();
			}
			return;
		}
		if (control || alt)
			return;

		switch (e.Key)
		{
			case Key.F5:
				e.Handled = true;
				if (shift)
				{
					if (ViewModel.CanStop)
						_ = ViewModel.StopAsync();
				}
				else if (ViewModel.IsPaused)
				{
					_ = ViewModel.ContinueAsync();
				}
				else if (ViewModel.IsNotDebugging || ViewModel.IsExited)
				{
					if (ProgramPathBox is not null)
						ViewModel.ProgramPath = ProgramPathBox.Text ?? ViewModel.ProgramPath;
					if (ArgumentsBox is not null)
						ViewModel.Arguments = ArgumentsBox.Text ?? ViewModel.Arguments;
					if (WorkingDirectoryBox is not null)
						ViewModel.WorkingDirectory = WorkingDirectoryBox.Text ?? ViewModel.WorkingDirectory;
					_ = ViewModel.LaunchFromUiAsync();
				}
				break;
			case Key.F10:
				e.Handled = true;
				_ = ViewModel.StepOverAsync();
				break;
			case Key.F11:
				e.Handled = true;
				if (shift)
					_ = ViewModel.StepOutAsync();
				else
					_ = ViewModel.StepIntoAsync();
				break;
			case Key.F2:
				if (ViewModel.SelectedVariable is { IsEditable: true } selectedVariable)
				{
					e.Handled = true;
					_ = EditVariableAsync(selectedVariable);
				}
				break;
			case Key.Escape:
				if (shift)
					return;
				e.Handled = true;
				CloseWindow();
				break;
		}
	}
}
