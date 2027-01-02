using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.Views;

/// <summary>TextBlock that applies debugger SyntaxHighlight coloring to values and call stack text.</summary>
public sealed class DebuggerSyntaxTextBlock : TextBlock
{
	public static readonly StyledProperty<string?> SourceTextProperty =
		AvaloniaProperty.Register<DebuggerSyntaxTextBlock, string?>(nameof(SourceText));
	public static readonly StyledProperty<bool> SyntaxHighlightProperty =
		AvaloniaProperty.Register<DebuggerSyntaxTextBlock, bool>(nameof(SyntaxHighlight), true);

	private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
	{
		"true", "false", "null", "this", "base", "new", "typeof", "default", "void",
		"bool", "byte", "sbyte", "char", "short", "ushort", "int", "uint", "long", "ulong",
		"float", "double", "decimal", "string", "object", "var", "dynamic", "nameof",
	};

	public string? SourceText
	{
		get => GetValue(SourceTextProperty);
		set => SetValue(SourceTextProperty, value);
	}

	public bool SyntaxHighlight
	{
		get => GetValue(SyntaxHighlightProperty);
		set => SetValue(SyntaxHighlightProperty, value);
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (change.Property == SourceTextProperty || change.Property == SyntaxHighlightProperty)
			RebuildInlines();
	}

	private void RebuildInlines()
	{
		Inlines ??= new InlineCollection();
		Inlines.Clear();
		string text = SourceText ?? "";
		if (text.Length == 0)
			return;
		if (!SyntaxHighlight)
		{
			Inlines.Add(new Run(text));
			return;
		}
		IBrush stringBrush = ResolveBrush("WarningBrush", Brushes.Orange);
		IBrush numberBrush = ResolveBrush("SuccessBrush", Brushes.LightGreen);
		IBrush keywordBrush = ResolveBrush("AccentTextBrush", Brushes.DeepSkyBlue);
		int plainStart = 0;
		void FlushPlain(int end)
		{
			if (end > plainStart)
				Inlines.Add(new Run(text[plainStart..end]));
		}
		int i = 0;
		while (i < text.Length)
		{
			char c = text[i];
			if (c == '"' || c == '\'')
			{
				FlushPlain(i);
				int start = i++;
				while (i < text.Length)
				{
					if (text[i] == '\\' && i + 1 < text.Length)
					{
						i += 2;
						continue;
					}
					if (text[i] == c)
					{
						i++;
						break;
					}
					i++;
				}
				Inlines.Add(new Run(text[start..i]) { Foreground = stringBrush });
				plainStart = i;
			}
			else if (char.IsDigit(c) && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
			{
				FlushPlain(i);
				int start = i++;
				while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_' || text[i] == '.'))
					i++;
				Inlines.Add(new Run(text[start..i]) { Foreground = numberBrush });
				plainStart = i;
			}
			else if (char.IsLetter(c) || c == '_')
			{
				int start = i;
				while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
					i++;
				string word = text[start..i];
				if (Keywords.Contains(word))
				{
					FlushPlain(start);
					Inlines.Add(new Run(word) { Foreground = keywordBrush });
					plainStart = i;
				}
			}
			else
			{
				i++;
			}
		}
		FlushPlain(text.Length);
	}

	private IBrush ResolveBrush(string key, IBrush fallback) =>
		this.TryFindResource(key, out object? value) && value is IBrush brush ? brush : fallback;
}

/// <summary>
/// Top-level interactive debugger window backed by the netcoredbg DAP service
/// (<see cref="IDapDebuggerService"/>). Provides multi-process sessions, launch/attach, breakpoints
/// (source/function/tracepoint), exception settings, stepping with client-side step filters, threads,
/// call stack, scopes/variables, Autos, Static Fields, Watch 1-4, expression evaluation, categorized
/// output and debugger dialogs.
/// </summary>
public partial class DebuggerWindow : Window
{
	private readonly MainWindowViewModel _main;
	private bool _uiReady;
	private bool _isClosed;
	private bool _cleanedUp;
	private ThreadItemViewModel? _contextThread;
	private StackFrameItemViewModel? _contextFrame;
	private DebugProcessSessionViewModel? _contextProcess;
	private BreakpointItemViewModel? _contextBreakpoint;
	private ModuleBreakpointRowViewModel? _contextModuleBreakpoint;
	private Control? _contextModuleBreakpointControl;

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
		_main.ActiveDebuggerWindowProvider = () => ViewModel;
		Localization.EnsureResources();
		InitializeComponent();
		DataContext = ViewModel;
		LocalizeStaticMenus();
		Opened += (_, _) => LocalizeStaticMenus();
		LayoutUpdated += (_, _) => LocalizeStaticMenus();
		CultureService.Changed += OnCultureChanged;
		_uiReady = true;

		ViewModel.PropertyChanged += OnViewModelPropertyChanged;
		ViewModel.CopyTextRequested += OnCopyTextRequested;
		ViewModel.FocusRequested += OnFocusRequested;
		ViewModel.SaveTextFileRequested += OnSaveTextFileRequested;
		ViewModel.GoToSourceRequested += OnGoToSourceRequested;
		ViewModel.RunToCursorRequested += OnRunToCursorRequested;
		ViewModel.MemorySearchMatchRequested += OnMemorySearchMatchRequested;
		AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
		Closed += OnWindowClosed;
		UpdatePaneLayout();
		UpdateExtendedPaneLayout();
	}

	public DebuggerWindowViewModel ViewModel { get; }

	private void OnCultureChanged(object? sender, EventArgs e) => LocalizeStaticMenus();

	private void LocalizeStaticMenus()
	{
		if (ThreadsList?.ContextMenu is { } threadsMenu)
			LocalizeMenuItems(threadsMenu.Items);
		if (CallStackList?.ContextMenu is { } callStackMenu)
			LocalizeMenuItems(callStackMenu.Items);
		if (VariablesTree?.ContextMenu is { } variablesMenu)
			LocalizeMenuItems(variablesMenu.Items);
		if (PanesButton?.Flyout is MenuFlyout panesFlyout)
			LocalizeMenuItems(panesFlyout.Items);
		if (CallStackOptionsButton?.Flyout is MenuFlyout callStackFlyout)
			LocalizeMenuItems(callStackFlyout.Items);
		foreach (var control in this.GetVisualDescendants().OfType<Control>())
		{
			if (control.ContextMenu is { } contextMenu)
				LocalizeMenuItems(contextMenu.Items);
			if (control is Button { Flyout: MenuFlyout flyout })
				LocalizeMenuItems(flyout.Items);
		}
	}

