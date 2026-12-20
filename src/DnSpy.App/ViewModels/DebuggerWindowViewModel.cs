using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using Avalonia.Threading;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.ViewModels;

/// <summary>High-level interaction state of the debugger window.</summary>
public enum DebuggerViewState
{
	NotDebugging,
	Launching,
	Running,
	Paused,
	Exited,
}

/// <summary>One row in the breakpoints panel.</summary>
public sealed class BreakpointItemViewModel : ObservableObject
{
	private int _id;
	private string _filePath;
	private int _line;
	private bool _verified;
	private string? _message;
	private bool _isPending;
	private bool _enabled = true;
	private string? _condition;
	private string? _hitCondition;
	private string? _logMessage;
	private string? _filter;
	private DapBreakpointConditionKind _conditionKind = DapBreakpointConditionKind.IsTrue;
	private bool _continueOnHit = true;

	public BreakpointItemViewModel(string filePath, int line, bool pending = true)
	{
		_filePath = filePath ?? "";
		_line = line;
		_isPending = pending;
	}

	public BreakpointItemViewModel(DebugBreakpointInfo info, bool pending)
		: this(info.FilePath, info.Line, pending)
	{
		_id = info.Id;
		_verified = info.Verified;
		_message = info.Message;
	}

	public int Id
	{
		get => _id;
		private set
		{
			if (SetProperty(ref _id, value))
				OnPropertyChanged(nameof(IdText));
		}
	}