	private void LocalizeContextMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
	{
		if (sender is ContextMenu menu)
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

	/// <summary>The Start Debugging (Debug Program) dialog currently shown from this window, if any.</summary>
	public DebugProgramDialog? ActiveStartDebuggingDialog { get; private set; }

	/// <summary>The Exception Settings dialog currently shown from this window, if any.</summary>
	public ExceptionSettingsDialog? ActiveExceptionSettingsDialog { get; private set; }

	/// <summary>The Breakpoint Settings dialog currently shown from this window, if any.</summary>
	public BreakpointSettingsDialog? ActiveBreakpointSettingsDialog { get; private set; }

	/// <summary>The Modules dialog currently shown from this window, if any.</summary>
	/// <summary>The window has no asynchronous initialization work; the task is always completed.</summary>
	public Task InitializationTask => Task.CompletedTask;

	/// <summary>Focuses a debugger pane by name (Breakpoints/Processes/Threads/CallStack/Variables/Autos/StaticFields/Evaluate/Output).</summary>
	public bool ShowPane(string paneName) => FocusPane(paneName);
	public void TogglePane(string paneName) => ViewModel.TogglePaneVisibility(paneName);
	public bool FocusBreakpointsPane() => FocusPane("Breakpoints");
	public bool FocusProcessesPane() => FocusPane("Processes");
	public bool FocusThreadsPane() => FocusPane("Threads");
	public bool FocusCallStackPane() => FocusPane("CallStack");
	public bool FocusVariablesPane() => FocusPane("Variables");
	public bool FocusAutosPane() => FocusPane("Autos");
	public bool FocusStaticFieldsPane() => FocusPane("StaticFields");
	public bool FocusEvaluatePane() => FocusPane("Evaluate");
	public bool FocusOutputPane() => FocusPane("Output");

	public bool FocusPane(string paneName)
	{
		string key = (paneName ?? "").Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
		Control? target = null;
		switch (key)
		{
			case "breakpoints":
				ViewModel.ShowBreakpointsPane = true;
				target = BreakpointsList;
				break;
			case "processes":
				ViewModel.ShowProcessesPane = true;
				target = ProcessesList;
				break;
			case "threads":
				ViewModel.ShowThreadsPane = true;
				target = ThreadsList;
				break;
			case "callstack":
				ViewModel.ShowCallStackPane = true;
				target = CallStackList;
				break;
			case "variables":
			case "locals":
				ViewModel.ShowVariablesPane = true;
				VariablesTabs.SelectedIndex = 0;
				target = VariablesTree;
				break;
			case "autos":
				ViewModel.ShowVariablesPane = true;
				ViewModel.ShowAutosPane = true;
				VariablesTabs.SelectedItem = AutosTab;
				target = AutosList;
				break;
			case "staticfields":
				ViewModel.ShowVariablesPane = true;
				ViewModel.ShowStaticFieldsPane = true;
				VariablesTabs.SelectedItem = StaticFieldsTab;
				target = StaticFieldsList;
				break;
			case "evaluate":
			case "watch":
				ViewModel.ShowEvaluatePane = true;
				target = EvaluateBox;
				break;
			case "output":
				ViewModel.ShowOutputPane = true;
				target = OutputTextBlock;
				break;
			case "modules":
				ViewModel.ShowModulesPane = true;
				target = ModulesList ?? (Control?)ModulesPane;
				break;
			case "memory":
			case "disassembly":
				return FocusDebuggerPane(paneName ?? "");
			default:
				return false;
		}
		UpdatePaneLayout();
		target?.Focus();
		return true;
	}

	private void UpdatePaneLayout()
	{
		if (!_uiReady || BreakpointsPane is null)
			return;
		if (BreakpointsPane.Parent is Grid sidebarGrid && sidebarGrid.ColumnDefinitions.Count > 0)
			sidebarGrid.ColumnDefinitions[0].Width = ViewModel.ShowBreakpointsPane ? new GridLength(330) : new GridLength(0);
		if (RightWorkspace is not null && RightWorkspace.RowDefinitions.Count >= 7)
		{
			var rows = RightWorkspace.RowDefinitions;
			rows[0].Height = ViewModel.ShowProcessesPane ? new GridLength(118) : new GridLength(0);
			rows[1].Height = new GridLength(ViewModel.ShowProcessesPane ? 4 : 0);
			rows[2].Height = ViewModel.ShowThreadsPane || ViewModel.ShowCallStackPane ? new GridLength(1.0, GridUnitType.Star) : new GridLength(0);
			rows[3].Height = new GridLength(ViewModel.ShowThreadsPane || ViewModel.ShowCallStackPane ? 4 : 0);
			rows[4].Height = ViewModel.ShowVariablesPane ? new GridLength(1.12, GridUnitType.Star) : new GridLength(0);
			rows[5].Height = new GridLength(ViewModel.ShowVariablesPane ? 4 : 0);
			rows[6].Height = ViewModel.ShowEvaluatePane || ViewModel.ShowOutputPane ? new GridLength(0.9, GridUnitType.Star) : new GridLength(0);
			if (rows.Count >= 9)
			{
				rows[7].Height = new GridLength(ViewModel.ShowAnyExtendedPane ? 4 : 0);
				rows[8].Height = ViewModel.ShowAnyExtendedPane ? new GridLength(1, GridUnitType.Auto) : new GridLength(0);
			}
		}
		if (ThreadsStackGrid is not null && ThreadsStackGrid.ColumnDefinitions.Count >= 3)
		{
			var cols = ThreadsStackGrid.ColumnDefinitions;
			cols[0].Width = ViewModel.ShowThreadsPane ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
			cols[1].Width = new GridLength(ViewModel.ShowThreadsPane && ViewModel.ShowCallStackPane ? 4 : 0);
			cols[2].Width = ViewModel.ShowCallStackPane ? new GridLength(1.3, GridUnitType.Star) : new GridLength(0);
		}
		if (EvaluateOutputGrid is not null && EvaluateOutputGrid.ColumnDefinitions.Count >= 3)
		{
			var cols = EvaluateOutputGrid.ColumnDefinitions;
			cols[0].Width = ViewModel.ShowEvaluatePane ? new GridLength(1.05, GridUnitType.Star) : new GridLength(0);
			cols[1].Width = new GridLength(ViewModel.ShowEvaluatePane && ViewModel.ShowOutputPane ? 4 : 0);
			cols[2].Width = ViewModel.ShowOutputPane ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
		}
		if (RootLayout is not null && RootLayout.RowDefinitions.Count >= 6)
			RootLayout.RowDefinitions[4].Height = ViewModel.ShowModulesPane ? new GridLength(260) : new GridLength(0);
	}

	private DebugCodeIntegrationService? ResolveIntegration()
	{
		if (Owner is MainWindow owner && owner.DebugIntegration is { } ownerIntegration)
			return ownerIntegration;
		if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
		{
			foreach (var window in desktop.Windows)
			{
				if (window is MainWindow main && main.DebugIntegration is { } integration)
					return integration;
			}
		}
		return null;
	}

	// ---------------------------------------------------------------------
	// Extended panes: public tool-window / focus entry points
	// ---------------------------------------------------------------------

	/// <summary>
	/// Opens one of the debugger tool panes by name (Memory, Disassembly, Breakpoints, Threads,
	/// Call Stack, Variables/Locals, Evaluate/Watch, Output). Returns true when the name is known.
	/// </summary>
	public bool OpenDebuggerToolWindow(string name)
	{
		string key = DebuggerWindowViewModel.NormalizePaneName(name);
		bool opened = ViewModel.OpenToolWindow(name);
		if (opened)
		{
			UpdatePaneLayout();
			UpdateExtendedPaneLayout();
		}
		return opened;
	}

	/// <summary>
	/// Opens (when hidden) and focuses the named debugger pane. Returns false for an unknown pane
	/// name or when the pane's control is unavailable.
	/// </summary>
	public bool FocusDebuggerPane(string name)
	{
		string key = DebuggerWindowViewModel.NormalizePaneName(name);
		if (key is "memory" or "disassembly")
		{
			bool visible = key == "memory" ? ViewModel.ShowMemoryPane : ViewModel.ShowDisassemblyPane;
			if (!visible && !OpenDebuggerToolWindow(name))
				return false;
		}
		else if (!OpenDebuggerToolWindow(name))
		{
			return false;
		}
		UpdatePaneLayout();
		Control? target = key switch
		{
			"modules" => ModulesList ?? (Control?)ModulesPane,
			"memory" => MemoryAddressBox,
			"disassembly" => DisassemblyList ?? (Control?)DisassemblyAddressBox,
			"breakpoints" => BreakpointsList,
			"threads" => ThreadsList,
			"callstack" => CallStackList,
			"variables" or "locals" => VariablesTree,
			"evaluate" or "watch" => EvaluateBox,
			"output" => OutputTextBlock,
			_ => null,
		};
		if (target is null)
			return false;
		Dispatcher.UIThread.Post(() =>
		{
			try { target.Focus(); }
			catch { /* focus is best effort */ }
		}, DispatcherPriority.Input);
		try { target.Focus(); } catch { }
		return true;
	}

	private void UpdateExtendedPaneLayout()
	{
		if (MemoryPane is null || DisassemblyPane is null || ExtendedPaneSplitter is null)
			return;
		bool showMemory = ViewModel.ShowMemoryPane;
		bool showDisassembly = ViewModel.ShowDisassemblyPane;
		if (showMemory && showDisassembly)
		{
			Grid.SetColumn(MemoryPane, 0);
			Grid.SetColumnSpan(MemoryPane, 1);
			Grid.SetColumn(ExtendedPaneSplitter, 1);
			ExtendedPaneSplitter.IsVisible = true;
			Grid.SetColumn(DisassemblyPane, 2);
			Grid.SetColumnSpan(DisassemblyPane, 1);
		}
		else if (showMemory)
		{
			Grid.SetColumn(MemoryPane, 0);
			Grid.SetColumnSpan(MemoryPane, 3);
			ExtendedPaneSplitter.IsVisible = false;
		}
		else if (showDisassembly)
		{
			ExtendedPaneSplitter.IsVisible = false;
			Grid.SetColumn(DisassemblyPane, 0);
			Grid.SetColumnSpan(DisassemblyPane, 3);
		}
		else
		{
			ExtendedPaneSplitter.IsVisible = false;
		}
	}

	private void MemoryCopy_Click(object? sender, RoutedEventArgs e)
	{
		if (MemoryHexView is null)
			return;
		string text = MemoryHexView.HasSelection ? MemoryHexView.GetSelectedHexBytes() : (ViewModel.MemoryDocument is { } doc ? HexDocumentCopy(doc) : "");
		if (!string.IsNullOrEmpty(text))
			_ = CopyToClipboardAsync(text);
	}

	private static string HexDocumentCopy(DnSpy.App.Controls.HexDocument document)
	{
		try { return Convert.ToHexString(document.Bytes); }
		catch { return ""; }
	}

	private async void MemorySave_Click(object? sender, RoutedEventArgs e)
	{
		if (ViewModel.MemoryDocument is null)
		{
			ViewModel.SetStatusForUi(Localization.T("No memory buffer to save."), isError: true);
			return;
		}
		try
		{
			string? path = await _main.Dialogs.PickSaveFileAsync(Localization.T("Save Memory"), "Memory.bin", ".bin");
			if (!string.IsNullOrWhiteSpace(path))
				await ViewModel.SaveMemoryToFileAsync(path);
		}
		catch (Exception ex)
		{
			ViewModel.SetStatusForUi(string.Format(CultureInfo.CurrentCulture, Localization.T("Save failed: {0}"), ex.Message), isError: true);
		}
	}

	private void ToggleMemoryPane_Click(object? sender, RoutedEventArgs e)
	{
		ViewModel.ShowMemoryPane = !ViewModel.ShowMemoryPane;
		UpdateExtendedPaneLayout();
		if (ViewModel.ShowMemoryPane)
			FocusDebuggerPane("Memory");
	}

	private void ToggleDisassemblyPane_Click(object? sender, RoutedEventArgs e)
	{
		bool show = !ViewModel.ShowDisassemblyPane;
		ViewModel.ShowDisassemblyPane = show;
		UpdateExtendedPaneLayout();
		if (show)
		{
			_ = ViewModel.ShowDisassemblyForCurrentFrameAsync();
			FocusDebuggerPane("Disassembly");
		}
	}

	private void CallStackLanguageCs_Click(object? sender, RoutedEventArgs e) => ViewModel.CallStackLanguage = "C#";
	private void CallStackLanguageVb_Click(object? sender, RoutedEventArgs e) => ViewModel.CallStackLanguage = "Visual Basic";
	private void CallStackLanguageIl_Click(object? sender, RoutedEventArgs e) => ViewModel.CallStackLanguage = "IL";

	private void CallStackContextMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
	{
		if (sender is not ContextMenu menu)
			return;
		LocalizeMenuItems(menu.Items);
		foreach (var item in menu.Items.OfType<MenuItem>())
		{
			if (ReferenceEquals(item, CallStackSetNextMenuItem))
			{
				item.IsEnabled = ViewModel.CanSetNextStatement;
				ToolTip.SetTip(item, ViewModel.SetNextStatementSupportText);
			}
			else if (ReferenceEquals(item, CallStackUnwindMenuItem))
			{
				item.IsEnabled = ViewModel.CanUnwindToFrame;
				ToolTip.SetTip(item, ViewModel.UnwindToFrameSupportText);
			}
			else if (ReferenceEquals(item, CallStackEditAndContinueMenuItem))
			{
				item.IsEnabled = ViewModel.CanEditAndContinue;
				ToolTip.SetTip(item, ViewModel.EditAndContinueSupportText);
			}
		}
	}

	private void SetNextStatementButton_Click(object? sender, RoutedEventArgs e) =>
		_ = PromptSetNextStatementAsync();

	private void SetNextStatementMenu_Click(object? sender, RoutedEventArgs e) =>
		_ = PromptSetNextStatementAsync();

	private async Task PromptSetNextStatementAsync()
	{
		if (ViewModel.SelectedFrame is not { } frame || string.IsNullOrWhiteSpace(frame.SourcePath) || frame.Line <= 0)
		{
			ViewModel.SetStatusForUi(Localization.T("Set Next Statement requires a selected stack frame with a source location."), isError: true);
			return;
		}
		try
		{
			var dialog = new InputDialog(
				Localization.T("Set Next Statement"),
				string.Format(CultureInfo.CurrentCulture, Localization.T("Target source line in {0} (currently stopped at line {1}):"), Path.GetFileName(frame.SourcePath), frame.Line),
				frame.Line.ToString(CultureInfo.InvariantCulture),
				Localization.T("line"));
			var result = await dialog.ShowDialog<string?>(this);
			if (string.IsNullOrWhiteSpace(result))
				return;
			if (!int.TryParse(result.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int line) || line <= 0)
			{
				ViewModel.SetStatusForUi(Localization.T("Enter a positive line number for Set Next Statement."), isError: true);
				return;
			}
			await ViewModel.SetNextStatementAsync(frame.SourcePath!, line, null);
		}
		catch
		{
			// Prompt failures leave the current statement untouched.
		}
	}

	private void UnwindToFrameMenu_Click(object? sender, RoutedEventArgs e) =>
		_ = ViewModel.UnwindToSelectedFrameAsync();

	private void EditAndContinueMenu_Click(object? sender, RoutedEventArgs e) =>
		_ = ViewModel.ApplyEditAndContinueAsync();

	private void ReloadAllMethodBodiesMenu_Click(object? sender, RoutedEventArgs e) =>
		_ = ViewModel.ReloadAllMethodBodiesAsync();

	private void VariableContextMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
	{
		if (sender is not ContextMenu menu)
			return;
		LocalizeMenuItems(menu.Items);
		VariableNodeViewModel? variable = (menu.PlacementTarget as Control)?.DataContext as VariableNodeViewModel ?? ViewModel.SelectedVariable;
		foreach (var item in menu.Items.OfType<MenuItem>())
		{
			if (string.Equals(item.Header as string, Localization.T("Show in Memory"), StringComparison.Ordinal))
			{
				bool canShow = ViewModel.CanShowInMemory(variable);
				item.IsEnabled = canShow;
				ToolTip.SetTip(item, canShow
					? Localization.T("Open the Memory pane at this address (DAP readMemory when supported, otherwise ClrMD fallback).")
					: Localization.T("Show in Memory is unavailable: this variable has no memory address (DAP memoryReference)."));
			}
			else if (string.Equals(item.Header as string, Localization.T("Make Object ID"), StringComparison.Ordinal))
			{
				item.IsEnabled = ViewModel.CanMakeObjectId(variable);
				ToolTip.SetTip(item, Localization.T("Assign an object ID ($1, $2, ...) to this value for reuse in the Evaluate/Watch windows."));
			}
			else if (string.Equals(item.Header as string, Localization.T("Delete Object ID"), StringComparison.Ordinal))
			{
				item.IsEnabled = ViewModel.CanDeleteObjectId(variable);
				ToolTip.SetTip(item, Localization.T("Remove the object ID from this value."));
			}
		}
	}

	private void ShowInMemoryMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: WatchItemViewModel watch })
		{
			ViewModel.ShowMemoryPane = true;
			UpdateExtendedPaneLayout();
			_ = ViewModel.ShowWatchInMemoryAsync(watch);
			FocusDebuggerPane("Memory");
			return;
		}
		if (sender is Control { DataContext: VariableNodeViewModel fromData } && fromData.IsValueNode)
		{
			ViewModel.SelectedVariable = fromData;
			ViewModel.ShowMemoryPane = true;
			UpdateExtendedPaneLayout();
			_ = ViewModel.ShowInMemoryAsync(fromData);
			FocusDebuggerPane("Memory");
			return;
		}
		VariableNodeViewModel? variable = GetVariableFromMenu(sender) ?? ViewModel.SelectedVariable;
		if (variable is null)
			return;
		ViewModel.ShowMemoryPane = true;
		UpdateExtendedPaneLayout();
		_ = ViewModel.ShowInMemoryAsync(variable);
		FocusDebuggerPane("Memory");
	}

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

	public Task<bool> AddFunctionBreakpointAsync(DapFunctionBreakpointSpec spec) =>
		RunGuardedAsync(() => ViewModel.AddFunctionBreakpointAsync(spec));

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
	public Task<bool> BreakAllAsync() => RunGuardedAsync(() => ViewModel.BreakAllAsync());
	public Task<bool> ContinueAllAsync() => RunGuardedAsync(() => ViewModel.ContinueAllAsync());
	public Task<bool> DetachAllAsync() => RunGuardedAsync(() => ViewModel.DetachAllAsync());
	public Task<bool> TerminateAllAsync() => RunGuardedAsync(() => ViewModel.TerminateAllAsync());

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

	private void OnMemorySearchMatchRequested(object? sender, long offset)
	{
		if (MemoryHexView is null || offset < 0)
			return;
		MemoryHexView.GoToOffset(offset);
		int length = Math.Max(1, ViewModel.MemorySearchMatchLength);
		try { MemoryHexView.SelectRange(offset, length); } catch { }
	}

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
		CultureService.Changed -= OnCultureChanged;
		ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
		ViewModel.CopyTextRequested -= OnCopyTextRequested;
		ViewModel.FocusRequested -= OnFocusRequested;
		ViewModel.SaveTextFileRequested -= OnSaveTextFileRequested;
		ViewModel.GoToSourceRequested -= OnGoToSourceRequested;
		ViewModel.RunToCursorRequested -= OnRunToCursorRequested;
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
		else if (e.PropertyName is nameof(DebuggerWindowViewModel.ShowMemoryPane)
			or nameof(DebuggerWindowViewModel.ShowDisassemblyPane)
			or nameof(DebuggerWindowViewModel.ShowAnyExtendedPane)
			or nameof(DebuggerWindowViewModel.ShowModulesPane)
			or nameof(DebuggerWindowViewModel.ShowBreakpointsPane)
			or nameof(DebuggerWindowViewModel.ShowProcessesPane)
			or nameof(DebuggerWindowViewModel.ShowThreadsPane)
			or nameof(DebuggerWindowViewModel.ShowCallStackPane)
			or nameof(DebuggerWindowViewModel.ShowVariablesPane)
			or nameof(DebuggerWindowViewModel.ShowAutosPane)
			or nameof(DebuggerWindowViewModel.ShowStaticFieldsPane)
			or nameof(DebuggerWindowViewModel.ShowEvaluatePane)
			or nameof(DebuggerWindowViewModel.ShowOutputPane))
		{
			UpdatePaneLayout();
			UpdateExtendedPaneLayout();
		}
	}

	private void OnCopyTextRequested(object? sender, string text) =>
		_ = CopyToClipboardAsync(text);

	private void OnFocusRequested(object? sender, EventArgs e)
	{
		if (_isClosed)
			return;
		try
		{
			if (WindowState == WindowState.Minimized)
				WindowState = WindowState.Normal;
			Activate();
		}
		catch
		{
			// Focus is best effort.
		}
	}

	private async void OnSaveTextFileRequested(object? sender, string text)
	{
		try
		{
			string? path = await _main.Dialogs.PickSaveFileAsync(Localization.T("Export Breakpoints"), "Breakpoints.txt", ".txt");
			if (string.IsNullOrWhiteSpace(path))
				return;
			await File.WriteAllTextAsync(path, text ?? "");
			ViewModel.SetStatusForUi(string.Format(CultureInfo.CurrentCulture, Localization.T("Exported to {0}."), path));
		}
		catch (Exception ex)
		{
			ViewModel.SetStatusForUi(string.Format(CultureInfo.CurrentCulture, Localization.T("Export failed: {0}"), ex.Message), isError: true);
		}
	}

	private async void OnGoToSourceRequested(object? sender, (string FilePath, int Line, bool NewTab) request)
	{
		try
		{
			var integration = ResolveIntegration();
			bool ok = false;
			if (integration is not null)
				ok = await integration.OpenSourceLocationAsync(request.FilePath, request.Line, request.NewTab).ConfigureAwait(true);
			if (!ok && File.Exists(request.FilePath))
			{
				var doc = await _main.OpenSourceFileAsync(request.FilePath, request.Line, request.NewTab).ConfigureAwait(true);
				ok = doc is not null;
			}
			ViewModel.SetStatusForUi(ok
				? string.Format(CultureInfo.CurrentCulture, Localization.T("Opened source {0}:{1}."), Path.GetFileName(request.FilePath), request.Line)
				: string.Format(CultureInfo.CurrentCulture, Localization.T("Could not open source {0}:{1}."), request.FilePath, request.Line));
		}
		catch (Exception ex)
		{
			ViewModel.SetStatusForUi(string.Format(CultureInfo.CurrentCulture, Localization.T("Go to source failed: {0}"), ex.Message), isError: true);
		}
	}

	private async void OnRunToCursorRequested(object? sender, (string SourcePath, int Line) request)
	{
		try
		{
			var integration = ResolveIntegration();
			bool ok = integration is not null &&
				await integration.RunToCursorAtFrameAsync(ViewModel.SelectedFrame).ConfigureAwait(true);
			if (!ok)
				ViewModel.SetStatusForUi(Localization.T("Run To Cursor requires an open document mapping the frame source line."));
		}
		catch (Exception ex)
		{
			ViewModel.SetStatusForUi(string.Format(CultureInfo.CurrentCulture, Localization.T("Run To Cursor failed: {0}"), ex.Message), isError: true);
		}
	}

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

	private async Task<string?> PasteFromClipboardAsync()
	{
		try
		{
			var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
			if (clipboard is not null)
				return await clipboard.TryGetTextAsync();
		}
		catch
		{
			// Clipboard failures are non-fatal.
		}
		return null;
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
				ViewModel.SetStatusForUi(string.Format(CultureInfo.CurrentCulture, Localization.T("Environment updated ({0})."), ViewModel.EnvironmentSummaryText));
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
			if (accepted && dialog.ResultAttachRequests.Count > 0)
			{
				ViewModel.AttachPidText = dialog.ResultAttachRequests[0].ProcessId.ToString(CultureInfo.InvariantCulture);
				await ViewModel.AttachManyAsync(dialog.ResultAttachRequests);
			}
			else if (accepted && dialog.ResultProcessIds.Count > 0)
			{
				ViewModel.AttachPidText = dialog.ResultProcessId.ToString(CultureInfo.InvariantCulture);
				await ViewModel.AttachManyAsync(dialog.ResultProcessIds);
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

	/// <summary>
	/// Opens/focuses the docked Modules tool pane fed by DAP module events plus the persisted
	/// Module Breakpoints editor (baseline Modules tool window parity).
	/// </summary>
	public Task ShowModulesDialogAsync()
	{
		ViewModel.ShowModulesPane = true;
		UpdatePaneLayout();
		Dispatcher.UIThread.Post(() =>
		{
			try { ModulesFilterBox?.Focus(); }
			catch { /* focus is best effort */ }
		}, DispatcherPriority.Input);
		return Task.CompletedTask;
	}

	private ModulesDialogViewModel? ModulesVm => ViewModel.ModulesViewModel;

	private void SetModulesStatus(string status)
	{
		if (ModulesVm is { } vm)
			vm.StatusText = status;
		if (!string.IsNullOrWhiteSpace(status))
			ViewModel.SetStatusForUi(status);
	}

	private void ModulesClose_Click(object? sender, RoutedEventArgs e)
	{
		ViewModel.ShowModulesPane = false;
		UpdatePaneLayout();
	}

	private ModuleRowViewModel? GetModuleRowFromControl(object? sender) =>
		(sender as Control)?.DataContext as ModuleRowViewModel ?? ModulesVm?.SelectedItem;

	private async Task CopyModulesTextAsync(string? text)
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
			// Clipboard is best effort.
		}
	}

	private async void ModuleCopyMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is { } vm)
			await CopyModulesTextAsync(vm.GetCopyText(GetModuleRowFromControl(sender)));
	}

	private async void ModuleCopyAllMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is { } vm)
			await CopyModulesTextAsync(vm.GetAllText());
	}

	private async void ModuleCopyFilenameMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is { } vm)
			await CopyModulesTextAsync(vm.GetCopyFilenameText(GetModuleRowFromControl(sender)));
	}

	private void ModuleOpenFolderMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is { } vm)
			SetModulesStatus(vm.OpenContainingFolder(GetModuleRowFromControl(sender)));
	}

	private async void ModuleGoToMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is { } vm)
			SetModulesStatus(await vm.GoToModuleAsync(GetModuleRowFromControl(sender)));
	}

	private async void ModuleLoadMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is { } vm)
			SetModulesStatus(await vm.LoadModuleAsync(GetModuleRowFromControl(sender)));
	}

	private async void ModuleSaveMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is { } vm)
			SetModulesStatus(await vm.SaveModuleAsync(GetModuleRowFromControl(sender)));
	}

	private async void ModulesShowInMemory_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is { } vm)
			SetModulesStatus(await vm.ShowInMemoryAsync(vm.SelectedItem));
	}

	private async void ModuleShowInMemoryMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is not { } vm)
			return;
		int windowIndex = 0;
		if (sender is MenuItem { CommandParameter: string tag } && int.TryParse(tag, out int parsed))
			windowIndex = Math.Clamp(parsed, 0, 3);
		SetModulesStatus(await vm.ShowInMemoryAsync(vm.SelectedItem, windowIndex));
	}

	private void ModulesList_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (ModulesVm is { } vm && (e.Source as Control)?.DataContext is ModuleRowViewModel row)
			vm.SelectedItem = row;
	}

	private async void ModulesImportBreakpoints_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is not { } vm)
			return;
		try
		{
			var files = await _main.Dialogs.PickFilesAsync(Localization.T("Import Module Breakpoints"));
			if (files is null || files.Length == 0)
				return;
			int count = 0;
			foreach (string file in files)
			{
				if (!File.Exists(file))
					continue;
				var result = DebugBreakpointXml.Deserialize(await File.ReadAllTextAsync(file));
				count += vm.ModuleBreakpoints.ImportSaved(result.ModuleBreakpoints);
				if (result.ModuleBreakpoints.Count == 0 && result.CodeBreakpoints.Count > 0)
					count += vm.ModuleBreakpoints.ImportSaved(result.CodeBreakpoints.Select(b => new SavedDebuggerModuleBreakpoint
					{
						NamePattern = Path.GetFileName(b.FilePath),
						PathPattern = null,
						Enabled = b.Enabled,
					}).Where(s => !string.IsNullOrWhiteSpace(s.NamePattern)));
			}
			SetModulesStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Imported {0} module breakpoint(s)."), count));
		}
		catch (Exception ex)
		{
			SetModulesStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Import failed: {0}"), ex.Message));
		}
	}

	private async void ModulesExportBreakpoints_Click(object? sender, RoutedEventArgs e)
	{
		if (ModulesVm is not { } vm)
			return;
		try
		{
			string? path = await _main.Dialogs.PickSaveFileAsync(Localization.T("Export Module Breakpoints"), "ModuleBreakpoints.xml", ".xml");
			if (string.IsNullOrWhiteSpace(path))
				return;
			string xml = DebugBreakpointXml.SerializeModuleBreakpoints(vm.ModuleBreakpoints.ExportSaved());
			await File.WriteAllTextAsync(path, xml);
			SetModulesStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Exported {0} module breakpoint(s) to {1}."), vm.ModuleBreakpoints.ExportSaved().Count, path));
		}
		catch (Exception ex)
		{
			SetModulesStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Export failed: {0}"), ex.Message));
		}
	}

	private void ModuleBreakpointItem_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (sender is Control { DataContext: ModuleBreakpointRowViewModel row } control)
		{
			_contextModuleBreakpoint = row;
			_contextModuleBreakpointControl = control;
			if (ModulesVm is { } vm)
				vm.SelectedModuleBreakpoint = row;
		}
	}

	private void ModuleBreakpointToggle_Click(object? sender, RoutedEventArgs e)
	{
		var row = _contextModuleBreakpoint ?? ModulesVm?.SelectedModuleBreakpoint;
		if (row is not null)
			row.Enabled = !row.Enabled;
	}

	private void ModuleBreakpointRemove_Click(object? sender, RoutedEventArgs e)
	{
		var row = _contextModuleBreakpoint ?? ModulesVm?.SelectedModuleBreakpoint;
		if (row is null || ModulesVm is not { } vm)
			return;
		vm.ModuleBreakpoints.Remove(row);
		if (ReferenceEquals(vm.SelectedModuleBreakpoint, row))
			vm.SelectedModuleBreakpoint = null;
		_contextModuleBreakpoint = null;
		_contextModuleBreakpointControl = null;
	}

	private void ModuleBreakpointEditModuleName_Click(object? sender, RoutedEventArgs e) =>
		FocusModuleBreakpointField(_contextModuleBreakpoint ?? ModulesVm?.SelectedModuleBreakpoint, "ModuleName", _contextModuleBreakpointControl);

	private void ModuleBreakpointEditProcessName_Click(object? sender, RoutedEventArgs e) =>
		FocusModuleBreakpointField(_contextModuleBreakpoint ?? ModulesVm?.SelectedModuleBreakpoint, "ProcessName", _contextModuleBreakpointControl);

	private void ModuleBreakpointEditAppDomainName_Click(object? sender, RoutedEventArgs e) =>
		FocusModuleBreakpointField(_contextModuleBreakpoint ?? ModulesVm?.SelectedModuleBreakpoint, "AppDomainName", _contextModuleBreakpointControl);

	private Control? FindModuleBreakpointRowControl(ModuleBreakpointRowViewModel row)
	{
		if (ModulesBreakpointsList is null)
			return null;
		return ModulesBreakpointsList.GetVisualDescendants()
			.OfType<Control>()
			.FirstOrDefault(c => ReferenceEquals(c.DataContext, row) && c.ContextMenu is not null);
	}

	private void FocusModuleBreakpointField(ModuleBreakpointRowViewModel? row, string tag, Control? rowControl = null)
	{
		if (row is null)
			return;
		if (ModulesVm is { } vm)
			vm.SelectedModuleBreakpoint = row;
		_contextModuleBreakpoint = row;
		var root = rowControl ?? FindModuleBreakpointRowControl(row);
		var box = root?.GetVisualDescendants().OfType<TextBox>()
			.FirstOrDefault(t => string.Equals(t.Tag as string, tag, StringComparison.Ordinal));
		if (box is null)
			return;
		Dispatcher.UIThread.Post(() =>
		{
			try
			{
				if (ModulesVm is { } currentVm)
					currentVm.SelectedModuleBreakpoint = row;
				box.Focus();
				box.SelectAll();
			}
			catch
			{
				// Focus is best effort.
			}
		}, DispatcherPriority.Input);
		try { box.Focus(); } catch { }
	}

	// ---------------------------------------------------------------------
	// Breakpoints panel
	// ---------------------------------------------------------------------

	private void BreakpointItem_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (sender is Control { DataContext: BreakpointItemViewModel breakpoint })
		{
			ViewModel.SelectedBreakpoint = breakpoint;
			_contextBreakpoint = breakpoint;
		}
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
		return _contextBreakpoint ?? ViewModel.SelectedBreakpoint;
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

	private void GoToBreakpointSourceMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetBreakpointFromMenu(sender) is { } breakpoint)
			ViewModel.GoToBreakpointSource(breakpoint);
	}

	private void ResetBreakpointHitCountMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetBreakpointFromMenu(sender) is { } breakpoint)
			ViewModel.ResetHitCount(breakpoint);
	}

	private void CopyBreakpointRowMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetBreakpointFromMenu(sender) is { } breakpoint)
			_ = CopyToClipboardAsync(ViewModel.GetBreakpointRowCopyText(breakpoint));
	}

	private async void RemoveBreakpointMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetBreakpointFromMenu(sender) is { } breakpoint)
			await ViewModel.RemoveBreakpointAsync(breakpoint);
	}

	private async void ExportBreakpoints_Click(object? sender, RoutedEventArgs e)
	{
		bool selectedOnly = ViewModel.SelectedBreakpoints.Count > 0;
		await ExportBreakpointsXmlAsync(selectedOnly);
	}

	private async Task ExportBreakpointsXmlAsync(bool selectedOnly)
	{
		try
		{
			string? path = await _main.Dialogs.PickSaveFileAsync(selectedOnly ? Localization.T("Export Selected Breakpoints") : Localization.T("Export Matching Breakpoints"), "Breakpoints.xml", ".xml");
			if (!string.IsNullOrWhiteSpace(path))
				await ViewModel.ExportBreakpointsXmlToAsync(path, selectedOnly, includeModuleBreakpoints: false);
		}
		catch (Exception ex)
		{
			ViewModel.SetStatusForUi(string.Format(CultureInfo.CurrentCulture, Localization.T("Export failed: {0}"), ex.Message), isError: true);
		}
	}

	private async void ExportSelectedBreakpointsMenu_Click(object? sender, RoutedEventArgs e) => await ExportBreakpointsXmlAsync(selectedOnly: true);
	private async void ExportMatchingBreakpointsMenu_Click(object? sender, RoutedEventArgs e) => await ExportBreakpointsXmlAsync(selectedOnly: false);

	private async void ImportBreakpoints_Click(object? sender, RoutedEventArgs e) => await ImportBreakpointsAsync();
	private async void ImportBreakpointsMenu_Click(object? sender, RoutedEventArgs e) => await ImportBreakpointsAsync();

	private async Task ImportBreakpointsAsync()
	{
		try
		{
			var files = await _main.Dialogs.PickFilesAsync(Localization.T("Import Breakpoints"));
			if (files is null || files.Length == 0)
				return;
			foreach (string file in files)
			{
				if (!File.Exists(file))
					continue;
				string xml = await File.ReadAllTextAsync(file);
				await ViewModel.ImportBreakpointsXmlAsync(xml);
			}
		}
		catch (Exception ex)
		{
			ViewModel.SetStatusForUi(string.Format(CultureInfo.CurrentCulture, Localization.T("Import failed: {0}"), ex.Message), isError: true);
		}
	}

	private void BreakpointsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (BreakpointsList is null)
			return;
		ViewModel.SetSelectedBreakpoints(BreakpointsList.SelectedItems?.OfType<BreakpointItemViewModel>() ?? Array.Empty<BreakpointItemViewModel>());
	}

	private async void RemoveMatchingBreakpoints_Click(object? sender, RoutedEventArgs e) => await ViewModel.RemoveMatchingBreakpointsAsync();
	private async void ToggleMatchingBreakpoints_Click(object? sender, RoutedEventArgs e) => await ViewModel.ToggleMatchingBreakpointsAsync();
	private async void RemoveMatchingBreakpointsMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.RemoveMatchingBreakpointsAsync();
	private async void ToggleMatchingBreakpointsMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.ToggleMatchingBreakpointsAsync();
	private async void RemoveSelectedBreakpointsMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.RemoveSelectedBreakpointsAsync();
	private async void EnableSelectedBreakpointsMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.SetBreakpointsEnabledAsync(true, selectedOnly: true);
	private async void DisableSelectedBreakpointsMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.SetBreakpointsEnabledAsync(false, selectedOnly: true);

	private void CopyBreakpoints_Click(object? sender, RoutedEventArgs e) => ViewModel.CopySelectedOrAllBreakpoints();

	private void ResetHitCounts_Click(object? sender, RoutedEventArgs e) => ViewModel.ResetAllHitCounts();

	public Task ShowEditBreakpointDialogAsync(BreakpointItemViewModel breakpoint) =>
		OpenBreakpointEditorAsync(breakpoint);

	private async Task OpenBreakpointEditorAsync(BreakpointItemViewModel breakpoint)
	{
		try
		{
			var vm = breakpoint.IsFunctionBreakpoint
				? BreakpointSettingsViewModel.ForEditFunction(breakpoint.FunctionName, breakpoint.ToSpec())
				: BreakpointSettingsViewModel.ForEdit(breakpoint.FilePath, breakpoint.Line, breakpoint.ToSpec());
			var dialog = new BreakpointSettingsDialog(vm, _main.Dialogs);
			ActiveBreakpointSettingsDialog = dialog;
			try
			{
				bool accepted = await dialog.ShowDialog<bool>(this);
				if (accepted)
				{
					if (breakpoint.IsFunctionBreakpoint && dialog.ResultFunctionSpec is { } functionSpec)
						await ViewModel.UpdateFunctionBreakpointAsync(breakpoint, functionSpec);
					else if (dialog.ResultSpec is { } spec)
						await ViewModel.UpdateBreakpointOptionsAsync(breakpoint, spec);
				}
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

	private async void NewFunctionBreakpoint_Click(object? sender, RoutedEventArgs e) =>
		await ShowNewFunctionBreakpointDialogAsync();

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
			ActiveBreakpointSettingsDialog = dialog;
			try
			{
				bool accepted = await dialog.ShowDialog<bool>(this);
				if (accepted && dialog.ResultFunctionSpec is { } functionSpec)
					await ViewModel.AddFunctionBreakpointAsync(functionSpec);
				else if (accepted && dialog.ResultSpec is { } spec)
					await ViewModel.AddBreakpointAsync(dialog.ResultFilePath, dialog.ResultLine, spec);
			}
			finally
			{
				if (ReferenceEquals(ActiveBreakpointSettingsDialog, dialog))
					ActiveBreakpointSettingsDialog = null;
			}
		}
		catch
		{
			// Dialog failures leave the debugger usable.
		}
	}

	public async Task ShowNewFunctionBreakpointDialogAsync()
	{
		try
		{
			var vm = BreakpointSettingsViewModel.ForNewFunction(null);
			var dialog = new BreakpointSettingsDialog(vm, _main.Dialogs);
			ActiveBreakpointSettingsDialog = dialog;
			try
			{
				bool accepted = await dialog.ShowDialog<bool>(this);
				if (accepted && dialog.ResultFunctionSpec is { } functionSpec)
					await ViewModel.AddFunctionBreakpointAsync(functionSpec);
			}
			finally
			{
				if (ReferenceEquals(ActiveBreakpointSettingsDialog, dialog))
					ActiveBreakpointSettingsDialog = null;
			}
		}
		catch
		{
			// Dialog failures leave the debugger usable.
		}
	}

	// ---------------------------------------------------------------------
	// Processes pane
	// ---------------------------------------------------------------------

	private void ProcessItem_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (sender is Control { DataContext: DebugProcessSessionViewModel process })
			_contextProcess = process;
	}

	private DebugProcessSessionViewModel? GetProcessFromControl(object? sender) =>
		(sender as Control)?.DataContext as DebugProcessSessionViewModel ?? _contextProcess ?? ViewModel.SelectedProcess;

	private void ActivateProcessMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetProcessFromControl(sender) is { } process)
			ViewModel.ActiveProcess = process;
	}

	private async void ContinueProcessRow_Click(object? sender, RoutedEventArgs e)
	{
		if (GetProcessFromControl(sender) is { } process)
			await ViewModel.ContinueProcessAsync(process);
	}

	private async void BreakProcessRow_Click(object? sender, RoutedEventArgs e)
	{
		if (GetProcessFromControl(sender) is { } process)
			await ViewModel.PauseProcessAsync(process);
	}

	private async void StepOverProcessRow_Click(object? sender, RoutedEventArgs e) => await ViewModel.StepOverProcessAsync(GetProcessFromControl(sender));
	private async void StepIntoProcessRow_Click(object? sender, RoutedEventArgs e) => await ViewModel.StepIntoProcessAsync(GetProcessFromControl(sender));
	private async void StepOutProcessRow_Click(object? sender, RoutedEventArgs e) => await ViewModel.StepOutProcessAsync(GetProcessFromControl(sender));
	private async void StepOverProcessMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.StepOverProcessAsync(GetProcessFromControl(sender));
	private async void StepIntoProcessMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.StepIntoProcessAsync(GetProcessFromControl(sender));
	private async void StepOutProcessMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.StepOutProcessAsync(GetProcessFromControl(sender));

	private async void DetachProcessRow_Click(object? sender, RoutedEventArgs e)
	{
		if (GetProcessFromControl(sender) is { } process)
			await ViewModel.DetachProcessAsync(process);
	}

	private async void TerminateProcessRow_Click(object? sender, RoutedEventArgs e)
	{
		if (GetProcessFromControl(sender) is { } process)
			await ViewModel.TerminateProcessAsync(process);
	}

	private async void ContinueProcessMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.ContinueProcessAsync(GetProcessFromControl(sender));
	private async void BreakProcessMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.PauseProcessAsync(GetProcessFromControl(sender));
	private async void DetachProcessMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.DetachProcessAsync(GetProcessFromControl(sender));
	private async void TerminateProcessMenu_Click(object? sender, RoutedEventArgs e) => await ViewModel.TerminateProcessAsync(GetProcessFromControl(sender));

	// ---------------------------------------------------------------------
	// Threads pane
	// ---------------------------------------------------------------------

	private ThreadItemViewModel? GetThreadFromControl(object? sender) =>
		(sender as Control)?.DataContext as ThreadItemViewModel ?? _contextThread ?? ViewModel.SelectedThread;

	private void ThreadsList_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if ((e.Source as Control)?.DataContext is ThreadItemViewModel thread)
			_contextThread = thread;
		else if (sender is Control { DataContext: ThreadItemViewModel fromSender })
			_contextThread = fromSender;
	}

	private void SwitchThreadMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetThreadFromControl(sender) is { } thread)
			ViewModel.SwitchThread(thread);
	}

	private async void RenameThreadMenu_Click(object? sender, RoutedEventArgs e)
	{
		var thread = GetThreadFromControl(sender);
		if (thread is null)
			return;
		try
		{
			string? alias = await _main.Dialogs.PromptAsync(Localization.T("Rename Thread"), string.Format(CultureInfo.CurrentCulture, Localization.T("Display alias for thread #{0} ({1}):"), thread.Id, thread.Name), thread.Alias, Localization.T("alias (empty to clear)"));
			if (alias is not null)
				ViewModel.RenameThread(thread, alias);
		}
		catch
		{
		}
	}

	private async void CopyThreadMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetThreadFromControl(sender) is { } thread)
			await CopyToClipboardAsync(thread.CopyText);
	}

	private async void CopyAllThreadsMenu_Click(object? sender, RoutedEventArgs e)
	{
		await CopyToClipboardAsync(string.Join(Environment.NewLine, ViewModel.Threads.Select(t => t.CopyText)));
	}

	private void SelectAllThreadsMenu_Click(object? sender, RoutedEventArgs e) => ThreadsList?.SelectAll();

	private async void FreezeThreadMenu_Click(object? sender, RoutedEventArgs e)
	{
		var thread = GetThreadFromControl(sender);
		if (thread is null && ThreadsList?.SelectedItem is ThreadItemViewModel selected)
			thread = selected;
		await ViewModel.FreezeThreadAsync(thread);
	}

	private async void ThawThreadMenu_Click(object? sender, RoutedEventArgs e)
	{
		var thread = GetThreadFromControl(sender);
		if (thread is null && ThreadsList?.SelectedItem is ThreadItemViewModel selected)
			thread = selected;
		await ViewModel.ThawThreadAsync(thread);
	}

	// ---------------------------------------------------------------------
	// Call Stack pane
	// ---------------------------------------------------------------------

	private void CallStackList_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if ((e.Source as Control)?.DataContext is StackFrameItemViewModel frame)
			_contextFrame = frame;
		else if (sender is Control { DataContext: StackFrameItemViewModel fromSender })
			_contextFrame = fromSender;
	}

	private StackFrameItemViewModel? GetFrameFromControl(object? sender) =>
		(sender as Control)?.DataContext as StackFrameItemViewModel ?? _contextFrame ?? ViewModel.SelectedFrame;

	private void SwitchFrameMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetFrameFromControl(sender) is { } frame)
			ViewModel.SwitchToFrame(frame);
	}

	private void GoToFrameSourceMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetFrameFromControl(sender) is { } frame)
			ViewModel.GoToFrameSource(frame, newTab: false);
	}

	private void GoToFrameSourceNewTabMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetFrameFromControl(sender) is { } frame)
			ViewModel.GoToFrameSource(frame, newTab: true);
	}

	private async void GoToFrameDisassemblyMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetFrameFromControl(sender) is { } frame)
			await ViewModel.GoToFrameDisassemblyAsync(frame);
	}

	private async void RunToCursorFrameMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetFrameFromControl(sender) is { } frame)
		{
			var integration = ResolveIntegration();
			if (integration is not null)
				await integration.RunToCursorAtFrameAsync(frame);
			else
				ViewModel.SetStatusForUi(Localization.T("Run To Cursor requires an open main window integration."));
		}
	}

	private async void ToggleFrameBreakpointMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetFrameFromControl(sender) is { } frame)
			await ViewModel.ToggleBreakpointAtFrameAsync(frame);
	}

	private async void DeleteFrameBreakpointMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetFrameFromControl(sender) is { } frame)
			await ViewModel.RemoveBreakpointAtFrameAsync(frame);
	}

	private async void FrameBreakpointSettingsMenu_Click(object? sender, RoutedEventArgs e)
	{
		var frame = GetFrameFromControl(sender);
		if (frame is null || string.IsNullOrWhiteSpace(frame.SourcePath))
			return;
		var existing = ViewModel.FindBreakpointForFrame(frame);
		if (existing is not null)
		{
			await OpenBreakpointEditorAsync(existing);
			return;
		}
		try
		{
			var vm = BreakpointSettingsViewModel.ForNew(frame.SourcePath, frame.Line);
			var dialog = new BreakpointSettingsDialog(vm, _main.Dialogs);
			ActiveBreakpointSettingsDialog = dialog;
			try
			{
				bool accepted = await dialog.ShowDialog<bool>(this);
				if (accepted && dialog.ResultSpec is { } spec)
					await ViewModel.AddBreakpointAsync(dialog.ResultFilePath, dialog.ResultLine, spec);
			}
			finally
			{
				if (ReferenceEquals(ActiveBreakpointSettingsDialog, dialog))
					ActiveBreakpointSettingsDialog = null;
			}
		}
		catch
		{
		}
	}

	private async void CopyFrameMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetFrameFromControl(sender) is { } frame)
			await CopyToClipboardAsync(frame.DisplayText);
	}

	private async void CopyAllFramesMenu_Click(object? sender, RoutedEventArgs e)
	{
		await CopyToClipboardAsync(string.Join(Environment.NewLine, ViewModel.StackFrames.Select(f => f.DisplayText)));
	}

	private void SelectAllFramesMenu_Click(object? sender, RoutedEventArgs e) => CallStackList?.SelectAll();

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

	private async void EditWatchResultMenu_Click(object? sender, RoutedEventArgs e)
	{
		var watch = GetWatchFromControl(sender);
		if (watch is null)
			return;
		if (!ViewModel.CanEditWatchResult)
		{
			ViewModel.SetStatusForUi(ViewModel.EditWatchResultNote, isError: true);
			return;
		}
		try
		{
			var dialog = new InputDialog(Localization.T("Edit Watch Result"), string.Format(CultureInfo.CurrentCulture, Localization.T("New result for '{0}':"), watch.Expression), watch.Result, Localization.T("value"));
			var result = await dialog.ShowDialog<string?>(this);
			if (result is not null)
				await ViewModel.EditWatchResultAsync(watch, result);
		}
		catch
		{
		}
	}

	private void CopyWatchValueMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetWatchFromControl(sender) is { } watch)
			ViewModel.CopyWatchValue(watch);
	}

	private void CopyWatchExpressionMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetWatchFromControl(sender) is { } watch)
			ViewModel.CopyWatchExpression(watch);
	}

	private void AddWatchExpressionMenu_Click(object? sender, RoutedEventArgs e)
	{
		if (GetWatchFromControl(sender) is { } watch)
			ViewModel.EvaluateExpression = watch.Expression;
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
			var dialog = new InputDialog(Localization.T("Edit Watch Expression"), string.Format(CultureInfo.CurrentCulture, Localization.T("Expression for watch '{0}':"), watch.Expression), watch.Expression, Localization.T("expression"));
			var result = await dialog.ShowDialog<string?>(this);
			if (result is not null)
				await ViewModel.EditWatchAsync(watch, result);
		}
		catch
		{
			// Prompt failures leave the watch unchanged.
		}
	}

	private void EvaluatorLanguageCs_Click(object? sender, RoutedEventArgs e) => ViewModel.SelectedEvaluatorLanguage = "C#";
	private void EvaluatorLanguageVb_Click(object? sender, RoutedEventArgs e) => ViewModel.SelectedEvaluatorLanguage = "Visual Basic";

	private void CopyEvaluateExpressionMenu_Click(object? sender, RoutedEventArgs e) => ViewModel.CopyEvaluateExpression();

	private async void PasteEvaluateExpressionMenu_Click(object? sender, RoutedEventArgs e)
	{
		string? text = await PasteFromClipboardAsync();
		ViewModel.PasteExpression(text);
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

	private async void MakeObjectIdMenu_Click(object? sender, RoutedEventArgs e) =>
		await ViewModel.MakeObjectIdAsync(GetVariableFromMenu(sender) ?? ViewModel.SelectedVariable);

	private async void DeleteObjectIdMenu_Click(object? sender, RoutedEventArgs e) =>
		await ViewModel.DeleteObjectIdAsync(GetVariableFromMenu(sender) ?? ViewModel.SelectedVariable);

	private void ExpandVariableMenu_Click(object? sender, RoutedEventArgs e) =>
		ViewModel.ExpandVariable(GetVariableFromMenu(sender));

	private void CollapseVariableMenu_Click(object? sender, RoutedEventArgs e) =>
		ViewModel.CollapseVariable(GetVariableFromMenu(sender));

	private void ExpandAllVariablesMenu_Click(object? sender, RoutedEventArgs e) => ViewModel.ExpandAllVariables();
	private void CollapseAllVariablesMenu_Click(object? sender, RoutedEventArgs e) => ViewModel.CollapseAllVariables();

	private void ToggleShowOnlyPublicMenu_Click(object? sender, RoutedEventArgs e) => ViewModel.ShowOnlyPublicMembers = !ViewModel.ShowOnlyPublicMembers;
	private void ToggleShowRawLocalsMenu_Click(object? sender, RoutedEventArgs e) => ViewModel.ShowRawLocals = !ViewModel.ShowRawLocals;
	private void ToggleFullStringMenu_Click(object? sender, RoutedEventArgs e) => ViewModel.FullString = !ViewModel.FullString;
	private void ToggleRawStructureMenu_Click(object? sender, RoutedEventArgs e) => ViewModel.ShowRawStructureOfObjects = !ViewModel.ShowRawStructureOfObjects;
	private void ToggleHexDisplayMenu_Click(object? sender, RoutedEventArgs e) => ViewModel.UseHexDisplay = !ViewModel.UseHexDisplay;
	private void ToggleDigitSeparatorsMenu_Click(object? sender, RoutedEventArgs e) => ViewModel.UseDigitSeparatorsDisplay = !ViewModel.UseDigitSeparatorsDisplay;

	private async void SaveVariables_Click(object? sender, RoutedEventArgs e)
	{
		try
		{
			string? path = await _main.Dialogs.PickSaveFileAsync(Localization.T("Save Variables"), "Variables.txt", ".txt");
			if (string.IsNullOrWhiteSpace(path))
				return;
			await File.WriteAllTextAsync(path, ViewModel.BuildVariablesText());
			ViewModel.SetStatusForUi(string.Format(CultureInfo.CurrentCulture, Localization.T("Saved variables to {0}."), path));
		}
		catch (Exception ex)
		{
			ViewModel.SetStatusForUi(string.Format(CultureInfo.CurrentCulture, Localization.T("Save variables failed: {0}"), ex.Message), isError: true);
		}
	}

	private async Task EditVariableAsync(VariableNodeViewModel? node)
	{
		if (node is null || !node.IsEditable)
			return;
		try
		{
			var dialog = new InputDialog(
				Localization.T("Edit Value"),
				string.Format(CultureInfo.CurrentCulture, Localization.T("New value for {0} (current: {1}):"), node.Name, node.Value),
				node.Value,
				node.Type.Length > 0 ? node.Type : Localization.T("value"));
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
		if (control && !alt)
		{
			if (e.Key is Key.D1 or Key.D3 or Key.D4 && ModulesVm is { SelectedModuleBreakpoint: { } selectedRow })
			{
				e.Handled = true;
				string tag = e.Key switch
				{
					Key.D1 => "ModuleName",
					Key.D3 => "ProcessName",
					_ => "AppDomainName",
				};
				FocusModuleBreakpointField(selectedRow, tag);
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
				if (ViewModel.ShowModulesPane && ModulesVm is { SelectedModuleBreakpoint: { } selectedModuleBreakpoint } &&
					(ModulesBreakpointsList?.IsKeyboardFocusWithin == true || ViewModel.SelectedVariable is not { IsEditable: true }))
				{
					e.Handled = true;
					FocusModuleBreakpointField(selectedModuleBreakpoint, "ModuleName");
				}
				else if (ViewModel.SelectedVariable is { IsEditable: true } selectedVariable)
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