	public string FilePath
	{
		get => _filePath;
		private set
		{
			if (!SetProperty(ref _filePath, value ?? ""))
				return;
			OnPropertyChanged(nameof(FileName));
			OnPropertyChanged(nameof(LocationText));
			OnPropertyChanged(nameof(DetailText));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public int Line
	{
		get => _line;
		private set
		{
			if (!SetProperty(ref _line, value))
				return;
			OnPropertyChanged(nameof(LocationText));
			OnPropertyChanged(nameof(DetailText));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public bool Verified
	{
		get => _verified;
		private set
		{
			if (!SetProperty(ref _verified, value))
				return;
			OnPropertyChanged(nameof(StatusText));
			OnPropertyChanged(nameof(DetailText));
			OnPropertyChanged(nameof(IsUnverified));
			OnPropertyChanged(nameof(IsVerified));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public string? Message
	{
		get => _message;
		private set
		{
			if (!SetProperty(ref _message, value))
				return;
			OnPropertyChanged(nameof(HasMessage));
			OnPropertyChanged(nameof(DetailText));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public bool IsPending
	{
		get => _isPending;
		private set
		{
			if (!SetProperty(ref _isPending, value))
				return;
			OnPropertyChanged(nameof(StatusText));
			OnPropertyChanged(nameof(DetailText));
			OnPropertyChanged(nameof(IsUnverified));
			OnPropertyChanged(nameof(IsPendingOnly));
			OnPropertyChanged(nameof(IsVerified));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public bool Enabled
	{
		get => _enabled;
		private set
		{
			if (!SetProperty(ref _enabled, value))
				return;
			OnPropertyChanged(nameof(StatusText));
			OnPropertyChanged(nameof(DetailText));
			OnPropertyChanged(nameof(IsDisabled));
			OnPropertyChanged(nameof(IsUnverified));
			OnPropertyChanged(nameof(IsPendingOnly));
			OnPropertyChanged(nameof(IsVerified));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public string? Condition
	{
		get => _condition;
		private set
		{
			if (!SetProperty(ref _condition, value))
				return;
			OnPropertyChanged(nameof(HasCondition));
			OnPropertyChanged(nameof(HasOptions));
			OnPropertyChanged(nameof(OptionsText));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public string? HitCondition
	{
		get => _hitCondition;
		private set
		{
			if (!SetProperty(ref _hitCondition, value))
				return;
			OnPropertyChanged(nameof(HasHitCondition));
			OnPropertyChanged(nameof(HasOptions));
			OnPropertyChanged(nameof(OptionsText));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public string? LogMessage
	{
		get => _logMessage;
		private set
		{
			if (!SetProperty(ref _logMessage, value))
				return;
			OnPropertyChanged(nameof(HasLogMessage));
			OnPropertyChanged(nameof(IsTracepoint));
			OnPropertyChanged(nameof(HasOptions));
			OnPropertyChanged(nameof(OptionsText));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public string? Filter
	{
		get => _filter;
		private set
		{
			if (!SetProperty(ref _filter, value))
				return;
			OnPropertyChanged(nameof(HasFilter));
			OnPropertyChanged(nameof(HasOptions));
			OnPropertyChanged(nameof(OptionsText));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public DapBreakpointConditionKind ConditionKind
	{
		get => _conditionKind;
		private set
		{
			if (!SetProperty(ref _conditionKind, value))
				return;
			OnPropertyChanged(nameof(ConditionKindText));
			OnPropertyChanged(nameof(OptionsText));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public bool ContinueOnHit
	{
		get => _continueOnHit;
		private set
		{
			if (!SetProperty(ref _continueOnHit, value))
				return;
			OnPropertyChanged(nameof(OptionsText));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public string IdText => _id > 0 ? $"#{_id}" : "";
	public string FileName => GetFileNameSafe(_filePath);
	public string LocationText => $"{FileName}:{Line}";
	public string StatusText => !Enabled ? "Disabled" : IsPending ? "Pending" : Verified ? "Verified" : "Unverified";
	public bool IsDisabled => !Enabled;
	public bool IsUnverified => Enabled && !IsPending && !Verified;
	public bool IsVerified => Enabled && !IsPending && Verified;
	public bool IsPendingOnly => Enabled && IsPending;
	public bool HasMessage => !string.IsNullOrWhiteSpace(_message);

	public bool HasCondition => !string.IsNullOrWhiteSpace(_condition);
	public bool HasHitCondition => !string.IsNullOrWhiteSpace(_hitCondition);
	public bool HasLogMessage => !string.IsNullOrWhiteSpace(_logMessage);
	public bool HasFilter => !string.IsNullOrWhiteSpace(_filter);
	public bool IsTracepoint => HasLogMessage;
	public bool HasOptions => HasCondition || HasHitCondition || HasLogMessage || HasFilter;
	public string ConditionKindText => ConditionKind == DapBreakpointConditionKind.WhenChanged ? " (when changed)" : "";

	public string OptionsText
	{
		get
		{
			var parts = new List<string>(4);
			if (HasCondition)
				parts.Add($"Condition{ConditionKindText}: {_condition}");
			if (HasHitCondition)
				parts.Add($"Hit count: {_hitCondition}");
			if (HasFilter)
				parts.Add($"Filter: {_filter}");
			if (HasLogMessage)
				parts.Add(ContinueOnHit ? $"Log: {_logMessage}" : $"Log (break): {_logMessage}");
			return string.Join(" · ", parts);
		}
	}

	public string DetailText
	{
		get
		{
			if (!Enabled)
				return "Disabled — not sent to the debugger";
			if (!string.IsNullOrWhiteSpace(_message))
				return _message!;
			if (IsPending)
				return Verified ? "Pending — binds when the session starts" : "Pending — not yet bound";
			return Verified ? "Bound" : "Unverified";
		}
	}

	public string ToolTipText
	{
		get
		{
			var builder = new System.Text.StringBuilder();
			builder.Append(_filePath).Append(':').Append(Line);
			builder.Append('\n').Append(StatusText).Append(": ").Append(DetailText);
			if (HasOptions)
				builder.Append('\n').Append(OptionsText);
			return builder.ToString();
		}
	}

	public DapBreakpointSpec ToSpec() =>
		new(Line, Condition, HitCondition, LogMessage, Enabled, Filter, ConditionKind, ContinueOnHit);

	public void ApplySpec(DapBreakpointSpec spec)
	{
		Enabled = spec.Enabled;
		Condition = string.IsNullOrWhiteSpace(spec.Condition) ? null : spec.Condition;
		HitCondition = string.IsNullOrWhiteSpace(spec.HitCondition) ? null : spec.HitCondition;
		LogMessage = string.IsNullOrWhiteSpace(spec.LogMessage) ? null : spec.LogMessage;
		Filter = string.IsNullOrWhiteSpace(spec.Filter) ? null : spec.Filter;
		ConditionKind = spec.ConditionKind;
		ContinueOnHit = spec.ContinueOnHit;
	}

	public void Update(DebugBreakpointInfo info, bool pending)
	{
		if (info.Id > 0)
			Id = info.Id;
		if (info.Line > 0)
			Line = info.Line;
		if (!string.IsNullOrWhiteSpace(info.FilePath))
			FilePath = info.FilePath;
		Verified = info.Verified;
		Message = info.Message;
		IsPending = pending;
		OnPropertyChanged(nameof(StatusText));
		OnPropertyChanged(nameof(DetailText));
		OnPropertyChanged(nameof(IsUnverified));
		OnPropertyChanged(nameof(IsPendingOnly));
		OnPropertyChanged(nameof(IsVerified));
		OnPropertyChanged(nameof(ToolTipText));
	}

	internal void UpdateDisabled(bool pending)
	{
		Id = 0;
		Verified = false;
		Message = null;
		IsPending = pending;
		OnPropertyChanged(nameof(StatusText));
		OnPropertyChanged(nameof(DetailText));
		OnPropertyChanged(nameof(IsUnverified));
		OnPropertyChanged(nameof(IsPendingOnly));
		OnPropertyChanged(nameof(IsVerified));
		OnPropertyChanged(nameof(ToolTipText));
	}

	public void MarkLive()
	{
		if (!IsPending)
			return;
		IsPending = false;
	}

	public void ApplyHit(DebugBreakpointInfo hit)
	{
		if (!Enabled)
			return;
		if (hit.Id > 0)
			Id = hit.Id;
		if (hit.Line > 0)
			Line = hit.Line;
		if (!string.IsNullOrWhiteSpace(hit.FilePath))
			FilePath = hit.FilePath;
		Message = hit.Message;
		Verified = true;
		IsPending = false;
		OnPropertyChanged(nameof(StatusText));
		OnPropertyChanged(nameof(DetailText));
		OnPropertyChanged(nameof(IsUnverified));
		OnPropertyChanged(nameof(IsPendingOnly));
		OnPropertyChanged(nameof(IsVerified));
	}

	private static string GetFileNameSafe(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
			return "(unknown)";
		try
		{
			var name = Path.GetFileName(path);
			return string.IsNullOrWhiteSpace(name) ? path : name;
		}
		catch
		{
			return path;
		}
	}
}

/// <summary>One row in the threads list.</summary>
public sealed class ThreadItemViewModel
{
	public ThreadItemViewModel(DebugThreadInfo info)
	{
		Id = info.Id;
		Name = info.Name ?? "";
	}

	public int Id { get; }
	public string Name { get; }
	public string DisplayText => string.IsNullOrWhiteSpace(Name) ? $"Thread {Id}" : $"#{Id}  {Name}";
	public string ToolTipText => $"Thread {Id}: {Name}";
}

/// <summary>One row in the call stack list.</summary>
public sealed class StackFrameItemViewModel
{
	public StackFrameItemViewModel(DebugStackFrameInfo info)
	{
		Frame = info;
	}

	public DebugStackFrameInfo Frame { get; }
	public int Id => Frame.Id;
	public string FunctionName => string.IsNullOrWhiteSpace(Frame.FunctionName) ? "(unknown)" : Frame.FunctionName;
	public string? SourcePath => Frame.SourcePath;
	public int Line => Frame.Line;
	public int Column => Frame.Column;
	public string FileDisplay => string.IsNullOrWhiteSpace(SourcePath) ? "(no source)" : GetFileNameSafe(SourcePath!);
	public string ModuleName => Frame.ModuleName ?? "";
	public string ModuleDisplay => string.IsNullOrWhiteSpace(Frame.ModuleName) ? "(unknown module)" : Frame.ModuleName;
	public string DisplayText => $"{FunctionName} — {FileDisplay}:{Line} [{ModuleDisplay}]";
	public string LocationText => $"{FileDisplay}:{Line}";

	private static string GetFileNameSafe(string path)
	{
		try
		{
			var name = Path.GetFileName(path);
			return string.IsNullOrWhiteSpace(name) ? path : name;
		}
		catch
		{
			return path;
		}
	}
}

/// <summary>
/// Node in the variables tree: either a scope (root node, expanded, children loaded eagerly by the
/// view model) or a variable (children loaded lazily when expanded).
/// </summary>
public sealed class VariableNodeViewModel : ObservableObject
{
	private readonly Func<VariableNodeViewModel, Task>? _loadChildren;
	private readonly Func<string, string, string>? _valueFormatter;
	private bool _isExpanded;
	private bool _isLoaded;
	private bool _isLoading;
	private bool _isChanged;
	private string _value = "";
	private string _type = "";

	private VariableNodeViewModel(string name, bool isScope, bool isPlaceholder)
	{
		Name = name;
		IsScope = isScope;
		IsPlaceholder = isPlaceholder;
	}

	public VariableNodeViewModel(DebugScopeInfo scope)
		: this(string.IsNullOrWhiteSpace(scope.Name) ? "Scope" : scope.Name, isScope: true, isPlaceholder: false)
	{
		VariablesReference = scope.VariablesReference;
		HasChildren = scope.VariablesReference > 0;
		Expensive = scope.Expensive;
		_isExpanded = true;
		_isLoaded = true;
		if (HasChildren)
			Children.Add(CreatePlaceholder("(loading…)"));
	}

	public VariableNodeViewModel(DebugVariableInfo variable, Func<VariableNodeViewModel, Task>? loadChildren)
		: this(variable, loadChildren, parentVariablesReference: 0, expressionPath: null)
	{
	}

	public VariableNodeViewModel(
		DebugVariableInfo variable,
		Func<VariableNodeViewModel, Task>? loadChildren,
		int parentVariablesReference,
		string? expressionPath,
		Func<string, string, string>? valueFormatter = null)
		: this(string.IsNullOrWhiteSpace(variable.Name) ? "(unnamed)" : variable.Name, isScope: false, isPlaceholder: false)
	{
		_value = variable.Value ?? "";
		_type = variable.Type ?? "";
		_valueFormatter = valueFormatter;
		VariablesReference = variable.VariablesReference;
		HasChildren = variable.HasChildren || variable.VariablesReference > 0;
		ParentVariablesReference = parentVariablesReference;
		ExpressionPath = string.IsNullOrWhiteSpace(expressionPath) ? Name : expressionPath!;
		_loadChildren = loadChildren;
		if (HasChildren)
			Children.Add(CreatePlaceholder("(expand to load)"));
	}

	public string Name { get; }
	public string Value => _value;
	public string Type => _type;
	public string DisplayValue => _valueFormatter is null ? _value : _valueFormatter(_value, _type);
	public bool IsChanged
	{
		get => _isChanged;
		set => SetProperty(ref _isChanged, value);
	}

	public int VariablesReference { get; }
	public int ParentVariablesReference { get; }
	public string ExpressionPath { get; } = "";
	public bool HasChildren { get; }
	public bool Expensive { get; }
	public bool IsScope { get; }
	public bool IsPlaceholder { get; }
	public bool IsValueNode => !IsScope;
	public bool IsEditable => !IsScope && !IsPlaceholder && ParentVariablesReference > 0;
	public bool CanAddWatch => !IsScope && !IsPlaceholder;
	public ObservableCollection<VariableNodeViewModel> Children { get; } = new();

	public bool IsExpanded
	{
		get => _isExpanded;
		set
		{
			if (!SetProperty(ref _isExpanded, value))
				return;
			if (value && !IsScope && !_isLoaded && !_isLoading && VariablesReference > 0 && _loadChildren is not null)
				_ = LoadChildrenAsync();
		}
	}

	public bool IsLoading
	{
		get => _isLoading;
		private set => SetProperty(ref _isLoading, value);
	}

	public bool IsLoaded => _isLoaded;

	public string DisplayText
	{
		get
		{
			if (IsScope)
				return Name;
			if (IsPlaceholder)
				return Name;
			string value = DisplayValue;
			return Type.Length == 0 ? $"{Name} = {value}" : $"{Name} = {value} : {Type}";
		}
	}

	public string ToolTipText
	{
		get
		{
			if (IsScope)
				return Name;
			string value = DisplayValue;
			return Type.Length == 0 ? $"{Name} = {value}" : $"{Name} = {value} : {Type}";
		}
	}

	public void UpdateValue(string? value, string? type = null)
	{
		string newValue = value ?? "";
		if (!string.Equals(_value, newValue, StringComparison.Ordinal))
		{
			_value = newValue;
			OnPropertyChanged(nameof(Value));
			OnPropertyChanged(nameof(DisplayValue));
		}
		if (type is not null && !string.Equals(_type, type, StringComparison.Ordinal))
		{
			_type = type;
			OnPropertyChanged(nameof(Type));
			OnPropertyChanged(nameof(DisplayValue));
		}
		OnPropertyChanged(nameof(DisplayText));
		OnPropertyChanged(nameof(ToolTipText));
	}

	public void Expand() => IsExpanded = true;
	public void Collapse() => IsExpanded = false;

	public async Task LoadChildrenAsync()
	{
		if (_loadChildren is null || _isLoading || IsScope)
			return;
		if (_isLoaded && Children.Count > 0 && !(Children.Count == 1 && Children[0].IsPlaceholder))
			return;
		_isLoading = true;
		IsLoading = true;
		try
		{
			await _loadChildren(this);
		}
		catch
		{
			// Child loading errors are handled by the view model loader.
		}
		finally
		{
			IsLoading = false;
			_isLoading = false;
		}
	}

	internal void SetChildren(IEnumerable<VariableNodeViewModel> children)
	{
		Children.Clear();
		foreach (var child in children)
			Children.Add(child);
		if (Children.Count == 0)
			Children.Add(CreatePlaceholder("(no child values)"));
		_isLoaded = true;
	}

	internal void SetChildrenError(string message)
	{
		Children.Clear();
		Children.Add(CreatePlaceholder(string.IsNullOrWhiteSpace(message) ? "(unavailable)" : $"({message})"));
		_isLoaded = true;
	}

	internal static VariableNodeViewModel CreatePlaceholder(string label) => new(label, isScope: false, isPlaceholder: true);
}

/// <summary>One entry in the watch / evaluation history list.</summary>
public sealed class WatchItemViewModel : ObservableObject
{
	private string _expression;
	private string _result = "";
	private string _type = "";
	private string? _error;
	private bool _isError;

	public WatchItemViewModel(string expression)
	{
		_expression = expression ?? "";
	}

	public string Expression
	{
		get => _expression;
		private set
		{
			if (SetProperty(ref _expression, value ?? ""))
				OnPropertyChanged(nameof(ExpressionDisplay));
		}
	}

	public string ExpressionDisplay => Expression;

	public string Result
	{
		get => _result;
		private set
		{
			if (SetProperty(ref _result, value ?? ""))
				OnPropertyChanged(nameof(ResultText));
		}
	}

	public string Type
	{
		get => _type;
		private set
		{
			if (SetProperty(ref _type, value ?? ""))
				OnPropertyChanged(nameof(ResultText));
		}
	}

	public string? Error
	{
		get => _error;
		private set
		{
			if (SetProperty(ref _error, value))
				OnPropertyChanged(nameof(ResultText));
		}
	}

	public bool IsError
	{
		get => _isError;
		private set
		{
			if (!SetProperty(ref _isError, value))
				return;
			OnPropertyChanged(nameof(ResultText));
			OnPropertyChanged(nameof(IsSuccess));
		}
	}

	public bool IsSuccess => !_isError;
	public Func<string, string, string>? ResultFormatter { get; set; }
	public string ResultText => IsError
		? (string.IsNullOrWhiteSpace(_error) ? "Evaluation failed." : _error!)
		: (ResultFormatter is null ? DebuggerWindowViewModel.FormatResultValue(Result, Type) : ResultFormatter(Result, Type));

	public void UpdateExpression(string expression) => Expression = expression;

	public void Update(DebugEvaluateResult result)
	{
		IsError = !result.Success;
		Result = result.Result ?? "";
		Type = result.Type ?? "";
		Error = result.Error;
		OnPropertyChanged(nameof(ResultText));
	}
}

/// <summary>
/// View model behind the interactive DAP debugger window. Wraps <see cref="IDapDebuggerService"/>
/// (netcoredbg) with a launch/attach bar, breakpoints, threads, call stack, scopes/variables tree,
/// expression evaluation / watch history and an output log.
/// </summary>
public sealed class DebuggerWindowViewModel : ObservableObject, IDisposable
{
	private readonly MainWindowViewModel _main;
	private readonly IDapDebuggerService? _service;
	private readonly IAdvancedDapDebuggerService? _advancedService;
	private readonly IFullDebuggerExtension? _extension;
	private readonly IExtendedDebuggerExtension? _extendedExtension;
	private readonly DebuggerWindowOptions _options;
	private readonly DebuggerSettingsOptions _debuggerSettings;
	private readonly bool _applySettingsBehavior;
	private readonly Dictionary<string, string> _previousVariableValues = new(StringComparer.Ordinal);
	private readonly List<(string Text, DebugOutputCategory Category)> _outputEntries = new();
	private readonly CancellationTokenSource _lifetimeCts = new();
	private readonly DispatcherTimer _elapsedTimer;
	private readonly Stopwatch _elapsedStopwatch = new();
	private readonly HashSet<string> _trackedBreakpointFiles = new(PathComparer);
	private readonly HashSet<string> _dirtyBreakpointFiles = new(PathComparer);

	private readonly AsyncRelayCommand _continueCommand;
	private readonly AsyncRelayCommand _pauseCommand;
	private readonly AsyncRelayCommand _stepOverCommand;
	private readonly AsyncRelayCommand _stepIntoCommand;
	private readonly AsyncRelayCommand _stepOutCommand;
	private readonly AsyncRelayCommand _stopCommand;
	private readonly AsyncRelayCommand _launchCommand;
	private readonly AsyncRelayCommand _attachCommand;
	private readonly AsyncRelayCommand _evaluateCommand;
	private readonly AsyncRelayCommand _applyBreakpointInputCommand;
	private readonly AsyncRelayCommand _removeSelectedBreakpointCommand;
	private readonly AsyncRelayCommand _clearBreakpointsCommand;
	private readonly RelayCommand _clearWatchesCommand;
	private readonly RelayCommand _clearOutputCommand;
	private readonly RelayCommand _copyOutputCommand;
	private readonly RelayCommand _evaluateWatchCommand;
	private readonly AsyncRelayCommand _detachCommand;
	private readonly AsyncRelayCommand _restartCommand;
	private readonly AsyncRelayCommand _startWithoutDebuggingCommand;

	private DebuggerViewState _viewState = DebuggerViewState.NotDebugging;
	private string _pauseReason = "";
	private int? _exitCode;
	private DebugSessionInfo? _lastSession;
	private bool _isBusy;
	private bool _isResuming;
	private bool _disposed;
	private bool _suppressSelectionRefresh;

	private int _stopSerial;
	private int _stackSerial;
	private int _scopeSerial;
	private int _variableTreeGeneration;
	private TaskCompletionSource<bool> _stopTcs = NewSignal();
	private TaskCompletionSource<bool> _exitTcs = NewSignal();

	private string _programPath = "";
	private string _arguments = "";
	private string _workingDirectory = "";
	private bool _stopAtEntry;
	private string _attachPidText = "";
	private string _sourceFilePath = "";
	private string _breakpointLinesText = "";
	private string? _noDebugSessionId;
	private bool _noDebugMode;
	private DapLaunchRequest? _lastLaunchRequest;
	private bool _showProgramStdout = true;
	private bool _showProgramStderr = true;
	private bool _showDebuggerMessages = true;
	private bool _showModuleEvents = true;
	private bool _showThreadEvents = true;
	private bool _showProcessEvents = true;
	private bool _showExceptionEvents = true;

	private string _evaluateExpression = "";
	private string _evaluateResultText = "";
	private bool _isEvaluateError;
	private bool _hasEvaluateResult;

	private string _currentStatus = "";
	private bool _statusIsError;
	private string _elapsedText = "00:00";
	private string _processInfoText = "No process";
	private string _outputText = "";

	private BreakpointItemViewModel? _selectedBreakpoint;
	private ThreadItemViewModel? _selectedThread;
	private StackFrameItemViewModel? _selectedFrame;
	private VariableNodeViewModel? _selectedVariable;
	private IReadOnlyList<DebugScopeInfo> _scopes = Array.Empty<DebugScopeInfo>();

	public DebuggerWindowViewModel(
		MainWindowViewModel main,
		LoadedAssembly? selectedAssembly = null,
		DebuggerWindowOptions? options = null,
		IDapDebuggerService? debuggingService = null,
		IFullDebuggerExtension? debuggerExtension = null,
		DebuggerSettingsOptions? settings = null)
	{
		_main = main ?? throw new ArgumentNullException(nameof(main));
		_options = options ?? new DebuggerWindowOptions();
		var explicitSettings = settings ?? _options.Settings;
		_debuggerSettings = explicitSettings ?? DebuggerSettingsOptions.Default;
		_applySettingsBehavior = explicitSettings is not null;
		_extension = debuggerExtension ?? main.Extensions?.Get<IFullDebuggerExtension>();
		_service = debuggingService ?? _extension?.Debugging;
		_advancedService = _service as IAdvancedDapDebuggerService;
		_extendedExtension = _extension as IExtendedDebuggerExtension;
		_stopAtEntry = _options.StopAtEntryDefault;
		var categories = _options.OutputCategories ?? new DebuggerOutputCategoryOptions();
		_showProgramStdout = categories.ShowProgramStdout;
		_showProgramStderr = categories.ShowProgramStderr;
		_showDebuggerMessages = categories.ShowDebuggerMessages;
		_showModuleEvents = categories.ShowModuleEvents;
		_showThreadEvents = categories.ShowThreadEvents;
		_showProcessEvents = categories.ShowProcessEvents;
		_showExceptionEvents = categories.ShowExceptionEvents;

		if (selectedAssembly is not null)
		{
			try
			{
				if (selectedAssembly.Module.EntryPoint is not null)
					_programPath = selectedAssembly.Path;
			}
			catch
			{
				// A malformed module simply leaves the program path empty.
			}
		}

		if (_service is not null)
		{
			_service.Stopped += OnServiceStopped;
			_service.Continued += OnServiceContinued;
			if (_advancedService is not null)
				_advancedService.OutputEntryReceived += OnServiceOutputEntryReceived;
			else
				_service.OutputReceived += OnServiceOutputReceived;
			_service.SessionChanged += OnServiceSessionChanged;
			_service.Terminated += OnServiceTerminated;
		}
		if (_extension is not null)
			_extension.SessionChanged += OnExtensionSessionChanged;
		if (_extendedExtension is not null)
			_extendedExtension.ProcessOutputReceived += OnExtensionProcessOutputReceived;

		LaunchEnvironment = new EnvironmentVariablesViewModel();
		LaunchEnvironment.PropertyChanged += OnLaunchEnvironmentPropertyChanged;
		ExceptionSettings = new ExceptionSettingsViewModel();
		ExceptionSettings.SettingsChanged += OnExceptionSettingsChanged;

		_elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
		_elapsedTimer.Tick += (_, _) => UpdateElapsed();

		_continueCommand = new AsyncRelayCommand(() => ContinueAsync(), () => CanContinue);
		_pauseCommand = new AsyncRelayCommand(() => PauseAsync(), () => CanPause);
		_stepOverCommand = new AsyncRelayCommand(() => StepOverAsync(), () => CanStep);
		_stepIntoCommand = new AsyncRelayCommand(() => StepIntoAsync(), () => CanStep);
		_stepOutCommand = new AsyncRelayCommand(() => StepOutAsync(), () => CanStep);
		_stopCommand = new AsyncRelayCommand(() => StopAsync(), () => CanStop);
		_launchCommand = new AsyncRelayCommand(() => LaunchFromUiAsync(), () => CanLaunch);
		_attachCommand = new AsyncRelayCommand(() => AttachFromUiAsync(), () => CanAttach);
		_evaluateCommand = new AsyncRelayCommand(() => EvaluateAsync(EvaluateExpression), () => CanEvaluate);
		_applyBreakpointInputCommand = new AsyncRelayCommand(() => ApplyBreakpointInputAsync(), () => CanApplyBreakpointInput);
		_removeSelectedBreakpointCommand = new AsyncRelayCommand(
			() => SelectedBreakpoint is { } bp ? RemoveBreakpointAsync(bp) : Task.CompletedTask,
			() => SelectedBreakpoint is not null);
		_clearBreakpointsCommand = new AsyncRelayCommand(() => ClearBreakpointsAsync(), () => Breakpoints.Count > 0);
		_clearWatchesCommand = new RelayCommand(ClearWatches, () => Watches.Count > 0);
		_clearOutputCommand = new RelayCommand(ClearOutput, () => OutputText.Length > 0);
		_copyOutputCommand = new RelayCommand(() => RaiseCopyText(OutputText), () => OutputText.Length > 0);
		_evaluateWatchCommand = new RelayCommand(p =>
		{
			if (p is WatchItemViewModel watch)
				_ = EvaluateWatchAsync(watch);
		}, p => p is WatchItemViewModel);
		_detachCommand = new AsyncRelayCommand(() => DetachAsync(), () => CanDetach);
		_restartCommand = new AsyncRelayCommand(() => RestartAsync(), () => CanRestart);
		_startWithoutDebuggingCommand = new AsyncRelayCommand(() => StartWithoutDebuggingFromUiAsync(), () => CanStartWithoutDebugging);

		_currentStatus = _service is null
			? "Debugger service is not available. Ensure the debugger extension is loaded."
			: "Ready. Set breakpoints and launch a program (or attach to a process).";
		_statusIsError = _service is null;
		_ = ApplyExceptionSettingsAsync();
	}

	// ---------------------------------------------------------------------
	// Service / commands
	// ---------------------------------------------------------------------

	public IDapDebuggerService? Debugging => _service;
	public IAdvancedDapDebuggerService? AdvancedDebugging => _advancedService;
	public IDapModuleDebuggerService? ModuleDebugging => _service as IDapModuleDebuggerService;
	public bool IsServiceAvailable => _service is not null;
	public string ServiceStatusText => _service is null ? "Debugger extension unavailable" : "DAP debugger ready";
	public DebuggerWindowOptions Options => _options;
	public DebuggerSettingsOptions Settings => _debuggerSettings;
	public bool IsSettingsBehaviorActive => _applySettingsBehavior;
	public DebugProgramOptionsCache DebugProgramOptionsCache { get; } = new();
	public ExceptionSettingsViewModel ExceptionSettings { get; }
	public EnvironmentVariablesViewModel LaunchEnvironment { get; }
	public ObservableCollection<string> RecentPrograms { get; } = new();
	public event EventHandler<string>? CopyTextRequested;
	public event EventHandler? BreakpointsChanged;

	public ICommand ContinueCommand => _continueCommand;
	public ICommand PauseCommand => _pauseCommand;
	public ICommand StepOverCommand => _stepOverCommand;
	public ICommand StepIntoCommand => _stepIntoCommand;
	public ICommand StepOutCommand => _stepOutCommand;
	public ICommand StopCommand => _stopCommand;
	public ICommand LaunchCommand => _launchCommand;
	public ICommand AttachCommand => _attachCommand;
	public ICommand DetachCommand => _detachCommand;
	public ICommand RestartCommand => _restartCommand;
	public ICommand StartWithoutDebuggingCommand => _startWithoutDebuggingCommand;
	public ICommand EvaluateCommand => _evaluateCommand;
	public ICommand ApplyBreakpointInputCommand => _applyBreakpointInputCommand;
	public ICommand RemoveSelectedBreakpointCommand => _removeSelectedBreakpointCommand;
	public ICommand ClearBreakpointsCommand => _clearBreakpointsCommand;
	public ICommand ClearWatchesCommand => _clearWatchesCommand;
	public ICommand ClearOutputCommand => _clearOutputCommand;
	public ICommand CopyOutputCommand => _copyOutputCommand;
	public ICommand EvaluateWatchCommand => _evaluateWatchCommand;

	// ---------------------------------------------------------------------
	// Launch / attach input
	// ---------------------------------------------------------------------

	public string ProgramPath
	{
		get => _programPath;
		set
		{
			if (SetProperty(ref _programPath, value ?? ""))
				RaiseCommandStates();
		}
	}

	public string Arguments
	{
		get => _arguments;
		set => SetProperty(ref _arguments, value ?? "");
	}

	public string WorkingDirectory
	{
		get => _workingDirectory;
		set => SetProperty(ref _workingDirectory, value ?? "");
	}

	public bool StopAtEntry
	{
		get => _stopAtEntry;
		set => SetProperty(ref _stopAtEntry, value);
	}

	public string AttachPidText
	{
		get => _attachPidText;
		set
		{
			if (SetProperty(ref _attachPidText, value ?? ""))
				RaiseCommandStates();
		}
	}

	public string SourceFilePath
	{
		get => _sourceFilePath;
		set
		{
			if (SetProperty(ref _sourceFilePath, value ?? ""))
				RaiseCommandStates();
		}
	}

	public string BreakpointLinesText
	{
		get => _breakpointLinesText;
		set
		{
			if (SetProperty(ref _breakpointLinesText, value ?? ""))
				RaiseCommandStates();
		}
	}

	// ---------------------------------------------------------------------
	// State / status
	// ---------------------------------------------------------------------

	public DebuggerViewState ViewState => _viewState;
	public bool IsNotDebugging => _viewState == DebuggerViewState.NotDebugging;
	public bool IsLaunching => _viewState == DebuggerViewState.Launching;
	public bool IsRunning => _viewState == DebuggerViewState.Running;
	public bool IsPaused => _viewState == DebuggerViewState.Paused;
	public bool IsExited => _viewState == DebuggerViewState.Exited;
	public bool IsActive => _viewState is DebuggerViewState.Launching or DebuggerViewState.Running or DebuggerViewState.Paused;
	public bool IsBusy => _isBusy;
	public bool IsNotBusy => !_isBusy;

	public string StateText => _viewState switch
	{
		DebuggerViewState.NotDebugging => "Not debugging",
		DebuggerViewState.Launching => "Launching…",
		DebuggerViewState.Running => "Running",
		DebuggerViewState.Paused => _pauseReason switch
		{
			"breakpoint" => "Paused at breakpoint",
			"entry" => "Paused at entry",
			"step" => "Paused (step)",
			"pause" => "Paused",
			"exception" => "Paused (exception)",
			"" => "Paused",
			_ => $"Paused ({_pauseReason})",
		},
		DebuggerViewState.Exited => _exitCode is { } code ? $"Exited (code {code})" : "Exited",
		_ => "",
	};

	public void SetStatusForUi(string message, bool isError = false) => SetStatus(message, isError);

	public string CurrentStatus => _currentStatus;
	public bool StatusIsError => _statusIsError;
	public string ElapsedText => _elapsedText;
	public string ProcessInfoText => _processInfoText;
	public string OutputText => _outputText;
	public bool HasOutput => _outputText.Length > 0;
	public bool IsOutputEmpty => !HasOutput;

	public bool CanContinue => _service is not null && !_noDebugMode && _viewState == DebuggerViewState.Paused && !_isResuming;
	public bool CanPause => _service is not null && !_noDebugMode && _viewState == DebuggerViewState.Running && !_isResuming && _lastSession is not null;
	public bool CanStep => CanContinue;
	public bool CanStop => _viewState is DebuggerViewState.Launching or DebuggerViewState.Running or DebuggerViewState.Paused &&
		(_service is not null || _noDebugMode);
	public bool CanLaunch => _service is not null && !_isBusy && !string.IsNullOrWhiteSpace(_programPath);
	public bool CanAttach => _service is not null && !_isBusy &&
		int.TryParse((_attachPidText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid) && pid > 0;
	public bool CanDetach => _advancedService is not null && !_noDebugMode && !_isBusy &&
		_viewState is DebuggerViewState.Running or DebuggerViewState.Paused && _service?.CurrentSession is not null;
	public bool CanRestart => _service is not null && !_noDebugMode && !_isBusy && _lastLaunchRequest is not null;
	public bool CanStartWithoutDebugging => _extendedExtension is not null && !_isBusy &&
		_viewState is DebuggerViewState.NotDebugging or DebuggerViewState.Exited && !string.IsNullOrWhiteSpace(_programPath);
	public bool CanEvaluate => _service is not null && _viewState == DebuggerViewState.Paused && _selectedFrame is not null && !string.IsNullOrWhiteSpace(_evaluateExpression);
	public bool CanApplyBreakpointInput => !string.IsNullOrWhiteSpace(_sourceFilePath) && !string.IsNullOrWhiteSpace(_breakpointLinesText);

	// ---------------------------------------------------------------------
	// Output category toggles / launch environment / watches helpers
	// ---------------------------------------------------------------------

	public bool ShowProgramStdout
	{
		get => _showProgramStdout;
		set
		{
			if (SetProperty(ref _showProgramStdout, value))
				RebuildOutput();
		}
	}

	public bool ShowProgramStderr
	{
		get => _showProgramStderr;
		set
		{
			if (SetProperty(ref _showProgramStderr, value))
				RebuildOutput();
		}
	}

	public bool ShowDebuggerMessages
	{
		get => _showDebuggerMessages;
		set
		{
			if (SetProperty(ref _showDebuggerMessages, value))
				RebuildOutput();
		}
	}

	public bool ShowModuleEvents
	{
		get => _showModuleEvents;
		set
		{
			if (SetProperty(ref _showModuleEvents, value))
				RebuildOutput();
		}
	}

	public bool ShowThreadEvents
	{
		get => _showThreadEvents;
		set
		{
			if (SetProperty(ref _showThreadEvents, value))
				RebuildOutput();
		}
	}

	public bool ShowProcessEvents
	{
		get => _showProcessEvents;
		set
		{
			if (SetProperty(ref _showProcessEvents, value))
				RebuildOutput();
		}
	}

	public bool ShowExceptionEvents
	{
		get => _showExceptionEvents;
		set
		{
			if (SetProperty(ref _showExceptionEvents, value))
				RebuildOutput();
		}
	}

	public string EnvironmentSummaryText => LaunchEnvironment.Items.Count == 0
		? "No env vars"
		: LaunchEnvironment.Items.Count == 1 ? "1 env var" : $"{LaunchEnvironment.Items.Count} env vars";

	public bool HasLaunchEnvironment => LaunchEnvironment.Items.Count > 0;
	public bool HasRecentPrograms => RecentPrograms.Count > 0;

	public VariableNodeViewModel? SelectedVariable
	{
		get => _selectedVariable;
		set => SetProperty(ref _selectedVariable, value);
	}

	// ---------------------------------------------------------------------
	// Evaluate / watch bindings
	// ---------------------------------------------------------------------

	public string EvaluateExpression
	{
		get => _evaluateExpression;
		set
		{
			if (SetProperty(ref _evaluateExpression, value ?? ""))
				RaiseCommandStates();
		}
	}

	public string EvaluateResultText
	{
		get => _evaluateResultText;
		private set => SetProperty(ref _evaluateResultText, value ?? "");
	}

	public bool IsEvaluateError
	{
		get => _isEvaluateError;
		private set => SetProperty(ref _isEvaluateError, value);
	}

	public bool HasEvaluateResult
	{
		get => _hasEvaluateResult;
		private set
		{
			if (SetProperty(ref _hasEvaluateResult, value))
				OnPropertyChanged(nameof(IsEvaluateResultEmpty));
		}
	}

	public bool IsEvaluateResultEmpty => !_hasEvaluateResult;

	// ---------------------------------------------------------------------
	// Collections
	// ---------------------------------------------------------------------

	public ObservableCollection<BreakpointItemViewModel> Breakpoints { get; } = new();
	public ObservableCollection<ThreadItemViewModel> Threads { get; } = new();
	public ObservableCollection<StackFrameItemViewModel> StackFrames { get; } = new();
	public ObservableCollection<VariableNodeViewModel> RootVariables { get; } = new();
	public ObservableCollection<WatchItemViewModel> Watches { get; } = new();

	public bool HasBreakpoints => Breakpoints.Count > 0;
	public bool IsBreakpointsEmpty => !HasBreakpoints;
	public string BreakpointCountText => Breakpoints.Count == 1 ? "1 breakpoint" : $"{Breakpoints.Count} breakpoints";

	public bool HasThreads => Threads.Count > 0;
	public bool IsThreadsEmpty => !HasThreads;
	public int ThreadCount => Threads.Count;

	public bool HasStackFrames => StackFrames.Count > 0;
	public bool IsCallStackEmpty => !HasStackFrames;
	public int StackFrameCount => StackFrames.Count;

	public bool HasVariables => RootVariables.Count > 0;
	public bool IsVariablesEmpty => !HasVariables;

	public IReadOnlyList<DebugScopeInfo> Scopes => _scopes;

	public bool HasWatches => Watches.Count > 0;
	public bool IsWatchesEmpty => !HasWatches;

	public BreakpointItemViewModel? SelectedBreakpoint
	{
		get => _selectedBreakpoint;
		set
		{
			if (SetProperty(ref _selectedBreakpoint, value))
			{
				OnPropertyChanged(nameof(HasSelectedBreakpoint));
				RaiseCommandStates();
			}
		}
	}

	public bool HasSelectedBreakpoint => _selectedBreakpoint is not null;

	public ThreadItemViewModel? SelectedThread
	{
		get => _selectedThread;
		set
		{
			if (value is null && !_suppressSelectionRefresh && _viewState == DebuggerViewState.Paused && Threads.Count > 0 && _selectedThread is not null)
				return;
			if (!SetProperty(ref _selectedThread, value))
				return;
			if (!_suppressSelectionRefresh && _viewState == DebuggerViewState.Paused && value is not null)
				_ = RefreshStackForThreadAsync(value.Id);
		}
	}

	public StackFrameItemViewModel? SelectedFrame
	{
		get => _selectedFrame;
		set
		{
			// The ListBox pushes a transient null through the TwoWay SelectedItem binding when its
			// containers are re-created (for example on a theme switch); keep the current frame.
			if (value is null && !_suppressSelectionRefresh && _viewState == DebuggerViewState.Paused && StackFrames.Count > 0 && _selectedFrame is not null)
				return;
			if (!SetProperty(ref _selectedFrame, value))
				return;
			OnPropertyChanged(nameof(SelectedFrameId));
			OnPropertyChanged(nameof(SelectedFrameDisplay));
			RaiseCommandStates();
			if (!_suppressSelectionRefresh && _viewState == DebuggerViewState.Paused && value is not null)
				_ = RefreshScopesForFrameAsync(value);
		}
	}

	public int SelectedFrameId => _selectedFrame?.Id ?? 0;
	public string SelectedFrameDisplay => _selectedFrame is null ? "No frame selected" : _selectedFrame.DisplayText;

	// ---------------------------------------------------------------------
	// Public operations
	// ---------------------------------------------------------------------

	public async Task<bool> LaunchFromUiAsync()
	{
		if (!LaunchEnvironment.TryGetVariables(out var environment, out string? envError))
		{
			ReportUiError(envError ?? "Invalid environment variables.");
			return false;
		}
		var request = new DapLaunchRequest(
			ProgramPath,
			string.IsNullOrWhiteSpace(Arguments) ? null : Arguments,
			string.IsNullOrWhiteSpace(WorkingDirectory) ? null : WorkingDirectory,
			environment.Count == 0 ? null : environment,
			StopAtEntry);
		return await LaunchRequestAsync(request).ConfigureAwait(true);
	}

	public Task<bool> LaunchAsync(string programPath, string? arguments = null, bool stopAtEntry = false) =>
		LaunchAsync(programPath, arguments, null, stopAtEntry);

	public async Task<bool> LaunchAsync(string programPath, string? arguments, string? workingDirectory, bool stopAtEntry)
	{
		Dictionary<string, string>? environment = null;
		if (LaunchEnvironment.Items.Count > 0)
		{
			if (!LaunchEnvironment.TryGetVariables(out var variables, out string? envError))
			{
				ReportUiError(envError ?? "Invalid environment variables.");
				return false;
			}
			if (variables.Count > 0)
				environment = variables;
		}
		return await LaunchRequestAsync(new DapLaunchRequest(programPath, arguments, workingDirectory, environment, stopAtEntry)).ConfigureAwait(true);
	}

	public Task<bool> LaunchAsync(DapLaunchRequest request) => LaunchRequestAsync(request);

	public async Task<bool> LaunchRequestAsync(DapLaunchRequest request)
	{
		if (_disposed)
			return false;
		var service = _service;
		if (service is null)
		{
			ReportUiError("Debugger service is not available. Ensure the debugger extension is loaded.");
			return false;
		}
		if (request is null)
		{
			ReportUiError("Enter a program path to launch (a .dll or executable).");
			return false;
		}
		if (string.IsNullOrWhiteSpace(request.ProgramPath))
		{
			ReportUiError("Enter a program path to launch (a .dll or executable).");
			return false;
		}

		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(request.ProgramPath.Trim());
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			ReportUiError($"Invalid program path: {ex.Message}");
			return false;
		}
		if (Directory.Exists(fullPath))
		{
			ReportUiError($"The program path is a directory, not a program: {fullPath}");
			return false;
		}
		if (!File.Exists(fullPath))
		{
			ReportUiError($"Program not found: {fullPath}");
			return false;
		}

		string? resolvedWorkingDirectory = null;
		if (!string.IsNullOrWhiteSpace(request.WorkingDirectory))
		{
			try
			{
				resolvedWorkingDirectory = Path.GetFullPath(request.WorkingDirectory.Trim());
			}
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
			{
				ReportUiError($"Invalid working directory: {ex.Message}");
				return false;
			}
			if (!Directory.Exists(resolvedWorkingDirectory))
			{
				ReportUiError($"Working directory not found: {resolvedWorkingDirectory}");
				return false;
			}
		}

		Dictionary<string, string>? environment = null;
		if (request.EnvironmentVariables is not null)
		{
			environment = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (var pair in request.EnvironmentVariables)
			{
				if (string.IsNullOrWhiteSpace(pair.Key))
				{
					ReportUiError("Environment variable names cannot be empty.");
					return false;
				}
				if (pair.Key.Contains('=', StringComparison.Ordinal))
				{
					ReportUiError($"Environment variable name '{pair.Key}' cannot contain '='.");
					return false;
				}
				environment[pair.Key] = pair.Value ?? "";
			}
			if (environment.Count == 0)
				environment = null;
		}

		if (_isBusy)
		{
			SetStatus("A debug operation is already in progress.");
			return false;
		}

		string? arguments = string.IsNullOrWhiteSpace(request.Arguments) ? null : request.Arguments;
		var normalized = request with
		{
			ProgramPath = fullPath,
			Arguments = arguments,
			WorkingDirectory = resolvedWorkingDirectory,
			EnvironmentVariables = environment,
		};
		if (_applySettingsBehavior)
			normalized = normalized with { JustMyCode = _debuggerSettings.EnableJustMyCodeDebugging };
		SetBusy(true);
		try
		{
			ProgramPath = fullPath;
			Arguments = arguments ?? "";
			if (resolvedWorkingDirectory is not null)
				WorkingDirectory = resolvedWorkingDirectory;
			StopAtEntry = request.StopAtEntry;
			if (environment is not null)
				LaunchEnvironment.Load(environment);
			_lastLaunchRequest = normalized;
			RememberRecentProgram(fullPath);

			ResetForNewSession();
			SetState(DebuggerViewState.Launching);
			string launchText = $"Launching {Path.GetFileName(fullPath)}…";
			SetStatus(launchText);
			AppendDebugLine($"Launching {fullPath}{(string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments!.Trim())}");
			LogMain($"Debugger: launching {fullPath}{(string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments!.Trim())}");

			// Push breakpoints to the service first: the engine buffers them and applies them before
			// the debuggee starts, so early breakpoints such as the first method call are never missed.
			await SyncAllBreakpointsAsync().ConfigureAwait(true);
			if (_disposed)
				return false;

			DebugSessionInfo info;
			try
			{
				if (service is IAdvancedDapDebuggerService advanced)
				{
					info = await advanced.LaunchAsync(normalized, _lifetimeCts.Token).ConfigureAwait(true);
				}
				else
				{
					if (environment is { Count: > 0 })
						throw new InvalidOperationException("Environment variables require an advanced DAP debugger service.");
					info = await service.LaunchAsync(fullPath, arguments, resolvedWorkingDirectory, request.StopAtEntry, _lifetimeCts.Token).ConfigureAwait(true);
				}
			}
			catch (Exception ex)
			{
				FailSession("Launch failed", ex);
				return false;
			}
			if (_disposed)
				return false;

			_lastSession = info;
			UpdateProcessInfo(info, exited: false);
			StartElapsed();
			MarkBreakpointsLive();
			await SyncDirtyBreakpointsAsync().ConfigureAwait(true);
			if (_disposed)
				return false;
			ExceptionSettings.ApplyCapabilities(_advancedService?.AdapterCapabilities);

			string? state = service.CurrentSession?.State ?? info.State;
			if (string.Equals(state, "Exited", StringComparison.OrdinalIgnoreCase))
			{
				SetExited(service.CurrentSession ?? info);
				return true;
			}

			if (_viewState == DebuggerViewState.Launching)
			{
				if (string.Equals(state, "Stopped", StringComparison.OrdinalIgnoreCase) || service.IsStopped)
				{
					// The stopped event is queued (or already handled); keep the paused indicator
					// until the event handler refreshes threads/stack/variables.
					SetState(DebuggerViewState.Paused);
				}
				else
				{
					SetState(DebuggerViewState.Running);
					SetStatus($"Running — {Path.GetFileName(fullPath)} (PID {(info.ProcessId > 0 ? info.ProcessId : service.CurrentSession?.ProcessId ?? 0)})");
				}
			}

			AppendDebugLine($"Started {(Path.GetFileName(fullPath))} (PID {info.ProcessId}).");
			LogMain($"Debugger: started {Path.GetFileName(fullPath)} (PID {info.ProcessId}).", OutputLevel.Success);
			return true;
		}
		finally
		{
			SetBusy(false);
		}
	}

	public Task<bool> AttachFromUiAsync()
	{
		var text = (AttachPidText ?? "").Trim();
		if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
		{
			ReportUiError("Enter a valid positive process id to attach.");
			return Task.FromResult(false);
		}
		return AttachAsync(pid);
	}

	public async Task<bool> AttachAsync(int processId)
	{
		if (_disposed)
			return false;
		var service = _service;
		if (service is null)
		{
			ReportUiError("Debugger service is not available. Ensure the debugger extension is loaded.");
			return false;
		}
		if (processId <= 0)
		{
			ReportUiError("Enter a valid positive process id to attach.");
			return false;
		}
		if (_isBusy)
		{
			SetStatus("A debug operation is already in progress.");
			return false;
		}

		SetBusy(true);
		try
		{
			_lastLaunchRequest = null;
			ResetForNewSession();
			SetState(DebuggerViewState.Launching);
			SetStatus($"Attaching to process {processId}…");
			AppendDebugLine($"Attaching to process {processId}…");
			LogMain($"Debugger: attaching to process {processId}");

			await SyncAllBreakpointsAsync().ConfigureAwait(true);
			if (_disposed)
				return false;

			DebugSessionInfo info;
			try
			{
				info = await service.AttachAsync(processId, _lifetimeCts.Token).ConfigureAwait(true);
			}
			catch (Exception ex)
			{
				FailSession("Attach failed", ex);
				return false;
			}
			if (_disposed)
				return false;

			_lastSession = info;
			UpdateProcessInfo(info, exited: false);
			StartElapsed();
			MarkBreakpointsLive();
			await SyncDirtyBreakpointsAsync().ConfigureAwait(true);
			if (_disposed)
				return false;
			ExceptionSettings.ApplyCapabilities(_advancedService?.AdapterCapabilities);

			string? state = service.CurrentSession?.State ?? info.State;
			if (string.Equals(state, "Exited", StringComparison.OrdinalIgnoreCase))
			{
				SetExited(service.CurrentSession ?? info);
				return true;
			}
			if (_viewState == DebuggerViewState.Launching)
			{
				if (string.Equals(state, "Stopped", StringComparison.OrdinalIgnoreCase) || service.IsStopped)
					SetState(DebuggerViewState.Paused);
				else
				{
					SetState(DebuggerViewState.Running);
					SetStatus($"Attached to process {processId} — running.");
				}
			}

			AppendDebugLine($"Attached to process {info.ProcessId}.");
			LogMain($"Debugger: attached to process {info.ProcessId}.", OutputLevel.Success);
			return true;
		}
		finally
		{
			SetBusy(false);
		}
	}

	public Task<bool> ContinueAsync() =>
		ResumeAsync("Continuing…", "Continuing", ct => _service!.ContinueAsync(ct));

	public async Task<bool> PauseAsync()
	{
		if (_disposed)
			return false;
		var service = _service;
		if (service is null)
		{
			ReportUiError("Debugger service is not available.");
			return false;
		}
		if (_viewState != DebuggerViewState.Running)
		{
			SetStatus("The debuggee is not running.");
			return false;
		}
		try
		{
			SetStatus("Pausing…");
			await service.PauseAsync(_lifetimeCts.Token).ConfigureAwait(true);
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError($"Pause failed: {ex.Message}");
			return false;
		}
	}

	public Task<bool> StepOverAsync() =>
		ResumeAsync("Stepping over…", "Step over", ct => _service!.StepOverAsync(ct));

	public Task<bool> StepIntoAsync() =>
		ResumeAsync("Stepping into…", "Step into", ct => _service!.StepIntoAsync(ct));

	public Task<bool> StepOutAsync() =>
		ResumeAsync("Stepping out…", "Step out", ct => _service!.StepOutAsync(ct));

	private async Task<bool> ResumeAsync(string statusText, string logText, Func<CancellationToken, Task> action)
	{
		if (_disposed)
			return false;
		var service = _service;
		if (service is null)
		{
			ReportUiError("Debugger service is not available.");
			return false;
		}
		if (_viewState != DebuggerViewState.Paused)
		{
			SetStatus("The debuggee is not paused.");
			return false;
		}
		if (_isResuming)
			return false;

		_isResuming = true;
		string previousReason = _pauseReason;
		ResetStopSignal();
		int mySerial = ++_stopSerial;
		++_stackSerial;
		++_scopeSerial;
		++_variableTreeGeneration;
		_pauseReason = "";
		ClearInspection(clearThreads: true);
		SetState(DebuggerViewState.Running);
		OnPropertyChanged(nameof(StateText));
		SetStatus(statusText);
		AppendDebugLine(logText);
		try
		{
			await action(_lifetimeCts.Token).ConfigureAwait(true);
			return true;
		}
		catch (Exception ex)
		{
			if (!_disposed && mySerial == _stopSerial && _viewState == DebuggerViewState.Running && !service.IsStopped)
			{
				_pauseReason = previousReason;
				SetState(DebuggerViewState.Paused);
				OnPropertyChanged(nameof(StateText));
			}
			ReportUiError($"{logText} failed: {ex.Message}");
			return false;
		}
		finally
		{
			_isResuming = false;
			if (!_disposed)
				RaiseCommandStates();
		}
	}

	public async Task<bool> StopAsync()
	{
		if (_disposed)
			return false;
		if (_noDebugMode && _noDebugSessionId is { } noDebugId && _extendedExtension is not null)
		{
			try
			{
				SetStatus("Stopping process…");
				AppendDebugLine("Stopping process (no debugging)…");
				await _extendedExtension.StopAsync(noDebugId, _lifetimeCts.Token).ConfigureAwait(true);
				if (_disposed)
					return true;
				var noDebugSession = _lastSession;
				_noDebugMode = false;
				_noDebugSessionId = null;
				SetExited(noDebugSession);
				SetStatus("Process stopped.");
				return true;
			}
			catch (Exception ex)
			{
				ReportUiError($"Stop failed: {ex.Message}");
				return false;
			}
		}
		var service = _service;
		if (service is null)
		{
			ReportUiError("Debugger service is not available.");
			return false;
		}
		if (_viewState is DebuggerViewState.NotDebugging or DebuggerViewState.Exited && service.CurrentSession is null)
			return false;

		try
		{
			SetStatus("Stopping debug session…");
			AppendDebugLine("Terminating debug session…");
			await service.TerminateAsync(_lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return true;
			var session = service.CurrentSession;
			if (_viewState != DebuggerViewState.Exited && (session is null || string.Equals(session.State, "Exited", StringComparison.OrdinalIgnoreCase)))
				SetExited(session ?? _lastSession);
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError($"Stop failed: {ex.Message}");
			return false;
		}
	}

	public async Task<bool> DetachAsync()
	{
		if (_disposed)
			return false;
		if (_noDebugMode)
		{
			ReportUiError("Detach is only available for a debug session.");
			return false;
		}
		var advanced = _advancedService;
		if (_service is null || advanced is null)
		{
			ReportUiError("Detach is not supported by the current debugger adapter.");
			return false;
		}
		if (_viewState is not (DebuggerViewState.Running or DebuggerViewState.Paused))
		{
			SetStatus("The debuggee is not running.");
			return false;
		}
		try
		{
			SetStatus("Detaching from debuggee…");
			await advanced.DetachAsync(_lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return true;
			var session = _service.CurrentSession ?? _lastSession;
			SetExited(session);
			SetStatus("Detached — the debuggee continues running without the debugger.");
			AppendDebugLine("Detached from debuggee (debuggee left running).");
			LogMain("Debugger: detached (debuggee left running).");
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError($"Detach failed: {ex.Message}");
			return false;
		}
	}

	public async Task<bool> RestartAsync()
	{
		if (_disposed)
			return false;
		var service = _service;
		if (service is null)
		{
			ReportUiError("Debugger service is not available.");
			return false;
		}
		if (_noDebugMode)
		{
			ReportUiError("Restart is only available for a debug session.");
			return false;
		}
		var request = _lastLaunchRequest;
		if (request is null)
		{
			ReportUiError("Restart is only available after launching a program (not after attaching).");
			return false;
		}
		if (_isBusy)
		{
			SetStatus("A debug operation is already in progress.");
			return false;
		}
		try
		{
			if (service.CurrentSession is not null)
			{
				SetStatus("Restarting debug session…");
				AppendDebugLine("Restarting debug session…");
				await service.TerminateAsync(_lifetimeCts.Token).ConfigureAwait(true);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// A stale/failed previous session must not prevent relaunching.
			AppendDebugLine($"Could not terminate previous session before restart: {ex.Message}");
		}
		if (_disposed)
			return false;
		return await LaunchRequestAsync(request).ConfigureAwait(true);
	}

	public Task<bool> StartWithoutDebuggingFromUiAsync()
	{
		if (!LaunchEnvironment.TryGetVariables(out var environment, out string? envError))
		{
			ReportUiError(envError ?? "Invalid environment variables.");
			return Task.FromResult(false);
		}
		return StartWithoutDebuggingCoreAsync(
			ProgramPath,
			Arguments,
			WorkingDirectory,
			environment.Count == 0 ? null : environment);
	}

	public Task<bool> StartWithoutDebuggingAsync(
		string programPath,
		string? arguments = null,
		string? workingDirectory = null,
		IReadOnlyDictionary<string, string>? environment = null) =>
		StartWithoutDebuggingCoreAsync(programPath, arguments, workingDirectory, environment, updateEnvironment: true);

	private async Task<bool> StartWithoutDebuggingCoreAsync(
		string programPath,
		string? arguments,
		string? workingDirectory,
		IReadOnlyDictionary<string, string>? environment,
		bool updateEnvironment = false)
	{
		if (_disposed)
			return false;
		var extension = _extendedExtension;
		if (extension is null)
		{
			ReportUiError("Start Without Debugging requires the debugger extension.");
			return false;
		}
		if (string.IsNullOrWhiteSpace(programPath))
		{
			ReportUiError("Enter a program path to launch (a .dll or executable).");
			return false;
		}
		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(programPath.Trim());
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			ReportUiError($"Invalid program path: {ex.Message}");
			return false;
		}
		if (Directory.Exists(fullPath))
		{
			ReportUiError($"The program path is a directory, not a program: {fullPath}");
			return false;
		}
		if (!File.Exists(fullPath))
		{
			ReportUiError($"Program not found: {fullPath}");
			return false;
		}
		string? resolvedWorkingDirectory = null;
		if (!string.IsNullOrWhiteSpace(workingDirectory))
		{
			try
			{
				resolvedWorkingDirectory = Path.GetFullPath(workingDirectory.Trim());
			}
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
			{
				ReportUiError($"Invalid working directory: {ex.Message}");
				return false;
			}
			if (!Directory.Exists(resolvedWorkingDirectory))
			{
				ReportUiError($"Working directory not found: {resolvedWorkingDirectory}");
				return false;
			}
		}
		var envCopy = new Dictionary<string, string>(StringComparer.Ordinal);
		if (environment is not null)
		{
			foreach (var pair in environment)
			{
				if (string.IsNullOrWhiteSpace(pair.Key))
				{
					ReportUiError("Environment variable names cannot be empty.");
					return false;
				}
				if (pair.Key.Contains('=', StringComparison.Ordinal))
				{
					ReportUiError($"Environment variable name '{pair.Key}' cannot contain '='.");
					return false;
				}
				envCopy[pair.Key] = pair.Value ?? "";
			}
		}
		if (_isBusy)
		{
			SetStatus("A debug operation is already in progress.");
			return false;
		}

		SetBusy(true);
		try
		{
			ProgramPath = fullPath;
			Arguments = arguments ?? "";
			if (resolvedWorkingDirectory is not null)
				WorkingDirectory = resolvedWorkingDirectory;
			if (updateEnvironment)
				LaunchEnvironment.Load(envCopy);
			else if (envCopy.Count > 0)
				LaunchEnvironment.Load(envCopy);
			_lastLaunchRequest = null;
			RememberRecentProgram(fullPath);
			ResetForNewSession();
			SetState(DebuggerViewState.Launching);
			SetStatus($"Starting {Path.GetFileName(fullPath)} without debugging…");
			AppendDebugLine($"Starting {fullPath} without debugging{(string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments!.Trim())}");
			LogMain($"Debugger: starting {fullPath} without debugging");

			DebugSessionInfo info;
			try
			{
				info = await extension.LaunchProcessAsync(
					new DebugProcessLaunchRequest(
						fullPath,
						string.IsNullOrWhiteSpace(arguments) ? null : arguments,
						resolvedWorkingDirectory,
						envCopy.Count == 0 ? null : envCopy),
					_lifetimeCts.Token).ConfigureAwait(true);
			}
			catch (Exception ex)
			{
				FailSession("Start without debugging failed", ex);
				return false;
			}
			if (_disposed)
				return false;
			_noDebugSessionId = info.Id;
			_noDebugMode = true;
			_lastSession = info;
			UpdateProcessInfo(info, exited: false);
			StartElapsed();
			SetState(DebuggerViewState.Running);
			SetStatus($"Running without debugging — {Path.GetFileName(fullPath)} (PID {info.ProcessId})");
			AppendDebugLine($"Started {Path.GetFileName(fullPath)} (PID {info.ProcessId}) without debugging.");
			LogMain($"Debugger: started {Path.GetFileName(fullPath)} (PID {info.ProcessId}) without debugging.", OutputLevel.Success);
			return true;
		}
		finally
		{
			SetBusy(false);
		}
	}

	// ---------------------------------------------------------------------
	// Breakpoints
	// ---------------------------------------------------------------------

	public static IReadOnlyList<int> ParseBreakpointLines(string? text)
	{
		var lines = new List<int>();
		if (string.IsNullOrWhiteSpace(text))
			return lines;
		var tokens = text.Split(new[] { ';', ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
		var seen = new HashSet<int>();
		foreach (var token in tokens)
		{
			if (!int.TryParse(token.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int line) || line <= 0)
				return Array.Empty<int>();
			if (seen.Add(line))
				lines.Add(line);
		}
		return lines;
	}

	public async Task<bool> ApplyBreakpointInputAsync()
	{
		var lines = ParseBreakpointLines(BreakpointLinesText);
		if (lines.Count == 0)
		{
			ReportUiError("Enter one or more positive line numbers (for example 13 or 13; 14).");
			return false;
		}
		if (string.IsNullOrWhiteSpace(SourceFilePath))
		{
			ReportUiError("Enter a source file path for the breakpoint(s).");
			return false;
		}
		return await SetBreakpointsAsync(SourceFilePath, lines).ConfigureAwait(true);
	}

	/// <summary>
	/// Sets (replaces) the breakpoints for <paramref name="filePath"/>. Breakpoints can be queued
	/// before a session exists; they are kept pending and applied when a session starts.
	/// </summary>
	public async Task<bool> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines)
	{
		if (_disposed)
			return false;
		if (string.IsNullOrWhiteSpace(filePath))
		{
			ReportUiError("Enter a source file path for the breakpoint(s).");
			return false;
		}
		if (lines is null || lines.Count == 0)
		{
			ReportUiError("Enter at least one line number for the breakpoint(s).");
			return false;
		}
		var cleanLines = new List<int>();
		foreach (int line in lines)
		{
			if (line <= 0)
			{
				ReportUiError($"Invalid breakpoint line '{line}'. Line numbers must be positive.");
				return false;
			}
			if (!cleanLines.Contains(line))
				cleanLines.Add(line);
		}
		if (!TryGetFullFilePath(filePath, out string fullPath))
			return false;
		var specs = cleanLines.Select(line => new DapBreakpointSpec(line)).ToList();
		return await ApplyBreakpointSpecsAsync(fullPath, specs).ConfigureAwait(true);
	}

	/// <summary>
	/// Sets (replaces) the breakpoints for <paramref name="filePath"/> including options
	/// (condition, hitCondition, logMessage, enabled). Breakpoints can be queued before a session.
	/// </summary>
	public async Task<bool> SetBreakpointSpecsAsync(string filePath, IReadOnlyList<DapBreakpointSpec> specs)
	{
		if (_disposed)
			return false;
		if (string.IsNullOrWhiteSpace(filePath))
		{
			ReportUiError("Enter a source file path for the breakpoint(s).");
			return false;
		}
		if (specs is null || specs.Count == 0)
		{
			ReportUiError("Enter at least one line number for the breakpoint(s).");
			return false;
		}
		if (!ValidateSpecs(specs))
			return false;
		if (!TryGetFullFilePath(filePath, out string fullPath))
			return false;
		return await ApplyBreakpointSpecsAsync(fullPath, specs).ConfigureAwait(true);
	}

	/// <summary>Adds a breakpoint (or updates the breakpoint at the same line if present).</summary>
	public async Task<bool> AddBreakpointAsync(string filePath, int line, DapBreakpointSpec? options = null)
	{
		if (_disposed)
			return false;
		if (line <= 0)
		{
			ReportUiError($"Invalid breakpoint line '{line}'. Line numbers must be positive.");
			return false;
		}
		if (string.IsNullOrWhiteSpace(filePath))
		{
			ReportUiError("Enter a source file path for the breakpoint(s).");
			return false;
		}
		if (!TryGetFullFilePath(filePath, out string fullPath))
			return false;
		var spec = (options ?? new DapBreakpointSpec(line)) with { Line = line };
		if (!ValidateSpecs(new[] { spec }))
			return false;
		var specs = Breakpoints
			.Where(b => PathsEqual(b.FilePath, fullPath))
			.Select(b => b.ToSpec())
			.ToList();
		int existingIndex = specs.FindIndex(existing => existing.Line == line);
		if (existingIndex >= 0)
			specs[existingIndex] = spec;
		else
			specs.Add(spec);
		specs.Sort((a, b) => a.Line.CompareTo(b.Line));
		return await ApplyBreakpointSpecsAsync(fullPath, specs).ConfigureAwait(true);
	}

	/// <summary>Updates the options of an existing breakpoint, preserving its file/line.</summary>
	public async Task<bool> UpdateBreakpointOptionsAsync(BreakpointItemViewModel breakpoint, DapBreakpointSpec spec)
	{
		if (_disposed || breakpoint is null)
			return false;
		var updated = spec with { Line = breakpoint.Line };
		if (!ValidateSpecs(new[] { updated }))
			return false;
		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(breakpoint.FilePath);
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			ReportUiError($"Invalid source file path: {ex.Message}");
			return false;
		}
		var specs = Breakpoints
			.Where(b => PathsEqual(b.FilePath, fullPath))
			.Select(b => b.ToSpec())
			.ToList();
		int index = specs.FindIndex(existing => existing.Line == breakpoint.Line);
		if (index < 0)
			specs.Add(updated);
		else
			specs[index] = updated;
		specs.Sort((a, b) => a.Line.CompareTo(b.Line));
		return await ApplyBreakpointSpecsAsync(fullPath, specs).ConfigureAwait(true);
	}

	public Task<bool> SetBreakpointEnabledAsync(BreakpointItemViewModel breakpoint, bool enabled) =>
		UpdateBreakpointOptionsAsync(breakpoint, breakpoint.ToSpec() with { Enabled = enabled });

	/// <summary>Finds the breakpoint row at a file/line (used by code-view glyph/context-menu wiring).</summary>
	public BreakpointItemViewModel? FindBreakpoint(string filePath, int line)
	{
		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(filePath);
		}
		catch
		{
			fullPath = filePath;
		}
		return Breakpoints.FirstOrDefault(bp => bp.Line == line && PathsEqual(bp.FilePath, fullPath));
	}

	public bool HasBreakpointAt(string filePath, int line) => FindBreakpoint(filePath, line) is not null;

	public IReadOnlyList<BreakpointItemViewModel> GetBreakpointsForFile(string filePath)
	{
		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(filePath);
		}
		catch
		{
			fullPath = filePath;
		}
		return Breakpoints.Where(bp => PathsEqual(bp.FilePath, fullPath)).ToList();
	}

	/// <summary>
	/// Toggles a plain breakpoint at a file/line: removes the existing breakpoint or adds an enabled
	/// default one (without options). Used by code-view glyphs and context-menu commands.
	/// </summary>
	public async Task<bool> ToggleBreakpointAsync(string filePath, int line)
	{
		if (_disposed)
			return false;
		var existing = FindBreakpoint(filePath, line);
		if (existing is not null)
			return await RemoveBreakpointAsync(existing).ConfigureAwait(true);
		return await AddBreakpointAsync(filePath, line, null).ConfigureAwait(true);
	}

	public async Task<bool> RemoveBreakpointAsync(BreakpointItemViewModel breakpoint)
	{
		if (_disposed || breakpoint is null)
			return false;
		if (!Breakpoints.Remove(breakpoint))
			return false;
		if (ReferenceEquals(SelectedBreakpoint, breakpoint))
			SelectedBreakpoint = null;
		RaiseBreakpointState();

		string file = breakpoint.FilePath;
		if (!Breakpoints.Any(b => PathsEqual(b.FilePath, file)))
		{
			_trackedBreakpointFiles.Add(file);
			_dirtyBreakpointFiles.Add(file);
			await SyncBreakpointFileAsync(file).ConfigureAwait(true);
			RaiseBreakpointState();
		}
		else
		{
			// Updating options/removing one breakpoint still requires resending the file's list so the
			// adapter drops the removed line (setBreakpoints replaces all breakpoints for a file).
			await SyncBreakpointFileAsync(file).ConfigureAwait(true);
		}
		return true;
	}

	public async Task<bool> ClearBreakpointsAsync()
	{
		if (_disposed)
			return false;
		if (Breakpoints.Count == 0)
			return true;
		var files = new HashSet<string>(_trackedBreakpointFiles, PathComparer);
		foreach (var bp in Breakpoints)
			files.Add(bp.FilePath);
		Breakpoints.Clear();
		SelectedBreakpoint = null;
		RaiseBreakpointState();
		foreach (var file in files)
		{
			_trackedBreakpointFiles.Add(file);
			_dirtyBreakpointFiles.Add(file);
			await SyncBreakpointFileAsync(file).ConfigureAwait(true);
		}
		RaiseBreakpointState();
		return true;
	}

	private bool TryGetFullFilePath(string filePath, out string fullPath)
	{
		try
		{
			fullPath = Path.GetFullPath(filePath.Trim());
			return true;
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			fullPath = "";
			ReportUiError($"Invalid source file path: {ex.Message}");
			return false;
		}
	}

	private bool ValidateSpecs(IReadOnlyList<DapBreakpointSpec> specs)
	{
		var seen = new HashSet<int>();
		foreach (var spec in specs)
		{
			if (spec is null)
			{
				ReportUiError("Breakpoint entries cannot be empty.");
				return false;
			}
			if (spec.Line <= 0)
			{
				ReportUiError($"Invalid breakpoint line '{spec.Line}'. Line numbers must be positive.");
				return false;
			}
			if (!seen.Add(spec.Line))
			{
				ReportUiError($"Duplicate breakpoint line {spec.Line}.");
				return false;
			}
		}
		return true;
	}

	private async Task<bool> ApplyBreakpointSpecsAsync(string fullPath, IReadOnlyList<DapBreakpointSpec> specs)
	{
		// Replace existing entries for the file with pending placeholders carrying the new options so
		// the UI reflects the request even when the service is unavailable.
		RemoveBreakpointEntriesForFile(fullPath);
		foreach (var spec in specs)
		{
			var item = new BreakpointItemViewModel(fullPath, spec.Line, pending: true);
			item.ApplySpec(spec);
			Breakpoints.Add(item);
		}
		_trackedBreakpointFiles.Add(fullPath);
		_dirtyBreakpointFiles.Add(fullPath);
		RaiseBreakpointState();

		bool synced = await SyncBreakpointFileAsync(fullPath).ConfigureAwait(true);
		if (!synced)
		{
			// Stored as pending; keep the request and apply it once a session exists.
			RaiseBreakpointState();
		}
		return true;
	}

	private async Task SyncAllBreakpointsAsync()
	{
		var files = new HashSet<string>(_trackedBreakpointFiles, PathComparer);
		foreach (var bp in Breakpoints)
			files.Add(bp.FilePath);
		foreach (var file in files)
			await SyncBreakpointFileAsync(file).ConfigureAwait(true);
	}

	private async Task SyncDirtyBreakpointsAsync()
	{
		if (_dirtyBreakpointFiles.Count == 0)
			return;
		foreach (var file in _dirtyBreakpointFiles.ToList())
			await SyncBreakpointFileAsync(file).ConfigureAwait(true);
	}

	private async Task<bool> SyncBreakpointFileAsync(string filePath)
	{
		var service = _service;
		var items = Breakpoints
			.Where(b => PathsEqual(b.FilePath, filePath))
			.ToList();
		var specs = items.Select(b => b.ToSpec()).ToList();
		if (service is null)
		{
			foreach (var bp in items)
				bp.Update(new DebugBreakpointInfo(bp.Id, bp.FilePath, bp.Line, bp.Verified, bp.Message), pending: true);
			return false;
		}

		bool live = IsLiveSessionState(service.CurrentSession?.State);
		IReadOnlyList<DebugBreakpointInfo> result;
		try
		{
			if (service is IAdvancedDapDebuggerService advanced)
			{
				result = await advanced.SetBreakpointSpecsAsync(filePath, specs, _lifetimeCts.Token).ConfigureAwait(true);
			}
			else
			{
				var enabledLines = specs.Where(spec => spec.Enabled).Select(spec => spec.Line).ToList();
				result = await service.SetBreakpointsAsync(filePath, enabledLines, _lifetimeCts.Token).ConfigureAwait(true);
			}
			if (_disposed)
				return false;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_dirtyBreakpointFiles.Add(filePath);
			AppendDebugLine($"Could not set breakpoints for {Path.GetFileName(filePath)}: {ex.Message}");
			if (specs.Count > 0)
				SetStatus($"Breakpoints stored as pending for {Path.GetFileName(filePath)} ({ex.Message}).", isError: false);
			return false;
		}

		_dirtyBreakpointFiles.Remove(filePath);
		result ??= Array.Empty<DebugBreakpointInfo>();
		int enabledIndex = 0;
		foreach (var item in items)
		{
			if (!item.Enabled)
			{
				item.UpdateDisabled(pending: !live);
				continue;
			}
			DebugBreakpointInfo info;
			if (enabledIndex < result.Count)
			{
				info = result[enabledIndex];
				if (string.IsNullOrWhiteSpace(info.FilePath))
					info = info with { FilePath = item.FilePath };
				if (info.Line <= 0)
					info = info with { Line = item.Line };
			}
			else
			{
				info = new DebugBreakpointInfo(0, item.FilePath, item.Line, false, null);
			}
			item.Update(info, pending: !live);
			enabledIndex++;
		}
		if (SelectedBreakpoint is null && Breakpoints.Count > 0)
			SelectedBreakpoint = Breakpoints[0];
		RaiseBreakpointState();

		int enabledCount = items.Count(item => item.Enabled);
		if (enabledCount > 0)
		{
			int verifiedCount = result.Count(b => b.Verified);
			if (live)
				SetStatus($"Breakpoints set for {Path.GetFileName(filePath)}: {verifiedCount} of {result.Count} verified.");
			else
				SetStatus($"Breakpoints queued for {Path.GetFileName(filePath)}: {enabledCount} line(s). They bind when a session starts.");
		}
		else if (items.Count > 0)
		{
			SetStatus($"All breakpoints for {Path.GetFileName(filePath)} are disabled.");
		}
		return true;
	}

	private void RemoveBreakpointEntriesForFile(string filePath)
	{
		for (int i = Breakpoints.Count - 1; i >= 0; i--)
		{
			if (PathsEqual(Breakpoints[i].FilePath, filePath))
			{
				var item = Breakpoints[i];
				Breakpoints.RemoveAt(i);
				if (ReferenceEquals(SelectedBreakpoint, item))
					SelectedBreakpoint = null;
			}
		}
	}

	private void MarkHitBreakpoints(DebugStopEvent stop)
	{
		if (stop.HitBreakpoints is not { Count: > 0 } hits)
			return;
		foreach (var hit in hits)
		{
			BreakpointItemViewModel? match = null;
			if (hit.Id > 0)
				match = Breakpoints.FirstOrDefault(b => b.Id > 0 && b.Id == hit.Id);
			if (match is null && !string.IsNullOrWhiteSpace(hit.FilePath) && hit.Line > 0)
				match = Breakpoints.FirstOrDefault(b => PathsEqual(b.FilePath, hit.FilePath) && b.Line == hit.Line);
			if (match is null && hit.Id > 0 && !string.IsNullOrWhiteSpace(hit.FilePath))
				match = Breakpoints.FirstOrDefault(b => PathsEqual(b.FilePath, hit.FilePath) && b.Id == 0);
			match?.ApplyHit(hit);
		}
		RaiseBreakpointState();
	}

	private void MarkBreakpointsLive()
	{
		foreach (var bp in Breakpoints)
		{
			if (bp.Enabled)
				bp.MarkLive();
			else
				bp.UpdateDisabled(pending: false);
		}
		RaiseBreakpointState();
	}

	// ---------------------------------------------------------------------
	// Evaluation / watches
	// ---------------------------------------------------------------------

	public async Task<DebugEvaluateResult?> EvaluateAsync(string? expression)
	{
		return await EvaluateCoreAsync(expression, addWatch: true).ConfigureAwait(true);
	}

	public async Task<bool> EvaluateWatchAsync(WatchItemViewModel watch)
	{
		if (_disposed || watch is null)
			return false;
		var result = await EvaluateCoreAsync(watch.Expression, addWatch: false).ConfigureAwait(true);
		if (result is not null)
			watch.Update(result);
		return result?.Success ?? false;
	}

	private async Task<DebugEvaluateResult?> EvaluateCoreAsync(string? expression, bool addWatch)
	{
		if (_disposed)
			return null;
		string expr = (expression ?? "").Trim();
		if (expr.Length == 0)
		{
			var empty = new DebugEvaluateResult(false, null, null, 0, "Enter an expression to evaluate.");
			SetEvaluateResult(expr, empty);
			return empty;
		}

		DebugEvaluateResult result;
		var service = _service;
		var frame = _selectedFrame;
		int frameId = frame?.Id ?? 0;
		if (service is null)
		{
			result = new DebugEvaluateResult(false, null, null, 0, "Debugger service is not available.");
		}
		else if (_viewState != DebuggerViewState.Paused || frame is null)
		{
			result = new DebugEvaluateResult(false, null, null, 0, "No paused stack frame is available to evaluate the expression.");
		}
		else
		{
			try
			{
				result = await service.EvaluateAsync(frameId, expr, _lifetimeCts.Token).ConfigureAwait(true);
			}
			catch (OperationCanceledException)
			{
				return null;
			}
			catch (Exception ex)
			{
				result = new DebugEvaluateResult(false, null, null, 0, string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
			}
		}

		if (_disposed)
			return result;
		SetEvaluateResult(expr, result);
		if (addWatch)
			RecordWatch(expr, result);
		return result;
	}

	private void SetEvaluateResult(string expression, DebugEvaluateResult result)
	{
		if (result.Success)
		{
			EvaluateResultText = _applySettingsBehavior
				? FormatResultText(result.Result ?? "", result.Type ?? "")
				: FormatResultValue(result.Result ?? "", result.Type ?? "");
			IsEvaluateError = false;
		}
		else
		{
			EvaluateResultText = string.IsNullOrWhiteSpace(result.Error) ? "Evaluation failed." : result.Error!;
			IsEvaluateError = true;
		}
		HasEvaluateResult = true;
		if (!string.IsNullOrWhiteSpace(expression))
			SetStatus(result.Success ? $"Evaluated '{expression}'." : $"Evaluation failed: {EvaluateResultText}");
	}

	private string FormatDisplayValue(string? value, string? type) =>
		_applySettingsBehavior ? DebuggerValueFormatter.FormatValue(value, type, _debuggerSettings) : (value ?? "");

	private string FormatResultText(string? value, string? type)
	{
		string text = _applySettingsBehavior ? DebuggerValueFormatter.FormatValue(value, type, _debuggerSettings) : (value ?? "null");
		if (string.IsNullOrWhiteSpace(type))
			return text;
		return $"{text} : {type}";
	}

	private IEnumerable<DebugVariableInfo> FilterAndSortVariables(IEnumerable<DebugVariableInfo>? variables, string scopeName)
	{
		var list = variables?.ToList() ?? new List<DebugVariableInfo>();
		if (!_applySettingsBehavior)
			return list;
		if (!_debuggerSettings.ShowCompilerGeneratedVariables)
			list = list.Where(v => !IsCompilerGeneratedVariable(v.Name)).ToList();
		bool sortLocals = _debuggerSettings.SortLocals &&
			scopeName.Contains("Local", StringComparison.OrdinalIgnoreCase);
		bool sortParameters = _debuggerSettings.SortParameters &&
			(scopeName.Contains("Argument", StringComparison.OrdinalIgnoreCase) ||
			 scopeName.Contains("Param", StringComparison.OrdinalIgnoreCase));
		if (sortLocals || sortParameters)
			list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
		return list;
	}

	private static bool IsCompilerGeneratedVariable(string? name)
	{
		if (string.IsNullOrEmpty(name))
			return false;
		return name!.StartsWith("<", StringComparison.Ordinal) ||
			name.StartsWith("CS$", StringComparison.Ordinal) ||
			name.Contains(">k__BackingField", StringComparison.Ordinal);
	}

	private bool UpdateVariableChanged(string key, string? value)
	{
		if (!_applySettingsBehavior || !_debuggerSettings.HighlightChangedVariables)
			return false;
		string newValue = value ?? "";
		bool changed = _previousVariableValues.TryGetValue(key, out string? previous) &&
			!string.Equals(previous, newValue, StringComparison.Ordinal);
		_previousVariableValues[key] = newValue;
		return changed;
	}

	private void RecordWatch(string expression, DebugEvaluateResult result)
	{
		var existing = Watches.FirstOrDefault(w => string.Equals(w.Expression, expression, StringComparison.Ordinal));
		if (existing is not null)
		{
			Watches.Remove(existing);
			existing.ResultFormatter = _applySettingsBehavior ? FormatResultText : null;
			existing.Update(result);
			Watches.Insert(0, existing);
		}
		else
		{
			var item = new WatchItemViewModel(expression)
			{
				ResultFormatter = _applySettingsBehavior ? FormatResultText : null,
			};
			item.Update(result);
			Watches.Insert(0, item);
		}
		while (Watches.Count > 30)
			Watches.RemoveAt(Watches.Count - 1);
		RaiseWatchState();
	}

	public void ClearWatches()
	{
		Watches.Clear();
		RaiseWatchState();
	}

	public bool RemoveWatch(WatchItemViewModel? watch)
	{
		if (watch is null || !Watches.Remove(watch))
			return false;
		RaiseWatchState();
		return true;
	}

	public async Task<bool> EditWatchAsync(WatchItemViewModel? watch, string? newExpression)
	{
		if (_disposed || watch is null)
			return false;
		string expression = (newExpression ?? "").Trim();
		if (expression.Length == 0)
		{
			ReportUiError("Enter an expression for the watch.");
			return false;
		}
		watch.UpdateExpression(expression);
		return await EvaluateWatchAsync(watch).ConfigureAwait(true);
	}

	public async Task<bool> ReevaluateAllWatchesAsync()
	{
		if (_disposed || Watches.Count == 0)
			return true;
		if (_service is null || _viewState != DebuggerViewState.Paused || _selectedFrame is null)
			return false;
		bool allSucceeded = true;
		foreach (var watch in Watches.ToList())
		{
			if (_disposed)
				return false;
			bool ok = await EvaluateWatchAsync(watch).ConfigureAwait(true);
			allSucceeded &= ok;
		}
		return allSucceeded;
	}

	// ---------------------------------------------------------------------
	// Variable tree / watch actions
	// ---------------------------------------------------------------------

	public void CopyVariableValue(VariableNodeViewModel? node)
	{
		if (node is null || node.IsScope || node.IsPlaceholder)
			return;
		RaiseCopyText(node.DisplayValue);
	}

	public void CopyVariableName(VariableNodeViewModel? node)
	{
		if (node is null)
			return;
		RaiseCopyText(node.Name);
	}

	public void CopyWatchValue(WatchItemViewModel? watch)
	{
		if (watch is null)
			return;
		RaiseCopyText(watch.ResultText);
	}

	public void CopyWatchExpression(WatchItemViewModel? watch)
	{
		if (watch is null)
			return;
		RaiseCopyText(watch.Expression);
	}

	public async Task<bool> AddVariableToWatchAsync(VariableNodeViewModel? node)
	{
		if (_disposed || node is null || node.IsScope || node.IsPlaceholder)
			return false;
		string expression = string.IsNullOrWhiteSpace(node.ExpressionPath) ? node.Name : node.ExpressionPath;
		var result = await EvaluateCoreAsync(expression, addWatch: true).ConfigureAwait(true);
		return result?.Success ?? false;
	}

	public async Task<bool> EditVariableAsync(VariableNodeViewModel? node, string? newValue)
	{
		if (_disposed || node is null)
			return false;
		var service = _service;
		if (service is null)
		{
			ReportUiError("Debugger service is not available.");
			return false;
		}
		if (!node.IsEditable || node.ParentVariablesReference <= 0)
		{
			ReportUiError($"'{node.Name}' cannot be edited.");
			return false;
		}
		if (_viewState != DebuggerViewState.Paused)
		{
			ReportUiError("Wait until the debuggee is paused to edit variable values.");
			return false;
		}
		if (newValue is null)
			return false;
		try
		{
			DebugSetVariableResult result;
			if (service is IAdvancedDapDebuggerService advanced)
			{
				result = await advanced.SetVariableWithResultAsync(
					node.ParentVariablesReference,
					node.Name,
					newValue,
					_lifetimeCts.Token).ConfigureAwait(true);
			}
			else
			{
				bool ok = await service.SetVariableAsync(node.ParentVariablesReference, node.Name, newValue, _lifetimeCts.Token).ConfigureAwait(true);
				result = new DebugSetVariableResult(ok, ok ? newValue : null, null, ok ? null : "The debugger rejected the new value.");
			}
			if (_disposed)
				return false;
			if (result.Success)
			{
				node.UpdateValue(result.Value ?? newValue, result.Type);
				string shown = result.Value ?? newValue;
				SetStatus($"Set {node.Name} = {shown}.");
				AppendDebugLine($"Set variable {node.Name} = {shown}");
				return true;
			}
			string error = result.Error ?? "The debugger rejected the new value.";
			SetStatus($"Could not set {node.Name}: {error}", isError: true);
			AppendDebugLine($"Could not set variable {node.Name}: {error}");
			return false;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			ReportUiError($"Could not set {node.Name}: {ex.Message}");
			return false;
		}
	}

	public void ExpandVariable(VariableNodeViewModel? node) => node?.Expand();

	public void CollapseVariable(VariableNodeViewModel? node) => node?.Collapse();

	public void ToggleVariableExpanded(VariableNodeViewModel? node)
	{
		if (node is null)
			return;
		node.IsExpanded = !node.IsExpanded;
	}

	public static string FormatResultValue(string? value, string? type)
	{
		string text = value ?? "null";
		if (string.IsNullOrWhiteSpace(type))
			return text;
		return $"{text} : {type}";
	}

	// ---------------------------------------------------------------------
	// Exception settings
	// ---------------------------------------------------------------------

	private void OnExceptionSettingsChanged(object? sender, DapExceptionSettings settings) =>
		_ = ApplyExceptionSettingsAsync();

	public async Task<bool> ApplyExceptionSettingsAsync()
	{
		if (_disposed)
			return false;
		var advanced = _advancedService;
		if (advanced is null)
			return false;
		var settings = ExceptionSettings.BuildSettings();
		try
		{
			await advanced.SetExceptionBreakpointsAsync(settings, _lifetimeCts.Token).ConfigureAwait(true);
			return true;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			if (!_disposed)
			{
				AppendDebugLine($"Could not apply exception settings: {ex.Message}");
				SetStatus($"Exception settings failed: {ex.Message}", isError: true);
			}
			return false;
		}
	}

	// ---------------------------------------------------------------------
	// Output
	// ---------------------------------------------------------------------

	public void ClearOutput()
	{
		_outputEntries.Clear();
		RebuildOutput();
	}

	public void AppendOutputLine(string? text, DebugOutputCategory category = DebugOutputCategory.Debugger)
	{
		if (string.IsNullOrEmpty(text))
			return;
		_outputEntries.Add((text, category));
		int total = 0;
		foreach (var entry in _outputEntries)
			total += entry.Text.Length;
		while (_outputEntries.Count > 1 && total > 400_000)
		{
			total -= _outputEntries[0].Text.Length;
			_outputEntries.RemoveAt(0);
		}
		if (total > 400_000 && _outputEntries.Count == 1)
		{
			var only = _outputEntries[0];
			_outputEntries[0] = (only.Text[^200_000..], only.Category);
		}
		RebuildOutput();
	}

	private void RebuildOutput()
	{
		var builder = new System.Text.StringBuilder();
		foreach (var entry in _outputEntries)
		{
			if (IsOutputCategoryVisible(entry.Category))
				builder.Append(entry.Text);
		}
		_outputText = builder.ToString();
		OnPropertyChanged(nameof(OutputText));
		OnPropertyChanged(nameof(HasOutput));
		OnPropertyChanged(nameof(IsOutputEmpty));
		_clearOutputCommand?.RaiseCanExecuteChanged();
		_copyOutputCommand?.RaiseCanExecuteChanged();
	}

	public bool IsOutputCategoryVisible(DebugOutputCategory category) => category switch
	{
		DebugOutputCategory.ProgramStdout => _showProgramStdout,
		DebugOutputCategory.ProgramStderr => _showProgramStderr,
		DebugOutputCategory.Debugger => _showDebuggerMessages,
		DebugOutputCategory.Module => _showModuleEvents,
		DebugOutputCategory.Thread => _showThreadEvents,
		DebugOutputCategory.Process => _showProcessEvents,
		DebugOutputCategory.Exception => _showExceptionEvents,
		_ => true,
	};

	private void AppendOutput(string? text) => AppendOutputLine(text, DebugOutputCategory.Debugger);

	private void AppendDebugLine(string message, DebugOutputCategory category = DebugOutputCategory.Debugger)
	{
		if (string.IsNullOrWhiteSpace(message))
			return;
		string prefix = _outputText.Length > 0 && !_outputText.EndsWith('\n') ? "\n" : "";
		AppendOutputLine($"{prefix}[debug] {message.TrimEnd()}\n", category);
	}

	private void RaiseCopyText(string? text)
	{
		if (text is null)
			return;
		CopyTextRequested?.Invoke(this, text);
	}

	private void LogMain(string message, OutputLevel level = OutputLevel.Info)
	{
		try
		{
			_main.Output?.Add(message, level);
		}
		catch
		{
			// Logging to the main window output is best effort.
		}
	}

	// ---------------------------------------------------------------------
	// Waiting helpers (tests / automation)
	// ---------------------------------------------------------------------

	public async Task<bool> WaitForStoppedAsync(int timeoutMs = 15000)
	{
		var signal = _stopTcs;
		try
		{
			return await signal.Task.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs))).ConfigureAwait(true);
		}
		catch (TimeoutException)
		{
			return false;
		}
	}

	public async Task<bool> WaitForExitAsync(int timeoutMs = 15000)
	{
		var signal = _exitTcs;
		try
		{
			return await signal.Task.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs))).ConfigureAwait(true);
		}
		catch (TimeoutException)
		{
			return false;
		}
	}

	// ---------------------------------------------------------------------
	// Service events
	// ---------------------------------------------------------------------

	private void OnServiceStopped(object? sender, DebugStopEvent e) =>
		PostToUi(() => _ = HandleStoppedAsync(e));

	private void OnServiceContinued(object? sender, EventArgs e) =>
		PostToUi(HandleContinued);

	private void OnServiceOutputReceived(object? sender, string text) =>
		PostToUi(() =>
		{
			var category = text.StartsWith("[stderr] ", StringComparison.Ordinal)
				? DebugOutputCategory.ProgramStderr
				: DebugOutputCategory.ProgramStdout;
			AppendOutputLine(text, category);
		});

	private void OnServiceOutputEntryReceived(object? sender, DebugOutputEvent entry) =>
		PostToUi(() => AppendOutputLine(entry.Text, entry.Category));

	private void OnServiceSessionChanged(object? sender, DebugSessionInfo session) =>
		PostToUi(() => HandleSessionChanged(session));

	private void OnServiceTerminated(object? sender, EventArgs e) =>
		PostToUi(HandleTerminated);

	private void OnExtensionSessionChanged(object? sender, DebugSessionInfo session) =>
		PostToUi(() => HandleExtensionSessionChanged(session));

	private void OnExtensionProcessOutputReceived(object? sender, DebugProcessOutputEvent entry) =>
		PostToUi(() =>
		{
			if (_noDebugMode)
				AppendOutputLine(entry.Text, entry.Category);
		});

	private void OnLaunchEnvironmentPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is nameof(EnvironmentVariablesViewModel.SummaryText) or nameof(EnvironmentVariablesViewModel.Count))
		{
			OnPropertyChanged(nameof(EnvironmentSummaryText));
			OnPropertyChanged(nameof(HasLaunchEnvironment));
		}
	}

	private void HandleExtensionSessionChanged(DebugSessionInfo info)
	{
		if (_disposed || info is null || !_noDebugMode || _noDebugSessionId is null || !string.Equals(info.Id, _noDebugSessionId, StringComparison.Ordinal))
			return;
		_lastSession = info;
		if (string.Equals(info.State, "Exited", StringComparison.OrdinalIgnoreCase))
		{
			_exitCode = info.ExitCode;
			_noDebugMode = false;
			_noDebugSessionId = null;
			SetExited(info);
			string status = info.ExitCode is { } code
				? $"Process exited with code {code} (no debugging)."
				: "Process exited (no debugging).";
			SetStatus(status);
			AppendDebugLine(status);
		}
		else
		{
			UpdateProcessInfo(info, exited: false);
		}
	}

	private void RememberRecentProgram(string fullPath)
	{
		if (string.IsNullOrWhiteSpace(fullPath))
			return;
		var existing = RecentPrograms.FirstOrDefault(p => PathComparer.Equals(p, fullPath));
		if (existing is not null)
			RecentPrograms.Remove(existing);
		RecentPrograms.Insert(0, fullPath);
		while (RecentPrograms.Count > 10)
			RecentPrograms.RemoveAt(RecentPrograms.Count - 1);
		OnPropertyChanged(nameof(HasRecentPrograms));
	}

	private void PostToUi(Action action)
	{
		if (_disposed)
			return;
		if (Dispatcher.UIThread.CheckAccess())
		{
			action();
			return;
		}
		Dispatcher.UIThread.Post(() =>
		{
			if (!_disposed)
				action();
		});
	}

	private async Task HandleStoppedAsync(DebugStopEvent stop)
	{
		if (_disposed || stop is null)
			return;
		int serial = ++_stopSerial;
		++_stackSerial;
		++_scopeSerial;
		int treeGeneration = ++_variableTreeGeneration;

		_pauseReason = (stop.Reason ?? "").Trim();
		string status = DescribeStop(stop);
		SetState(DebuggerViewState.Paused);
		OnPropertyChanged(nameof(StateText));
		MarkHitBreakpoints(stop);
		MarkBreakpointsLive();
		SetStatus(status);
		AppendDebugLine(status, string.Equals(_pauseReason, "exception", StringComparison.OrdinalIgnoreCase)
			? DebugOutputCategory.Exception
			: DebugOutputCategory.Debugger);
		LogMain($"Debugger: {status}");

		var service = _service;
		try
		{
			if (service is not null)
			{
				IReadOnlyList<DebugThreadInfo> threads;
				try
				{
					threads = await service.GetThreadsAsync(_lifetimeCts.Token).ConfigureAwait(true);
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					threads = Array.Empty<DebugThreadInfo>();
					if (!_disposed && serial == _stopSerial)
					{
						AppendDebugLine($"Could not load threads: {ex.Message}");
						SetStatus($"{status} — could not load threads: {ex.Message}");
					}
				}
				if (_disposed || serial != _stopSerial)
					return;

				PopulateThreads(threads, stop.ThreadId);
				int threadId = SelectedThread?.Id ?? 0;
				if (threadId > 0)
				{
					int stackSerial = ++_stackSerial;
					IReadOnlyList<DebugStackFrameInfo> frames;
					try
					{
						frames = await service.GetStackTraceAsync(threadId, _lifetimeCts.Token).ConfigureAwait(true);
					}
					catch (Exception ex) when (ex is not OperationCanceledException)
					{
						frames = Array.Empty<DebugStackFrameInfo>();
						if (!_disposed && serial == _stopSerial && stackSerial == _stackSerial)
						{
							AppendDebugLine($"Could not load call stack: {ex.Message}");
							SetStatus($"{status} — could not load call stack: {ex.Message}");
						}
					}
					if (_disposed || serial != _stopSerial || stackSerial != _stackSerial)
						return;

					PopulateStackFrames(frames);
					if (SelectedFrame is { } frame)
						await LoadScopesForFrameAsync(frame.Id, serial, treeGeneration).ConfigureAwait(true);
					if (!_disposed && serial == _stopSerial && Watches.Count > 0)
						await ReevaluateAllWatchesAsync().ConfigureAwait(true);
				}
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			if (!_disposed && serial == _stopSerial)
			{
				AppendDebugLine($"Inspection failed: {ex}");
				SetStatus($"{status} — inspection failed: {ex.Message}");
			}
		}
		finally
		{
			if (!_disposed && serial == _stopSerial && _viewState == DebuggerViewState.Paused)
			{
				RaiseInspectionState();
				_stopTcs.TrySetResult(true);
			}
		}
	}

	private void HandleContinued()
	{
		if (_disposed)
			return;
		// Our own Continue/Step methods already moved the view model to Running and armed a fresh
		// stop signal before calling the service; only react when the service resumed externally.
		if (_viewState != DebuggerViewState.Paused)
			return;
		ResetStopSignal();
		++_stopSerial;
		++_stackSerial;
		++_scopeSerial;
		++_variableTreeGeneration;
		_pauseReason = "";
		ClearInspection(clearThreads: true);
		SetState(DebuggerViewState.Running);
		OnPropertyChanged(nameof(StateText));
		SetStatus("Running");
		AppendDebugLine("Continued");
	}

	private void HandleSessionChanged(DebugSessionInfo session)
	{
		if (_disposed || session is null)
			return;
		_lastSession = session;
		if (string.Equals(session.State, "Exited", StringComparison.OrdinalIgnoreCase))
		{
			if (_viewState is DebuggerViewState.Launching or DebuggerViewState.Running or DebuggerViewState.Paused or DebuggerViewState.Exited)
				SetExited(session);
			return;
		}
		if (_viewState is DebuggerViewState.Launching or DebuggerViewState.Running or DebuggerViewState.Paused)
		{
			UpdateProcessInfo(session, exited: false);
			if (_viewState is DebuggerViewState.Running or DebuggerViewState.Paused)
				StartElapsedIfNeeded();
		}
	}

	private void HandleTerminated()
	{
		if (_disposed)
			return;
		var current = _service?.CurrentSession;
		if (_viewState == DebuggerViewState.Launching && current is not null &&
			!string.Equals(current.State, "Exited", StringComparison.OrdinalIgnoreCase))
		{
			// A late terminated event from a previous session during relaunch/attach.
			return;
		}
		if (_viewState is DebuggerViewState.Paused or DebuggerViewState.Running or DebuggerViewState.Launching)
			SetExited(current ?? _lastSession);
		else if (_viewState == DebuggerViewState.Exited)
			_exitTcs.TrySetResult(true);
	}

	// ---------------------------------------------------------------------
	// Inspection refresh
	// ---------------------------------------------------------------------

	private void PopulateThreads(IReadOnlyList<DebugThreadInfo> threads, int preferredThreadId)
	{
		_suppressSelectionRefresh = true;
		try
		{
			Threads.Clear();
			foreach (var thread in threads)
				Threads.Add(new ThreadItemViewModel(thread));
			SelectedThread = Threads.FirstOrDefault(t => t.Id == preferredThreadId) ?? Threads.FirstOrDefault();
		}
		finally
		{
			_suppressSelectionRefresh = false;
		}
		RaiseInspectionState();
	}

	private void PopulateStackFrames(IReadOnlyList<DebugStackFrameInfo> frames)
	{
		_suppressSelectionRefresh = true;
		try
		{
			StackFrames.Clear();
			foreach (var frame in frames)
				StackFrames.Add(new StackFrameItemViewModel(frame));
			SelectedFrame = StackFrames.FirstOrDefault();
		}
		finally
		{
			_suppressSelectionRefresh = false;
		}
		RaiseInspectionState();
	}

	private async Task RefreshStackForThreadAsync(int threadId)
	{
		var service = _service;
		if (_disposed || service is null || _viewState != DebuggerViewState.Paused)
			return;
		int stopSerial = _stopSerial;
		int stackSerial = ++_stackSerial;
		++_scopeSerial;
		int treeGeneration = ++_variableTreeGeneration;

		_suppressSelectionRefresh = true;
		try
		{
			StackFrames.Clear();
			SelectedFrame = null;
		}
		finally
		{
			_suppressSelectionRefresh = false;
		}
		RootVariables.Clear();
		_scopes = Array.Empty<DebugScopeInfo>();
		OnPropertyChanged(nameof(Scopes));
		RaiseInspectionState();

		IReadOnlyList<DebugStackFrameInfo> frames;
		try
		{
			frames = await service.GetStackTraceAsync(threadId, _lifetimeCts.Token).ConfigureAwait(true);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			if (!_disposed && stopSerial == _stopSerial && stackSerial == _stackSerial)
			{
				AppendDebugLine($"Could not load call stack: {ex.Message}");
				SetStatus($"Could not load call stack: {ex.Message}");
			}
			return;
		}
		if (_disposed || stopSerial != _stopSerial || stackSerial != _stackSerial || _viewState != DebuggerViewState.Paused)
			return;

		PopulateStackFrames(frames);
		if (SelectedFrame is { } frame)
			await LoadScopesForFrameAsync(frame.Id, stopSerial, treeGeneration).ConfigureAwait(true);
	}

	private async Task RefreshScopesForFrameAsync(StackFrameItemViewModel frame)
	{
		if (_disposed || _service is null || _viewState != DebuggerViewState.Paused)
			return;
		int stopSerial = _stopSerial;
		int treeGeneration = ++_variableTreeGeneration;
		RootVariables.Clear();
		_scopes = Array.Empty<DebugScopeInfo>();
		OnPropertyChanged(nameof(Scopes));
		RaiseInspectionState();
		await LoadScopesForFrameAsync(frame.Id, stopSerial, treeGeneration).ConfigureAwait(true);
	}

	private async Task LoadScopesForFrameAsync(int frameId, int stopSerial, int treeGeneration)
	{
		var service = _service;
		if (service is null)
			return;
		int scopeSerial = ++_scopeSerial;
		IReadOnlyList<DebugScopeInfo> scopes;
		try
		{
			scopes = await service.GetScopesAsync(frameId, _lifetimeCts.Token).ConfigureAwait(true);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			if (!_disposed && stopSerial == _stopSerial && scopeSerial == _scopeSerial)
			{
				AppendDebugLine($"Could not load scopes: {ex.Message}");
				SetStatus($"Could not load scopes: {ex.Message}");
			}
			return;
		}
		if (_disposed || stopSerial != _stopSerial || scopeSerial != _scopeSerial || treeGeneration != _variableTreeGeneration)
			return;
		if (_viewState != DebuggerViewState.Paused)
			return;

		RootVariables.Clear();
		_scopes = scopes ?? Array.Empty<DebugScopeInfo>();
		OnPropertyChanged(nameof(Scopes));
		foreach (var scope in _scopes)
			RootVariables.Add(new VariableNodeViewModel(scope));
		RaiseInspectionState();

		foreach (var scopeNode in RootVariables.ToList())
		{
			if (_disposed || stopSerial != _stopSerial || scopeSerial != _scopeSerial || treeGeneration != _variableTreeGeneration)
				return;
			if (scopeNode.VariablesReference <= 0)
			{
				scopeNode.SetChildren(Array.Empty<VariableNodeViewModel>());
				RaiseInspectionState();
				continue;
			}
			IReadOnlyList<DebugVariableInfo> variables;
			try
			{
				variables = await service.GetVariablesAsync(scopeNode.VariablesReference, _lifetimeCts.Token).ConfigureAwait(true);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				if (!_disposed && stopSerial == _stopSerial && scopeSerial == _scopeSerial && treeGeneration == _variableTreeGeneration)
				{
					scopeNode.SetChildrenError("unavailable");
					AppendDebugLine($"Could not load variables for {scopeNode.Name}: {ex.Message}");
					RaiseInspectionState();
				}
				continue;
			}
			if (_disposed || stopSerial != _stopSerial || scopeSerial != _scopeSerial || treeGeneration != _variableTreeGeneration)
				return;
			if (_viewState != DebuggerViewState.Paused)
				return;
			var rootFormatter = _applySettingsBehavior ? new Func<string, string, string>(FormatDisplayValue) : null;
			var rootNodes = new List<VariableNodeViewModel>();
			foreach (var v in FilterAndSortVariables(variables, scopeNode.Name))
			{
				var childNode = new VariableNodeViewModel(
					v,
					node => LoadVariableChildrenAsync(node, treeGeneration),
					scopeNode.VariablesReference,
					v.Name,
					rootFormatter);
				childNode.IsChanged = UpdateVariableChanged(scopeNode.Name + "\0" + v.Name, v.Value);
				rootNodes.Add(childNode);
			}
			scopeNode.SetChildren(rootNodes);
			RaiseInspectionState();
		}
	}

	private async Task LoadVariableChildrenAsync(VariableNodeViewModel node, int treeGeneration)
	{
		var service = _service;
		if (_disposed || service is null || node.VariablesReference <= 0)
		{
			node.SetChildren(Array.Empty<VariableNodeViewModel>());
			return;
		}
		IReadOnlyList<DebugVariableInfo> variables;
		try
		{
			variables = await service.GetVariablesAsync(node.VariablesReference, _lifetimeCts.Token).ConfigureAwait(true);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			void ApplyError()
			{
				if (_disposed || treeGeneration != _variableTreeGeneration)
					return;
				node.SetChildrenError(Path.GetFileName(ex.Message));
				RaiseInspectionState();
			}
			if (Dispatcher.UIThread.CheckAccess())
				ApplyError();
			else
				await Dispatcher.UIThread.InvokeAsync(ApplyError);
			return;
		}
		catch (OperationCanceledException)
		{
			return;
		}

		var nestedFormatter = _applySettingsBehavior ? new Func<string, string, string>(FormatDisplayValue) : null;
		var nodes = new List<VariableNodeViewModel>();
		foreach (var v in FilterAndSortVariables(variables, node.Name))
		{
			string path = string.IsNullOrWhiteSpace(node.ExpressionPath) ? v.Name : $"{node.ExpressionPath}.{v.Name}";
			var childNode = new VariableNodeViewModel(
				v,
				child => LoadVariableChildrenAsync(child, treeGeneration),
				node.VariablesReference,
				path,
				nestedFormatter);
			childNode.IsChanged = UpdateVariableChanged(path, v.Value);
			nodes.Add(childNode);
		}
		void Apply()
		{
			if (_disposed || treeGeneration != _variableTreeGeneration)
				return;
			node.SetChildren(nodes);
			RaiseInspectionState();
		}
		if (Dispatcher.UIThread.CheckAccess())
			Apply();
		else
			await Dispatcher.UIThread.InvokeAsync(Apply);
	}

	// ---------------------------------------------------------------------
	// State transitions / helpers
	// ---------------------------------------------------------------------

	private void ResetForNewSession()
	{
		StopElapsed();
		_elapsedStopwatch.Reset();
		SetElapsedText("00:00");
		_stopTcs.TrySetResult(false);
		_exitTcs.TrySetResult(false);
		_stopTcs = NewSignal();
		_exitTcs = NewSignal();
		++_stopSerial;
		++_stackSerial;
		++_scopeSerial;
		++_variableTreeGeneration;
		_pauseReason = "";
		_exitCode = null;
		_lastSession = null;
		_noDebugMode = false;
		_noDebugSessionId = null;
		_previousVariableValues.Clear();
		SelectedVariable = null;
		UpdateProcessInfo(null, exited: false);
		ClearInspection(clearThreads: true);
		SetEvaluateError(false);
		HasEvaluateResult = false;
		EvaluateResultText = "";
		RaiseCommandStates();
	}

	private void ResetStopSignal()
	{
		var previous = _stopTcs;
		_stopTcs = NewSignal();
		previous.TrySetResult(false);
	}

	private void SetState(DebuggerViewState state)
	{
		if (_viewState == state)
		{
			RaiseStateProperties();
			return;
		}
		_viewState = state;
		OnPropertyChanged(nameof(ViewState));
		RaiseStateProperties();
	}

	private void RaiseStateProperties()
	{
		OnPropertyChanged(nameof(StateText));
		OnPropertyChanged(nameof(IsNotDebugging));
		OnPropertyChanged(nameof(IsLaunching));
		OnPropertyChanged(nameof(IsRunning));
		OnPropertyChanged(nameof(IsPaused));
		OnPropertyChanged(nameof(IsExited));
		OnPropertyChanged(nameof(IsActive));
		OnPropertyChanged(nameof(CanContinue));
		OnPropertyChanged(nameof(CanPause));
		OnPropertyChanged(nameof(CanStep));
		OnPropertyChanged(nameof(CanStop));
		OnPropertyChanged(nameof(CanEvaluate));
		RaiseCommandStates();
	}

	private void ClearInspection(bool clearThreads)
	{
		++_variableTreeGeneration;
		_suppressSelectionRefresh = true;
		try
		{
			if (clearThreads)
			{
				Threads.Clear();
				SelectedThread = null;
			}
			StackFrames.Clear();
			SelectedFrame = null;
			RootVariables.Clear();
			_scopes = Array.Empty<DebugScopeInfo>();
			OnPropertyChanged(nameof(Scopes));
		}
		finally
		{
			_suppressSelectionRefresh = false;
		}
		RaiseInspectionState();
	}

	private void SetExited(DebugSessionInfo? session)
	{
		bool wasExited = _viewState == DebuggerViewState.Exited;
		int? newExitCode = session?.ExitCode ?? _exitCode;
		bool exitCodeChanged = newExitCode != _exitCode;
		_exitCode = newExitCode;
		_pauseReason = "";
		StopElapsed();
		++_stopSerial;
		++_stackSerial;
		++_scopeSerial;
		++_variableTreeGeneration;
		ClearInspection(clearThreads: true);
		UpdateProcessInfo(session ?? _lastSession, exited: true);
		SetState(DebuggerViewState.Exited);
		OnPropertyChanged(nameof(StateText));
		_stopTcs.TrySetResult(false);

		if (wasExited)
		{
			if (exitCodeChanged && _exitCode is { } updatedCode)
				SetStatus($"Debug session exited with code {updatedCode}.");
			_exitTcs.TrySetResult(true);
			return;
		}

		string status = _exitCode is { } code ? $"Debug session exited with code {code}." : "Debug session terminated.";
		SetStatus(status);
		AppendDebugLine(status);
		LogMain($"Debugger: {status}", _exitCode is null or 0 ? OutputLevel.Info : OutputLevel.Warning);
		_exitTcs.TrySetResult(true);
	}

	private void FailSession(string prefix, Exception ex)
	{
		string message = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
		StopElapsed();
		++_stopSerial;
		++_stackSerial;
		++_scopeSerial;
		++_variableTreeGeneration;
		_pauseReason = "";
		_exitCode = null;
		_lastSession = null;
		ClearInspection(clearThreads: true);
		UpdateProcessInfo(null, exited: false);
		SetState(DebuggerViewState.NotDebugging);
		OnPropertyChanged(nameof(StateText));
		SetStatus($"{prefix}: {message}", isError: true);
		AppendDebugLine($"{prefix}: {message}");
		LogMain($"Debugger: {prefix}: {message}", OutputLevel.Error);
		_stopTcs.TrySetResult(false);
		_exitTcs.TrySetResult(false);
	}

	private void ReportUiError(string message)
	{
		SetStatus(message, isError: true);
		AppendDebugLine(message);
		LogMain($"Debugger: {message}", OutputLevel.Warning);
	}

	private void SetStatus(string message, bool isError = false)
	{
		message ??= "";
		if (_statusIsError != isError)
		{
			_statusIsError = isError;
			OnPropertyChanged(nameof(StatusIsError));
		}
		if (!string.Equals(_currentStatus, message, StringComparison.Ordinal))
		{
			_currentStatus = message;
			OnPropertyChanged(nameof(CurrentStatus));
		}
	}

	private void SetEvaluateError(bool value)
	{
		if (_isEvaluateError != value)
		{
			_isEvaluateError = value;
			OnPropertyChanged(nameof(IsEvaluateError));
		}
	}

	private void SetBusy(bool value)
	{
		if (_isBusy == value)
			return;
		_isBusy = value;
		OnPropertyChanged(nameof(IsBusy));
		OnPropertyChanged(nameof(IsNotBusy));
		OnPropertyChanged(nameof(CanLaunch));
		OnPropertyChanged(nameof(CanAttach));
		RaiseCommandStates();
	}

	private static string DescribeStop(DebugStopEvent stop)
	{
		string reason = (stop.Reason ?? "").Trim();
		string threadPart = stop.ThreadId > 0 ? $" at thread {stop.ThreadId}" : "";
		string label = reason.Length == 0 ? "paused" : reason;
		string status = $"Paused ({label}){threadPart}";
		if (stop.HitBreakpoints is { Count: > 0 } hits)
		{
			var first = hits[0];
			string file = string.IsNullOrWhiteSpace(first.FilePath) ? "unknown" : SafeFileName(first.FilePath);
			status += $" — hit {file}:{first.Line}";
		}
		else if (!string.IsNullOrWhiteSpace(stop.Text))
		{
			status += $" — {stop.Text!.Trim()}";
		}
		return status;
	}

	private static string SafeFileName(string path)
	{
		try
		{
			var name = Path.GetFileName(path);
			return string.IsNullOrWhiteSpace(name) ? path : name;
		}
		catch
		{
			return path;
		}
	}

	private void UpdateProcessInfo(DebugSessionInfo? session, bool exited)
	{
		string text;
		if (session is null)
		{
			text = "No process";
		}
		else if (session.ProcessId > 0)
		{
			text = $"PID {session.ProcessId} · {SafeFileName(session.FilePath)}{(exited ? " · exited" : "")}";
		}
		else
		{
			text = exited ? "Exited" : $"Launching {SafeFileName(session.FilePath)}…";
		}
		if (!string.Equals(_processInfoText, text, StringComparison.Ordinal))
		{
			_processInfoText = text;
			OnPropertyChanged(nameof(ProcessInfoText));
		}
	}

	private void StartElapsed()
	{
		_elapsedStopwatch.Restart();
		if (!_elapsedTimer.IsEnabled)
			_elapsedTimer.Start();
		UpdateElapsed();
	}

	private void StartElapsedIfNeeded()
	{
		if (!_elapsedTimer.IsEnabled && _viewState is DebuggerViewState.Running or DebuggerViewState.Paused)
		{
			if (!_elapsedStopwatch.IsRunning)
				_elapsedStopwatch.Start();
			_elapsedTimer.Start();
			UpdateElapsed();
		}
	}

	private void StopElapsed()
	{
		_elapsedTimer.Stop();
		_elapsedStopwatch.Stop();
		UpdateElapsed();
	}

	private void UpdateElapsed()
	{
		var elapsed = _elapsedStopwatch.Elapsed;
		string text = elapsed.TotalHours >= 1
			? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
			: $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";
		SetElapsedText(text);
	}

	private void SetElapsedText(string text)
	{
		if (string.Equals(_elapsedText, text, StringComparison.Ordinal))
			return;
		_elapsedText = text;
		OnPropertyChanged(nameof(ElapsedText));
	}

	private void RaiseBreakpointState()
	{
		OnPropertyChanged(nameof(HasBreakpoints));
		OnPropertyChanged(nameof(IsBreakpointsEmpty));
		OnPropertyChanged(nameof(BreakpointCountText));
		OnPropertyChanged(nameof(HasSelectedBreakpoint));
		RaiseCommandStates();
		try
		{
			BreakpointsChanged?.Invoke(this, EventArgs.Empty);
		}
		catch
		{
			// A subscriber must not break breakpoint synchronization.
		}
	}

	private void RaiseWatchState()
	{
		OnPropertyChanged(nameof(HasWatches));
		OnPropertyChanged(nameof(IsWatchesEmpty));
		RaiseCommandStates();
	}

	private void RaiseInspectionState()
	{
		OnPropertyChanged(nameof(HasThreads));
		OnPropertyChanged(nameof(IsThreadsEmpty));
		OnPropertyChanged(nameof(ThreadCount));
		OnPropertyChanged(nameof(HasStackFrames));
		OnPropertyChanged(nameof(IsCallStackEmpty));
		OnPropertyChanged(nameof(StackFrameCount));
		OnPropertyChanged(nameof(HasVariables));
		OnPropertyChanged(nameof(IsVariablesEmpty));
		OnPropertyChanged(nameof(SelectedFrameId));
		OnPropertyChanged(nameof(SelectedFrameDisplay));
		OnPropertyChanged(nameof(CanEvaluate));
		RaiseCommandStates();
	}

	private void RaiseCommandStates()
	{
		OnPropertyChanged(nameof(CanContinue));
		OnPropertyChanged(nameof(CanPause));
		OnPropertyChanged(nameof(CanStep));
		OnPropertyChanged(nameof(CanStop));
		OnPropertyChanged(nameof(CanLaunch));
		OnPropertyChanged(nameof(CanAttach));
		OnPropertyChanged(nameof(CanDetach));
		OnPropertyChanged(nameof(CanRestart));
		OnPropertyChanged(nameof(CanStartWithoutDebugging));
		OnPropertyChanged(nameof(CanEvaluate));
		OnPropertyChanged(nameof(CanApplyBreakpointInput));
		_continueCommand.RaiseCanExecuteChanged();
		_pauseCommand.RaiseCanExecuteChanged();
		_stepOverCommand.RaiseCanExecuteChanged();
		_stepIntoCommand.RaiseCanExecuteChanged();
		_stepOutCommand.RaiseCanExecuteChanged();
		_stopCommand.RaiseCanExecuteChanged();
		_launchCommand.RaiseCanExecuteChanged();
		_attachCommand.RaiseCanExecuteChanged();
		_evaluateCommand.RaiseCanExecuteChanged();
		_applyBreakpointInputCommand.RaiseCanExecuteChanged();
		_removeSelectedBreakpointCommand.RaiseCanExecuteChanged();
		_clearBreakpointsCommand.RaiseCanExecuteChanged();
		_clearWatchesCommand.RaiseCanExecuteChanged();
		_clearOutputCommand.RaiseCanExecuteChanged();
		_copyOutputCommand.RaiseCanExecuteChanged();
		_evaluateWatchCommand.RaiseCanExecuteChanged();
		_detachCommand.RaiseCanExecuteChanged();
		_restartCommand.RaiseCanExecuteChanged();
		_startWithoutDebuggingCommand.RaiseCanExecuteChanged();
	}

	private static TaskCompletionSource<bool> NewSignal() =>
		new(TaskCreationOptions.RunContinuationsAsynchronously);

	private static readonly StringComparer PathComparer =
		OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

	private static bool IsLiveSessionState(string? state) =>
		!string.IsNullOrWhiteSpace(state) &&
		!string.Equals(state, "Exited", StringComparison.OrdinalIgnoreCase) &&
		!string.Equals(state, "Launching", StringComparison.OrdinalIgnoreCase);

	private static bool PathsEqual(string? left, string? right)
	{
		if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
			return false;
		return PathComparer.Equals(left, right);
	}

	// ---------------------------------------------------------------------
	// Dispose
	// ---------------------------------------------------------------------

	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;
		var service = _service;
		bool wasActive = _viewState is DebuggerViewState.Launching or DebuggerViewState.Running or DebuggerViewState.Paused;
		if (service is not null)
		{
			service.Stopped -= OnServiceStopped;
			service.Continued -= OnServiceContinued;
			service.OutputReceived -= OnServiceOutputReceived;
			if (_advancedService is not null)
				_advancedService.OutputEntryReceived -= OnServiceOutputEntryReceived;
			service.SessionChanged -= OnServiceSessionChanged;
			service.Terminated -= OnServiceTerminated;
		}
		if (_extension is not null)
			_extension.SessionChanged -= OnExtensionSessionChanged;
		if (_extendedExtension is not null)
			_extendedExtension.ProcessOutputReceived -= OnExtensionProcessOutputReceived;
		LaunchEnvironment.PropertyChanged -= OnLaunchEnvironmentPropertyChanged;
		ExceptionSettings.SettingsChanged -= OnExceptionSettingsChanged;
		if (_noDebugMode && _noDebugSessionId is { } noDebugId && _extendedExtension is { } extended)
			_ = StopNoDebugOnDisposeAsync(extended, noDebugId);
		else if (wasActive && service is not null)
			_ = TerminateOnDisposeAsync(service);
		try
		{
			_elapsedTimer.Stop();
			_lifetimeCts.Cancel();
		}
		catch
		{
			// Cancellation is best effort during teardown.
		}
		_stopTcs.TrySetResult(false);
		_exitTcs.TrySetResult(false);
		_lifetimeCts.Dispose();
	}

	private static async Task TerminateOnDisposeAsync(IDapDebuggerService service)
	{
		try
		{
			await service.TerminateAsync().ConfigureAwait(false);
		}
		catch
		{
			// Best effort: do not leak an exception from window teardown.
		}
	}

	private static async Task StopNoDebugOnDisposeAsync(IExtendedDebuggerExtension extension, string sessionId)
	{
		try
		{
			await extension.StopAsync(sessionId).ConfigureAwait(false);
		}
		catch
		{
			// Best effort: do not leak an exception from window teardown.
		}
	}
}
