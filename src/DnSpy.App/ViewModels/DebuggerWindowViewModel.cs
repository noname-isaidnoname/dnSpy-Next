using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Windows.Input;
using Avalonia.Threading;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Extension.Debugger;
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
	private string? _labels;
	private bool _isFunctionBreakpoint;
	private string _functionName = "";
	private bool _isTemporary;
	private string? _moduleName;
	private int _hitCount;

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
		if (info.Line <= 0 && !string.IsNullOrWhiteSpace(info.FilePath))
		{
			_isFunctionBreakpoint = true;
			_functionName = info.FilePath;
		}
	}

	public static BreakpointItemViewModel ForFunction(DapFunctionBreakpointSpec spec, bool pending = true)
	{
		var item = new BreakpointItemViewModel("", 0, pending)
		{
			_isFunctionBreakpoint = true,
			_functionName = spec.Name ?? "",
		};
		item.ApplyFunctionSpec(spec);
		return item;
	}

	public bool IsFunctionBreakpoint => _isFunctionBreakpoint;

	public string FunctionName
	{
		get => _functionName;
		private set
		{
			if (SetProperty(ref _functionName, value ?? ""))
			{
				OnPropertyChanged(nameof(LocationText));
				OnPropertyChanged(nameof(DetailText));
				OnPropertyChanged(nameof(ToolTipText));
				OnPropertyChanged(nameof(FileName));
			}
		}
	}

	public bool IsTemporary
	{
		get => _isTemporary;
		private set
		{
			if (SetProperty(ref _isTemporary, value))
				OnPropertyChanged(nameof(DetailText));
		}
	}

	public string? ModuleName
	{
		get => _moduleName;
		private set
		{
			if (SetProperty(ref _moduleName, value))
			{
				OnPropertyChanged(nameof(ModuleText));
				OnPropertyChanged(nameof(ToolTipText));
			}
		}
	}

	public int HitCount => _hitCount;

	public void SetModuleName(string? moduleName) => ModuleName = string.IsNullOrWhiteSpace(moduleName) ? null : moduleName;

	public void ResetHitCount()
	{
		if (_hitCount == 0)
			return;
		_hitCount = 0;
		OnPropertyChanged(nameof(HitCount));
	}

	public string? Labels
	{
		get => _labels;
		private set
		{
			if (SetProperty(ref _labels, value))
			{
				OnPropertyChanged(nameof(LabelsText));
				OnPropertyChanged(nameof(ToolTipText));
			}
		}
	}

	public string LabelsText => string.IsNullOrWhiteSpace(_labels) ? "—" : _labels!;
	public string ConditionText => string.IsNullOrWhiteSpace(_condition) ? "—" : _condition! + ConditionKindText;
	public string HitCountValueText => string.IsNullOrWhiteSpace(_hitCondition) ? "—" : _hitCondition!;
	public string FilterText => string.IsNullOrWhiteSpace(_filter) ? "—" : _filter!;
	public string WhenHitText => string.IsNullOrWhiteSpace(_logMessage) ? "—" : (_continueOnHit ? string.Format(CultureInfo.CurrentCulture, Localization.T("Log: {0}"), _logMessage) : string.Format(CultureInfo.CurrentCulture, Localization.T("Log (break): {0}"), _logMessage));
	public string ModuleText => string.IsNullOrWhiteSpace(_moduleName) ? "—" : _moduleName!;
	public string NameText => _isFunctionBreakpoint ? (_functionName.Length > 0 ? _functionName : Localization.T("(function)")) : FileName + ":" + Line;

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
			OnPropertyChanged(nameof(ConditionText));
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
			OnPropertyChanged(nameof(HitCountValueText));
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
			OnPropertyChanged(nameof(WhenHitText));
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
			OnPropertyChanged(nameof(FilterText));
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
			OnPropertyChanged(nameof(ConditionText));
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
			OnPropertyChanged(nameof(WhenHitText));
			OnPropertyChanged(nameof(ToolTipText));
		}
	}

	public string IdText => _id > 0 ? $"#{_id}" : "";
	public string FileName => IsFunctionBreakpoint ? (string.IsNullOrWhiteSpace(_functionName) ? Localization.T("(function)") : _functionName) : GetFileNameSafe(_filePath);
	public string LocationText => IsFunctionBreakpoint ? FileName : $"{FileName}:{Line}";
	public string StatusText => !Enabled ? Localization.T("Disabled") : IsPending ? Localization.T("Pending") : Verified ? Localization.T("Verified") : Localization.T("Unverified");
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
	public string ConditionKindText => ConditionKind == DapBreakpointConditionKind.WhenChanged ? Localization.T(" (when changed)") : "";

	public string OptionsText
	{
		get
		{
			var parts = new List<string>(4);
			if (HasCondition)
				parts.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("Condition{0}: {1}"), ConditionKindText, _condition));
			if (HasHitCondition)
				parts.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("Hit count: {0}"), _hitCondition));
			if (HasFilter)
				parts.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("Filter: {0}"), _filter));
			if (HasLogMessage)
				parts.Add(ContinueOnHit ? string.Format(CultureInfo.CurrentCulture, Localization.T("Log: {0}"), _logMessage) : string.Format(CultureInfo.CurrentCulture, Localization.T("Log (break): {0}"), _logMessage));
			return string.Join(" · ", parts);
		}
	}

	public string DetailText
	{
		get
		{
			if (!Enabled)
				return Localization.T("Disabled — not sent to the debugger");
			if (!string.IsNullOrWhiteSpace(_message))
				return _message!;
			if (IsPending)
				return Verified ? Localization.T("Pending — binds when the session starts") : Localization.T("Pending — not yet bound");
			return Verified ? Localization.T("Bound") : Localization.T("Unverified");
		}
	}

	public string HeaderDetailText
	{
		get
		{
			if (!Enabled)
				return Localization.T("Disabled");
			if (IsPending)
				return Localization.T("Pending");
			return Verified ? Localization.T("Bound") : Localization.T("Unverified");
		}
	}

	public string ToolTipText
	{
		get
		{
			var builder = new System.Text.StringBuilder();
			builder.Append(IsFunctionBreakpoint ? _functionName : _filePath + ":" + Line.ToString(System.Globalization.CultureInfo.InvariantCulture));
			builder.Append('\n').Append(StatusText).Append(": ").Append(DetailText);
			if (IsTemporary)
				builder.Append(Localization.T("\nTemporary (Run To Cursor); removed when execution stops."));
			if (HasOptions)
				builder.Append('\n').Append(OptionsText);
			if (!string.IsNullOrWhiteSpace(_labels))
				builder.Append(Localization.T("\nLabels: ")).Append(_labels);
			if (_hitCount > 0)
				builder.Append(Localization.T("\nHits: ")).Append(_hitCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
			return builder.ToString();
		}
	}

	public DapBreakpointSpec ToSpec() =>
		new(Line, Condition, HitCondition, LogMessage, Enabled, Filter, ConditionKind, ContinueOnHit, Labels, IsTemporary);

	public DapFunctionBreakpointSpec ToFunctionSpec() =>
		new(FunctionName, Enabled, Condition, HitCondition, Labels);

	public SavedDebugBreakpoint? ToSaved()
	{
		if (IsFunctionBreakpoint)
		{
			var fn = ToFunctionSpec();
			if (string.IsNullOrWhiteSpace(fn.Name))
				return null;
			return SavedDebugBreakpoint.FromFunction(fn);
		}
		if (string.IsNullOrWhiteSpace(_filePath) || _line <= 0)
			return null;
		return SavedDebugBreakpoint.FromSpec(_filePath, _line, ToSpec());
	}

	public void ApplySpec(DapBreakpointSpec spec)
	{
		Enabled = spec.Enabled;
		Condition = string.IsNullOrWhiteSpace(spec.Condition) ? null : spec.Condition;
		HitCondition = string.IsNullOrWhiteSpace(spec.HitCondition) ? null : spec.HitCondition;
		LogMessage = string.IsNullOrWhiteSpace(spec.LogMessage) ? null : spec.LogMessage;
		Filter = string.IsNullOrWhiteSpace(spec.Filter) ? null : spec.Filter;
		Labels = string.IsNullOrWhiteSpace(spec.Labels) ? null : spec.Labels;
		IsTemporary = spec.IsTemporary;
		ConditionKind = spec.ConditionKind;
		ContinueOnHit = spec.ContinueOnHit;
	}

	public void ApplyFunctionSpec(DapFunctionBreakpointSpec spec)
	{
		Enabled = spec.Enabled;
		Condition = string.IsNullOrWhiteSpace(spec.Condition) ? null : spec.Condition;
		HitCondition = string.IsNullOrWhiteSpace(spec.HitCondition) ? null : spec.HitCondition;
		LogMessage = null;
		Filter = null;
		Labels = string.IsNullOrWhiteSpace(spec.Labels) ? null : spec.Labels;
		ConditionKind = DapBreakpointConditionKind.IsTrue;
		ContinueOnHit = true;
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
		if (IsFunctionBreakpoint && string.IsNullOrWhiteSpace(_functionName) && !string.IsNullOrWhiteSpace(hit.FilePath))
			FunctionName = hit.FilePath;
		_hitCount++;
		OnPropertyChanged(nameof(HitCount));
		OnPropertyChanged(nameof(StatusText));
		OnPropertyChanged(nameof(DetailText));
		OnPropertyChanged(nameof(IsUnverified));
		OnPropertyChanged(nameof(IsPendingOnly));
		OnPropertyChanged(nameof(IsVerified));
	}

	private static string GetFileNameSafe(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
			return Localization.T("(unknown)");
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

/// <summary>One row in the threads list (with optional in-session display alias).</summary>
public sealed class ThreadItemViewModel : ObservableObject
{
	private string _alias = "";
	private bool _isFrozen;

	public ThreadItemViewModel(DebugThreadInfo info)
	{
		Id = info.Id;
		Name = info.Name ?? "";
		ManagedThreadId = info.ManagedThreadId;
		Category = string.IsNullOrWhiteSpace(info.Category) ? Localization.T("Unknown") : info.Category!;
		ThreadKind = info.ThreadKind ?? Category;
		State = info.State ?? "";
		Location = info.Location ?? "";
		ProcessName = info.ProcessName ?? "";
		ProcessId = info.ProcessId;
		AppDomain = info.AppDomain ?? "";
		Priority = info.Priority;
		AffinityMask = info.AffinityMask;
		SuspendedCount = info.SuspendedCount;
	}

	public int Id { get; }
	public string Name { get; }
	public int? ManagedThreadId { get; }
	public string Category { get; }
	public string ThreadKind { get; }
	public string State { get; }
	public string Location { get; }
	public string ProcessName { get; }
	public int? ProcessId { get; }
	public string AppDomain { get; }
	public int? Priority { get; }
	public ulong? AffinityMask { get; }
	public int? SuspendedCount { get; }

	public string ManagedIdText => ManagedThreadId is { } m ? m.ToString(System.Globalization.CultureInfo.InvariantCulture) : "—";
	public string StateText => string.IsNullOrWhiteSpace(State) ? "—" : State;
	public string LocationText => string.IsNullOrWhiteSpace(Location) ? "—" : Location;
	public string ProcessText => string.IsNullOrWhiteSpace(ProcessName) && ProcessId is null
		? "—"
		: ProcessId is { } pid ? $"{ProcessName} ({pid})" : ProcessName;
	public string AppDomainText => string.IsNullOrWhiteSpace(AppDomain) ? "—" : AppDomain;
	public string PriorityText => Priority switch
	{
		-2 => Localization.T("Lowest"),
		-1 => Localization.T("BelowNormal"),
		0 => Localization.T("Normal"),
		1 => Localization.T("AboveNormal"),
		2 => Localization.T("Highest"),
		_ => Priority is { } p ? p.ToString(System.Globalization.CultureInfo.InvariantCulture) : "—",
	};
	public string AffinityMaskText => AffinityMask is { } mask && mask != 0 ? "0x" + mask.ToString("X") : "—";
	public string SuspendedCountText => SuspendedCount is { } s ? s.ToString(System.Globalization.CultureInfo.InvariantCulture) : "—";

	public bool IsFrozen
	{
		get => _isFrozen;
		set
		{
			if (SetProperty(ref _isFrozen, value))
			{
				OnPropertyChanged(nameof(DisplayText));
				OnPropertyChanged(nameof(ToolTipText));
			}
		}
	}
	public string Alias
	{
		get => _alias;
		set
		{
			if (SetProperty(ref _alias, value ?? ""))
			{
				OnPropertyChanged(nameof(DisplayText));
				OnPropertyChanged(nameof(ToolTipText));
				OnPropertyChanged(nameof(EffectiveName));
			}
		}
	}
	public string EffectiveName => string.IsNullOrWhiteSpace(_alias) ? Name : _alias;

	public string[] SearchValues => new[]
	{
		Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
		ManagedThreadId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
		Category,
		EffectiveName,
		Location,
		PriorityText,
		AffinityMaskText,
		SuspendedCountText,
		ProcessText,
		AppDomainText,
		State,
	};

	public bool Matches(string? filter) =>
		DebuggerColumnSearch.Matches(filter, SearchValues, new[] { "i", "m", "cat", "n", "o", "pri", "a", "sc", "p", "ad", "s" });

	public string DisplayText
	{
		get
		{
			string frozen = _isFrozen ? Localization.T("[frozen] ") : "";
			string name = EffectiveName;
			string head;
			if (string.IsNullOrWhiteSpace(name))
				head = string.IsNullOrWhiteSpace(_alias) ? string.Format(CultureInfo.CurrentCulture, Localization.T("{0}Thread {1}"), frozen, Id) : string.Format(CultureInfo.CurrentCulture, Localization.T("{0}#{1}  {2} ({3})"), frozen, Id, _alias, Name);
			else
				head = string.IsNullOrWhiteSpace(_alias) || string.Equals(_alias, Name, StringComparison.Ordinal)
					? string.Format(CultureInfo.CurrentCulture, Localization.T("{0}#{1}  {2}"), frozen, Id, name)
					: string.Format(CultureInfo.CurrentCulture, Localization.T("{0}#{1}  {2} ({3})"), frozen, Id, _alias, Name);
			string extra = $"[{Category}]";
			if (!string.IsNullOrWhiteSpace(State))
				extra += " " + State;
			if (!string.IsNullOrWhiteSpace(Location))
				extra += " — " + Location;
			return head + "  " + extra;
		}
	}
	public string ToolTipText =>
		string.Format(CultureInfo.CurrentCulture, Localization.T("Thread {0}: {1} (managed {2}, {3})"), Id, Name, ManagedIdText, Category) +
		(string.IsNullOrWhiteSpace(_alias) ? "" : string.Format(CultureInfo.CurrentCulture, Localization.T(" (alias: {0})"), _alias)) +
		(string.IsNullOrWhiteSpace(State) ? "" : string.Format(CultureInfo.CurrentCulture, Localization.T("\nState: {0}"), State)) +
		(string.IsNullOrWhiteSpace(Location) ? "" : string.Format(CultureInfo.CurrentCulture, Localization.T("\nLocation: {0}"), Location)) +
		(string.IsNullOrWhiteSpace(AppDomain) ? "" : string.Format(CultureInfo.CurrentCulture, Localization.T("\nAppDomain: {0}"), AppDomain)) +
		(string.IsNullOrWhiteSpace(ProcessText) ? "" : string.Format(CultureInfo.CurrentCulture, Localization.T("\nProcess: {0}"), ProcessText)) +
		(_isFrozen ? Localization.T("\n(frozen)") : "");
	public string CopyText => DisplayText + "\t" + ManagedIdText + "\t" + Category + "\t" + Name + "\t" + LocationText + "\t" + StateText + "\t" + ProcessText;
}

/// <summary>One row in the call stack list with token-mapped metadata and configurable display.</summary>
public sealed class StackFrameItemViewModel : ObservableObject
{
	private string _declaringType = "";
	private string _namespace = "";
	private string _returnType = "";
	private int _token;
	private IReadOnlyList<(string Type, string Name)> _parameters = Array.Empty<(string, string)>();
	private readonly Dictionary<string, string> _parameterValues = new(StringComparer.Ordinal);
	private string _intrinsicKeyword = "";
	private Func<StackFrameItemViewModel, string>? _displayFormatter;

	public StackFrameItemViewModel(DebugStackFrameInfo info)
	{
		Frame = info;
		ParseSignature();
	}

	public DebugStackFrameInfo Frame { get; }
	public int Id => Frame.Id;
	public string FunctionName => string.IsNullOrWhiteSpace(Frame.FunctionName) ? Localization.T("(unknown)") : Frame.FunctionName;
	public string? SourcePath => Frame.SourcePath;
	public int Line => Frame.Line;
	public int Column => Frame.Column;
	public string FileDisplay => string.IsNullOrWhiteSpace(SourcePath) ? Localization.T("(no source)") : GetFileNameSafe(SourcePath!);
	public string ModuleName => Frame.ModuleName ?? "";
	public string ModuleDisplay => string.IsNullOrWhiteSpace(Frame.ModuleName) ? Localization.T("(unknown module)") : Frame.ModuleName;
	public string DisplayText => _displayFormatter?.Invoke(this) ?? $"{FunctionName} — {FileDisplay}:{Line} [{ModuleDisplay}]";
	public string LocationText => $"{FileDisplay}:{Line}";
	public int? FunctionOffset => Frame.FunctionOffset;
	public ulong? InstructionPointer => Frame.InstructionPointer;
	public string OffsetText
	{
		get
		{
			if (FunctionOffset is not { } offset)
				return "";
			return offset.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
		}
	}
	public string DeclaringType => _declaringType;
	public string Namespace => _namespace;
	public string ReturnType => _returnType;
	public int Token => _token;
	public string TokenText => _token != 0 ? $"0x{_token:X8}" : "—";
	public string IntrinsicKeyword => _intrinsicKeyword;
	public string IntrinsicKeywords => _intrinsicKeyword;
	public IReadOnlyList<(string Type, string Name)> Parameters => _parameters;
	public IReadOnlyDictionary<string, string> ParameterValues => _parameterValues;
	public bool HasSource => !string.IsNullOrWhiteSpace(SourcePath) && Line > 0;

	public Func<StackFrameItemViewModel, string>? DisplayFormatter
	{
		get => _displayFormatter;
		set
		{
			_displayFormatter = value;
			OnPropertyChanged(nameof(DisplayText));
		}
	}

	public void SetDisplayFormatter(Func<StackFrameItemViewModel, string>? formatter)
	{
		_displayFormatter = formatter;
		OnPropertyChanged(nameof(DisplayText));
	}

	internal void SetMetadata(string declaringType, string ns, string returnType, int token, string intrinsicKeyword)
	{
		_declaringType = declaringType ?? "";
		_namespace = ns ?? "";
		_returnType = returnType ?? "";
		_token = token;
		_intrinsicKeyword = intrinsicKeyword ?? "";
		OnPropertyChanged(nameof(DeclaringType));
		OnPropertyChanged(nameof(IntrinsicKeywords));
		OnPropertyChanged(nameof(Namespace));
		OnPropertyChanged(nameof(ReturnType));
		OnPropertyChanged(nameof(Token));
		OnPropertyChanged(nameof(TokenText));
		OnPropertyChanged(nameof(IntrinsicKeyword));
		OnPropertyChanged(nameof(DisplayText));
	}

	internal void SetParameterValue(string name, string value)
	{
		if (string.IsNullOrWhiteSpace(name))
			return;
		_parameterValues[name] = value ?? "";
		OnPropertyChanged(nameof(ParameterValues));
		OnPropertyChanged(nameof(DisplayText));
	}

	private void ParseSignature()
	{
		string name = Frame.FunctionName ?? "";
		int paren = name.IndexOf('(');
		string head = paren >= 0 ? name[..paren] : name;
		string paramText = paren >= 0 && name.EndsWith(')') ? name[(paren + 1)..^1] : "";
		int lastDot = head.LastIndexOf('.');
		if (lastDot > 0)
		{
			string typeName = head[..lastDot];
			int lastTypeDot = typeName.LastIndexOf('.');
			_declaringType = lastTypeDot >= 0 ? typeName[(lastTypeDot + 1)..] : typeName;
			_namespace = lastTypeDot >= 0 ? typeName[..lastTypeDot] : "";
		}
		if (!string.IsNullOrWhiteSpace(paramText))
		{
			var list = new List<(string, string)>();
			foreach (string raw in SplitParameters(paramText))
			{
				string p = raw.Trim();
				if (p.Length == 0)
					continue;
				int eq = p.IndexOf('=');
				if (eq >= 0)
					p = p[..eq].Trim();
				int space = p.LastIndexOf(' ');
				if (space > 0)
					list.Add((p[..space].Trim(), p[(space + 1)..].Trim()));
				else
					list.Add((p, p));
			}
			_parameters = list;
		}
	}

	private static IEnumerable<string> SplitParameters(string text)
	{
		int depth = 0;
		int start = 0;
		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];
			if (c is '<' or '(' or '[')
				depth++;
			else if (c is '>' or ')' or ']')
				depth = Math.Max(0, depth - 1);
			else if (c == ',' && depth == 0)
			{
				yield return text[start..i];
				start = i + 1;
			}
		}
		if (start <= text.Length)
			yield return text[start..];
	}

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
	private uint? _objectId;
	private string _value = "";
	private string _type = "";

	private VariableNodeViewModel(string name, bool isScope, bool isPlaceholder)
	{
		Name = name;
		IsScope = isScope;
		IsPlaceholder = isPlaceholder;
	}

	public VariableNodeViewModel(DebugScopeInfo scope)
		: this(string.IsNullOrWhiteSpace(scope.Name) ? Localization.T("Scope") : scope.Name, isScope: true, isPlaceholder: false)
	{
		VariablesReference = scope.VariablesReference;
		HasChildren = scope.VariablesReference > 0;
		Expensive = scope.Expensive;
		_isExpanded = true;
		_isLoaded = true;
		if (HasChildren)
			Children.Add(CreatePlaceholder(Localization.T("(loading…)")));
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
		: this(string.IsNullOrWhiteSpace(variable.Name) ? Localization.T("(unnamed)") : variable.Name, isScope: false, isPlaceholder: false)
	{
		_value = variable.Value ?? "";
		_type = variable.Type ?? "";
		MemoryReference = string.IsNullOrWhiteSpace(variable.MemoryReference) ? null : variable.MemoryReference;
		_valueFormatter = valueFormatter;
		VariablesReference = variable.VariablesReference;
		HasChildren = variable.HasChildren || variable.VariablesReference > 0;
		ParentVariablesReference = parentVariablesReference;
		ExpressionPath = string.IsNullOrWhiteSpace(expressionPath) ? Name : expressionPath!;
		_loadChildren = loadChildren;
		if (HasChildren)
			Children.Add(CreatePlaceholder(Localization.T("(expand to load)")));
	}

	public string Name { get; }
	public string Value => _value;
	public string Type => _type;
	public string? MemoryReference { get; private set; }
	private bool _canShowInMemory;
	public bool CanShowInMemory
	{
		get => _canShowInMemory;
		private set => SetProperty(ref _canShowInMemory, value);
	}
	public string DisplayValue => _valueFormatter is null ? _value : _valueFormatter(_value, _type);
	public bool IsChanged
	{
		get => _isChanged;
		set => SetProperty(ref _isChanged, value);
	}

	public uint? ObjectId => _objectId;
	public bool HasObjectId => _objectId is not null;
	public string ObjectIdText => _objectId is { } id ? " {$" + id.ToString(CultureInfo.InvariantCulture) + "}" : "";

	internal void SetObjectId(uint? id)
	{
		if (_objectId == id)
			return;
		_objectId = id;
		OnPropertyChanged(nameof(ObjectId));
		OnPropertyChanged(nameof(HasObjectId));
		OnPropertyChanged(nameof(ObjectIdText));
		OnPropertyChanged(nameof(DisplayText));
		OnPropertyChanged(nameof(ToolTipText));
	}

	public int VariablesReference { get; }
	public int ParentVariablesReference { get; }
	public string ExpressionPath { get; } = "";
	public bool HasMemoryAddress => DebuggerWindowViewModel.TryParseAddress(MemoryReference, out ulong address) && address != 0;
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
			return (Type.Length == 0 ? $"{Name} = {value}" : $"{Name} = {value} : {Type}") + ObjectIdText;
		}
	}

	public string ToolTipText
	{
		get
		{
			if (IsScope)
				return Name;
			string value = DisplayValue;
			return (Type.Length == 0 ? $"{Name} = {value}" : $"{Name} = {value} : {Type}") + ObjectIdText;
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

	internal void NotifyFormattingChanged()
	{
		OnPropertyChanged(nameof(DisplayValue));
		OnPropertyChanged(nameof(DisplayText));
		OnPropertyChanged(nameof(ToolTipText));
	}

	internal void UpdateMemorySupport(bool capabilityPresent)
	{
		CanShowInMemory = capabilityPresent && !string.IsNullOrWhiteSpace(MemoryReference);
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
			Children.Add(CreatePlaceholder(Localization.T("(no child values)")));
		_isLoaded = true;
	}

	internal void SetChildrenError(string message)
	{
		Children.Clear();
		Children.Add(CreatePlaceholder(string.IsNullOrWhiteSpace(message) ? Localization.T("(unavailable)") : $"({message})"));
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
	private string? _memoryReference;
	private bool _isError;
	private bool _isDerived;
	private string? _note;

	public WatchItemViewModel(string expression)
	{
		_expression = expression ?? "";
	}

	/// <summary>True for Autos entries derived from the current statement/locals (not user watches).</summary>
	public bool IsDerived
	{
		get => _isDerived;
		set
		{
			if (SetProperty(ref _isDerived, value))
				OnPropertyChanged(nameof(ExpressionDisplay));
		}
	}

	public string? Note
	{
		get => _note;
		set
		{
			if (SetProperty(ref _note, value))
				OnPropertyChanged(nameof(ExpressionDisplay));
		}
	}

	public bool IsWatch => !IsDerived;

	public string Expression
	{
		get => _expression;
		private set
		{
			if (SetProperty(ref _expression, value ?? ""))
				OnPropertyChanged(nameof(ExpressionDisplay));
		}
	}

	public string ExpressionDisplay => IsDerived ? string.Format(CultureInfo.CurrentCulture, Localization.T("{0} (derived{1})"), Expression, _note is null ? "" : ": " + _note) : Expression;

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
	public string? MemoryReference
	{
		get => _memoryReference;
		private set
		{
			if (SetProperty(ref _memoryReference, value))
				OnPropertyChanged(nameof(CanShowInMemory));
		}
	}
	public bool CanShowInMemory =>
		!IsError && DebuggerWindowViewModel.TryParseAddress(MemoryReference, out ulong address) && address != 0;
	public Func<string, string, string>? ResultFormatter { get; set; }
	public string ResultText => IsError
		? (string.IsNullOrWhiteSpace(_error) ? Localization.T("Evaluation failed.") : _error!)
		: (ResultFormatter is null ? DebuggerWindowViewModel.FormatResultValue(Result, Type) : ResultFormatter(Result, Type));

	internal void NotifyResultFormattingChanged() => OnPropertyChanged(nameof(ResultText));

	public void UpdateExpression(string expression) => Expression = expression;

	public void Update(DebugEvaluateResult result)
	{
		IsError = !result.Success;
		Result = result.Result ?? "";
		Type = result.Type ?? "";
		Error = result.Error;
		MemoryReference = string.IsNullOrWhiteSpace(result.MemoryReference) ? null : result.MemoryReference;
		OnPropertyChanged(nameof(ResultText));
		OnPropertyChanged(nameof(CanShowInMemory));
	}
}

/// <summary>One loaded module range from ClrMD, displayed in the Memory pane module list.</summary>
public sealed class MemoryModuleItemViewModel
{
	public MemoryModuleItemViewModel(DebugModuleRangeInfo module)
	{
		Module = module;
	}

	public DebugModuleRangeInfo Module { get; }
	public string Name => string.IsNullOrWhiteSpace(Module.Name) ? Localization.T("(unnamed module)") : Module.Name;
	public string AddressText => $"0x{Module.BaseAddress:X}";
	public ulong BaseAddress => Module.BaseAddress;
	public ulong Size => Module.Size;
	public string SizeText => $"0x{Module.Size:X}";
	public string DisplayText => $"{AddressText}  {SizeText}  {Name}";
}

/// <summary>One rendered row in the Disassembly pane (instruction, label or basic-block blank line).</summary>
public sealed class DisassemblyLineViewModel
{
	public DisassemblyLineViewModel(DisassemblyRow row)
	{
		ArgumentNullException.ThrowIfNull(row);
		Kind = row.Kind;
		LabelText = row.LabelText ?? "";
		AddressText = row.AddressText ?? "";
		BytesText = row.BytesText ?? "";
		InstructionText = row.Kind == DisassemblyRowKind.Label
			? (string.IsNullOrEmpty(row.DisplayText) ? row.LabelText ?? "" : row.DisplayText)
			: row.InstructionText ?? "";
		SymbolText = row.Kind == DisassemblyRowKind.Instruction ? row.SymbolText ?? "" : "";
		DisplayText = row.DisplayText ?? "";
		ShowAddress = row.Kind != DisassemblyRowKind.Blank && row.ShowAddressColumn && AddressText.Length > 0;
		ShowBytes = row.Kind != DisassemblyRowKind.Blank && row.ShowBytesColumn && BytesText.Length > 0;
	}

	public DisassemblyLineViewModel(DebugDisassemblyInstruction instruction)
		: this(BuildRow(instruction))
	{
	}

	public DisassemblyLineViewModel(string managedIlLine)
		: this(new DisassemblyRow(DisassemblyRowKind.Instruction, "", "", managedIlLine ?? "", "", "", managedIlLine ?? "", false, false))
	{
	}

	private static DisassemblyRow BuildRow(DebugDisassemblyInstruction instruction)
	{
		var input = new DisassemblyInput(instruction.Address, instruction.Instruction ?? "", instruction.Bytes, instruction.Symbol, instruction.Location);
		var rows = DisassemblyPresentation.Build(new[] { input }, DisassemblerSettingsStore.Current);
		return rows.Count > 0
			? rows[^1]
			: new DisassemblyRow(DisassemblyRowKind.Instruction, $"0x{instruction.Address:X}", "", instruction.Instruction ?? "", "", "", instruction.Instruction ?? "", true, true);
	}

	public DisassemblyRowKind Kind { get; }
	public bool IsInstructionRow => Kind == DisassemblyRowKind.Instruction;
	public bool IsLabelRow => Kind == DisassemblyRowKind.Label;
	public bool IsBlankRow => Kind == DisassemblyRowKind.Blank;
	public string AddressText { get; }
	public string BytesText { get; }
	public string InstructionText { get; }
	public string SymbolText { get; }
	public string LabelText { get; }
	public bool ShowAddress { get; }
	public bool ShowBytes { get; }
	public string DisplayText { get; }
}

/// <summary>One debuggee process/session row in the Processes pane (one netcoredbg per target).</summary>
public sealed class DebugProcessSessionViewModel : ObservableObject
{
	private DebuggerViewState _viewState = DebuggerViewState.Running;
	private string _pauseReason = "";
	private int? _exitCode;
	private bool _isActive;
	private string _filePath = "";
	private int _processId;
	private string _statusText = "";

	public DebugProcessSessionViewModel(IDapDebuggerService service, string id, string filePath, int processId)
	{
		Service = service ?? throw new ArgumentNullException(nameof(service));
		Id = id;
		_filePath = filePath ?? "";
		_processId = processId;
	}

	public IDapDebuggerService Service { get; }
	public string Id { get; }
	internal MemoryProcessState MemoryState { get; } = new();
	internal DebugSessionInfo? LastSession { get; set; }
	internal DebugStopEvent? LastStopEvent { get; set; }
	public IAdvancedDapDebuggerService? Advanced => Service as IAdvancedDapDebuggerService;

	public int ProcessId
	{
		get => _processId;
		set { if (SetProperty(ref _processId, value)) { OnPropertyChanged(nameof(ProcessInfo)); OnPropertyChanged(nameof(DisplayText)); } }
	}

	public string FilePath
	{
		get => _filePath;
		set { if (SetProperty(ref _filePath, value ?? "")) { OnPropertyChanged(nameof(ProcessInfo)); OnPropertyChanged(nameof(DisplayText)); OnPropertyChanged(nameof(ProcessName)); } }
	}

	public string ProcessName
	{
		get
		{
			if (string.IsNullOrWhiteSpace(_filePath))
				return Localization.T("process");
			if (_filePath.StartsWith("process:", StringComparison.Ordinal))
				return _filePath;
			try
			{
				if (_processId > 0 && OperatingSystem.IsLinux())
				{
					try
					{
						string? comm = File.Exists($"/proc/{_processId}/comm")
							? File.ReadAllText($"/proc/{_processId}/comm").Trim()
							: null;
						if (!string.IsNullOrWhiteSpace(comm))
							return comm!;
					}
					catch
					{
					}
				}
				string name = Path.GetFileNameWithoutExtension(_filePath);
				return string.IsNullOrWhiteSpace(name) ? _filePath : name;
			}
			catch
			{
				return _filePath;
			}
		}
	}

	public DebuggerViewState ViewState
	{
		get => _viewState;
		set
		{
			if (SetProperty(ref _viewState, value))
			{
				OnPropertyChanged(nameof(IsRunning));
				OnPropertyChanged(nameof(IsPaused));
				OnPropertyChanged(nameof(IsExited));
				OnPropertyChanged(nameof(StateText));
				OnPropertyChanged(nameof(DisplayText));
				OnPropertyChanged(nameof(CanContinue));
				OnPropertyChanged(nameof(CanPause));
				OnPropertyChanged(nameof(CanStep));
				OnPropertyChanged(nameof(CanDetach));
				OnPropertyChanged(nameof(CanTerminate));
			}
		}
	}

	public bool IsActive
	{
		get => _isActive;
		set { if (SetProperty(ref _isActive, value)) OnPropertyChanged(nameof(DisplayText)); }
	}

	public string PauseReason
	{
		get => _pauseReason;
		set { if (SetProperty(ref _pauseReason, value ?? "")) OnPropertyChanged(nameof(StateText)); }
	}

	public int? ExitCode
	{
		get => _exitCode;
		set { if (SetProperty(ref _exitCode, value)) { OnPropertyChanged(nameof(StateText)); OnPropertyChanged(nameof(DisplayText)); } }
	}

	public string StatusText
	{
		get => _statusText;
		set { if (SetProperty(ref _statusText, value ?? "")) OnPropertyChanged(nameof(DisplayText)); }
	}

	public bool IsRunning => _viewState == DebuggerViewState.Running;
	public bool IsPaused => _viewState == DebuggerViewState.Paused;
	public bool IsExited => _viewState == DebuggerViewState.Exited;
	public bool CanContinue => IsPaused;
	public bool CanPause => IsRunning && Service.CurrentSession is not null;
	public bool CanStep => IsPaused;
	public bool CanDetach => !IsExited && Advanced is not null && Service.CurrentSession is not null;
	public bool CanTerminate => !IsExited && Service.CurrentSession is not null;

	public string StateText => _viewState switch
	{
		DebuggerViewState.Launching => Localization.T("Launching"),
		DebuggerViewState.Running => Localization.T("Running"),
		DebuggerViewState.Paused => string.IsNullOrWhiteSpace(_pauseReason) ? Localization.T("Paused") : string.Format(CultureInfo.CurrentCulture, Localization.T("Paused ({0})"), _pauseReason),
		DebuggerViewState.Exited => _exitCode is { } code ? string.Format(CultureInfo.CurrentCulture, Localization.T("Exited ({0})"), code) : Localization.T("Exited"),
		_ => Localization.T("Not debugging"),
	};

	public string ProcessInfo => _processId > 0 ? $"PID {_processId} · {ProcessName}{(string.IsNullOrWhiteSpace(_filePath) || _filePath.StartsWith("process:", StringComparison.Ordinal) ? "" : " · " + Path.GetFileName(_filePath))}" : ProcessName;
	public string DisplayText => $"{(_isActive ? "▶ " : "")}{ProcessInfo} — {StateText}";
}

/// <summary>One evaluated static field row in the Static Fields pane.</summary>
public sealed class StaticFieldItemViewModel : ObservableObject
{
	private string _value = "";
	private string _type = "";
	private string? _error;

	public Func<string, string, string>? ValueFormatter { get; init; }

	public StaticFieldItemViewModel(string typeName, string fieldName, string expression)
	{
		TypeName = typeName;
		FieldName = fieldName;
		Expression = expression;
	}

	public string TypeName { get; }
	public string FieldName { get; }
	public string Expression { get; }
	public string? FieldTypeName { get; init; }
	public bool IsLiteral { get; init; }
	public string DisplayName => Expression;
	public string Value => _value;
	public string Type => _type;
	public string? Error => _error;
	public bool IsError => !string.IsNullOrWhiteSpace(_error);
	public string ResultText
	{
		get
		{
			if (IsError)
				return _error!;
			string value = ValueFormatter is null ? _value : ValueFormatter(_value, _type);
			return string.IsNullOrWhiteSpace(_type) ? value : $"{value} : {_type}";
		}
	}

	internal void NotifyFormattingChanged() => OnPropertyChanged(nameof(ResultText));

	public void Update(string? value, string? type)
	{
		_value = value ?? "";
		_type = type ?? "";
		_error = null;
		OnPropertyChanged(nameof(Value));
		OnPropertyChanged(nameof(Type));
		OnPropertyChanged(nameof(Error));
		OnPropertyChanged(nameof(IsError));
		OnPropertyChanged(nameof(ResultText));
	}

	public void UpdateError(string error)
	{
		_error = error;
		OnPropertyChanged(nameof(Error));
		OnPropertyChanged(nameof(IsError));
		OnPropertyChanged(nameof(ResultText));
	}
}

/// <summary>Call Stack window display toggles (persisted in AppSettings).</summary>
public sealed record DebugCallStackDisplayOptions(
	bool ShowModuleNames = true,
	bool ShowParameterTypes = true,
	bool ShowParameterNames = true,
	bool ShowParameterValues = true,
	bool ShowDeclaringType = true,
	bool ShowNamespace = true,
	bool ShowReturnType = true,
	bool ShowTokens = true,
	bool ShowIntrinsicKeywords = true,
	bool ShowFunctionOffset = true,
	bool UseHexadecimal = true,
	bool UseDigitSeparators = false,
	string Language = "C#");

/// <summary>
/// View model behind the interactive DAP debugger window. Wraps <see cref="IDapDebuggerService"/>
/// (netcoredbg) with a launch/attach bar, breakpoints, threads, call stack, scopes/variables tree,
/// expression evaluation / watch history and an output log.
/// </summary>
public sealed class DebuggerWindowViewModel : ObservableObject, IDisposable
{
	private readonly MainWindowViewModel _main;
	private IDapDebuggerService? _service;
	private IAdvancedDapDebuggerService? _advancedService;
	private IDapExtendedDebuggerService? _extendedService;
	private readonly IFullDebuggerExtension? _extension;
	private readonly IExtendedDebuggerExtension? _extendedExtension;
	private DebuggerWindowOptions _options;
	private DebuggerSettingsOptions _debuggerSettings;
	private bool _lastStopAtEntryDefault;
	private readonly bool _applySettingsBehavior;
	private readonly IMultiProcessDebuggerExtension? _multiProcessExtension;
	private readonly bool _allowNewSessions;
	private readonly List<DebugProcessSessionViewModel> _processes = new();
	private readonly ObservableCollection<DebugProcessSessionViewModel> _processCollection = new();
	private DebugProcessSessionViewModel? _activeProcess;
	private DebugProcessSessionViewModel? _initialProcessEntry;
	private bool _switchingProcess;
	private bool _pendingBreakAllPause;
	private bool _loadingPersistedState;
	private readonly ObservableCollection<WatchItemViewModel>[] _watchLists;
	private int _activeWatchIndex;
	private readonly ModuleBreakpointsViewModel _moduleBreakpoints = new();
	private string? _pendingModuleLoadMessage;
	private DebugProcessSessionViewModel? _pendingModuleLoadProcess;
	private readonly Dictionary<int, string> _threadAliases = new();
	private readonly HashSet<int> _frozenThreadIds = new();
	private DebugMemoryReadResult? _lastMemoryRead;
	private string _lastMemoryText = "";
	private string _breakpointSearchText = "";
	private int _breakpointSortColumn;
	private bool _breakpointSortAscending = true;
	private string _threadSearchText = "";
	private string _callStackSearchText = "";
	private string _exceptionTypeText = "";
	private string _exceptionMessageText = "";
	private string _exceptionModuleText = "";
	private bool _hasExceptionStop;
	private string _staticFieldsStatus = "";
	private bool _showBreakpointsPane = true;
	private bool _showProcessesPane = true;
	private bool _showThreadsPane = true;
	private bool _showCallStackPane = true;
	private bool _showVariablesPane = true;
	private bool _showAutosPane = true;
	private bool _showStaticFieldsPane = true;
	private bool _showEvaluatePane = true;
	private bool _showOutputPane = true;
	private bool _showModulesPane;
	private ModulesDialogViewModel? _modulesViewModel;
	private IDapModuleDebuggerService? _modulesService;
	private DebugCallStackDisplayOptions _callStackDisplayOptions = new();
	private int _pendingStepKind; // 0 none, 1 over, 2 into, 3 out
	private int _autoStepLoops;
	private readonly List<DapFunctionBreakpointSpec> _sessionFunctionBreakpoints = new();
	private readonly Dictionary<DebugProcessSessionViewModel, HashSet<string>> _seenModuleIds = new();
	private string _selectedEvaluatorLanguage = "C#";
	private string _autosStatus = "";
	private bool _suppressPersist;
	private readonly Dictionary<string, string> _previousVariableValues = new(StringComparer.Ordinal);
	private readonly Dictionary<uint, DebugObjectIdEntry> _objectIds = new();
	private uint _nextObjectId = 1;
	private sealed class DebugObjectIdEntry
	{
		public required uint Id { get; init; }
		public required string Expression { get; init; }
		public required string Path { get; init; }
		public string Type { get; set; } = "";
		public string? Value { get; set; }
		public string? MemoryReference { get; init; }
		public int VariablesReference { get; init; }
		public int FrameId { get; init; }
		public IDapDebuggerService? Service { get; init; }
	}
	private readonly List<(string Text, DebugOutputCategory Category)> _outputEntries = new();
	private readonly CancellationTokenSource _lifetimeCts = new();
	private readonly DispatcherTimer _elapsedTimer;
	private readonly Stopwatch _elapsedStopwatch = new();
	private readonly HashSet<string> _trackedBreakpointFiles = new(PathComparer);
	private readonly HashSet<string> _dirtyBreakpointFiles = new(PathComparer);
	private readonly Dictionary<string, bool> _deprecatedMemberCache = new(StringComparer.Ordinal);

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
	private readonly AsyncRelayCommand _memoryGoCommand;
	private readonly AsyncRelayCommand _memoryRefreshModulesCommand;
	private readonly AsyncRelayCommand _disassemblyGoCommand;
	private readonly AsyncRelayCommand _disassemblyFrameCommand;
	private readonly AsyncRelayCommand _setNextStatementCommand;
	private readonly AsyncRelayCommand _unwindToFrameCommand;
	private readonly AsyncRelayCommand _editAndContinueCommand;
	private readonly AsyncRelayCommand _reloadAllMethodBodiesCommand;
	private readonly AsyncRelayCommand _makeObjectIdCommand;
	private readonly AsyncRelayCommand _deleteObjectIdCommand;
	private readonly RelayCommand _memoryShowInMemoryCommand;

	private readonly AsyncRelayCommand _continueAllCommand;
	private readonly AsyncRelayCommand _breakAllCommand;
	private readonly AsyncRelayCommand _detachAllCommand;
	private readonly AsyncRelayCommand _terminateAllCommand;
	private readonly AsyncRelayCommand _refreshAutosCommand;
	private readonly AsyncRelayCommand _refreshStaticFieldsCommand;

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
	private bool _showModuleLoadEvents = true;
	private bool _showModuleUnloadEvents = true;
	private bool _showStepFilteringMessages = true;
	private bool _showMdaMessages = true;
	private bool _showProcessExitEvents = true;
	private bool _showThreadExitEvents = true;

	private string _evaluateExpression = "";
	private string _evaluateResultText = "";
	private bool _isEvaluateError;
	private bool _hasEvaluateResult;
	private string? _evaluateRawValue;
	private string? _evaluateRawType;
	private bool _evaluateRawSuccess;

	private string _currentStatus = "";
	private bool _statusIsError;
	private string _elapsedText = "00:00";
	private string _processInfoText = Localization.T("No process");
	private string _outputText = "";

	private bool _showMemoryPane;
	private bool _showDisassemblyPane;
	private readonly ObservableCollection<MemoryBufferViewModel> _memoryWindows = new();
	private readonly Dictionary<DebugProcessSessionViewModel, MemoryProcessState> _memoryStates = new();
	private int _activeMemoryIndex;
	private string _memoryFindText = "";
	private string _memorySearchStatus = "";
	private string _memoryModulesStatusText = "";
	private MemoryModuleItemViewModel? _selectedMemoryModule;
	private readonly RelayCommand _memorySelectWindowCommand;
	private readonly RelayCommand _memoryFindNextCommand;
	private readonly RelayCommand _memoryFindPreviousCommand;
	private string _disassemblyAddressText = "";
	private string _disassemblySourceText = "";
	private string _disassemblyStatusText = "";
	private bool _disassemblyIsError;
	private bool _disassemblyIsManagedIL;
	private bool _disassemblyFollowFrame = true;
	private bool _disassemblyShowAddressColumn = true;
	private bool _disassemblyShowBytesColumn = true;
	private bool _disassemblyIsNative;
	private ulong _lastDisassemblyAddress;
	private int _lastDisassemblyInstructionCount = 48;
	private IReadOnlyList<DisassemblyInput>? _lastDisassemblyInputs;
	private string? _lastDisassemblyManagedIlText;
	private int _disassemblySettingsRefreshGeneration;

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
		_lastStopAtEntryDefault = _options.StopAtEntryDefault;
		for (int i = 1; i <= 4; i++)
			_memoryWindows.Add(new MemoryBufferViewModel(i));
		_memoryWindows[0].IsActive = true;
		_main.PropertyChanged += OnMainWindowPropertyChanged;
		ConfigureHexBackgroundFromSettings();
		var explicitSettings = settings ?? _options.Settings;
		_debuggerSettings = explicitSettings ?? DebuggerSettingsOptions.Default;
		_applySettingsBehavior = explicitSettings is not null;
		_selectedEvaluatorLanguage = string.IsNullOrWhiteSpace(_debuggerSettings.EvaluatorLanguage) ? "C#" : _debuggerSettings.EvaluatorLanguage;
		_extension = debuggerExtension ?? main.Extensions?.Get<IFullDebuggerExtension>();
		_service = debuggingService ?? _extension?.Debugging;
		_advancedService = _service as IAdvancedDapDebuggerService;
		_extendedService = _service as IDapExtendedDebuggerService;
		EnsureModulesViewModel();

		_multiProcessExtension = debuggingService is null ? _extension as IMultiProcessDebuggerExtension : null;
		_allowNewSessions = _multiProcessExtension is not null;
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
		_showModuleLoadEvents = categories.ShowModuleLoadEvents;
		_showModuleUnloadEvents = categories.ShowModuleUnloadEvents;
		_showStepFilteringMessages = categories.ShowStepFilteringMessages;
		_showMdaMessages = categories.ShowMdaMessages;
		_showProcessExitEvents = categories.ShowProcessExitEvents;
		_showThreadExitEvents = categories.ShowThreadExitEvents;
		_watchLists = new[]
		{
			new ObservableCollection<WatchItemViewModel>(),
			new ObservableCollection<WatchItemViewModel>(),
			new ObservableCollection<WatchItemViewModel>(),
			new ObservableCollection<WatchItemViewModel>(),
		};
		if (_multiProcessExtension is not null && _main.SettingsService is not null)
		{
			// Output categories are persisted in AppSettings too; options built from settings take precedence.
			var s = _main.SettingsService.Current;
			if (_options.Settings is not null)
			{
				_showProgramStdout = s.DebuggerOutputShowProgramStdout;
				_showProgramStderr = s.DebuggerOutputShowProgramStderr;
				_showDebuggerMessages = s.DebuggerOutputShowDebuggerMessages;
				_showModuleEvents = s.DebuggerOutputShowModuleEvents;
				_showThreadEvents = s.DebuggerOutputShowThreadEvents;
				_showProcessEvents = s.DebuggerOutputShowProcessEvents;
				_showExceptionEvents = s.DebuggerOutputShowExceptionEvents;
				_showModuleLoadEvents = s.DebuggerOutputShowModuleLoadEvents;
				_showModuleUnloadEvents = s.DebuggerOutputShowModuleUnloadEvents;
				_showStepFilteringMessages = s.DebuggerOutputShowStepFilteringMessages;
				_showMdaMessages = s.DebuggerOutputShowMdaMessages;
				_showProcessExitEvents = s.DebuggerOutputShowProcessExitEvents;
				_showThreadExitEvents = s.DebuggerOutputShowThreadExitEvents;
			}
		}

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
			if (_service.CurrentSession is { } existingSession)
			{
				var initial = new DebugProcessSessionViewModel(
					_service,
					existingSession.Id,
					existingSession.FilePath,
					existingSession.ProcessId);
				initial.LastSession = existingSession;
				initial.ViewState = existingSession.State.Equals("Stopped", StringComparison.OrdinalIgnoreCase)
					? DebuggerViewState.Paused
					: existingSession.State.Equals("Exited", StringComparison.OrdinalIgnoreCase)
						? DebuggerViewState.Exited
						: DebuggerViewState.Running;
				initial.ExitCode = existingSession.ExitCode;
				AddProcessEntry(initial);
				_activeProcess = initial;
				initial.IsActive = true;
				AttachServiceEvents(initial);
			}
			else
			{
				// Subscribe to the primary service before the first launch so output/state events
				// emitted by injected fakes or by the extension are never lost; the entry is added
				// to the Processes pane when the first target starts.
				var pending = new DebugProcessSessionViewModel(_service, Guid.NewGuid().ToString("N"), "", 0)
				{
					ViewState = DebuggerViewState.NotDebugging,
				};
				_initialProcessEntry = pending;
				AttachServiceEvents(pending);
			}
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
		_memoryGoCommand = new AsyncRelayCommand(() => ReadMemoryFromAddressBoxAsync(), () => CanUseMemoryPanes);
		_memoryRefreshModulesCommand = new AsyncRelayCommand(() => RefreshMemoryModulesAsync(), () => CanUseMemoryPanes);
		_memorySelectWindowCommand = new RelayCommand(p =>
		{
			if (p is int i) ActiveMemoryIndex = i;
			else if (p is string text && int.TryParse(text, out int parsed)) ActiveMemoryIndex = parsed - 1;
		});
		_memoryFindNextCommand = new RelayCommand(() => FindMemoryNext(forward: true), () => ActiveMemoryWindow.HasDocument && !string.IsNullOrWhiteSpace(MemoryFindText));
		_memoryFindPreviousCommand = new RelayCommand(() => FindMemoryNext(forward: false), () => ActiveMemoryWindow.HasDocument && !string.IsNullOrWhiteSpace(MemoryFindText));
		_disassemblyGoCommand = new AsyncRelayCommand(() => DisassembleFromAddressBoxAsync(), () => CanUseMemoryPanes);
		_disassemblyFrameCommand = new AsyncRelayCommand(() => ShowDisassemblyForCurrentFrameAsync(), () => CanUseMemoryPanes);
		_setNextStatementCommand = new AsyncRelayCommand(() => SetNextStatementAtSelectedFrameAsync(), () => CanSetNextStatement);
		_unwindToFrameCommand = new AsyncRelayCommand(() => UnwindToSelectedFrameAsync(), () => CanUnwindToFrame);
		_editAndContinueCommand = new AsyncRelayCommand(() => ApplyEditAndContinueAsync(), () => CanEditAndContinue);
		_reloadAllMethodBodiesCommand = new AsyncRelayCommand(() => ReloadAllMethodBodiesAsync(), () => CanReloadAllMethodBodies);
		_makeObjectIdCommand = new AsyncRelayCommand(() => MakeObjectIdAsync(SelectedVariable), () => CanMakeObjectId(SelectedVariable));
		_deleteObjectIdCommand = new AsyncRelayCommand(() => DeleteObjectIdAsync(SelectedVariable), () => CanDeleteObjectId(SelectedVariable));
		_memoryShowInMemoryCommand = new RelayCommand(p => { if (p is VariableNodeViewModel node) _ = ShowInMemoryAsync(node); }, p => p is VariableNodeViewModel node && CanShowInMemory(node));

		_continueAllCommand = new AsyncRelayCommand(() => ContinueAllAsync(), () => _processes.Any(p => p.CanContinue));
		_breakAllCommand = new AsyncRelayCommand(() => BreakAllAsync(), () => _processes.Any(p => p.CanPause));
		_detachAllCommand = new AsyncRelayCommand(() => DetachAllAsync(), () => _processes.Any(p => p.Advanced is not null && !p.IsExited && p.Service.CurrentSession is not null));
		_terminateAllCommand = new AsyncRelayCommand(() => TerminateAllAsync(), () => _processes.Any(p => !p.IsExited && p.Service.CurrentSession is not null));
		_refreshAutosCommand = new AsyncRelayCommand(() => RefreshAutosAsync());
		_refreshStaticFieldsCommand = new AsyncRelayCommand(() => RefreshStaticFieldsAsync());
		LoadPersistedState();
		_moduleBreakpoints.Changed += OnModuleBreakpointsChanged;

		DisassemblerSettingsStore.Changed += OnDisassemblerSettingsChanged;
		_currentStatus = _service is null
			? Localization.T("Debugger service is not available. Ensure the debugger extension is loaded.")
			: Localization.T("Ready. Set breakpoints and launch a program (or attach to a process).");
		_statusIsError = _service is null;
		_ = ApplyExceptionSettingsAsync();
	}

	// ---------------------------------------------------------------------
	// Multi-process session helpers
	// ---------------------------------------------------------------------

	private void AddProcessEntry(DebugProcessSessionViewModel entry)
	{
		_processes.Add(entry);
		_processCollection.Add(entry);
		OnPropertyChanged(nameof(ProcessCountText));
		OnPropertyChanged(nameof(HasProcesses));
		OnPropertyChanged(nameof(IsProcessesEmpty));
		RaiseProcessCommandStates();
	}

	private void AttachServiceEvents(DebugProcessSessionViewModel entry)
	{
		var service = entry.Service;
		service.Stopped += (_, e) => OnEntryStopped(entry, e);
		service.Continued += (_, _) => OnEntryContinued(entry);
		if (service is IAdvancedDapDebuggerService advanced)
			advanced.OutputEntryReceived += (_, e) => OnEntryOutputEntry(entry, e);
		else
			service.OutputReceived += (_, text) => OnEntryOutputText(entry, text);
		service.SessionChanged += (_, session) => OnEntrySessionChanged(entry, session);
		service.Terminated += (_, _) => OnEntryTerminated(entry);
		if (service is IDapModuleLoadEventService moduleLoad)
			moduleLoad.ModuleLoaded += (_, module) => OnEntryModuleLoaded(entry, module);
		if (service is IDapModuleDebuggerService moduleDebug)
		{
			moduleDebug.ModulesChanged += (_, _) =>
			{
				if (_disposed)
					return;
				foreach (var module in moduleDebug.Modules)
					OnEntryModuleLoaded(entry, module);
			};
		}
	}

	private DebugProcessSessionViewModel EnsureProcessForNewSession(string filePath, int processId, string? engineId = null)
	{
		bool reuseCurrent = _activeProcess is not null && !_allowNewSessions;
		if (_activeProcess is not null && _allowNewSessions && _activeProcess.LastSession is null &&
			_activeProcess.ViewState is DebuggerViewState.NotDebugging or DebuggerViewState.Exited)
			reuseCurrent = true;
		if (reuseCurrent && _activeProcess is not null)
		{
			_activeProcess.FilePath = filePath;
			_activeProcess.ProcessId = processId;
			_activeProcess.ViewState = DebuggerViewState.Launching;
			_activeProcess.PauseReason = "";
			_activeProcess.ExitCode = null;
			return _activeProcess;
		}
		if (_initialProcessEntry is { } pendingEntry && !_processes.Contains(pendingEntry) && _activeProcess is null)
		{
			pendingEntry.FilePath = filePath;
			pendingEntry.ProcessId = processId;
			pendingEntry.ViewState = DebuggerViewState.Launching;
			pendingEntry.PauseReason = "";
			pendingEntry.ExitCode = null;
			pendingEntry.LastSession = null;
			AddProcessEntry(pendingEntry);
			ApplyActiveProcess(pendingEntry, loadInspection: false);
			return pendingEntry;
		}
		IDapDebuggerService? service = null;
		if (_processes.Count == 0 && _activeProcess is null && _service is not null)
		{
			// First target uses the extension's primary DAP service.
			service = _service;
		}
		else if (_allowNewSessions && _multiProcessExtension is not null)
		{
			service = !string.IsNullOrWhiteSpace(engineId)
				? _multiProcessExtension.CreateDebugSession(engineId!)
				: _multiProcessExtension.CreateDebugSession();
		}
		if (service is null)
		{
			// Fallback: single injected service can only own one target at a time.
			if (_activeProcess is null)
			{
				if (_service is null)
					throw new InvalidOperationException(Localization.T("Debugger service is not available."));
				var single = new DebugProcessSessionViewModel(_service, Guid.NewGuid().ToString("N"), filePath, processId);
				AddProcessEntry(single);
				AttachServiceEvents(single);
				_activeProcess = single;
				_activeProcess.IsActive = true;
			}
			else
			{
				_activeProcess.FilePath = filePath;
				_activeProcess.ProcessId = processId;
				_activeProcess.ViewState = DebuggerViewState.Launching;
				_activeProcess.PauseReason = "";
				_activeProcess.ExitCode = null;
			}
			return _activeProcess;
		}
		var entry = new DebugProcessSessionViewModel(service, Guid.NewGuid().ToString("N"), filePath, processId)
		{
			ViewState = DebuggerViewState.Launching,
		};
		AddProcessEntry(entry);
		AttachServiceEvents(entry);
		ApplyActiveProcess(entry, loadInspection: false);
		return entry;
	}

	private void ApplyActiveProcess(DebugProcessSessionViewModel entry, bool loadInspection)
	{
		_switchingProcess = true;
		try
		{
			if (_activeProcess is not null && !ReferenceEquals(_activeProcess, entry))
				SaveMemoryStateForProcess(_activeProcess);
			foreach (var process in _processes)
				process.IsActive = ReferenceEquals(process, entry);
			_activeProcess = entry;
			_service = entry.Service;
			_advancedService = _service as IAdvancedDapDebuggerService;
			_extendedService = _service as IDapExtendedDebuggerService;
			EnsureModulesViewModel();
			_viewState = entry.ViewState;
			_pauseReason = entry.PauseReason;
			_exitCode = entry.ExitCode;
			_lastSession = entry.LastSession;
			UpdateProcessInfo(entry.LastSession, entry.IsExited);
			ClearInspection(clearThreads: true);
			LoadMemoryStateForProcess(entry);
			RaiseStateProperties();
			OnPropertyChanged(nameof(ActiveProcess));
			OnPropertyChanged(nameof(SelectedProcess));
			OnPropertyChanged(nameof(ProcessInfoText));
			OnPropertyChanged(nameof(ModuleDebugging));
			OnPropertyChanged(nameof(Debugging));
			OnPropertyChanged(nameof(AdvancedDebugging));
			ExceptionSettings.ApplyCapabilities(_advancedService?.AdapterCapabilities);
			RaiseAdapterCapabilityState();
			RaiseProcessCommandStates();
		}
		finally
		{
			_switchingProcess = false;
		}
		if (loadInspection && entry.IsPaused)
			_ = RefreshActiveProcessInspectionAsync();
	}

	private async Task SetActiveProcessAsync(DebugProcessSessionViewModel entry, bool loadInspection)
	{
		if (entry is null || ReferenceEquals(entry, _activeProcess))
			return;
		ApplyActiveProcess(entry, loadInspection);
		await Task.CompletedTask.ConfigureAwait(true);
	}

	private void OnEntryStopped(DebugProcessSessionViewModel entry, DebugStopEvent e) =>
		PostToUi(() => _ = HandleEntryStoppedAsync(entry, e));

	private async Task HandleEntryStoppedAsync(DebugProcessSessionViewModel entry, DebugStopEvent stop)
	{
		if (_disposed)
			return;
		entry.ViewState = DebuggerViewState.Paused;
		entry.PauseReason = (stop.Reason ?? "").Trim();
		entry.LastStopEvent = stop;
		if (!ReferenceEquals(entry, _activeProcess))
		{
			if (_pendingBreakAllPause)
			{
				// Paused as part of BreakAll: keep the active process on the one that triggered the break.
				AppendOutputLine($"[debug] Process {entry.ProcessName} paused (break all).\n", DebugOutputCategory.Process);
				RaiseProcessCommandStates();
				return;
			}
			if (_debuggerSettings.BreakAllProcesses)
				_ = PauseOtherProcessesAsync(entry);
			bool switchActive = _debuggerSettings.FocusActiveProcess || !(_activeProcess?.IsPaused == true);
			if (switchActive)
			{
				ApplyActiveProcess(entry, loadInspection: false);
			}
			else
			{
				AppendOutputLine($"[debug] Process {entry.ProcessName} paused ({entry.PauseReason}).\n", DebugOutputCategory.Process);
				RaiseProcessCommandStates();
				return;
			}
		}
		else if (_debuggerSettings.BreakAllProcesses && !_pendingBreakAllPause)
		{
			_ = PauseOtherProcessesAsync(entry);
		}
		await HandleStoppedAsync(stop).ConfigureAwait(true);
		RaiseProcessCommandStates();
	}

	private async Task PauseOtherProcessesAsync(DebugProcessSessionViewModel stoppedEntry)
	{
		if (_pendingBreakAllPause)
			return;
		_pendingBreakAllPause = true;
		try
		{
			foreach (var process in _processes.ToList())
			{
				if (ReferenceEquals(process, stoppedEntry) || !process.IsRunning || process.Service.CurrentSession is null)
					continue;
				try
				{
					await process.Service.PauseAsync(_lifetimeCts.Token).ConfigureAwait(true);
				}
				catch
				{
					// Best effort: other processes may have exited or not started yet.
				}
			}
		}
		finally
		{
			_pendingBreakAllPause = false;
		}
	}

	private void OnEntryContinued(DebugProcessSessionViewModel entry)
	{
		PostToUi(() =>
		{
			entry.ViewState = DebuggerViewState.Running;
			entry.PauseReason = "";
			entry.LastStopEvent = null;
			if (ReferenceEquals(entry, _activeProcess))
				HandleContinued();
			RaiseProcessCommandStates();
		});
	}

	private void OnEntrySessionChanged(DebugProcessSessionViewModel entry, DebugSessionInfo session)
	{
		PostToUi(() =>
		{
			if (_disposed || session is null)
				return;
			entry.LastSession = session;
			if (session.ProcessId > 0)
				entry.ProcessId = session.ProcessId;
			if (!string.IsNullOrWhiteSpace(session.FilePath) && !session.FilePath.StartsWith("process:", StringComparison.Ordinal))
				entry.FilePath = session.FilePath;
			if (string.Equals(session.State, "Exited", StringComparison.OrdinalIgnoreCase))
			{
				entry.ViewState = DebuggerViewState.Exited;
				entry.ExitCode = session.ExitCode;
			}
			else if (string.Equals(session.State, "Stopped", StringComparison.OrdinalIgnoreCase))
			{
				entry.ViewState = DebuggerViewState.Paused;
			}
			else if (string.Equals(session.State, Localization.T("Running"), StringComparison.OrdinalIgnoreCase))
			{
				if (entry.ViewState != DebuggerViewState.Paused)
					entry.ViewState = DebuggerViewState.Running;
			}
			if (ReferenceEquals(entry, _activeProcess))
			{
				HandleSessionChanged(session);
				RaiseCommandStates();
			}
			RaiseProcessCommandStates();
		});
	}

	private void OnEntryTerminated(DebugProcessSessionViewModel entry)
	{
		PostToUi(() =>
		{
			if (_disposed)
				return;
			entry.ViewState = DebuggerViewState.Exited;
			entry.ExitCode ??= entry.LastSession?.ExitCode;
			if (ReferenceEquals(entry, _activeProcess))
			{
				HandleTerminated();
				RaiseProcessCommandStates();
			}
			else
			{
				AppendOutputLine($"[debug] Process {entry.ProcessName} terminated.\n", DebugOutputCategory.Process);
				RaiseProcessCommandStates();
			}
		});
	}

	private void OnEntryOutputEntry(DebugProcessSessionViewModel entry, DebugOutputEvent output) =>
		PostToUi(() =>
		{
			if (_disposed)
				return;
			if (_applySettingsBehavior && !_debuggerSettings.RedirectGuiConsoleOutput &&
				output.Category is DebugOutputCategory.ProgramStdout or DebugOutputCategory.ProgramStderr)
				return;
			AppendOutputLine(output.Text, output.Category);
			MirrorOutputToMain(output.Text, output.Category);
		});

	private void OnEntryOutputText(DebugProcessSessionViewModel entry, string text) =>
		PostToUi(() =>
		{
			if (_disposed)
				return;
			var category = text.StartsWith("[stderr] ", StringComparison.Ordinal)
				? DebugOutputCategory.ProgramStderr
				: DebugOutputCategory.ProgramStdout;
			if (_applySettingsBehavior && !_debuggerSettings.RedirectGuiConsoleOutput &&
				category is DebugOutputCategory.ProgramStdout or DebugOutputCategory.ProgramStderr)
				return;
			AppendOutputLine(text, category);
			MirrorOutputToMain(text, category);
		});

	private void OnEntryModuleLoaded(DebugProcessSessionViewModel entry, DebuggerModuleInfo module)
	{
		if (module is null || string.IsNullOrWhiteSpace(module.Id))
			return;
		if (!_seenModuleIds.TryGetValue(entry, out var seen))
			_seenModuleIds[entry] = seen = new HashSet<string>(StringComparer.Ordinal);
		if (!seen.Add(module.Id))
			return;
		PostToUi(() => _ = HandleModuleLoadedAsync(entry, module));
	}

	private void MirrorOutputToMain(string? text, DebugOutputCategory category)
	{
		if (string.IsNullOrEmpty(text))
			return;
		bool mirror = IsOutputCategoryVisible(category);
		if (!mirror)
			return;
		try
		{
			if (_main.DebuggerLogSessionOutput)
				_main.Output.Add("[debug] " + text.TrimEnd(), OutputLevel.Info, Localization.T("Debugger"));
		}
		catch
		{
		}
	}

	// ---------------------------------------------------------------------
	// Persisted debugger state (AppSettings)
	// ---------------------------------------------------------------------

	private void LoadPersistedState()
	{
		var settings = _main.SettingsService?.Current;
		if (settings is null)
			return;
		_loadingPersistedState = true;
		_suppressPersist = true;
		try
		{
			_showBreakpointsPane = settings.DebuggerShowBreakpointsPane;
			_showProcessesPane = settings.DebuggerShowProcessesPane;
			_showThreadsPane = settings.DebuggerShowThreadsPane;
			_showCallStackPane = settings.DebuggerShowCallStackPane;
			_showVariablesPane = settings.DebuggerShowVariablesPane;
			_showAutosPane = settings.DebuggerShowAutosPane;
			_showStaticFieldsPane = settings.DebuggerShowStaticFieldsPane;
			_showEvaluatePane = settings.DebuggerShowEvaluatePane;
			_showOutputPane = settings.DebuggerShowOutputPane;
			_callStackDisplayOptions = new DebugCallStackDisplayOptions(
				settings.DebuggerCallStackShowModuleNames,
				settings.DebuggerCallStackShowParameterTypes,
				settings.DebuggerCallStackShowParameterNames,
				settings.DebuggerCallStackShowParameterValues,
				settings.DebuggerCallStackShowDeclaringType,
				settings.DebuggerCallStackShowNamespace,
				settings.DebuggerCallStackShowReturnType,
				settings.DebuggerCallStackShowTokens,
				settings.DebuggerCallStackShowIntrinsicKeywords,
				settings.DebuggerCallStackShowFunctionOffset,
				settings.DebuggerUseHexadecimal,
				settings.DebuggerUseDigitSeparators,
				settings.DebuggerCallStackLanguage);

			ExceptionSettings.LoadSavedSettings(settings.DebuggerExceptionSettings, settings.DebuggerBreakOnAllExceptions);
			ExceptionSettings.IgnoreUnhandledExceptions = settings.DebuggerIgnoreUnhandledExceptions;

			LoadWatchLists(settings);
			_moduleBreakpoints.LoadSaved(settings.DebuggerModuleBreakpoints);
			LoadBreakpointsFromSettings(settings.DebuggerBreakpoints);
			RebuildVisibleBreakpoints();
		}
		finally
		{
			_suppressPersist = false;
			_loadingPersistedState = false;
		}
		if (Breakpoints.Count > 0)
			RaiseBreakpointState();
		if (_watchLists.Any(l => l.Count > 0))
			RaiseWatchState();
	}

	private void SaveSettingsSafe()
	{
		if (_suppressPersist || _loadingPersistedState)
			return;
		try
		{
			_main.SaveSettings();
		}
		catch
		{
		}
	}

	private void LoadWatchLists(AppSettings settings)
	{
		var lists = new[]
		{
			settings.DebuggerWatch1 ?? new List<string>(),
			settings.DebuggerWatch2 ?? new List<string>(),
			settings.DebuggerWatch3 ?? new List<string>(),
			settings.DebuggerWatch4 ?? new List<string>(),
		};
		for (int i = 0; i < 4; i++)
		{
			_watchLists[i].Clear();
			foreach (string expression in lists[i])
			{
				if (string.IsNullOrWhiteSpace(expression))
					continue;
				_watchLists[i].Add(new WatchItemViewModel(expression)
				{
					ResultFormatter = _applySettingsBehavior ? FormatResultText : null,
				});
			}
		}
	}

	private void SaveWatchListsToSettings()
	{
		if (_suppressPersist || _loadingPersistedState)
			return;
		var settings = _main.SettingsService?.Current;
		if (settings is null)
			return;
		settings.DebuggerWatch1 = _watchLists[0].Select(w => w.Expression).ToList();
		settings.DebuggerWatch2 = _watchLists[1].Select(w => w.Expression).ToList();
		settings.DebuggerWatch3 = _watchLists[2].Select(w => w.Expression).ToList();
		settings.DebuggerWatch4 = _watchLists[3].Select(w => w.Expression).ToList();
		SaveSettingsSafe();
	}

	private void LoadBreakpointsFromSettings(IReadOnlyList<SavedDebugBreakpoint>? saved)
	{
		if (saved is null || saved.Count == 0)
			return;
		foreach (var entry in saved)
		{
			if (entry is null)
				continue;
			if (entry.IsFunctionBreakpoint)
			{
				var functionSpec = entry.ToFunctionSpec();
				if (string.IsNullOrWhiteSpace(functionSpec.Name))
					continue;
				var item = BreakpointItemViewModel.ForFunction(functionSpec, pending: true);
				Breakpoints.Add(item);
				continue;
			}
			if (string.IsNullOrWhiteSpace(entry.FilePath))
				continue;
			string fullPath;
			try
			{
				fullPath = Path.GetFullPath(entry.FilePath);
			}
			catch
			{
				fullPath = entry.FilePath;
			}
			var sourceItem = new BreakpointItemViewModel(fullPath, Math.Max(1, entry.Line), pending: true);
			sourceItem.ApplySpec(entry.ToSpec() with { Line = Math.Max(1, entry.Line), IsTemporary = false });
			Breakpoints.Add(sourceItem);
		}
	}

	private void SaveBreakpointsToSettings()
	{
		if (_suppressPersist || _loadingPersistedState)
			return;
		var settings = _main.SettingsService?.Current;
		if (settings is null)
			return;
		var list = new List<SavedDebugBreakpoint>();
		foreach (var bp in Breakpoints)
		{
			if (bp.IsTemporary)
				continue;
			if (bp.IsFunctionBreakpoint)
				list.Add(SavedDebugBreakpoint.FromFunction(bp.ToFunctionSpec()));
			else
				list.Add(SavedDebugBreakpoint.FromSpec(bp.FilePath, bp.Line, bp.ToSpec()));
		}
		settings.DebuggerBreakpoints = list;
		SaveSettingsSafe();
	}

	private void SaveExceptionSettingsToSettings()
	{
		if (_suppressPersist || _loadingPersistedState)
			return;
		var settings = _main.SettingsService?.Current;
		if (settings is null)
			return;
		var (items, breakAll) = ExceptionSettings.ExportSavedSettings();
		settings.DebuggerExceptionSettings = items;
		settings.DebuggerBreakOnAllExceptions = breakAll;
		settings.DebuggerIgnoreUnhandledExceptions = ExceptionSettings.IgnoreUnhandledExceptions;
		SaveSettingsSafe();
	}

	private void PersistModuleBreakpoints()
	{
		var settings = _main.SettingsService?.Current;
		if (settings is null)
			return;
		settings.DebuggerModuleBreakpoints = _moduleBreakpoints.ExportSaved();
		SaveSettingsSafe();
		_ = SyncModuleBreakpointsToAllAsync();
	}

	private void OnModuleBreakpointsChanged(object? sender, EventArgs e)
	{
		if (_suppressPersist || _loadingPersistedState)
			return;
		var settings = _main.SettingsService?.Current;
		if (settings is null)
			return;
		settings.DebuggerModuleBreakpoints = _moduleBreakpoints.ExportSaved();
		SaveSettingsSafe();
		_ = SyncModuleBreakpointsToAllAsync();
	}

	private async Task SyncModuleBreakpointsAsync(IDapDebuggerService? service)
	{
		if (_disposed || service is not IDapModuleBreakpointService moduleService)
			return;
		try
		{
			await moduleService.SetModuleBreakpointsAsync(_moduleBreakpoints.GetSpecs(), _lifetimeCts.Token).ConfigureAwait(true);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			AppendDebugLine($"Module breakpoint sync failed: {ex.Message}");
		}
	}

	private async Task SyncModuleBreakpointsToAllAsync()
	{
		var services = _processes.Select(p => p.Service).ToList();
		if (_service is not null)
			services.Add(_service);
		foreach (var service in services.Distinct())
			await SyncModuleBreakpointsAsync(service).ConfigureAwait(true);
	}

	private static string NormalizePath(string? path)
	{
		if (string.IsNullOrWhiteSpace(path))
			return "";
		try
		{
			return Path.GetFullPath(path);
		}
		catch
		{
			return path;
		}
	}

	// ---------------------------------------------------------------------
	// Service / commands
	// ---------------------------------------------------------------------

	public IDapDebuggerService? Debugging => _service;
	public IAdvancedDapDebuggerService? AdvancedDebugging => _advancedService;
	public IDapModuleDebuggerService? ModuleDebugging => _service as IDapModuleDebuggerService;
	public bool IsServiceAvailable => _service is not null;
	public string ServiceStatusText => _service is null ? Localization.T("Debugger extension unavailable") : Localization.T("Debugger ready");
	public DebuggerWindowOptions Options => _options;
	public DebuggerSettingsOptions Settings => _debuggerSettings;
	public bool IsSettingsBehaviorActive => _applySettingsBehavior;
	public bool SyntaxHighlight => _debuggerSettings.SyntaxHighlight;
	public bool HideDeprecatedError => _debuggerSettings.HideDeprecatedError;
	public DebugProgramOptionsCache DebugProgramOptionsCache => _main.DebuggerProgramOptionsCache;
	public ExceptionSettingsViewModel ExceptionSettings { get; }
	public EnvironmentVariablesViewModel LaunchEnvironment { get; }
	public ObservableCollection<string> RecentPrograms { get; } = new();
	public ModuleBreakpointsViewModel ModuleBreakpoints => _moduleBreakpoints;
	public ObservableCollection<DebugProcessSessionViewModel> Processes => _processCollection;
	public bool HasProcesses => _processCollection.Count > 0;
	public bool IsProcessesEmpty => _processCollection.Count == 0;
	public string ProcessCountText => _processCollection.Count == 1 ? Localization.T("1 process") : string.Format(CultureInfo.CurrentCulture, Localization.T("{0} processes"), _processCollection.Count);
	public event EventHandler<string>? CopyTextRequested;
	public event EventHandler? BreakpointsChanged;
	public event EventHandler? FocusRequested;
	public event EventHandler<string>? SaveTextFileRequested;
	public event EventHandler<(string FilePath, int Line, bool NewTab)>? GoToSourceRequested;
	public event EventHandler? SaveVariablesRequested;

	public ICommand ContinueAllCommand => _continueAllCommand;
	public ICommand BreakAllCommand => _breakAllCommand;
	public ICommand DetachAllCommand => _detachAllCommand;
	public ICommand TerminateAllCommand => _terminateAllCommand;
	public ICommand RefreshAutosCommand => _refreshAutosCommand;
	public ICommand RefreshStaticFieldsCommand => _refreshStaticFieldsCommand;
	public ICommand RefreshCommand => new AsyncRelayCommand(() => RefreshInspectionAsync());
	public IReadOnlyList<string> EvaluatorLanguages { get; } = new[] { "C#", "Visual Basic" };
	public bool ShowLanguageMenu => true;
	public string SelectedEvaluatorLanguage
	{
		get => _selectedEvaluatorLanguage;
		set
		{
			string normalized = string.Equals(value, "Visual Basic", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "VB", StringComparison.OrdinalIgnoreCase)
				? "Visual Basic"
				: "C#";
			bool languageChanged = SetProperty(ref _selectedEvaluatorLanguage, normalized);
			var settings = _main.SettingsService?.Current;
			string runtime = string.IsNullOrWhiteSpace(settings?.DebuggerRuntimeSelection)
				? (string.IsNullOrWhiteSpace(_debuggerSettings.RuntimeLanguage) ? ".NET" : _debuggerSettings.RuntimeLanguage)
				: settings!.DebuggerRuntimeSelection;
			_debuggerSettings = _debuggerSettings with { EvaluatorLanguage = normalized, RuntimeLanguage = runtime };
			if (settings is not null)
			{
				settings.DebuggerRuntimeLanguages[runtime] = normalized;
				if (string.Equals(runtime, ".NET", StringComparison.Ordinal) ||
					string.Equals(runtime, settings.DebuggerRuntimeSelection, StringComparison.Ordinal) ||
					string.IsNullOrWhiteSpace(settings.DebuggerRuntimeSelection))
					settings.DebuggerEvaluatorLanguage = normalized;
				SaveSettingsSafe();
			}
			if (languageChanged)
			{
				OnPropertyChanged(nameof(EvaluatorLanguageIsCSharp));
				OnPropertyChanged(nameof(EvaluatorLanguageIsVisualBasic));
			}
		}
	}
	public bool EvaluatorLanguageIsCSharp => string.Equals(_selectedEvaluatorLanguage, "C#", StringComparison.OrdinalIgnoreCase);
	public bool EvaluatorLanguageIsVisualBasic => string.Equals(_selectedEvaluatorLanguage, "Visual Basic", StringComparison.OrdinalIgnoreCase);
	public bool CanFreezeThreads => _advancedService?.AdapterCapabilities.SupportsFreezeThread == true;
	public bool CanThawThreads => _advancedService?.AdapterCapabilities.SupportsThawThread == true;
	public bool CanShowInMemoryCore => _service is IDapExtendedDebuggerService &&
		(_advancedService?.AdapterCapabilities.SupportsReadMemoryRequest == true || _extendedService is not null);
	public bool CanShowInMemorySelected => CanShowInMemory(_selectedVariable) && CanShowInMemoryCore;
	public string ShowInMemoryNote => _service is not IDapExtendedDebuggerService
		? Localization.T("Show in Memory is unavailable: the debugger service does not expose memory reads.")
		: _advancedService?.AdapterCapabilities.SupportsReadMemoryRequest == true
			? Localization.T("Show in Memory reads process memory using DAP readMemory (adapter advertises supportsReadMemoryRequest).")
			: Localization.T("Show in Memory reads process memory through the ClrMD/process-memory fallback (adapter does not advertise supportsReadMemoryRequest).");
	public DebugMemoryReadResult? LastMemoryRead => _lastMemoryRead;
	public string LastMemoryText => _lastMemoryText;
	public bool CanEditWatchResult => _advancedService?.AdapterCapabilities.SupportsSetExpression == true;
	public string EditWatchResultNote => CanEditWatchResult
		? Localization.T("Edit watch result via DAP setExpression (adapter advertises supportsSetExpression).")
		: Localization.T("Editing a watch result is unavailable: the adapter does not advertise DAP supportsSetExpression.");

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
	public ICommand MemoryGoCommand => _memoryGoCommand;
	public ICommand MemoryRefreshModulesCommand => _memoryRefreshModulesCommand;
	public ICommand MemoryShowInMemoryCommand => _memoryShowInMemoryCommand;
	public ICommand DisassemblyGoCommand => _disassemblyGoCommand;
	public ICommand DisassemblyFrameCommand => _disassemblyFrameCommand;
	public ICommand SetNextStatementCommand => _setNextStatementCommand;
	public ICommand UnwindToFrameCommand => _unwindToFrameCommand;
	public ICommand EditAndContinueCommand => _editAndContinueCommand;
	public ICommand ReloadAllMethodBodiesCommand => _reloadAllMethodBodiesCommand;
	public ICommand MakeObjectIdCommand => _makeObjectIdCommand;
	public ICommand DeleteObjectIdCommand => _deleteObjectIdCommand;

	// ---------------------------------------------------------------------
	// Extended debugger panes: process memory, native disassembly, engine ops
	// ---------------------------------------------------------------------

	public IDapExtendedDebuggerService? ExtendedDebugging => _extendedService;
	public bool CanUseMemoryPanes => _extendedService is not null;
	public bool SupportsSetNextStatement => _advancedService?.AdapterCapabilities.SupportsGotoTargetsRequest == true;
	public bool SupportsUnwindToFrame => _advancedService?.AdapterCapabilities.SupportsUnwindToFrame == true;
	public bool SupportsEditAndContinue => _advancedService?.AdapterCapabilities.SupportsEditAndContinue == true;
	public bool SupportsReloadAllMethodBodies => _advancedService?.AdapterCapabilities.SupportsReloadAllMethodBodies == true && _service is IDapReloadAllMethodBodiesService;
	public bool CanReloadAllMethodBodies => SupportsReloadAllMethodBodies && _viewState is DebuggerViewState.Paused or DebuggerViewState.Running;
	public string SetNextStatementSupportText => SupportsSetNextStatement
		? Localization.T("Set Next Statement uses DAP gotoTargets + goto (adapter advertises supportsGotoTargetsRequest).")
		: Localization.T("Set Next Statement is not supported by the current debug engine (it does not advertise DAP gotoTargets/goto and has no native set-IP implementation). No temporary-breakpoint simulation is used.");
	public string UnwindToFrameSupportText => SupportsUnwindToFrame
		? Localization.T("Unwind to Frame uses the adapter's unwindToFrame operation.")
		: Localization.T("Unwind to Frame is not supported by the current debug engine (DAP has no unwind-to-frame request and the engine does not expose a native unwind).");
	public string EditAndContinueSupportText => SupportsEditAndContinue
		? Localization.T("Edit and Continue generates a real Roslyn metadata/IL/PDB delta and applies it through the active engine's edit-and-continue implementation.")
		: Localization.T("Edit and Continue is not supported by the current debug engine (it does not advertise supportsEditAndContinue / applyDeltas and has no native EnC implementation).");

	public bool ShowMemoryPane
	{
		get => _showMemoryPane;
		set
		{
			if (!SetProperty(ref _showMemoryPane, value))
				return;
			OnPropertyChanged(nameof(ShowAnyExtendedPane));
			if (value)
				_ = EnsureMemoryPaneLoadedAsync();
		}
	}

	public bool ShowDisassemblyPane
	{
		get => _showDisassemblyPane;
		set
		{
			if (!SetProperty(ref _showDisassemblyPane, value))
				return;
			OnPropertyChanged(nameof(ShowAnyExtendedPane));
		}
	}

	public bool ShowAnyExtendedPane => ShowMemoryPane || ShowDisassemblyPane;

	public ObservableCollection<MemoryBufferViewModel> MemoryWindows => _memoryWindows;
	public MemoryBufferViewModel ActiveMemoryWindow => _memoryWindows[Math.Clamp(_activeMemoryIndex, 0, _memoryWindows.Count - 1)];
	public string ActiveMemoryTitle => ActiveMemoryWindow.Title;

	public int ActiveMemoryIndex
	{
		get => _activeMemoryIndex;
		set
		{
			int clamped = Math.Clamp(value, 0, Math.Max(0, _memoryWindows.Count - 1));
			if (!SetProperty(ref _activeMemoryIndex, clamped))
				return;
			for (int i = 0; i < _memoryWindows.Count; i++)
				_memoryWindows[i].IsActive = i == clamped;
			_activeProcess?.MemoryState.ActiveIndex = clamped;
			RaiseActiveMemoryPropertiesChanged();
		}
	}

	private void RaiseActiveMemoryPropertiesChanged()
	{
		OnPropertyChanged(nameof(ActiveMemoryWindow));
		OnPropertyChanged(nameof(ActiveMemoryTitle));
		OnPropertyChanged(nameof(MemoryAddressText));
		OnPropertyChanged(nameof(MemoryReadCountText));
		OnPropertyChanged(nameof(MemoryDocument));
		OnPropertyChanged(nameof(HasMemoryDocument));
		OnPropertyChanged(nameof(IsMemoryEmpty));
		OnPropertyChanged(nameof(MemoryStatusText));
		OnPropertyChanged(nameof(MemoryErrorText));
		OnPropertyChanged(nameof(HasMemoryError));
		OnPropertyChanged(nameof(MemorySourceText));
		OnPropertyChanged(nameof(MemoryIsLocalOnly));
	}

	public string MemoryAddressText
	{
		get => ActiveMemoryWindow.AddressText;
		set
		{
			if (!string.Equals(ActiveMemoryWindow.AddressText, value ?? "", StringComparison.Ordinal))
			{
				ActiveMemoryWindow.AddressText = value ?? "";
				OnPropertyChanged();
			}
		}
	}

	public string MemoryReadCountText
	{
		get => ActiveMemoryWindow.ReadCountText;
		set
		{
			if (!string.Equals(ActiveMemoryWindow.ReadCountText, value ?? "", StringComparison.Ordinal))
			{
				ActiveMemoryWindow.ReadCountText = value ?? "";
				OnPropertyChanged();
			}
		}
	}

	public HexDocument? MemoryDocument
	{
		get => ActiveMemoryWindow.Document;
		private set
		{
			SetMemoryDocument(ActiveMemoryWindow, value);
		}
	}

	private void SetMemoryDocument(MemoryBufferViewModel buffer, HexDocument? document)
	{
		var old = buffer.Document;
		if (ReferenceEquals(old, document))
			return;
		if (old is not null && buffer.Tag is EventHandler<HexDocumentEditedEventArgs> oldHandler)
			old.Edited -= oldHandler;
		buffer.Document = document;
		buffer.Tag = null;
		if (document is not null)
		{
			document.IsReadOnly = false;
			EventHandler<HexDocumentEditedEventArgs> handler = (_, args) =>
			{
				if (ReferenceEquals(buffer.Document, document))
					_ = OnMemoryBufferEditedAsync(buffer, args);
			};
			document.Edited += handler;
			buffer.Tag = handler;
		}
		OnPropertyChanged(nameof(MemoryDocument));
		OnPropertyChanged(nameof(HasMemoryDocument));
		OnPropertyChanged(nameof(IsMemoryEmpty));
		OnPropertyChanged(nameof(MemoryIsLocalOnly));
	}

	private void OnMemoryBufferEdited(MemoryBufferViewModel buffer, HexDocumentEditedEventArgs args)
	{
	}

	private async Task OnMemoryBufferEditedAsync(MemoryBufferViewModel buffer, HexDocumentEditedEventArgs args)
	{
		if (_disposed || buffer.Document is null)
			return;
		if (buffer.BaseAddress == 0 || args.PreviousData.Length != args.NewData.Length || args.NewData.Length == 0)
		{
			buffer.IsLocalOnly = true;
			buffer.StatusText = args.PreviousData.Length == args.NewData.Length
				? Localization.T("Edited local buffer only (no live base address).")
				: Localization.T("Edited local buffer (length changed; live write not possible).");
			if (ReferenceEquals(buffer, ActiveMemoryWindow))
			{
				OnPropertyChanged(nameof(MemoryStatusText));
				OnPropertyChanged(nameof(MemoryIsLocalOnly));
			}
			return;
		}
		var writer = _service as IDapMemoryWriteService;
		if (writer is null)
		{
			buffer.IsLocalOnly = true;
			buffer.StatusText = Localization.T("Edited local memory buffer; the active debug engine has no memory write support.");
			return;
		}
		ulong writeAddress = buffer.BaseAddress + (ulong)args.Offset;
		try
		{
			var result = await writer.WriteMemoryAsync(writeAddress, args.NewData, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return;
			if (result.Success)
			{
				buffer.IsLocalOnly = false;
				buffer.StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Wrote {0} byte(s) at 0x{1:X} to the debuggee ({2})."), result.Count, writeAddress, result.Source);
			}
			else
			{
				buffer.IsLocalOnly = true;
				buffer.StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Edited local buffer; live memory write failed: {0}"), result.Error);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			if (!_disposed)
			{
				buffer.IsLocalOnly = true;
				buffer.StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Edited local buffer; live memory write failed: {0}"), ex.Message);
			}
		}
		if (ReferenceEquals(buffer, ActiveMemoryWindow))
		{
			OnPropertyChanged(nameof(MemoryStatusText));
			OnPropertyChanged(nameof(MemoryIsLocalOnly));
		}
	}

	public bool HasMemoryDocument => ActiveMemoryWindow.HasDocument;
	public bool IsMemoryEmpty => !ActiveMemoryWindow.HasDocument;
	public bool MemoryIsLocalOnly => ActiveMemoryWindow.IsLocalOnly;

	public string MemoryStatusText
	{
		get => ActiveMemoryWindow.StatusText;
		private set
		{
			if (!string.Equals(ActiveMemoryWindow.StatusText, value ?? "", StringComparison.Ordinal))
			{
				ActiveMemoryWindow.StatusText = value ?? "";
				OnPropertyChanged();
			}
		}
	}

	public string MemoryErrorText
	{
		get => ActiveMemoryWindow.ErrorText;
		private set
		{
			if (!string.Equals(ActiveMemoryWindow.ErrorText, value ?? "", StringComparison.Ordinal))
			{
				ActiveMemoryWindow.ErrorText = value ?? "";
				OnPropertyChanged();
				OnPropertyChanged(nameof(HasMemoryError));
			}
		}
	}

	public bool HasMemoryError => ActiveMemoryWindow.HasError;

	public string MemorySourceText
	{
		get => ActiveMemoryWindow.SourceText;
		private set
		{
			if (!string.Equals(ActiveMemoryWindow.SourceText, value ?? "", StringComparison.Ordinal))
			{
				ActiveMemoryWindow.SourceText = value ?? "";
				OnPropertyChanged();
			}
		}
	}

	public event EventHandler<long>? MemorySearchMatchRequested;
	public int MemorySearchMatchLength { get; private set; }

	public string MemoryFindText
	{
		get => _memoryFindText;
		set
		{
			if (SetProperty(ref _memoryFindText, value ?? ""))
			{
				_memoryFindNextCommand.RaiseCanExecuteChanged();
				_memoryFindPreviousCommand.RaiseCanExecuteChanged();
			}
		}
	}

	public string MemorySearchStatus
	{
		get => _memorySearchStatus;
		private set => SetProperty(ref _memorySearchStatus, value ?? "");
	}

	public int MemoryBytesPerRow => _main.SettingsService?.Current.DebuggerMemoryBytesPerRow ?? _main.DebuggerMemoryBytesPerRow;
	public bool MemoryShowAscii => _main.SettingsService?.Current.DebuggerMemoryShowAscii ?? _main.DebuggerMemoryShowAscii;
	public bool MemoryLowerCaseHex => _main.SettingsService?.Current.DebuggerMemoryLowerCaseHex ?? _main.DebuggerMemoryLowerCaseHex;
	public string MemoryFontFamily => _main.SettingsService?.Current.DebuggerMemoryFontFamily ?? _main.DebuggerMemoryFontFamily;
	public double MemoryFontSize => _main.SettingsService?.Current.DebuggerMemoryFontSize ?? _main.DebuggerMemoryFontSize;
	public int MemoryGroupSize => _main.SettingsService?.Current.DebuggerMemoryGroupSize ?? _main.DebuggerMemoryGroupSize;

	public ICommand MemorySelectWindowCommand => _memorySelectWindowCommand;
	public ICommand MemoryFindNextCommand => _memoryFindNextCommand;
	public ICommand MemoryFindPreviousCommand => _memoryFindPreviousCommand;

	public ObservableCollection<MemoryModuleItemViewModel> MemoryModules { get; } = new();

	public MemoryModuleItemViewModel? SelectedMemoryModule
	{
		get => _selectedMemoryModule;
		set
		{
			if (SetProperty(ref _selectedMemoryModule, value) && value is not null)
				MemoryAddressText = value.AddressText;
		}
	}

	public string MemoryModulesStatusText
	{
		get => _memoryModulesStatusText;
		private set => SetProperty(ref _memoryModulesStatusText, value ?? "");
	}

	public string DisassemblyAddressText
	{
		get => _disassemblyAddressText;
		set => SetProperty(ref _disassemblyAddressText, value ?? "");
	}

	public string DisassemblySourceText
	{
		get => _disassemblySourceText;
		private set => SetProperty(ref _disassemblySourceText, value ?? "");
	}

	public string DisassemblyStatusText
	{
		get => _disassemblyStatusText;
		private set
		{
			if (!SetProperty(ref _disassemblyStatusText, value ?? ""))
				return;
			OnPropertyChanged(nameof(HasDisassemblyStatus));
		}
	}

	public bool HasDisassemblyStatus => !string.IsNullOrEmpty(_disassemblyStatusText);
	public bool DisassemblyIsError
	{
		get => _disassemblyIsError;
		private set => SetProperty(ref _disassemblyIsError, value);
	}
	public bool DisassemblyIsManagedIL
	{
		get => _disassemblyIsManagedIL;
		private set
		{
			if (SetProperty(ref _disassemblyIsManagedIL, value))
				OnPropertyChanged(nameof(DisassemblyManagedILNote));
		}
	}
	public string DisassemblyManagedILNote => DisassemblyIsManagedIL
		? Localization.T("IL (managed) — managed IL disassembly, not native machine code.")
		: "";
	public ObservableCollection<DisassemblyLineViewModel> DisassemblyLines { get; } = new();
	public bool DisassemblyShowAddressColumn => _disassemblyShowAddressColumn;
	public bool DisassemblyShowBytesColumn => _disassemblyShowBytesColumn;
	public bool IsDisassemblyEmpty => DisassemblyLines.Count == 0;
	public bool HasDisassemblyLines => DisassemblyLines.Count > 0;
	public string DisassemblyCountText => DisassemblyLines.Count == 1 ? Localization.T("1 line") : string.Format(CultureInfo.CurrentCulture, Localization.T("{0} lines"), DisassemblyLines.Count);

	public bool CanShowInMemory(VariableNodeViewModel? node) =>
		node is { IsScope: false, IsPlaceholder: false } &&
		TryParseAddress(node.MemoryReference, out ulong address) && address != 0;

	public bool CanMakeObjectIdForSelected => CanMakeObjectId(_selectedVariable);
	public bool CanDeleteObjectIdForSelected => CanDeleteObjectId(_selectedVariable);
	public int ObjectIdCount => _objectIds.Count;
	public bool HasObjectIds => _objectIds.Count > 0;

	public bool CanMakeObjectId(VariableNodeViewModel? node) =>
		node is { IsScope: false, IsPlaceholder: false } &&
		node.ObjectId is null &&
		_viewState == DebuggerViewState.Paused && _selectedFrame is not null &&
		(node.VariablesReference > 0 || !IsPrimitiveObjectIdType(node.Type));

	public bool CanDeleteObjectId(VariableNodeViewModel? node) =>
		node is { IsScope: false, IsPlaceholder: false } &&
		node.ObjectId is { } id && _objectIds.ContainsKey(id);

	private static bool IsPrimitiveObjectIdType(string? type)
	{
		if (string.IsNullOrWhiteSpace(type))
			return true;
		string t = type!.Trim();
		if (t.StartsWith("System.", StringComparison.Ordinal))
			t = t["System.".Length..];
		return t is "bool" or "Boolean" or "byte" or "Byte" or "sbyte" or "SByte" or "char" or "Char" or
			"short" or "Int16" or "ushort" or "UInt16" or "int" or "Int32" or "uint" or "UInt32" or
			"long" or "Int64" or "ulong" or "UInt64" or "float" or "Single" or "double" or "Double" or
			"decimal" or "Decimal" or "IntPtr" or "UIntPtr" or "nint" or "nuint" or "void" or "Void";
	}

	/// <summary>Creates a baseline-style object ID ($1, $2, ...) for a variable value.</summary>
	public Task<bool> MakeObjectIdAsync(VariableNodeViewModel? node)
	{
		if (_disposed || !CanMakeObjectId(node) || _selectedFrame is not { } frame)
			return Task.FromResult(false);
		uint id = _nextObjectId++;
		string path = string.IsNullOrWhiteSpace(node!.ExpressionPath) ? node.Name : node.ExpressionPath;
		_objectIds[id] = new DebugObjectIdEntry
		{
			Id = id,
			Expression = path,
			Path = path,
			Type = node.Type,
			Value = node.Value,
			MemoryReference = node.MemoryReference,
			VariablesReference = node.VariablesReference,
			FrameId = frame.Id,
			Service = _service,
		};
		foreach (var candidate in FlattenVariables(RootVariables))
		{
			if (string.Equals(candidate.ExpressionPath, path, StringComparison.Ordinal) &&
				string.Equals(candidate.Type, node.Type, StringComparison.Ordinal) &&
				!ReferenceEquals(candidate, node))
				candidate.SetObjectId(id);
		}
		node.SetObjectId(id);
		OnPropertyChanged(nameof(ObjectIdCount));
		OnPropertyChanged(nameof(HasObjectIds));
		OnPropertyChanged(nameof(CanMakeObjectIdForSelected));
		OnPropertyChanged(nameof(CanDeleteObjectIdForSelected));
		_makeObjectIdCommand?.RaiseCanExecuteChanged();
		_deleteObjectIdCommand?.RaiseCanExecuteChanged();
		SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Created object ID ${0} for {1}."), id, node.Name));
		AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Created object ID ${0} for {1}."), id, node.Name));
		return Task.FromResult(true);
	}

	public Task<bool> DeleteObjectIdAsync(VariableNodeViewModel? node)
	{
		if (_disposed || !CanDeleteObjectId(node))
			return Task.FromResult(false);
		uint id = node!.ObjectId!.Value;
		_objectIds.Remove(id);
		foreach (var candidate in FlattenVariables(RootVariables))
		{
			if (candidate.ObjectId == id)
				candidate.SetObjectId(null);
		}
		node.SetObjectId(null);
		OnPropertyChanged(nameof(ObjectIdCount));
		OnPropertyChanged(nameof(HasObjectIds));
		OnPropertyChanged(nameof(CanMakeObjectIdForSelected));
		OnPropertyChanged(nameof(CanDeleteObjectIdForSelected));
		_makeObjectIdCommand?.RaiseCanExecuteChanged();
		_deleteObjectIdCommand?.RaiseCanExecuteChanged();
		SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Deleted object ID ${0}."), id));
		AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Deleted object ID ${0}."), id));
		return Task.FromResult(true);
	}

	private void ApplyObjectIdToNode(VariableNodeViewModel node)
	{
		if (_objectIds.Count == 0 || _selectedFrame is not { } frame)
			return;
		foreach (var entry in _objectIds.Values)
		{
			if (entry.FrameId != frame.Id)
				continue;
			if (string.Equals(entry.Path, node.ExpressionPath, StringComparison.Ordinal) &&
				string.Equals(entry.Type, node.Type, StringComparison.Ordinal))
			{
				entry.Value = node.Value;
				entry.Type = node.Type;
				node.SetObjectId(entry.Id);
				return;
			}
		}
	}

	public bool CanShowSelectedVariableInMemory => CanShowInMemory(_selectedVariable);

	public bool CanSetNextStatement => SupportsSetNextStatement && _extendedService is not null && _viewState == DebuggerViewState.Paused &&
		_selectedFrame is not null && _selectedThread is not null && !string.IsNullOrWhiteSpace(_selectedFrame.SourcePath) && _selectedFrame.Line > 0;
	public bool CanUnwindToFrame => SupportsUnwindToFrame && _extendedService is not null && _viewState == DebuggerViewState.Paused &&
		_selectedFrame is not null && _selectedThread is not null;
	public bool CanEditAndContinue => SupportsEditAndContinue && _extendedService is not null && _viewState is DebuggerViewState.Paused or DebuggerViewState.Running;
	public string ReloadAllMethodBodiesSupportText => SupportsReloadAllMethodBodies
		? Localization.T("Reload All Method Bodies reloads all method bodies for the active module (or all loaded modules).")
		: Localization.T("Reload All Method Bodies is not supported by the current debug engine/session.");

	public static bool TryParseAddress(string? text, out ulong address)
	{
		address = 0;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		string value = text!.Trim();
		if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return ulong.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address) && address != 0;
		// DAP memoryReference/instructionPointerReference values are hexadecimal strings without a prefix.
		return ulong.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address) && address != 0;
	}

	public static bool TryParseByteCount(string? text, out int count)
	{
		count = 0;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		string value = text!.Trim();
		if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return int.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out count) && count > 0;
		return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) && count > 0;
	}

	private static string FormatExtendedError(string fallback, string? error, string? adapterError)
	{
		string message = string.IsNullOrWhiteSpace(error) ? fallback : error!;
		if (!string.IsNullOrWhiteSpace(adapterError) && !message.Contains(adapterError!, StringComparison.Ordinal))
			message += string.Format(CultureInfo.CurrentCulture, Localization.T(" (adapter error: {0})"), adapterError);
		return message;
	}

	private async Task EnsureMemoryPaneLoadedAsync()
	{
		if (_disposed || !ShowMemoryPane || _extendedService is null)
			return;
		if (MemoryModules.Count == 0)
			await RefreshMemoryModulesAsync().ConfigureAwait(true);
	}

	private void SetMemoryError(string message)
	{
		MemoryErrorText = message;
		MemoryStatusText = message;
		SetStatus(message, isError: true);
		AppendDebugLine($"Memory: {message}");
	}

	private void SetDisassemblyError(string message)
	{
		DisassemblyStatusText = message;
		DisassemblyIsError = true;
		SetStatus(message, isError: true);
		AppendDebugLine($"Disassembly: {message}");
	}

	public async Task<bool> ReadMemoryFromAddressBoxAsync()
	{
		if (!TryParseAddress(MemoryAddressText, out ulong address))
		{
			SetMemoryError(Localization.T("Enter a valid hexadecimal memory address (for example 0x7f... or 7ff...)."));
			return false;
		}
		if (!TryParseByteCount(MemoryReadCountText, out int count))
		{
			SetMemoryError(Localization.T("Enter a positive byte count (decimal, or 0x-prefixed hex)."));
			return false;
		}
		return await ReadMemoryAsync(address, count).ConfigureAwait(true);
	}

	public async Task<bool> ReadMemoryAsync(ulong address, int count)
	{
		if (_disposed)
			return false;
		var service = _extendedService;
		if (service is null)
		{
			string err = Localization.T("Memory reading is unavailable: the debugger service does not implement IDapExtendedDebuggerService.");
			SetMemoryError(err);
			return false;
		}
		if (address == 0)
		{
			SetMemoryError(Localization.T("Address 0x0 is not readable."));
			return false;
		}
		count = Math.Clamp(count, 1, 1024 * 1024);
		MemoryAddressText = "0x" + address.ToString("X", CultureInfo.InvariantCulture);
		MemoryStatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Reading {0} byte(s) at 0x{1:X}…"), count, address);
		try
		{
			var result = await service.ReadMemoryAsync(address, count, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return false;
			if (!result.Success)
			{
				string err = FormatExtendedError(
					string.Format(CultureInfo.CurrentCulture, Localization.T("Reading memory at 0x{0:X} failed."), address),
					result.Error,
					result.AdapterError);
				SetMemoryError(err);
				return false;
			}
			MemoryErrorText = "";
			string source = result.Source ?? Localization.T("Process memory");
			if (!string.IsNullOrWhiteSpace(result.AdapterError))
				MemorySourceText = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} (fallback; DAP readMemory error: {1})"), source, result.AdapterError);
			else
				MemorySourceText = source;
			var buffer = ActiveMemoryWindow;
			buffer.BaseAddress = address;
			buffer.IsLocalOnly = false;
			SetMemoryDocument(buffer, HexDocument.FromBytes(result.Bytes, string.Format(CultureInfo.CurrentCulture, Localization.T("Memory 0x{0:X}"), address)));
			MemoryStatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Read {0} byte(s) at 0x{1:X} from {2}."), result.Count, address, source);
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Memory: read {0} byte(s) at 0x{1:X} via {2}."), result.Count, address, source));
			AppendDebugLine($"Read {result.Count} byte(s) at 0x{address:X} via {source}" +
				(string.IsNullOrWhiteSpace(result.AdapterError) ? "" : $" (DAP readMemory error: {result.AdapterError})"));
			return true;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			if (!_disposed)
				SetMemoryError(string.Format(CultureInfo.CurrentCulture, Localization.T("Reading memory at 0x{0:X} failed: {1}"), address, ex.Message));
			return false;
		}
	}

	public async Task<bool> RefreshMemoryModulesAsync()
	{
		if (_disposed)
			return false;
		var service = _extendedService;
		if (service is null)
		{
			string err = Localization.T("Module ranges are unavailable: the debugger service does not implement IDapExtendedDebuggerService.");
			MemoryModulesStatusText = err;
			SetStatus(err, isError: true);
			return false;
		}
		try
		{
			var result = await service.GetModuleRangesAsync(_lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return false;
			if (!result.Success)
			{
				MemoryModulesStatusText = result.Error ?? Localization.T("Could not read module ranges.");
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Module ranges: {0}"), MemoryModulesStatusText), isError: true);
				AppendDebugLine($"Module ranges failed: {MemoryModulesStatusText}");
				return false;
			}
			MemoryModules.Clear();
			foreach (var module in result.Modules.OrderBy(m => m.BaseAddress))
				MemoryModules.Add(new MemoryModuleItemViewModel(module));
			MemoryModulesStatusText = MemoryModules.Count == 1
				? Localization.T("1 module range (ClrMD read-only attach)")
				: string.Format(CultureInfo.CurrentCulture, Localization.T("{0} module ranges (ClrMD read-only attach)"), MemoryModules.Count);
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
				MemoryModulesStatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Module ranges failed: {0}"), ex.Message);
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Module ranges: {0}"), ex.Message), isError: true);
			}
			return false;
		}
	}

	public async Task<bool> ShowWatchInMemoryAsync(WatchItemViewModel? watch)
	{
		if (_disposed || watch is null)
			return false;
		if (!watch.CanShowInMemory || !TryParseAddress(watch.MemoryReference, out ulong address))
		{
			SetStatusForUi(Localization.T("Show in Memory is unavailable for this watch: the result has no memory address (DAP memoryReference)."), isError: true);
			return false;
		}
		ShowMemoryPane = true;
		return await ShowMemoryWindowAsync(0, address, 256, watch.Expression).ConfigureAwait(true);
	}

	public async Task<bool> ShowInMemoryAsync(VariableNodeViewModel? node)
	{
		if (_disposed || node is null)
			return false;
		if (!CanShowInMemory(node))
		{
			string err = string.Format(CultureInfo.CurrentCulture, Localization.T("Show in Memory is unavailable for '{0}': the variable has no memory address (DAP memoryReference)."), node.Name);
			SetMemoryError(err);
			return false;
		}
		TryParseAddress(node.MemoryReference, out ulong address);
		ShowMemoryPane = true;
		MemoryAddressText = "0x" + address.ToString("X", CultureInfo.InvariantCulture);
		TryParseByteCount(MemoryReadCountText, out int count);
		if (count <= 0)
			count = 256;
		return await ReadMemoryAsync(address, count).ConfigureAwait(true);
	}

	public async Task<bool> ShowMemoryWindowAsync(int windowIndex, ulong address, int byteCount = 256, string? description = null)
	{
		if (_disposed)
			return false;
		ShowMemoryPane = true;
		ActiveMemoryIndex = Math.Clamp(windowIndex, 0, 3);
		var buffer = ActiveMemoryWindow;
		buffer.Description = description;
		buffer.AddressText = "0x" + address.ToString("X", CultureInfo.InvariantCulture);
		buffer.ReadCountText = Math.Max(1, byteCount).ToString(CultureInfo.InvariantCulture);
		OnPropertyChanged(nameof(MemoryAddressText));
		OnPropertyChanged(nameof(MemoryReadCountText));
		return await ReadMemoryAsync(address, Math.Max(1, byteCount)).ConfigureAwait(true);
	}

	/// <summary>Shows a module's base address in one of the four Memory windows.</summary>
	public Task<bool> ShowInModuleMemoryAsync(ulong address, string? moduleName = null, int? windowIndex = null, int byteCount = 256) =>
		ShowMemoryWindowAsync(windowIndex ?? _activeMemoryIndex, address, byteCount, moduleName is null ? null : string.Format(CultureInfo.CurrentCulture, Localization.T("Module {0}"), moduleName));

	public async Task<bool> ShowInMemoryInWindowAsync(VariableNodeViewModel? node, int windowIndex)
	{
		if (_disposed || node is null || !CanShowInMemory(node))
			return false;
		TryParseAddress(node.MemoryReference, out ulong address);
		TryParseByteCount(MemoryReadCountText, out int count);
		if (count <= 0)
			count = 256;
		return await ShowMemoryWindowAsync(windowIndex, address, count, node.Name).ConfigureAwait(true);
	}

	public long FindMemoryNext(bool forward = true)
	{
		var document = ActiveMemoryWindow.Document;
		if (document is null)
			return -1;
		byte[]? pattern = ParseMemorySearchPattern(MemoryFindText);
		if (pattern is null || pattern.Length == 0)
		{
			MemorySearchStatus = Localization.T("Enter hexadecimal bytes (for example 4D 5A) or text to find.");
			return -1;
		}
		long start = forward
			? (ActiveMemoryWindow.LastSearchOffset >= 0 ? ActiveMemoryWindow.LastSearchOffset + 1 : 0)
			: (ActiveMemoryWindow.LastSearchOffset >= 0 ? ActiveMemoryWindow.LastSearchOffset - 1 : document.ByteCount - 1);
		long found = document.Find(pattern, start, forward, wrap: true);
		if (found < 0 && ActiveMemoryWindow.LastSearchOffset >= 0)
			found = document.Find(pattern, forward ? 0 : document.ByteCount - 1, forward, wrap: false);
		if (found < 0)
		{
			MemorySearchStatus = string.Format(CultureInfo.CurrentCulture, Localization.T("Pattern not found in {0}."), ActiveMemoryWindow.Title);
			return -1;
		}
		ActiveMemoryWindow.LastSearchOffset = found;
		MemorySearchMatchLength = pattern.Length;
		MemorySearchStatus = string.Format(CultureInfo.CurrentCulture, Localization.T("Found at offset 0x{0:X} (address 0x{1:X})."), found, ActiveMemoryWindow.BaseAddress + (ulong)found);
		MemorySearchMatchRequested?.Invoke(this, found);
		return found;
	}

	private static byte[]? ParseMemorySearchPattern(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
			return null;
		string value = text!.Trim();
		// Try hex byte list first: "4D 5A", "0x4d 0x5a", "4d5a".
		string compact = value.Replace("0x", "", StringComparison.OrdinalIgnoreCase).Replace(" ", "").Replace(",", "").Replace("-", "");
		if (compact.Length > 0 && compact.Length % 2 == 0 && compact.All(Uri.IsHexDigit))
		{
			try
			{
				var bytes = new byte[compact.Length / 2];
				for (int i = 0; i < bytes.Length; i++)
					bytes[i] = Convert.ToByte(compact.Substring(i * 2, 2), 16);
				return bytes;
			}
			catch
			{
			}
		}
		return System.Text.Encoding.UTF8.GetBytes(text);
	}

	public async Task<bool> SaveMemoryToFileAsync(string path)
	{
		var document = ActiveMemoryWindow.Document;
		if (document is null || string.IsNullOrWhiteSpace(path))
			return false;
		try
		{
			await File.WriteAllBytesAsync(path, document.Bytes).ConfigureAwait(true);
			document.Path = Path.GetFullPath(path);
			document.Title = Path.GetFileName(path);
			MemoryStatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Saved {0} byte(s) to {1}."), document.ByteCount, path);
			return true;
		}
		catch (Exception ex)
		{
			MemoryStatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Save failed: {0}"), ex.Message);
			return false;
		}
	}

	private void SaveMemoryStateForProcess(DebugProcessSessionViewModel? process)
	{
		if (process is null)
			return;
		var state = process.MemoryState;
		state.ActiveIndex = _activeMemoryIndex;
		for (int i = 0; i < _memoryWindows.Count && i < state.Buffers.Length; i++)
		{
			var buffer = _memoryWindows[i];
			byte[]? bytes = null;
			try { bytes = buffer.Document?.Bytes; } catch { }
			state.Buffers[i] = new MemoryBufferSnapshot
			{
				AddressText = buffer.AddressText,
				ReadCountText = buffer.ReadCountText,
				Bytes = bytes is null ? null : (byte[])bytes.Clone(),
				BaseAddress = buffer.BaseAddress,
				StatusText = buffer.StatusText,
				ErrorText = buffer.ErrorText,
				SourceText = buffer.SourceText,
				IsLocalOnly = buffer.IsLocalOnly,
			};
		}
		state.Initialized = true;
	}

	private void LoadMemoryStateForProcess(DebugProcessSessionViewModel entry)
	{
		var state = entry.MemoryState;
		if (!state.Initialized)
		{
			state.ActiveIndex = 0;
			state.Initialized = true;
			foreach (var buffer in _memoryWindows)
			{
				buffer.AddressText = "";
				buffer.ReadCountText = "256";
				buffer.BaseAddress = 0;
				buffer.StatusText = "";
				buffer.ErrorText = "";
				buffer.SourceText = "";
				buffer.IsLocalOnly = false;
				SetMemoryDocument(buffer, null);
			}
			_activeMemoryIndex = 0;
			for (int i = 0; i < _memoryWindows.Count; i++)
				_memoryWindows[i].IsActive = i == 0;
			RaiseActiveMemoryPropertiesChanged();
			return;
		}
		_activeMemoryIndex = Math.Clamp(state.ActiveIndex, 0, 3);
		for (int i = 0; i < _memoryWindows.Count && i < state.Buffers.Length; i++)
		{
			var buffer = _memoryWindows[i];
			var snapshot = state.Buffers[i];
			buffer.AddressText = snapshot?.AddressText ?? "";
			buffer.ReadCountText = snapshot?.ReadCountText ?? "256";
			buffer.BaseAddress = snapshot?.BaseAddress ?? 0;
			buffer.StatusText = snapshot?.StatusText ?? "";
			buffer.ErrorText = snapshot?.ErrorText ?? "";
			buffer.SourceText = snapshot?.SourceText ?? "";
			buffer.IsLocalOnly = snapshot?.IsLocalOnly ?? false;
			buffer.LastSearchOffset = -1;
			HexDocument? document = null;
			if (snapshot?.Bytes is { Length: > 0 } bytes)
				document = HexDocument.FromBytes((byte[])bytes.Clone(), string.Format(CultureInfo.CurrentCulture, Localization.T("Memory 0x{0:X}"), buffer.BaseAddress));
			SetMemoryDocument(buffer, document);
			buffer.IsActive = i == _activeMemoryIndex;
		}
		RaiseActiveMemoryPropertiesChanged();
	}

	private void ConfigureHexBackgroundFromSettings()
	{
		var settings = _main.SettingsService?.Current;
		if (settings is null)
			return;
		BackgroundImageService.Configure(settings);
	}

	private void OnMainWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		switch (e.PropertyName)
		{
			case nameof(MainWindowViewModel.DebuggerMemoryBytesPerRow):
			case nameof(MainWindowViewModel.DebuggerMemoryShowAscii):
			case nameof(MainWindowViewModel.DebuggerMemoryLowerCaseHex):
			case nameof(MainWindowViewModel.DebuggerMemoryFontFamily):
			case nameof(MainWindowViewModel.DebuggerMemoryFontSize):
			case nameof(MainWindowViewModel.DebuggerMemoryGroupSize):
				OnPropertyChanged(nameof(MemoryBytesPerRow));
				OnPropertyChanged(nameof(MemoryShowAscii));
				OnPropertyChanged(nameof(MemoryLowerCaseHex));
				OnPropertyChanged(nameof(MemoryFontFamily));
				OnPropertyChanged(nameof(MemoryFontSize));
				OnPropertyChanged(nameof(MemoryGroupSize));
				ConfigureHexBackgroundFromSettings();
				break;
			case nameof(MainWindowViewModel.DebuggerWindowOptions):
				ApplyDebuggerOptions(_main.DebuggerWindowOptions);
				break;
		}
	}

	/// <summary>
	/// Applies changed debugger settings to this open window live (value formatting, call stack
	/// display, evaluator language, output categories, exception handling, memory background).
	/// Launch-time engine flags are stored for the next session launch.
	/// </summary>
	public void ApplyDebuggerOptions(DebuggerWindowOptions options)
	{
		if (_disposed || options is null)
			return;
		_options = options;
		var next = options.Settings;
		if (next is null)
			return;
		bool previousSuppress = _suppressPersist;
		_suppressPersist = true;
		try
		{
			string normalizedLanguage = NormalizeEvaluatorLanguage(next.EvaluatorLanguage);
			_debuggerSettings = next with
			{
				EvaluatorLanguage = normalizedLanguage,
				RuntimeLanguage = string.IsNullOrWhiteSpace(next.RuntimeLanguage)
					? (string.IsNullOrWhiteSpace(_main.SettingsService?.Current.DebuggerRuntimeSelection) ? ".NET" : _main.SettingsService!.Current.DebuggerRuntimeSelection)
					: next.RuntimeLanguage,
			};

			if (_stopAtEntry == _lastStopAtEntryDefault && _lastStopAtEntryDefault != options.StopAtEntryDefault)
			{
				_stopAtEntry = options.StopAtEntryDefault;
				OnPropertyChanged(nameof(StopAtEntry));
			}
			_lastStopAtEntryDefault = options.StopAtEntryDefault;

			if (!string.Equals(_selectedEvaluatorLanguage, normalizedLanguage, StringComparison.Ordinal))
			{
				_selectedEvaluatorLanguage = normalizedLanguage;
				OnPropertyChanged(nameof(SelectedEvaluatorLanguage));
			}
			OnPropertyChanged(nameof(EvaluatorLanguageIsCSharp));
			OnPropertyChanged(nameof(EvaluatorLanguageIsVisualBasic));

			_callStackDisplayOptions = new DebugCallStackDisplayOptions(
				_debuggerSettings.CallStackShowModuleNames,
				_debuggerSettings.CallStackShowParameterTypes,
				_debuggerSettings.CallStackShowParameterNames,
				_debuggerSettings.CallStackShowParameterValues,
				_debuggerSettings.CallStackShowDeclaringType,
				_debuggerSettings.CallStackShowNamespace,
				_debuggerSettings.CallStackShowReturnType,
				_debuggerSettings.CallStackShowTokens,
				_debuggerSettings.CallStackShowIntrinsicKeywords,
				_debuggerSettings.CallStackShowFunctionOffset,
				_debuggerSettings.UseHexadecimal,
				_debuggerSettings.UseDigitSeparators,
				_debuggerSettings.CallStackLanguage);
			foreach (var frame in StackFrames)
				frame.SetDisplayFormatter(f => FormatStackFrame(f, _callStackDisplayOptions));
			OnPropertyChanged(nameof(CallStackDisplayOptions));
			foreach (string name in new[]
			{
				nameof(CallStackShowModuleNames), nameof(CallStackShowParameterTypes), nameof(CallStackShowParameterNames),
				nameof(CallStackShowParameterValues), nameof(CallStackShowDeclaringType), nameof(CallStackShowNamespace),
				nameof(CallStackShowReturnType), nameof(CallStackShowTokens), nameof(CallStackShowIntrinsicKeywords),
				nameof(CallStackShowFunctionOffset), nameof(CallStackLanguage), nameof(CallStackLanguageIsCSharp),
				nameof(CallStackLanguageIsVisualBasic), nameof(CallStackLanguageIsIL),
			})
				OnPropertyChanged(name);

			ApplyOutputCategories(options.OutputCategories ?? _debuggerSettings.OutputCategories ?? new DebuggerOutputCategoryOptions());

			if (ExceptionSettings.IgnoreUnhandledExceptions != _debuggerSettings.IgnoreUnhandledExceptions)
			{
				ExceptionSettings.IgnoreUnhandledExceptions = _debuggerSettings.IgnoreUnhandledExceptions;
				_ = ApplyExceptionSettingsAsync();
			}

			foreach (var node in FlattenVariables(RootVariables))
				node.NotifyFormattingChanged();
			foreach (var watch in _watchLists.SelectMany(l => l).Concat(Autos))
				watch.NotifyResultFormattingChanged();
			foreach (var field in StaticFields)
				field.NotifyFormattingChanged();
			ReformatEvaluateResult();

			OnPropertyChanged(nameof(Settings));
			OnPropertyChanged(nameof(SyntaxHighlight));
			OnPropertyChanged(nameof(HideDeprecatedError));
			OnPropertyChanged(nameof(ShowOnlyPublicMembers));
			OnPropertyChanged(nameof(ShowRawLocals));
			OnPropertyChanged(nameof(FullString));
			OnPropertyChanged(nameof(ShowRawStructureOfObjects));
			OnPropertyChanged(nameof(UseHexDisplay));
			OnPropertyChanged(nameof(UseDigitSeparatorsDisplay));
			ConfigureHexBackgroundFromSettings();
		}
		finally
		{
			_suppressPersist = previousSuppress;
		}
		RebuildOutput();
	}

	private static string NormalizeEvaluatorLanguage(string? value) =>
		string.Equals(value, "Visual Basic", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "VB", StringComparison.OrdinalIgnoreCase)
			? "Visual Basic"
			: "C#";

	private void ApplyOutputCategories(DebuggerOutputCategoryOptions categories)
	{
		_showProgramStdout = categories.ShowProgramStdout;
		_showProgramStderr = categories.ShowProgramStderr;
		_showDebuggerMessages = categories.ShowDebuggerMessages;
		_showModuleEvents = categories.ShowModuleEvents;
		_showThreadEvents = categories.ShowThreadEvents;
		_showProcessEvents = categories.ShowProcessEvents;
		_showExceptionEvents = categories.ShowExceptionEvents;
		_showModuleLoadEvents = categories.ShowModuleLoadEvents;
		_showModuleUnloadEvents = categories.ShowModuleUnloadEvents;
		_showStepFilteringMessages = categories.ShowStepFilteringMessages;
		_showMdaMessages = categories.ShowMdaMessages;
		_showProcessExitEvents = categories.ShowProcessExitEvents;
		_showThreadExitEvents = categories.ShowThreadExitEvents;
		foreach (string name in new[]
		{
			nameof(ShowProgramStdout), nameof(ShowProgramStderr), nameof(ShowDebuggerMessages), nameof(ShowModuleEvents),
			nameof(ShowThreadEvents), nameof(ShowProcessEvents), nameof(ShowExceptionEvents), nameof(ShowModuleLoadEvents),
			nameof(ShowModuleUnloadEvents), nameof(ShowStepFilteringMessages), nameof(ShowMdaMessages),
			nameof(ShowProcessExitEvents), nameof(ShowThreadExitEvents),
		})
			OnPropertyChanged(name);
	}

	public async Task<bool> DisassembleFromAddressBoxAsync()
	{
		if (!TryParseAddress(DisassemblyAddressText, out ulong address))
		{
			SetDisassemblyError(Localization.T("Enter a valid hexadecimal address to disassemble (for example 0x7f... or 7ff...)."));
			return false;
		}
		_disassemblyFollowFrame = false;
		return await DisassembleAtAsync(address, 48).ConfigureAwait(true);
	}

	public async Task<bool> DisassembleAtAsync(ulong address, int instructionCount = 48, string? pointerSource = null)
	{
		if (_disposed)
			return false;
		var service = _extendedService;
		if (service is null)
		{
			SetDisassemblyError(Localization.T("Disassembly is unavailable: the debugger service does not implement IDapExtendedDebuggerService."));
			return false;
		}
		if (address == 0)
		{
			SetDisassemblyError(Localization.T("Address 0x0 cannot be disassembled."));
			return false;
		}
		instructionCount = Math.Clamp(instructionCount, 1, 512);
		DisassemblyStatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Disassembling at 0x{0:X}…"), address);
		try
		{
			var result = await service.DisassembleAsync(address, instructionCount, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return false;
			if (!result.Success)
			{
				string err = FormatExtendedError(
					string.Format(CultureInfo.CurrentCulture, Localization.T("Disassembling at 0x{0:X} failed."), address),
					result.Error,
					result.AdapterError);
				SetDisassemblyError(err);
				return false;
			}
			DisassemblyAddressText = "0x" + address.ToString("X", CultureInfo.InvariantCulture);
			_disassemblySettingsRefreshGeneration++;
			_lastDisassemblyAddress = address;
			_lastDisassemblyInstructionCount = instructionCount;
			_lastDisassemblyManagedIlText = null;
			_lastDisassemblyInputs = result.Instructions.Select(ToDisassemblyInput).ToList();
			_disassemblyIsNative = true;
			SetDisassemblyRows(DisassemblyPresentation.Build(_lastDisassemblyInputs, DisassemblerSettingsStore.Current), DisassemblerSettingsStore.Current);
			DisassemblyIsManagedIL = false;
			string source = result.Source ?? Localization.T("Native disassembly");
			if (!string.IsNullOrWhiteSpace(result.AdapterError))
				DisassemblySourceText = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} (fallback; DAP disassemble error: {1})"), source, result.AdapterError);
			else
				DisassemblySourceText = source;
			DisassemblyIsError = false;
			string ptrNote = string.IsNullOrWhiteSpace(pointerSource) ? "" : string.Format(CultureInfo.CurrentCulture, Localization.T(" from {0}"), pointerSource);
			DisassemblyStatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Disassembled {0} instruction(s) at 0x{1:X}{2} via {3}."), result.Instructions.Count, address, ptrNote, source);
			OnPropertyChanged(nameof(IsDisassemblyEmpty));
			OnPropertyChanged(nameof(HasDisassemblyLines));
			OnPropertyChanged(nameof(DisassemblyCountText));
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Disassembly: {0} instruction(s) at 0x{1:X} via {2}."), result.Instructions.Count, address, source));
			AppendDebugLine($"Disassembled {result.Instructions.Count} instruction(s) at 0x{address:X} via {source}" +
				(string.IsNullOrWhiteSpace(result.AdapterError) ? "" : $" (DAP disassemble error: {result.AdapterError})"));
			return true;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			if (!_disposed)
				SetDisassemblyError(string.Format(CultureInfo.CurrentCulture, Localization.T("Disassembling at 0x{0:X} failed: {1}"), address, ex.Message));
			return false;
		}
	}

	public async Task<bool> ShowDisassemblyForCurrentFrameAsync()
	{
		if (_disposed)
			return false;
		_disassemblyFollowFrame = true;
		if (_viewState != DebuggerViewState.Paused)
		{
			SetDisassemblyError(Localization.T("Wait until the debuggee is paused to disassemble the current frame."));
			return false;
		}
		if (_selectedFrame is not { } frame)
		{
			SetDisassemblyError(Localization.T("No application stack frame is selected."));
			return false;
		}
		var service = _extendedService;
		if (service is null)
		{
			SetDisassemblyError(Localization.T("Disassembly is unavailable: the debugger service does not implement IDapExtendedDebuggerService."));
			return false;
		}
		int threadId = _selectedThread?.Id ?? 0;
		int frameIndex = Math.Max(0, StackFrames.IndexOf(frame));
		DisassemblyStatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Resolving instruction pointer for {0}…"), frame.FunctionName);
		DebugInstructionPointerResult ip;
		try
		{
			ip = await service.ResolveInstructionPointerAsync(threadId, frameIndex, frame.Frame, _lifetimeCts.Token).ConfigureAwait(true);
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			ip = new DebugInstructionPointerResult(false, 0, Localization.T("instruction pointer"), ex.Message);
		}
		if (_disposed)
			return false;
		if (ip.Success && ip.Address != 0)
		{
			bool ok = await DisassembleAtAsync(ip.Address, 48, ip.Source).ConfigureAwait(true);
			if (!ok && !_disposed)
			{
				// Native disassembly failed (for example an unsupported architecture or unreadable
				// page); fall through to managed IL so the pane still shows real disassembly.
			}
			else if (ok)
			{
				DisassemblyStatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Native disassembly at 0x{0:X} ({1}) for {2}."), ip.Address, ip.Source ?? Localization.T("instruction pointer"), frame.FunctionName);
				return true;
			}
		}

		// No native instruction pointer (or native decode failed): show managed IL disassembly,
		// always clearly labelled "IL (managed)" and only when the Show IL code option is enabled.
		string nativeReason = ip.Error ?? (ip.Address == 0 ? Localization.T("the adapter and stack walk returned no instruction pointer") : Localization.T("native disassembly failed"));
		var displaySettings = DisassemblerSettingsStore.Current;
		if (!displaySettings.ShowILCode)
		{
			SetDisassemblyError(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not show disassembly for {0}: native instruction pointer unavailable ({1}); managed IL disassembly is disabled (Show IL code is off)."), frame.FunctionName, nativeReason));
			return false;
		}
		var (ilText, ilError) = await TryBuildManagedIlForFrameAsync(frame).ConfigureAwait(true);
		if (_disposed)
			return false;
		if (ilText is null)
		{
			string err = string.Format(CultureInfo.CurrentCulture, Localization.T("Could not show disassembly for {0}: native instruction pointer unavailable ({1}); managed IL disassembly failed ({2})."), frame.FunctionName, nativeReason, ilError);
			SetDisassemblyError(err);
			return false;
		}
		_disassemblySettingsRefreshGeneration++;
		_disassemblyIsNative = false;
		_lastDisassemblyInputs = null;
		_lastDisassemblyManagedIlText = ilText;
		SetDisassemblyRows(DisassemblyPresentation.BuildManagedIL(ilText, displaySettings), displaySettings);
		DisassemblySourceText = Localization.T("IL (managed)");
		DisassemblyIsManagedIL = true;
		DisassemblyIsError = false;
		DisassemblyStatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Native instruction pointer unavailable ({0}); showing IL (managed) disassembly for {1}."), nativeReason, frame.FunctionName);
		OnPropertyChanged(nameof(IsDisassemblyEmpty));
		OnPropertyChanged(nameof(HasDisassemblyLines));
		OnPropertyChanged(nameof(DisassemblyCountText));
		SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Disassembly: showing IL (managed) for {0} (native IP unavailable: {1})."), frame.FunctionName, nativeReason));
		AppendDebugLine($"Disassembly fallback: IL (managed) for {frame.FunctionName}; native IP unavailable ({nativeReason})");
		return true;
	}

	private static DisassemblyInput ToDisassemblyInput(DebugDisassemblyInstruction instruction) =>
		new(instruction.Address, instruction.Instruction ?? "", instruction.Bytes, instruction.Symbol, instruction.Location);

	private void SetDisassemblyRows(IReadOnlyList<DisassemblyRow> rows, DisassemblerSettings settings)
	{
		DisassemblyLines.Clear();
		foreach (var row in rows)
			DisassemblyLines.Add(new DisassemblyLineViewModel(row));
		if (_disassemblyShowAddressColumn != settings.ShowInstructionAddress)
		{
			_disassemblyShowAddressColumn = settings.ShowInstructionAddress;
			OnPropertyChanged(nameof(DisassemblyShowAddressColumn));
		}
		if (_disassemblyShowBytesColumn != settings.ShowInstructionBytes)
		{
			_disassemblyShowBytesColumn = settings.ShowInstructionBytes;
			OnPropertyChanged(nameof(DisassemblyShowBytesColumn));
		}
		OnPropertyChanged(nameof(IsDisassemblyEmpty));
		OnPropertyChanged(nameof(HasDisassemblyLines));
		OnPropertyChanged(nameof(DisassemblyCountText));
	}

	private void OnDisassemblerSettingsChanged(object? sender, DisassemblerSettings settings)
	{
		if (_disposed)
			return;
		void Apply()
		{
			if (_disposed)
				return;
			if (_lastDisassemblyManagedIlText is { } ilText)
			{
				SetDisassemblyRows(DisassemblyPresentation.BuildManagedIL(ilText, settings), settings);
			}
			else if (_lastDisassemblyInputs is { Count: > 0 } inputs)
			{
				SetDisassemblyRows(DisassemblyPresentation.Build(inputs, settings), settings);
			}
			else
			{
				if (_disassemblyShowAddressColumn != settings.ShowInstructionAddress)
				{
					_disassemblyShowAddressColumn = settings.ShowInstructionAddress;
					OnPropertyChanged(nameof(DisassemblyShowAddressColumn));
				}
				if (_disassemblyShowBytesColumn != settings.ShowInstructionBytes)
				{
					_disassemblyShowBytesColumn = settings.ShowInstructionBytes;
					OnPropertyChanged(nameof(DisassemblyShowBytesColumn));
				}
			}
			if (_disassemblyIsNative && _lastDisassemblyAddress != 0 && _extendedService is { } service)
			{
				int generation = ++_disassemblySettingsRefreshGeneration;
				_ = RefreshNativeDisassemblyForSettingsAsync(service, _lastDisassemblyAddress, _lastDisassemblyInstructionCount, generation);
			}
		}
		if (Dispatcher.UIThread.CheckAccess())
			Apply();
		else
			Dispatcher.UIThread.Post(Apply);
	}

	private async Task RefreshNativeDisassemblyForSettingsAsync(IDapExtendedDebuggerService service, ulong address, int instructionCount, int generation)
	{
		try
		{
			var result = await service.DisassembleAsync(address, instructionCount, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed || generation != _disassemblySettingsRefreshGeneration || !_disassemblyIsNative || _lastDisassemblyAddress != address || !result.Success)
				return;
			var settings = DisassemblerSettingsStore.Current;
			_lastDisassemblyInputs = result.Instructions.Select(ToDisassemblyInput).ToList();
			SetDisassemblyRows(DisassemblyPresentation.Build(_lastDisassemblyInputs, settings), settings);
		}
		catch (OperationCanceledException)
		{
		}
		catch
		{
			// A background re-format request must not overwrite the rows the user already sees.
		}
	}

	private async Task<(string? Text, string? Error)> TryBuildManagedIlForFrameAsync(StackFrameItemViewModel frame)
	{
		string? moduleName = frame.ModuleName;
		string? sourceDir = null;
		try
		{
			if (!string.IsNullOrWhiteSpace(frame.SourcePath))
				sourceDir = Path.GetDirectoryName(frame.SourcePath);
		}
		catch
		{
			sourceDir = null;
		}
		var assemblies = _main.Workspace.Assemblies;
		LoadedAssembly? assembly = null;
		if (!string.IsNullOrWhiteSpace(moduleName))
		{
			assembly = assemblies.FirstOrDefault(a =>
				string.Equals(a.ModuleName, moduleName, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(a.FileName, moduleName, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(a.Name, moduleName, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(Path.GetFileNameWithoutExtension(a.FileName), moduleName, StringComparison.OrdinalIgnoreCase));
		}
		if (assembly is null && !string.IsNullOrWhiteSpace(sourceDir))
		{
			assembly = assemblies.FirstOrDefault(a =>
				PathComparer.Equals(Path.GetFullPath(a.Directory), Path.GetFullPath(sourceDir!)));
		}
		if (assembly is null)
			return (null, string.Format(CultureInfo.CurrentCulture, Localization.T("the frame module '{0}' is not loaded in the workspace"), moduleName));

		var (typeName, methodName) = ParseFrameMethodName(frame.Frame.FunctionName);
		if (string.IsNullOrEmpty(methodName))
			return (null, string.Format(CultureInfo.CurrentCulture, Localization.T("could not parse method name from '{0}'"), frame.Frame.FunctionName));
		dnlib.DotNet.MethodDef? method = null;
		foreach (var type in assembly.AllTypeDefs)
		{
			foreach (var candidate in type.Methods)
			{
				if (candidate.Body is null)
					continue;
				if (!string.Equals(candidate.Name?.String, methodName, StringComparison.Ordinal) &&
					!string.Equals(candidate.Name?.String, methodName.TrimStart('.', ':'), StringComparison.Ordinal))
					continue;
				if (!string.IsNullOrEmpty(typeName))
				{
					string full = type.FullName.Replace('/', '.').Replace('+', '.');
					string normalized = StripGenericArgs(typeName);
					string normalizedFull = StripGenericArgs(full);
					if (!normalizedFull.EndsWith(normalized, StringComparison.Ordinal) &&
						!normalized.EndsWith(normalizedFull, StringComparison.Ordinal))
						continue;
				}
				method = candidate;
				break;
			}
			if (method is not null)
				break;
		}
		if (method is null)
			return (null, string.Format(CultureInfo.CurrentCulture, Localization.T("method '{0}' was not found in '{1}'"), frame.FunctionName, assembly.ModuleName));
		int token = unchecked((int)method.MDToken.Raw);
		try
		{
			var result = await Task.Run(() => _main.Workspace.Decompiler.Decompile(
				assembly, token, DecompilerLanguage.IL, _lifetimeCts.Token), _lifetimeCts.Token).ConfigureAwait(true);
			if (string.IsNullOrWhiteSpace(result.Text))
				return (null, result.Error ?? Localization.T("the IL decompiler returned no text"));
			return (result.Text, null);
		}
		catch (OperationCanceledException)
		{
			return (null, Localization.T("cancelled"));
		}
		catch (Exception ex)
		{
			return (null, ex.Message);
		}
	}

	private static (string? TypeName, string MethodName) ParseFrameMethodName(string? functionName)
	{
		string text = (functionName ?? "").Trim();
		if (text.Length == 0)
			return (null, "");
		int paren = text.IndexOf('(');
		if (paren >= 0)
			text = text[..paren].Trim();
		if (text.Length == 0)
			return (null, "");
		int space = text.LastIndexOf(' ');
		if (space >= 0)
			text = text[(space + 1)..].Trim();
		if (text.EndsWith("..ctor", StringComparison.Ordinal))
			return (StripGenericArgs(text[..^6].TrimEnd('.')), ".ctor");
		if (text.EndsWith("..cctor", StringComparison.Ordinal))
			return (StripGenericArgs(text[..^7].TrimEnd('.')), ".cctor");
		int lastDot = text.LastIndexOf('.');
		if (lastDot < 0)
			text = text.Replace("::", ".", StringComparison.Ordinal);
		lastDot = text.LastIndexOf('.');
		string methodName = lastDot >= 0 ? text[(lastDot + 1)..] : text;
		string typeName = lastDot >= 0 ? text[..lastDot] : "";
		return (StripGenericArgs(typeName), StripGenericArgs(methodName));
	}

	private static string StripGenericArgs(string text)
	{
		if (string.IsNullOrEmpty(text))
			return "";
		var builder = new System.Text.StringBuilder(text.Length);
		int depth = 0;
		foreach (char c in text)
		{
			if (c == '<')
			{
				depth++;
				continue;
			}
			if (c == '>')
			{
				if (depth > 0)
					depth--;
				continue;
			}
			if (depth == 0)
				builder.Append(c);
		}
		return builder.ToString().Replace('+', '.');
	}

	public async Task<bool> SetNextStatementAtSelectedFrameAsync()
	{
		if (_disposed)
			return false;
		if (_selectedFrame is not { } frame || string.IsNullOrWhiteSpace(frame.SourcePath) || frame.Line <= 0)
		{
			ReportUiError(Localization.T("Set Next Statement requires a selected stack frame with a source location."));
			return false;
		}
		var result = await SetNextStatementAsync(frame.SourcePath!, frame.Line, frame.Column > 0 ? frame.Column : null).ConfigureAwait(true);
		return result.Success;
	}

	public async Task<DebugSetNextStatementResult> SetNextStatementAsync(string filePath, int line, int? column = null)
	{
		if (_disposed)
			return new DebugSetNextStatementResult(false, null, Localization.T("The debugger window is closed."));
		var service = _extendedService;
		if (service is null)
		{
			var unavailable = new DebugSetNextStatementResult(false, null,
				Localization.T("Set Next Statement is unavailable: the debugger service does not implement IDapExtendedDebuggerService."));
			ReportUiError(unavailable.Error!);
			return unavailable;
		}
		int threadId = _selectedThread?.Id ?? 0;
		if (threadId <= 0)
		{
			var noThread = new DebugSetNextStatementResult(false, null, Localization.T("Set Next Statement requires a stopped thread."));
			ReportUiError(noThread.Error!);
			return noThread;
		}
		try
		{
			var result = await service.SetNextStatementAsync(threadId, filePath, line, column, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return result;
			if (result.Success)
			{
				string moved = string.Format(CultureInfo.CurrentCulture, Localization.T("Set Next Statement moved execution to {0}:{1}"), SafeFileName(filePath), line) +
					(result.TargetId is { } id ? string.Format(CultureInfo.CurrentCulture, Localization.T(" (goto target {0})."), id) : ".");
				SetStatus(moved);
				AppendDebugLine(moved);
				// ICorDebug::SetIP invalidates frames on the thread; reload the stack/scopes so the
				// UI shows the new statement location and fresh variables.
				await RefreshStackForThreadAsync(threadId).ConfigureAwait(true);
				if (!_disposed && _viewState == DebuggerViewState.Paused)
					SetStatus(moved);
			}
			else
			{
				string message = FormatExtendedError(Localization.T("Set Next Statement failed."), result.Error, result.AdapterError);
				SetStatus(message, isError: true);
				AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Set Next Statement failed: {0}"), message));
			}
			return result;
		}
		catch (OperationCanceledException)
		{
			return new DebugSetNextStatementResult(false, null, Localization.T("Set Next Statement was cancelled."));
		}
		catch (Exception ex)
		{
			string message = string.Format(CultureInfo.CurrentCulture, Localization.T("Set Next Statement failed: {0}"), ex.Message);
			if (!_disposed)
			{
				SetStatus(message, isError: true);
				AppendDebugLine(message);
			}
			return new DebugSetNextStatementResult(false, null, ex.Message);
		}
	}

	public async Task<bool> UnwindToSelectedFrameAsync()
	{
		if (_disposed)
			return false;
		if (_selectedFrame is not { } frame || _selectedThread is not { } thread)
		{
			ReportUiError(Localization.T("Unwind to Frame requires a selected stack frame."));
			return false;
		}
		var service = _extendedService;
		if (service is null)
		{
			ReportUiError(Localization.T("Unwind to Frame is unavailable: the debugger service does not implement IDapExtendedDebuggerService."));
			return false;
		}
		try
		{
			var result = await service.UnwindToFrameAsync(thread.Id, frame.Id, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return result.Success;
			if (result.Success)
			{
				string ok = string.Format(CultureInfo.CurrentCulture, Localization.T("Unwound execution to {0}."), frame.FunctionName);
				SetStatus(ok);
				AppendDebugLine(ok);
				return true;
			}
			string message = !result.Supported
				? (result.Error ?? UnwindToFrameSupportText)
				: (result.Error ?? Localization.T("Unwind to Frame failed."));
			SetStatus(message, isError: true);
			AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Unwind to Frame failed: {0}"), message));
			return false;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			string message = string.Format(CultureInfo.CurrentCulture, Localization.T("Unwind to Frame failed: {0}"), ex.Message);
			if (!_disposed)
			{
				SetStatus(message, isError: true);
				AppendDebugLine(message);
			}
			return false;
		}
	}

	public async Task<bool> ApplyEditAndContinueAsync(IReadOnlyList<DebugManagedEdit>? edits = null)
	{
		if (_disposed)
			return false;
		var service = _extendedService;
		if (service is null)
		{
			ReportUiError(Localization.T("Edit and Continue is unavailable: the debugger service does not implement IDapExtendedDebuggerService."));
			return false;
		}
		IReadOnlyList<DebugManagedEdit>? effectiveEdits = edits;
		if (effectiveEdits is null || effectiveEdits.Count == 0)
		{
			var built = await TryBuildEnCEditForCurrentStoppedMethodAsync().ConfigureAwait(true);
			if (_disposed)
				return false;
			if (built.Edit is null)
			{
				string buildError = string.Format(CultureInfo.CurrentCulture, Localization.T("Edit and Continue: {0}"), built.Error ?? Localization.T("No edited method body is available for the current stopped method."));
				SetStatus(buildError, isError: true);
				AppendDebugLine(buildError);
				return false;
			}
			effectiveEdits = new[] { built.Edit };
		}
		var result = await ApplyEditAndContinueWithEditsAsync(service, effectiveEdits).ConfigureAwait(true);
		return result;
	}

	/// <summary>
	/// Generates a real Roslyn EnC delta from original/edited source and sends it through the
	/// active debugger's applyDeltas contract. Exposed for automation and tests; the UI button
	/// uses the workspace-edited IL path in <see cref="ApplyEditAndContinueAsync"/>.
	/// </summary>
	public async Task<bool> ApplyEditAndContinueFromSourcesAsync(string modulePath, string originalSource, string editedSource, string sourcePath)
	{
		if (_disposed)
			return false;
		var service = _extendedService;
		if (service is null)
		{
			ReportUiError(Localization.T("Edit and Continue is unavailable: the debugger service does not implement IDapExtendedDebuggerService."));
			return false;
		}
		var built = RoslynEnCDeltaBuilder.BuildDelta(new RoslynEncSourceEditRequest(
			modulePath, originalSource, editedSource, sourcePath, Path.GetFileName(modulePath)));
		if (!built.Success || built.Edit is null)
		{
			string error = string.Format(CultureInfo.CurrentCulture, Localization.T("Edit and Continue: {0}"), built.Error ?? Localization.T("Roslyn EnC delta generation failed."));
			SetStatus(error, isError: true);
			AppendDebugLine(error);
			return false;
		}
		return await ApplyEditAndContinueWithEditsAsync(service, new[] { built.Edit }).ConfigureAwait(true);
	}

	private async Task<bool> ApplyEditAndContinueWithEditsAsync(IDapExtendedDebuggerService service, IReadOnlyList<DebugManagedEdit> edits)
	{
		try
		{
			var result = await service.ApplyEditAndContinueAsync(edits, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return result.Success;
			if (result.Success)
			{
				string ok = Localization.T("Edit and Continue changes applied.");
				SetStatus(ok);
				AppendDebugLine(ok);
				return true;
			}
			string message = !result.Supported
				? (result.Error ?? EditAndContinueSupportText)
				: (result.Error ?? Localization.T("Edit and Continue failed."));
			SetStatus(message, isError: true);
			AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Edit and Continue failed: {0}"), message));
			return false;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			string message = string.Format(CultureInfo.CurrentCulture, Localization.T("Edit and Continue failed: {0}"), ex.Message);
			if (!_disposed)
			{
				SetStatus(message, isError: true);
				AppendDebugLine(message);
			}
			return false;
		}
	}

	public async Task<bool> ReloadAllMethodBodiesAsync(string? modulePath = null)
	{
		if (_disposed)
			return false;
		if (_service is not IDapReloadAllMethodBodiesService service)
		{
			string err = Localization.T("Reload All Method Bodies is not supported by the current debug engine/session.");
			SetStatus(err, isError: true);
			return false;
		}
		if (_advancedService is { } advanced && !advanced.AdapterCapabilities.SupportsReloadAllMethodBodies)
		{
			string err = ReloadAllMethodBodiesSupportText;
			SetStatus(err, isError: true);
			return false;
		}
		try
		{
			var result = await service.ReloadAllMethodBodiesAsync(modulePath, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return result.Success;
			if (result.Success)
			{
				string ok = string.IsNullOrWhiteSpace(modulePath)
					? Localization.T("Reloaded all method bodies.")
					: string.Format(CultureInfo.CurrentCulture, Localization.T("Reloaded method bodies for {0}."), Path.GetFileName(modulePath));
				SetStatus(ok);
				AppendDebugLine(ok);
				return true;
			}
			string message = !result.Supported
				? (result.Error ?? ReloadAllMethodBodiesSupportText)
				: (result.Error ?? Localization.T("Reload All Method Bodies failed."));
			SetStatus(message, isError: true);
			AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Reload All Method Bodies failed: {0}"), message));
			return false;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			string message = string.Format(CultureInfo.CurrentCulture, Localization.T("Reload All Method Bodies failed: {0}"), ex.Message);
			if (!_disposed)
			{
				SetStatus(message, isError: true);
				AppendDebugLine(message);
			}
			return false;
		}
	}

	private async Task<(DebugManagedEdit? Edit, string? Error)> TryBuildEnCEditForCurrentStoppedMethodAsync()
	{
		if (_viewState != DebuggerViewState.Paused)
			return (null, Localization.T("Wait until the debuggee is paused in the method to edit."));
		if (_selectedFrame is not { } frame)
			return (null, Localization.T("No stack frame is selected."));
		string? moduleName = frame.ModuleName;
		var assembly = _main.Workspace.Assemblies.FirstOrDefault(a =>
			(!string.IsNullOrWhiteSpace(moduleName) &&
				(string.Equals(a.ModuleName, moduleName, StringComparison.OrdinalIgnoreCase) ||
				 string.Equals(a.FileName, moduleName, StringComparison.OrdinalIgnoreCase) ||
				 string.Equals(Path.GetFileNameWithoutExtension(a.FileName), moduleName, StringComparison.OrdinalIgnoreCase))) ||
			(!string.IsNullOrWhiteSpace(frame.SourcePath) &&
				PathComparer.Equals(Path.GetDirectoryName(frame.SourcePath) ?? "", Path.GetFullPath(a.Directory))));
		if (assembly is null)
			return (null, string.Format(CultureInfo.CurrentCulture, Localization.T("The stopped frame's module '{0}' is not loaded in the workspace."), moduleName));
		if (!assembly.HasInMemoryEdits)
			return (null, string.Format(CultureInfo.CurrentCulture, Localization.T("No edited method body found for {0}. Open the method's IL Instructions dialog and edit its body before invoking Edit and Continue."), frame.FunctionName));

		var (typeName, methodName) = ParseFrameMethodName(frame.Frame.FunctionName);
		dnlib.DotNet.MethodDef? method = null;
		foreach (var type in assembly.AllTypeDefs)
		{
			if (!string.IsNullOrEmpty(typeName))
			{
				string full = type.FullName.Replace('/', '.').Replace('+', '.');
				string normalized = StripGenericArgs(typeName);
				if (!StripGenericArgs(full).EndsWith(normalized, StringComparison.Ordinal) &&
					!normalized.EndsWith(StripGenericArgs(full), StringComparison.Ordinal))
					continue;
			}
			foreach (var candidate in type.Methods)
			{
				if (candidate.Body is null)
					continue;
				if (!string.Equals(candidate.Name?.String, methodName, StringComparison.Ordinal))
					continue;
				method = candidate;
				break;
			}
			if (method is not null)
				break;
		}
		if (method is null)
			return (null, string.Format(CultureInfo.CurrentCulture, Localization.T("Could not find method '{0}' in module '{1}'."), frame.FunctionName, assembly.ModuleName));
		int methodToken = unchecked((int)method.MDToken.Raw);

		// Verify the workspace method body actually differs from the original disk module.
		using var originalModule = dnlib.DotNet.ModuleDefMD.Load(assembly.Path, new dnlib.DotNet.ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		var originalMethod = IlMethodEditor.FindMethodByToken(originalModule, methodToken);
		if (originalMethod is null)
			return (null, string.Format(CultureInfo.CurrentCulture, Localization.T("Original method token 0x{0:X8} was not found in '{1}'."), methodToken, assembly.Path));
		if (string.Equals(GetIlBodyFingerprint(method), GetIlBodyFingerprint(originalMethod), StringComparison.Ordinal))
			return (null, string.Format(CultureInfo.CurrentCulture, Localization.T("The workspace body of {0} matches the original module; edit its IL in IL Instructions before invoking Edit and Continue."), frame.FunctionName));

		var decompiled = await Task.Run(() => _main.Workspace.Decompiler.Decompile(
			assembly, methodToken, DecompilerLanguage.CSharp, _lifetimeCts.Token), _lifetimeCts.Token).ConfigureAwait(true);
		if (decompiled.Error is not null || string.IsNullOrWhiteSpace(decompiled.Text))
			return (null, string.Format(CultureInfo.CurrentCulture, Localization.T("Decompiling the edited method {0} failed: {1}"), frame.FunctionName, decompiled.Error ?? Localization.T("empty output")));

		string originalSource;
		string sourcePath;
		if (!string.IsNullOrWhiteSpace(frame.SourcePath) && File.Exists(frame.SourcePath))
		{
			sourcePath = frame.SourcePath!;
			originalSource = await File.ReadAllTextAsync(sourcePath, _lifetimeCts.Token).ConfigureAwait(true);
		}
		else
		{
			// No original source on disk: decompile the original disk module whole as baseline source.
			using var tempWorkspace = new AssemblyWorkspace();
			var originalAssembly = tempWorkspace.LoadAssembly(assembly.Path);
			var originalDecompile = await Task.Run(() => tempWorkspace.Decompiler.DecompileAssembly(
				originalAssembly, DecompilerLanguage.CSharp, _lifetimeCts.Token), _lifetimeCts.Token).ConfigureAwait(true);
			if (originalDecompile.Error is not null || string.IsNullOrWhiteSpace(originalDecompile.Text))
				return (null, string.Format(CultureInfo.CurrentCulture, Localization.T("Original source '{0}' is unavailable and decompiling the original module failed: {1}"), frame.SourcePath, originalDecompile.Error ?? Localization.T("empty output")));
			originalSource = originalDecompile.Text;
			sourcePath = assembly.Path + ".cs";
		}

		int parameterCount = method.Parameters.Count(p => !p.IsHiddenThisParameter);
		var splice = RoslynEnCDeltaBuilder.SpliceEditedMethodBody(
			originalSource,
			decompiled.Text,
			sourcePath,
			method.Name?.String ?? methodName,
			parameterCount,
			method.DeclaringType?.Name?.String);
		if (!splice.Success || splice.EditedSource is null)
			return (null, splice.Error ?? Localization.T("Could not splice the edited method body into the source."));

		var delta = await Task.Run(() => RoslynEnCDeltaBuilder.BuildDelta(new RoslynEncSourceEditRequest(
			assembly.Path,
			originalSource,
			splice.EditedSource,
			sourcePath,
			Path.GetFileName(assembly.Path)), _lifetimeCts.Token), _lifetimeCts.Token).ConfigureAwait(true);
		return delta.Success && delta.Edit is not null
			? (delta.Edit, null)
			: (null, delta.Error ?? Localization.T("Roslyn EnC delta generation failed."));
	}

	private static string GetIlBodyFingerprint(dnlib.DotNet.MethodDef method)
	{
		if (method.Body is not dnlib.DotNet.Emit.CilBody body)
			return "";
		var builder = new System.Text.StringBuilder();
		builder.Append(body.InitLocals).Append('|').Append(body.MaxStack).Append('|');
		if (body.Variables.Count > 0)
			builder.Append(string.Join(",", body.Variables.Select(v => v.Type?.FullName))).Append('|');
		foreach (var instruction in body.Instructions)
			builder.Append(instruction.OpCode.Code).Append(':').Append(instruction.Operand?.ToString() ?? "").Append(';');
		foreach (var handler in body.ExceptionHandlers)
			builder.Append($"[{handler.HandlerType}:{handler.TryStart?.Offset}:{handler.TryEnd?.Offset}:{handler.HandlerStart?.Offset}:{handler.HandlerEnd?.Offset}:{handler.CatchType?.FullName}]");
		return builder.ToString();
	}

	public bool OpenToolWindow(string name)
	{
		switch (NormalizePaneName(name))
		{
			case "memory":
				ShowMemoryPane = true;
				return true;
			case "disassembly":
			{
				ShowDisassemblyPane = true;
				if (_viewState == DebuggerViewState.Paused && _selectedFrame is not null)
				{
					_disassemblyFollowFrame = true;
					_ = ShowDisassemblyForCurrentFrameAsync();
				}
				return true;
			}
			case "breakpoints":
				ShowBreakpointsPane = true;
				return true;
			case "processes":
				ShowProcessesPane = true;
				return true;
			case "threads":
				ShowThreadsPane = true;
				return true;
			case "callstack":
				ShowCallStackPane = true;
				return true;
			case "variables":
			case "locals":
				ShowVariablesPane = true;
				return true;
			case "autos":
				ShowVariablesPane = true;
				ShowAutosPane = true;
				return true;
			case "staticfields":
				ShowVariablesPane = true;
				ShowStaticFieldsPane = true;
				return true;
			case "evaluate":
			case "watch":
				ShowEvaluatePane = true;
				return true;
			case "output":
				ShowOutputPane = true;
				return true;
			case "modules":
				ShowModulesPane = true;
				return true;
			default:
				return false;
		}
	}

	public static string NormalizePaneName(string? name) =>
		(name ?? "").Replace(" ", "", StringComparison.Ordinal)
			.Replace("_", "", StringComparison.Ordinal)
			.Replace("-", "", StringComparison.Ordinal)
			.ToLowerInvariant();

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
		DebuggerViewState.NotDebugging => Localization.T("Not debugging"),
		DebuggerViewState.Launching => Localization.T("Launching…"),
		DebuggerViewState.Running => Localization.T("Running"),
		DebuggerViewState.Paused => _pauseReason switch
		{
			"breakpoint" => Localization.T("Paused at breakpoint"),
			"entry" => Localization.T("Paused at entry"),
			"step" => Localization.T("Paused (step)"),
			"pause" => Localization.T("Paused"),
			"exception" => Localization.T("Paused (exception)"),
			"module load" => Localization.T("Paused (module load)"),
			"" => Localization.T("Paused"),
			_ => string.Format(CultureInfo.CurrentCulture, Localization.T("Paused ({0})"), _pauseReason),
		},
		DebuggerViewState.Exited => _exitCode is { } code ? string.Format(CultureInfo.CurrentCulture, Localization.T("Exited (code {0})"), code) : Localization.T("Exited"),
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
			{
				RebuildOutput();
				if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowProgramStdout = value; SaveSettingsSafe(); }
			}
		}
	}

	public bool ShowProgramStderr
	{
		get => _showProgramStderr;
		set
		{
			if (SetProperty(ref _showProgramStderr, value))
			{
				RebuildOutput();
				if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowProgramStderr = value; SaveSettingsSafe(); }
			}
		}
	}

	public bool ShowDebuggerMessages
	{
		get => _showDebuggerMessages;
		set
		{
			if (SetProperty(ref _showDebuggerMessages, value))
			{
				RebuildOutput();
				if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowDebuggerMessages = value; SaveSettingsSafe(); }
			}
		}
	}

	public bool ShowModuleEvents
	{
		get => _showModuleEvents;
		set
		{
			if (SetProperty(ref _showModuleEvents, value))
			{
				RebuildOutput();
				if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowModuleEvents = value; SaveSettingsSafe(); }
			}
		}
	}

	public bool ShowThreadEvents
	{
		get => _showThreadEvents;
		set
		{
			if (SetProperty(ref _showThreadEvents, value))
			{
				RebuildOutput();
				if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowThreadEvents = value; SaveSettingsSafe(); }
			}
		}
	}

	public bool ShowProcessEvents
	{
		get => _showProcessEvents;
		set
		{
			if (SetProperty(ref _showProcessEvents, value))
			{
				RebuildOutput();
				if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowProcessEvents = value; SaveSettingsSafe(); }
			}
		}
	}

	public bool ShowExceptionEvents
	{
		get => _showExceptionEvents;
		set
		{
			if (SetProperty(ref _showExceptionEvents, value))
			{
				RebuildOutput();
				if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowExceptionEvents = value; SaveSettingsSafe(); }
			}
		}
	}

	public bool ShowModuleLoadEvents { get => _showModuleLoadEvents; set { if (SetProperty(ref _showModuleLoadEvents, value)) { RebuildOutput(); if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowModuleLoadEvents = value; SaveSettingsSafe(); } } } }
	public bool ShowModuleUnloadEvents { get => _showModuleUnloadEvents; set { if (SetProperty(ref _showModuleUnloadEvents, value)) { RebuildOutput(); if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowModuleUnloadEvents = value; SaveSettingsSafe(); } } } }
	public bool ShowStepFilteringMessages { get => _showStepFilteringMessages; set { if (SetProperty(ref _showStepFilteringMessages, value)) { RebuildOutput(); if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowStepFilteringMessages = value; SaveSettingsSafe(); } } } }
	public bool ShowMdaMessages { get => _showMdaMessages; set { if (SetProperty(ref _showMdaMessages, value)) { RebuildOutput(); if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowMdaMessages = value; SaveSettingsSafe(); } } } }
	public bool ShowProcessExitEvents { get => _showProcessExitEvents; set { if (SetProperty(ref _showProcessExitEvents, value)) { RebuildOutput(); if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowProcessExitEvents = value; SaveSettingsSafe(); } } } }
	public bool ShowThreadExitEvents { get => _showThreadExitEvents; set { if (SetProperty(ref _showThreadExitEvents, value)) { RebuildOutput(); if (_main.SettingsService?.Current is { } s) { s.DebuggerOutputShowThreadExitEvents = value; SaveSettingsSafe(); } } } }

	public string EnvironmentSummaryText => LaunchEnvironment.Items.Count == 0
		? Localization.T("No env vars")
		: LaunchEnvironment.Items.Count == 1 ? Localization.T("1 env var") : string.Format(CultureInfo.CurrentCulture, Localization.T("{0} env vars"), LaunchEnvironment.Items.Count);

	public bool HasLaunchEnvironment => LaunchEnvironment.Items.Count > 0;
	public bool HasRecentPrograms => RecentPrograms.Count > 0;

	public VariableNodeViewModel? SelectedVariable
	{
		get => _selectedVariable;
		set
		{
			if (SetProperty(ref _selectedVariable, value))
			{
				OnPropertyChanged(nameof(CanShowSelectedVariableInMemory));
				OnPropertyChanged(nameof(CanShowInMemorySelected));
				OnPropertyChanged(nameof(CanMakeObjectIdForSelected));
				OnPropertyChanged(nameof(CanDeleteObjectIdForSelected));
				_makeObjectIdCommand?.RaiseCanExecuteChanged();
				_deleteObjectIdCommand?.RaiseCanExecuteChanged();
			}
		}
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
	// Multi-process / panes / persisted display state
	// ---------------------------------------------------------------------

	public DebugProcessSessionViewModel? ActiveProcess
	{
		get => _activeProcess;
		set
		{
			if (_switchingProcess || value is null || ReferenceEquals(value, _activeProcess))
				return;
			_ = SetActiveProcessAsync(value, loadInspection: true);
		}
	}

	public DebugProcessSessionViewModel? SelectedProcess
	{
		get => _activeProcess;
		set
		{
			if (value is not null && !ReferenceEquals(value, _activeProcess))
				ActiveProcess = value;
		}
	}

	public bool HasProcessesRunning => _processes.Any(p => p.IsRunning);
	public bool HasProcessesPaused => _processes.Any(p => p.CanContinue);
	public bool HasDetachableProcesses => _processes.Any(p => !p.IsExited && p.Advanced is not null && p.Service.CurrentSession is not null);
	public bool HasActiveProcesses => _processes.Any(p => !p.IsExited && p.Service.CurrentSession is not null);
	public string SelectedProcessDisplay => _activeProcess?.DisplayText ?? Localization.T("No process");

	public bool ShowBreakpointsPane { get => _showBreakpointsPane; set { if (SetProperty(ref _showBreakpointsPane, value)) PersistPaneSetting("Breakpoints", value); } }
	public bool ShowProcessesPane { get => _showProcessesPane; set { if (SetProperty(ref _showProcessesPane, value)) PersistPaneSetting("Processes", value); } }
	public bool ShowThreadsPane { get => _showThreadsPane; set { if (SetProperty(ref _showThreadsPane, value)) PersistPaneSetting("Threads", value); } }
	public bool ShowCallStackPane { get => _showCallStackPane; set { if (SetProperty(ref _showCallStackPane, value)) PersistPaneSetting("CallStack", value); } }
	public bool ShowVariablesPane { get => _showVariablesPane; set { if (SetProperty(ref _showVariablesPane, value)) PersistPaneSetting("Variables", value); } }
	public bool ShowAutosPane { get => _showAutosPane; set { if (SetProperty(ref _showAutosPane, value)) PersistPaneSetting("Autos", value); } }
	public bool ShowStaticFieldsPane { get => _showStaticFieldsPane; set { if (SetProperty(ref _showStaticFieldsPane, value)) PersistPaneSetting("StaticFields", value); } }
	public bool ShowEvaluatePane { get => _showEvaluatePane; set { if (SetProperty(ref _showEvaluatePane, value)) PersistPaneSetting("Evaluate", value); } }
	public bool ShowOutputPane { get => _showOutputPane; set { if (SetProperty(ref _showOutputPane, value)) PersistPaneSetting("Output", value); } }
	public bool ShowModulesPane
	{
		get => _showModulesPane;
		set
		{
			if (!SetProperty(ref _showModulesPane, value))
				return;
			if (value)
				EnsureModulesViewModel();
			OnPropertyChanged(nameof(ModulesViewModel));
		}
	}
	public ModulesDialogViewModel? ModulesViewModel => _modulesViewModel;

	private void EnsureModulesViewModel()
	{
		var service = ModuleDebugging;
		if (_modulesViewModel is not null && ReferenceEquals(_modulesService, service))
			return;
		_modulesViewModel?.Dispose();
		_modulesService = service;
		_modulesViewModel = new ModulesDialogViewModel(service, subscribe: true, _main, _moduleBreakpoints);
		OnPropertyChanged(nameof(ModulesViewModel));
	}

	private void ReleaseModulesViewModel()
	{
		_modulesViewModel?.Dispose();
		_modulesViewModel = null;
		_modulesService = null;
		OnPropertyChanged(nameof(ModulesViewModel));
	}

	private void PersistPaneSetting(string pane, bool value)
	{
		var settings = _main.SettingsService?.Current;
		if (settings is null)
			return;
		switch (pane)
		{
			case "Breakpoints": settings.DebuggerShowBreakpointsPane = value; break;
			case "Processes": settings.DebuggerShowProcessesPane = value; break;
			case "Threads": settings.DebuggerShowThreadsPane = value; break;
			case "CallStack": settings.DebuggerShowCallStackPane = value; break;
			case "Variables": settings.DebuggerShowVariablesPane = value; break;
			case "Autos": settings.DebuggerShowAutosPane = value; break;
			case "StaticFields": settings.DebuggerShowStaticFieldsPane = value; break;
			case "Evaluate": settings.DebuggerShowEvaluatePane = value; break;
			case "Output": settings.DebuggerShowOutputPane = value; break;
		}
		SaveSettingsSafe();
	}

	public bool TogglePaneVisibility(string paneName)
	{
		switch (paneName.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant())
		{
			case "breakpoints": ShowBreakpointsPane = !ShowBreakpointsPane; return ShowBreakpointsPane;
			case "processes": ShowProcessesPane = !ShowProcessesPane; return ShowProcessesPane;
			case "threads": ShowThreadsPane = !ShowThreadsPane; return ShowThreadsPane;
			case "callstack": ShowCallStackPane = !ShowCallStackPane; return ShowCallStackPane;
			case "variables": case "locals": ShowVariablesPane = !ShowVariablesPane; return ShowVariablesPane;
			case "autos": ShowAutosPane = !ShowAutosPane; return ShowAutosPane;
			case "staticfields": ShowStaticFieldsPane = !ShowStaticFieldsPane; return ShowStaticFieldsPane;
			case "evaluate": case "watch": ShowEvaluatePane = !ShowEvaluatePane; return ShowEvaluatePane;
			case "output": ShowOutputPane = !ShowOutputPane; return ShowOutputPane;
			case "modules": ShowModulesPane = !ShowModulesPane; return ShowModulesPane;
			case "memory": ShowMemoryPane = !ShowMemoryPane; return ShowMemoryPane;
			case "disassembly": ShowDisassemblyPane = !ShowDisassemblyPane; return ShowDisassemblyPane;
			default: return false;
		}
	}

	public string BreakpointSearchText
	{
		get => _breakpointSearchText;
		set
		{
			if (SetProperty(ref _breakpointSearchText, value ?? ""))
				RebuildVisibleBreakpoints();
		}
	}

	public int BreakpointSortColumn
	{
		get => _breakpointSortColumn;
		set
		{
			if (SetProperty(ref _breakpointSortColumn, Math.Clamp(value, 0, 7)))
				RebuildVisibleBreakpoints();
		}
	}

	public bool BreakpointSortAscending
	{
		get => _breakpointSortAscending;
		set
		{
			if (SetProperty(ref _breakpointSortAscending, value))
				RebuildVisibleBreakpoints();
		}
	}

	public IReadOnlyList<string> BreakpointSortColumns => new[]
	{
		Localization.T("Name"), Localization.T("Labels"), Localization.T("Condition"), Localization.T("Hit Count"), Localization.T("Filter"), Localization.T("When Hit"), Localization.T("Module"), Localization.T("Status"),
	};

	public string ThreadSearchText
	{
		get => _threadSearchText;
		set
		{
			if (SetProperty(ref _threadSearchText, value ?? ""))
				RebuildVisibleThreads();
		}
	}

	public string CallStackSearchText
	{
		get => _callStackSearchText;
		set
		{
			if (SetProperty(ref _callStackSearchText, value ?? ""))
				RebuildVisibleStackFrames();
		}
	}

	public string ExceptionTypeText { get => _exceptionTypeText; private set { if (SetProperty(ref _exceptionTypeText, value ?? "")) OnPropertyChanged(nameof(HasExceptionStop)); } }
	public string ExceptionMessageText { get => _exceptionMessageText; private set { if (SetProperty(ref _exceptionMessageText, value ?? "")) OnPropertyChanged(nameof(HasExceptionStop)); } }
	public string ExceptionModuleText { get => _exceptionModuleText; private set { if (SetProperty(ref _exceptionModuleText, value ?? "")) OnPropertyChanged(nameof(HasExceptionStop)); } }
	public bool HasExceptionStop
	{
		get => _hasExceptionStop;
		private set
		{
			if (SetProperty(ref _hasExceptionStop, value))
			{
				OnPropertyChanged(nameof(ExceptionStopText));
				OnPropertyChanged(nameof(HasExceptionStop));
			}
		}
	}
	public string ExceptionStopText
	{
		get
		{
			if (!_hasExceptionStop)
				return "";
			string type = string.IsNullOrWhiteSpace(_exceptionTypeText) ? Localization.T("Exception") : _exceptionTypeText;
			string message = string.IsNullOrWhiteSpace(_exceptionMessageText) ? "" : ": " + _exceptionMessageText;
			string module = string.IsNullOrWhiteSpace(_exceptionModuleText) ? "" : string.Format(CultureInfo.CurrentCulture, Localization.T(" [{0}]"), _exceptionModuleText);
			return type + message + module;
		}
	}

	public string StaticFieldsStatus { get => _staticFieldsStatus; private set => SetProperty(ref _staticFieldsStatus, value ?? ""); }
	public string AutosStatus { get => _autosStatus; private set => SetProperty(ref _autosStatus, value ?? ""); }
	public bool HasStaticFields => StaticFields.Count > 0;
	public bool IsStaticFieldsEmpty => StaticFields.Count == 0;
	public bool HasAutos => Autos.Count > 0;
	public bool IsAutosEmpty => Autos.Count == 0;
	public bool HasExceptionStopText => HasExceptionStop;

	// Call Stack display options (persisted)
	public DebugCallStackDisplayOptions CallStackDisplayOptions => _callStackDisplayOptions;
	public bool CallStackShowModuleNames { get => _callStackDisplayOptions.ShowModuleNames; set => SetCallStackDisplayOption(_callStackDisplayOptions with { ShowModuleNames = value }, s => s.DebuggerCallStackShowModuleNames = value); }
	public bool CallStackShowParameterTypes { get => _callStackDisplayOptions.ShowParameterTypes; set => SetCallStackDisplayOption(_callStackDisplayOptions with { ShowParameterTypes = value }, s => s.DebuggerCallStackShowParameterTypes = value); }
	public bool CallStackShowParameterNames { get => _callStackDisplayOptions.ShowParameterNames; set => SetCallStackDisplayOption(_callStackDisplayOptions with { ShowParameterNames = value }, s => s.DebuggerCallStackShowParameterNames = value); }
	public bool CallStackShowParameterValues { get => _callStackDisplayOptions.ShowParameterValues; set => SetCallStackDisplayOption(_callStackDisplayOptions with { ShowParameterValues = value }, s => s.DebuggerCallStackShowParameterValues = value); }
	public bool CallStackShowDeclaringType { get => _callStackDisplayOptions.ShowDeclaringType; set => SetCallStackDisplayOption(_callStackDisplayOptions with { ShowDeclaringType = value }, s => s.DebuggerCallStackShowDeclaringType = value); }
	public bool CallStackShowNamespace { get => _callStackDisplayOptions.ShowNamespace; set => SetCallStackDisplayOption(_callStackDisplayOptions with { ShowNamespace = value }, s => s.DebuggerCallStackShowNamespace = value); }
	public bool CallStackShowReturnType { get => _callStackDisplayOptions.ShowReturnType; set => SetCallStackDisplayOption(_callStackDisplayOptions with { ShowReturnType = value }, s => s.DebuggerCallStackShowReturnType = value); }
	public bool CallStackShowTokens { get => _callStackDisplayOptions.ShowTokens; set => SetCallStackDisplayOption(_callStackDisplayOptions with { ShowTokens = value }, s => s.DebuggerCallStackShowTokens = value); }
	public bool CallStackShowIntrinsicKeywords { get => _callStackDisplayOptions.ShowIntrinsicKeywords; set => SetCallStackDisplayOption(_callStackDisplayOptions with { ShowIntrinsicKeywords = value }, s => s.DebuggerCallStackShowIntrinsicKeywords = value); }
	public bool CallStackShowFunctionOffset { get => _callStackDisplayOptions.ShowFunctionOffset; set => SetCallStackDisplayOption(_callStackDisplayOptions with { ShowFunctionOffset = value }, s => s.DebuggerCallStackShowFunctionOffset = value); }
	public string CallStackLanguage { get => _callStackDisplayOptions.Language; set => SetCallStackDisplayOption(_callStackDisplayOptions with { Language = string.IsNullOrWhiteSpace(value) ? "C#" : value }, s => s.DebuggerCallStackLanguage = value); }
	public IReadOnlyList<string> CallStackLanguages { get; } = new[] { "C#", "Visual Basic", "IL" };
	public bool CallStackLanguageIsCSharp => string.Equals(_callStackDisplayOptions.Language, "C#", StringComparison.OrdinalIgnoreCase);
	public bool CallStackLanguageIsVisualBasic => string.Equals(_callStackDisplayOptions.Language, "Visual Basic", StringComparison.OrdinalIgnoreCase);
	public bool CallStackLanguageIsIL => string.Equals(_callStackDisplayOptions.Language, "IL", StringComparison.OrdinalIgnoreCase);

	private void SetCallStackDisplayOption(DebugCallStackDisplayOptions options, Action<AppSettings>? persist)
	{
		_callStackDisplayOptions = options;
		var settings = _main.SettingsService?.Current;
		if (settings is not null && persist is not null)
		{
			persist(settings);
			SaveSettingsSafe();
		}
		foreach (var frame in StackFrames)
			frame.SetDisplayFormatter(f => FormatStackFrame(f, _callStackDisplayOptions));
		OnPropertyChanged(nameof(CallStackDisplayOptions));
		foreach (string name in new[] { nameof(CallStackShowModuleNames), nameof(CallStackShowParameterTypes), nameof(CallStackShowParameterNames), nameof(CallStackShowParameterValues), nameof(CallStackShowDeclaringType), nameof(CallStackShowNamespace), nameof(CallStackShowReturnType), nameof(CallStackShowTokens), nameof(CallStackShowIntrinsicKeywords), nameof(CallStackShowFunctionOffset), nameof(CallStackLanguage), nameof(CallStackLanguageIsCSharp), nameof(CallStackLanguageIsVisualBasic), nameof(CallStackLanguageIsIL) })
			OnPropertyChanged(name);
	}

	// Session-local variable display toggles (from item 6) and hex/digit toggles (item 15).
	private DebuggerSettingsOptions ActiveDebuggerSettings => _debuggerSettings;
	public bool ShowOnlyPublicMembers { get => _debuggerSettings.ShowOnlyPublicMembers; set => UpdateSettingBool(value, nameof(DebuggerSettingsOptions.ShowOnlyPublicMembers), (s, v) => _debuggerSettings = _debuggerSettings with { ShowOnlyPublicMembers = v }, s => s.DebuggerShowOnlyPublicMembers = value); }
	public bool ShowRawLocals { get => _debuggerSettings.ShowRawLocals; set => UpdateSettingBool(value, nameof(DebuggerSettingsOptions.ShowRawLocals), (s, v) => _debuggerSettings = _debuggerSettings with { ShowRawLocals = v }, s => s.DebuggerShowRawLocals = value); }
	public bool FullString { get => _debuggerSettings.FullString; set => UpdateSettingBool(value, nameof(DebuggerSettingsOptions.FullString), (s, v) => _debuggerSettings = _debuggerSettings with { FullString = v }, s => s.DebuggerFullString = value); }
	public bool ShowRawStructureOfObjects { get => _debuggerSettings.ShowRawStructureOfObjects; set => UpdateSettingBool(value, nameof(DebuggerSettingsOptions.ShowRawStructureOfObjects), (s, v) => _debuggerSettings = _debuggerSettings with { ShowRawStructureOfObjects = v }, s => s.DebuggerShowRawStructureOfObjects = value); }
	public bool UseHexDisplay { get => _debuggerSettings.UseHexadecimal; set => UpdateSettingBool(value, nameof(DebuggerSettingsOptions.UseHexadecimal), (s, v) => _debuggerSettings = _debuggerSettings with { UseHexadecimal = v }, s => s.DebuggerUseHexadecimal = value); }
	public bool UseDigitSeparatorsDisplay { get => _debuggerSettings.UseDigitSeparators; set => UpdateSettingBool(value, nameof(DebuggerSettingsOptions.UseDigitSeparators), (s, v) => _debuggerSettings = _debuggerSettings with { UseDigitSeparators = v }, s => s.DebuggerUseDigitSeparators = value); }

	private void UpdateSettingBool(bool value, string propertyName, Action<DebuggerSettingsOptions, bool> apply, Action<AppSettings>? persist)
	{
		apply(_debuggerSettings, value);
		if (propertyName is nameof(DebuggerSettingsOptions.UseHexadecimal) or nameof(DebuggerSettingsOptions.UseDigitSeparators))
		{
			_callStackDisplayOptions = _callStackDisplayOptions with
			{
				UseHexadecimal = _debuggerSettings.UseHexadecimal,
				UseDigitSeparators = _debuggerSettings.UseDigitSeparators,
			};
			foreach (var frame in StackFrames)
				frame.SetDisplayFormatter(f => FormatStackFrame(f, _callStackDisplayOptions));
		}
		var settings = _main.SettingsService?.Current;
		if (settings is not null && persist is not null)
		{
			persist(settings);
			SaveSettingsSafe();
		}
		OnPropertyChanged(propertyName);
		OnPropertyChanged("ShowOnlyPublicMembers");
		OnPropertyChanged("ShowRawLocals");
		OnPropertyChanged("FullString");
		OnPropertyChanged("ShowRawStructureOfObjects");
		OnPropertyChanged("UseHexDisplay");
		OnPropertyChanged("UseDigitSeparatorsDisplay");
		OnPropertyChanged(nameof(CallStackShowFunctionOffset));
		OnPropertyChanged(nameof(CallStackDisplayOptions));
		foreach (var node in FlattenVariables(RootVariables))
			node.NotifyFormattingChanged();
		foreach (var watch in _watchLists.SelectMany(l => l).Concat(Autos))
			watch.NotifyResultFormattingChanged();
	}

	public int ActiveWatchIndex
	{
		get => _activeWatchIndex;
		set
		{
			int clamped = Math.Clamp(value, 0, 3);
			if (SetProperty(ref _activeWatchIndex, clamped))
			{
				OnPropertyChanged(nameof(Watches));
				RaiseWatchState();
			}
		}
	}

	public ObservableCollection<WatchItemViewModel> Watch1 => _watchLists[0];
	public ObservableCollection<WatchItemViewModel> Watch2 => _watchLists[1];
	public ObservableCollection<WatchItemViewModel> Watch3 => _watchLists[2];
	public ObservableCollection<WatchItemViewModel> Watch4 => _watchLists[3];

	// ---------------------------------------------------------------------
	// Collections
	// ---------------------------------------------------------------------

	public ObservableCollection<BreakpointItemViewModel> Breakpoints { get; } = new();
	public ObservableCollection<BreakpointItemViewModel> VisibleBreakpoints { get; } = new();
	public ObservableCollection<BreakpointItemViewModel> SelectedBreakpoints { get; } = new();
	public ObservableCollection<ThreadItemViewModel> Threads { get; } = new();
	public ObservableCollection<ThreadItemViewModel> VisibleThreads { get; } = new();
	public ObservableCollection<StackFrameItemViewModel> StackFrames { get; } = new();
	public ObservableCollection<StackFrameItemViewModel> VisibleStackFrames { get; } = new();
	public ObservableCollection<VariableNodeViewModel> RootVariables { get; } = new();
	public ObservableCollection<WatchItemViewModel> Autos { get; } = new();
	public ObservableCollection<StaticFieldItemViewModel> StaticFields { get; } = new();
	public ObservableCollection<WatchItemViewModel> Watches => _watchLists[_activeWatchIndex];

	public bool HasBreakpoints => Breakpoints.Count > 0;
	public bool IsBreakpointsEmpty => !HasBreakpoints;
	public string BreakpointCountText => Breakpoints.Count == 1 ? Localization.T("1 breakpoint") : string.Format(CultureInfo.CurrentCulture, Localization.T("{0} breakpoints"), Breakpoints.Count);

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

	public void RebuildVisibleBreakpoints()
	{
		var query = _breakpointSearchText ?? "";
		IEnumerable<BreakpointItemViewModel> filtered = Breakpoints;
		if (!string.IsNullOrWhiteSpace(query))
		{
			string q = query.Trim();
			filtered = filtered.Where(bp =>
				Contains(bp.NameText, q) || Contains(bp.LabelsText, q) || Contains(bp.ConditionText, q) ||
				Contains(bp.HitCountValueText, q) || Contains(bp.FilterText, q) || Contains(bp.WhenHitText, q) ||
				Contains(bp.ModuleText, q) || Contains(bp.StatusText, q));
		}
		IEnumerable<BreakpointItemViewModel> sorted = (_breakpointSortColumn, _breakpointSortAscending) switch
		{
			(1, true) => filtered.OrderBy(b => b.LabelsText, StringComparer.OrdinalIgnoreCase),
			(1, false) => filtered.OrderByDescending(b => b.LabelsText, StringComparer.OrdinalIgnoreCase),
			(2, true) => filtered.OrderBy(b => b.ConditionText, StringComparer.OrdinalIgnoreCase),
			(2, false) => filtered.OrderByDescending(b => b.ConditionText, StringComparer.OrdinalIgnoreCase),
			(3, true) => filtered.OrderBy(b => b.HitCountValueText, StringComparer.OrdinalIgnoreCase),
			(3, false) => filtered.OrderByDescending(b => b.HitCountValueText, StringComparer.OrdinalIgnoreCase),
			(4, true) => filtered.OrderBy(b => b.FilterText, StringComparer.OrdinalIgnoreCase),
			(4, false) => filtered.OrderByDescending(b => b.FilterText, StringComparer.OrdinalIgnoreCase),
			(5, true) => filtered.OrderBy(b => b.WhenHitText, StringComparer.OrdinalIgnoreCase),
			(5, false) => filtered.OrderByDescending(b => b.WhenHitText, StringComparer.OrdinalIgnoreCase),
			(6, true) => filtered.OrderBy(b => b.ModuleText, StringComparer.OrdinalIgnoreCase),
			(6, false) => filtered.OrderByDescending(b => b.ModuleText, StringComparer.OrdinalIgnoreCase),
			(7, true) => filtered.OrderBy(b => b.StatusText, StringComparer.OrdinalIgnoreCase),
			(7, false) => filtered.OrderByDescending(b => b.StatusText, StringComparer.OrdinalIgnoreCase),
			(_, true) => filtered.OrderBy(b => b.NameText, StringComparer.OrdinalIgnoreCase),
			_ => filtered.OrderByDescending(b => b.NameText, StringComparer.OrdinalIgnoreCase),
		};
		VisibleBreakpoints.Clear();
		foreach (var bp in sorted)
			VisibleBreakpoints.Add(bp);
	}

	private static bool Contains(string? text, string query) =>
		(text ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

	public static IReadOnlyList<(string Short, string Display)> ThreadSearchColumns => new[]
	{
		("i", Localization.T("ID")), ("m", Localization.T("Managed ID")), ("cat", Localization.T("Category")), ("n", Localization.T("Name")), ("o", Localization.T("Location")),
		("pri", Localization.T("Priority")), ("a", Localization.T("Affinity mask")), ("sc", Localization.T("Suspended count")), ("p", Localization.T("Process")),
		("ad", Localization.T("AppDomain")), ("s", Localization.T("State")),
	};
	public string ThreadSearchHelpText => DebuggerColumnSearch.GetHelpText(ThreadSearchColumns);

	public void RebuildVisibleThreads()
	{
		var query = _threadSearchText ?? "";
		VisibleThreads.Clear();
		foreach (var thread in Threads)
		{
			if (thread.Matches(query))
				VisibleThreads.Add(thread);
		}
	}

	public void RebuildVisibleStackFrames()
	{
		var query = _callStackSearchText ?? "";
		VisibleStackFrames.Clear();
		foreach (var frame in StackFrames)
		{
			if (string.IsNullOrWhiteSpace(query) || Contains(frame.DisplayText, query) || Contains(frame.FunctionName, query) ||
				Contains(frame.FileDisplay, query) || Contains(frame.ModuleDisplay, query))
				VisibleStackFrames.Add(frame);
		}
	}

	private static string FormatOffsetDigits(int value, bool separators, int radix) =>
		FormatOffsetDigits((ulong)(uint)value, separators, radix);

	private static string FormatOffsetDigits(ulong value, bool separators, int radix)
	{
		if (radix == 16)
		{
			string hex = value.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
			if (separators && hex.Length > 4)
				hex = string.Join("_", Enumerable.Range(0, (hex.Length + 3) / 4).Select(i => hex.Substring(Math.Max(0, hex.Length - (i + 1) * 4), Math.Min(4, hex.Length - i * 4))).Reverse());
			return hex;
		}
		string dec = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
		if (separators && dec.Length > 3)
			dec = string.Join("_", Enumerable.Range(0, (dec.Length + 2) / 3).Select(i => dec.Substring(Math.Max(0, dec.Length - (i + 1) * 3), Math.Min(3, dec.Length - i * 3))).Reverse());
		return dec;
	}

	private static string FormatCallStackType(string type, DebugCallStackDisplayOptions options)
	{
		if (string.IsNullOrWhiteSpace(type) || !options.ShowIntrinsicKeywords)
			return type;
		if (string.Equals(options.Language, "Visual Basic", StringComparison.OrdinalIgnoreCase))
		{
			return type switch
			{
				"System.Boolean" or "Boolean" or "bool" => "Boolean",
				"System.Byte" or "Byte" or "byte" => "Byte",
				"System.SByte" or "SByte" or "sbyte" => "SByte",
				"System.Int16" or "Int16" or "short" => "Short",
				"System.UInt16" or "UInt16" or "ushort" => "UShort",
				"System.Int32" or "Int32" or "int" => "Integer",
				"System.UInt32" or "UInt32" or "uint" => "UInteger",
				"System.Int64" or "Int64" or "long" => "Long",
				"System.UInt64" or "UInt64" or "ulong" => "ULong",
				"System.Single" or "Single" or "float" => "Single",
				"System.Double" or "Double" or "double" => "Double",
				"System.Decimal" or "Decimal" or "decimal" => "Decimal",
				"System.Char" or "Char" or "char" => "Char",
				"System.String" or "String" or "string" => "String",
				"System.Object" or "Object" or "object" => "Object",
				"System.Void" or "Void" or "void" => "Void",
				_ => type,
			};
		}
		if (string.Equals(options.Language, "IL", StringComparison.OrdinalIgnoreCase))
		{
			return type switch
			{
				"bool" or "Boolean" => "Boolean",
				"byte" or "Byte" => "Byte",
				"sbyte" or "SByte" => "SByte",
				"short" or "Int16" => "Int16",
				"ushort" or "UInt16" => "UInt16",
				"int" or "Int32" => "Int32",
				"uint" or "UInt32" => "UInt32",
				"long" or "Int64" => "Int64",
				"ulong" or "UInt64" => "UInt64",
				"float" or "Single" => "Single",
				"double" or "Double" => "Double",
				"decimal" or "Decimal" => "Decimal",
				"char" or "Char" => "Char",
				"string" or "String" => "String",
				"object" or "Object" => "Object",
				"void" or "Void" => "Void",
				_ => type,
			};
		}
		return type switch
		{
			"Boolean" or "System.Boolean" => "bool",
			"Byte" or "System.Byte" => "byte",
			"SByte" or "System.SByte" => "sbyte",
			"Int16" or "System.Int16" => "short",
			"UInt16" or "System.UInt16" => "ushort",
			"Int32" or "System.Int32" => "int",
			"UInt32" or "System.UInt32" => "uint",
			"Int64" or "System.Int64" => "long",
			"UInt64" or "System.UInt64" => "ulong",
			"Single" or "System.Single" => "float",
			"Double" or "System.Double" => "double",
			"Decimal" or "System.Decimal" => "decimal",
			"Char" or "System.Char" => "char",
			"String" or "System.String" => "string",
			"Object" or "System.Object" => "object",
			"Void" or "System.Void" => "void",
			_ => type,
		};
	}

	public static string FormatStackFrame(StackFrameItemViewModel frame, DebugCallStackDisplayOptions options)
	{
		string raw = frame.FunctionName;
		string head = raw;
		int paren = raw.IndexOf('(');
		if (paren >= 0)
			head = raw[..paren];
		int lastDot = head.LastIndexOf('.');
		string methodName = lastDot >= 0 ? head[(lastDot + 1)..] : head;
		string qualified = head;
		if (!options.ShowDeclaringType && !options.ShowNamespace)
		{
			qualified = head;
		}
		else
		{
			var prefix = new List<string>();
			if (options.ShowNamespace && !string.IsNullOrWhiteSpace(frame.Namespace))
				prefix.Add(frame.Namespace);
			if (options.ShowDeclaringType && !string.IsNullOrWhiteSpace(frame.DeclaringType))
				prefix.Add(frame.DeclaringType);
			prefix.Add(methodName);
			qualified = string.Join(".", prefix);
		}
		string parameters = "";
		if (frame.Parameters.Count > 0 && (options.ShowParameterTypes || options.ShowParameterNames || options.ShowParameterValues))
		{
			var parts = new List<string>();
			foreach (var (rawType, name) in frame.Parameters)
			{
				var piece = new List<string>();
				if (options.ShowParameterTypes)
					piece.Add(FormatCallStackType(rawType, options));
				if (options.ShowParameterNames)
					piece.Add(name);
				if (options.ShowParameterValues && frame.ParameterValues.TryGetValue(name, out string? value))
					piece.Add("= " + value);
				parts.Add(string.Join(" ", piece));
			}
			parameters = "(" + string.Join(", ", parts) + ")";
		}
		else if (paren >= 0 && options.ShowParameterTypes && frame.Parameters.Count == 0)
		{
			parameters = raw[paren..];
		}
		string text = qualified + parameters;
		if (options.ShowReturnType && !string.IsNullOrWhiteSpace(frame.ReturnType))
			text = frame.ReturnType + " " + text;
		if (options.ShowIntrinsicKeywords && !string.IsNullOrWhiteSpace(frame.IntrinsicKeyword))
			text = frame.IntrinsicKeyword + " " + text;
		text += $" — {frame.FileDisplay}:{frame.Line}";
		if (options.ShowModuleNames && !string.IsNullOrWhiteSpace(frame.ModuleName))
			text += $" [{frame.ModuleName}]";
		if (options.ShowTokens && frame.Token != 0)
			text += $" [{frame.TokenText}]";
		if (options.ShowFunctionOffset && frame.FunctionOffset is { } ipOffset)
		{
			string offsetText = options.UseHexadecimal
				? "0x" + FormatOffsetDigits(ipOffset, options.UseDigitSeparators, 16)
				: FormatOffsetDigits(ipOffset, options.UseDigitSeparators, 10);
			text += $" (IL={offsetText})";
		}
		if (options.ShowFunctionOffset && frame.InstructionPointer is { } nativeIp && nativeIp != 0)
		{
			string nativeText = options.UseHexadecimal
				? "0x" + FormatOffsetDigits(nativeIp, options.UseDigitSeparators, 16)
				: FormatOffsetDigits(nativeIp, options.UseDigitSeparators, 10);
			text += $", Native={nativeText}";
		}
		return text;
	}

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
	public string SelectedFrameDisplay => _selectedFrame is null ? Localization.T("No frame selected") : _selectedFrame.DisplayText;

	// ---------------------------------------------------------------------
	// Public operations
	// ---------------------------------------------------------------------

	public async Task<bool> LaunchFromUiAsync()
	{
		if (!LaunchEnvironment.TryGetVariables(out var environment, out string? envError))
		{
			ReportUiError(envError ?? Localization.T("Invalid environment variables."));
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
				ReportUiError(envError ?? Localization.T("Invalid environment variables."));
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
			ReportUiError(Localization.T("Debugger service is not available. Ensure the debugger extension is loaded."));
			return false;
		}
		if (request is null)
		{
			ReportUiError(Localization.T("Enter a program path to launch (a .dll or executable)."));
			return false;
		}
		if (string.IsNullOrWhiteSpace(request.ProgramPath))
		{
			ReportUiError(Localization.T("Enter a program path to launch (a .dll or executable)."));
			return false;
		}

		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(request.ProgramPath.Trim());
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid program path: {0}"), ex.Message));
			return false;
		}
		if (Directory.Exists(fullPath))
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("The program path is a directory, not a program: {0}"), fullPath));
			return false;
		}
		if (!File.Exists(fullPath))
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Program not found: {0}"), fullPath));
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
				ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid working directory: {0}"), ex.Message));
				return false;
			}
			if (!Directory.Exists(resolvedWorkingDirectory))
			{
				ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Working directory not found: {0}"), resolvedWorkingDirectory));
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
					ReportUiError(Localization.T("Environment variable names cannot be empty."));
					return false;
				}
				if (pair.Key.Contains('=', StringComparison.Ordinal))
				{
					ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Environment variable name '{0}' cannot contain '='."), pair.Key));
					return false;
				}
				environment[pair.Key] = pair.Value ?? "";
			}
			if (environment.Count == 0)
				environment = null;
		}

		if (_isBusy)
		{
			SetStatus(Localization.T("A debug operation is already in progress."));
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
		{
			normalized = normalized with
			{
				JustMyCode = _debuggerSettings.EnableJustMyCodeDebugging,
				PropertyEvalAndFunctionCalls = _debuggerSettings.PropertyEvalAndFunctionCalls,
				UseStringConversionFunction = _debuggerSettings.UseStringConversionFunction,
				EnableManagedDebuggingAssistants = _debuggerSettings.EnableManagedDebuggingAssistants,
				IgnoreBreakInstructions = _debuggerSettings.IgnoreBreakInstructions,
				AsyncDebugging = _debuggerSettings.AsyncDebugging,
				StepOverPropertiesAndOperators = _debuggerSettings.StepOverPropertiesAndOperators,
				SuppressJitOptimizationProgramModules = _debuggerSettings.SuppressJITOptimization_ProgramModules,
				SuppressJitOptimizationSystemModules = _debuggerSettings.SuppressJITOptimization_SystemModules,
				UseMemoryModules = _debuggerSettings.UseMemoryModules,
				PreventManagedDebuggerDetection = _debuggerSettings.PreventManagedDebuggerDetection,
				AntiIsDebuggerPresent = _debuggerSettings.AntiIsDebuggerPresent,
				AntiCheckRemoteDebuggerPresent = _debuggerSettings.AntiCheckRemoteDebuggerPresent,
				AntiNtRaiseHardError = _debuggerSettings.AntiNtRaiseHardError,
				AntiCloseHandle = _debuggerSettings.AntiCloseHandle,
				BreakAllProcesses = _debuggerSettings.BreakAllProcesses,
				EvaluatorLanguage = _selectedEvaluatorLanguage,
			};
		}
		DebugProcessSessionViewModel entry;
		try
		{
			entry = EnsureProcessForNewSession(fullPath, 0, normalized.DebugEngine);
			service = entry.Service;
			_service = service;
			_advancedService = service as IAdvancedDapDebuggerService;
			_extendedService = _service as IDapExtendedDebuggerService;
		}
		catch (Exception ex)
		{
			ReportUiError(ex.Message);
			return false;
		}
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
			entry.ViewState = DebuggerViewState.Launching;
			SetState(DebuggerViewState.Launching);
			string launchText = string.Format(CultureInfo.CurrentCulture, Localization.T("Launching {0}…"), Path.GetFileName(fullPath));
			SetStatus(launchText);
			AppendDebugLine($"Launching {fullPath}{(string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments!.Trim())}");
			LogMain($"Debugger: launching {fullPath}{(string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments!.Trim())}");

			// Push breakpoints to the service first: the engine buffers them and applies them before
			// the debuggee starts, so early breakpoints such as the first method call are never missed.
			await SyncAllBreakpointsAsync().ConfigureAwait(true);
			await SyncModuleBreakpointsAsync(service).ConfigureAwait(true);
			await ApplySessionBreakAtAsync(service, normalized).ConfigureAwait(true);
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
						throw new InvalidOperationException(Localization.T("Environment variables require an advanced DAP debugger service."));
					info = await service.LaunchAsync(fullPath, arguments, resolvedWorkingDirectory, request.StopAtEntry, _lifetimeCts.Token).ConfigureAwait(true);
				}
			}
			catch (Exception ex)
			{
				entry.ViewState = DebuggerViewState.NotDebugging;
				entry.StatusText = Localization.T("Launch failed");
				FailSession(Localization.T("Launch failed"), ex);
				return false;
			}
			if (_disposed)
				return false;

			_lastSession = info;
			entry.LastSession = info;
			entry.FilePath = fullPath;
			if (info.ProcessId > 0)
				entry.ProcessId = info.ProcessId;
			entry.ViewState = DebuggerViewState.Running;
			UpdateProcessInfo(info, exited: false);
			StartElapsed();
			MarkBreakpointsLive();
			if (Breakpoints.Any(b => b.IsFunctionBreakpoint) || _sessionFunctionBreakpoints.Count > 0)
				await SyncFunctionBreakpointsAsync().ConfigureAwait(true);
			await SyncDirtyBreakpointsAsync().ConfigureAwait(true);
			if (_disposed)
				return false;
			ExceptionSettings.ApplyCapabilities(_advancedService?.AdapterCapabilities);
			RaiseAdapterCapabilityState();
			if (_applySettingsBehavior)
			{
				_showVariablesPane = _debuggerSettings.AutoOpenLocalsWindow;
				OnPropertyChanged(nameof(ShowVariablesPane));
			}

			string? state = service.CurrentSession?.State ?? info.State;
			if (string.Equals(state, "Exited", StringComparison.OrdinalIgnoreCase))
			{
				entry.ViewState = DebuggerViewState.Exited;
				entry.ExitCode = service.CurrentSession?.ExitCode ?? info.ExitCode;
				SetExited(service.CurrentSession ?? info);
				return true;
			}

			if (_viewState == DebuggerViewState.Launching)
			{
				if (string.Equals(state, "Stopped", StringComparison.OrdinalIgnoreCase) || service.IsStopped)
				{
					// The stopped event is queued (or already handled); keep the paused indicator
					// until the event handler refreshes threads/stack/variables.
					entry.ViewState = DebuggerViewState.Paused;
					SetState(DebuggerViewState.Paused);
				}
				else
				{
					entry.ViewState = DebuggerViewState.Running;
					SetState(DebuggerViewState.Running);
					SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Running — {0} (PID {1})"), Path.GetFileName(fullPath), (info.ProcessId > 0 ? info.ProcessId : service.CurrentSession?.ProcessId ?? 0)));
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
			ReportUiError(Localization.T("Enter a valid positive process id to attach."));
			return Task.FromResult(false);
		}
		return AttachAsync(pid);
	}

	public Task<bool> AttachAsync(int processId) =>
		AttachAsync(new DebuggerAttachRequest(processId));

	public async Task<bool> AttachAsync(DebuggerAttachRequest request)
	{
		if (_disposed)
			return false;
		var service = _service;
		if (service is null)
		{
			ReportUiError(Localization.T("Debugger service is not available. Ensure the debugger extension is loaded."));
			return false;
		}
		if (request is null || request.ProcessId <= 0)
		{
			ReportUiError(Localization.T("Enter a valid positive process id to attach."));
			return false;
		}
		int processId = request.ProcessId;
		if (_isBusy)
		{
			SetStatus(Localization.T("A debug operation is already in progress."));
			return false;
		}

		DebugProcessSessionViewModel attachEntry;
		try
		{
			attachEntry = EnsureProcessForNewSession($"process:{processId}", processId, request.EngineId);
			service = attachEntry.Service;
			_service = service;
			_advancedService = service as IAdvancedDapDebuggerService;
			_extendedService = _service as IDapExtendedDebuggerService;
		}
		catch (Exception ex)
		{
			ReportUiError(ex.Message);
			return false;
		}
		SetBusy(true);
		try
		{
			_lastLaunchRequest = null;
			ResetForNewSession();
			attachEntry.FilePath = $"process:{processId}";
			attachEntry.ProcessId = processId;
			attachEntry.ViewState = DebuggerViewState.Launching;
			SetState(DebuggerViewState.Launching);
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Attaching to process {0}…"), processId));
			AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Attaching to process {0}…"), processId));
			LogMain($"Debugger: attaching to process {processId}");

			await SyncAllBreakpointsAsync().ConfigureAwait(true);
			await SyncModuleBreakpointsAsync(service).ConfigureAwait(true);
			if (_disposed)
				return false;

			DebugSessionInfo info;
			try
			{
				info = service is IDapAttachRequestService attachRequestService
					? await attachRequestService.AttachAsync(request, _lifetimeCts.Token).ConfigureAwait(true)
					: await service.AttachAsync(processId, _lifetimeCts.Token).ConfigureAwait(true);
			}
			catch (Exception ex)
			{
				attachEntry.ViewState = DebuggerViewState.NotDebugging;
				attachEntry.StatusText = Localization.T("Attach failed");
				FailSession(Localization.T("Attach failed"), ex);
				return false;
			}
			if (_disposed)
				return false;

			_lastSession = info;
			attachEntry.LastSession = info;
			attachEntry.ProcessId = info.ProcessId > 0 ? info.ProcessId : processId;
			if (!string.IsNullOrWhiteSpace(info.FilePath))
				attachEntry.FilePath = info.FilePath;
			attachEntry.ViewState = DebuggerViewState.Running;
			UpdateProcessInfo(info, exited: false);
			StartElapsed();
			MarkBreakpointsLive();
			if (Breakpoints.Any(b => b.IsFunctionBreakpoint) || _sessionFunctionBreakpoints.Count > 0)
				await SyncFunctionBreakpointsAsync().ConfigureAwait(true);
			await SyncDirtyBreakpointsAsync().ConfigureAwait(true);
			if (_disposed)
				return false;
			ExceptionSettings.ApplyCapabilities(_advancedService?.AdapterCapabilities);
			RaiseAdapterCapabilityState();

			string? state = service.CurrentSession?.State ?? info.State;
			if (string.Equals(state, "Exited", StringComparison.OrdinalIgnoreCase))
			{
				attachEntry.ViewState = DebuggerViewState.Exited;
				attachEntry.ExitCode = service.CurrentSession?.ExitCode ?? info.ExitCode;
				SetExited(service.CurrentSession ?? info);
				return true;
			}
			if (_viewState == DebuggerViewState.Launching)
			{
				if (string.Equals(state, "Stopped", StringComparison.OrdinalIgnoreCase) || service.IsStopped)
				{
					attachEntry.ViewState = DebuggerViewState.Paused;
					SetState(DebuggerViewState.Paused);
				}
				else
				{
					attachEntry.ViewState = DebuggerViewState.Running;
					SetState(DebuggerViewState.Running);
					SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Attached to process {0} — running."), processId));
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

	public async Task<bool> AttachManyAsync(IReadOnlyList<int> processIds)
	{
		bool any = false;
		foreach (int pid in processIds ?? Array.Empty<int>())
		{
			if (_disposed)
				break;
			any |= await AttachAsync(pid).ConfigureAwait(true);
		}
		return any;
	}

	public async Task<bool> AttachManyAsync(IReadOnlyList<DebuggerAttachRequest> requests)
	{
		bool any = false;
		foreach (var request in requests ?? Array.Empty<DebuggerAttachRequest>())
		{
			if (_disposed)
				break;
			if (request is null)
				continue;
			any |= await AttachAsync(request).ConfigureAwait(true);
		}
		return any;
	}

	public async Task<bool> ContinueProcessAsync(DebugProcessSessionViewModel? process)
	{
		if (process is null || _disposed)
			return false;
		if (ReferenceEquals(process, _activeProcess))
			return await ContinueAsync().ConfigureAwait(true);
		try
		{
			await process.Service.ContinueAsync(_lifetimeCts.Token).ConfigureAwait(true);
			process.ViewState = DebuggerViewState.Running;
			process.PauseReason = "";
			RaiseProcessCommandStates();
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Continue failed for {0}: {1}"), process.ProcessName, ex.Message));
			return false;
		}
	}

	public async Task<bool> PauseProcessAsync(DebugProcessSessionViewModel? process)
	{
		if (process is null || _disposed)
			return false;
		if (ReferenceEquals(process, _activeProcess))
			return await PauseAsync().ConfigureAwait(true);
		try
		{
			await process.Service.PauseAsync(_lifetimeCts.Token).ConfigureAwait(true);
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Break failed for {0}: {1}"), process.ProcessName, ex.Message));
			return false;
		}
	}

	public Task<bool> StepOverCurrentProcessAsync() => StepProcessAsync(_activeProcess, 1);
	public Task<bool> StepIntoCurrentProcessAsync() => StepProcessAsync(_activeProcess, 2);
	public Task<bool> StepOutCurrentProcessAsync() => StepProcessAsync(_activeProcess, 3);

	public Task<bool> StepOverProcessAsync(DebugProcessSessionViewModel? process) => StepProcessAsync(process, 1);
	public Task<bool> StepIntoProcessAsync(DebugProcessSessionViewModel? process) => StepProcessAsync(process, 2);
	public Task<bool> StepOutProcessAsync(DebugProcessSessionViewModel? process) => StepProcessAsync(process, 3);

	private async Task<bool> StepProcessAsync(DebugProcessSessionViewModel? process, int kind)
	{
		if (process is null || _disposed)
			return false;
		if (ReferenceEquals(process, _activeProcess))
		{
			return kind switch
			{
				1 => await StepOverAsync().ConfigureAwait(true),
				2 => await StepIntoAsync().ConfigureAwait(true),
				_ => await StepOutAsync().ConfigureAwait(true),
			};
		}
		if (!process.IsPaused)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Process {0} is not paused and cannot be stepped."), process.ProcessName));
			return false;
		}
		try
		{
			process.Service.GetType();
			switch (kind)
			{
				case 1: await process.Service.StepOverAsync(_lifetimeCts.Token).ConfigureAwait(true); break;
				case 2: await process.Service.StepIntoAsync(_lifetimeCts.Token).ConfigureAwait(true); break;
				default: await process.Service.StepOutAsync(_lifetimeCts.Token).ConfigureAwait(true); break;
			}
			process.ViewState = DebuggerViewState.Running;
			process.PauseReason = "";
			RaiseProcessCommandStates();
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Stepping {0} ({1})…"), process.ProcessName, (kind == 1 ? Localization.T("over") : kind == 2 ? Localization.T("into") : Localization.T("out"))));
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Step failed for {0}: {1}"), process.ProcessName, ex.Message));
			return false;
		}
	}

	public async Task<bool> DetachProcessAsync(DebugProcessSessionViewModel? process)
	{
		if (process is null || _disposed || process.Advanced is null)
			return false;
		if (ReferenceEquals(process, _activeProcess))
			return await DetachAsync().ConfigureAwait(true);
		try
		{
			await process.Advanced.DetachAsync(_lifetimeCts.Token).ConfigureAwait(true);
			process.ViewState = DebuggerViewState.Exited;
			process.StatusText = Localization.T("Detached");
			RaiseProcessCommandStates();
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Detach failed for {0}: {1}"), process.ProcessName, ex.Message));
			return false;
		}
	}

	public async Task<bool> TerminateProcessAsync(DebugProcessSessionViewModel? process)
	{
		if (process is null || _disposed)
			return false;
		if (ReferenceEquals(process, _activeProcess))
		{
			bool ok = await StopAsync().ConfigureAwait(true);
			process.ViewState = DebuggerViewState.Exited;
			RaiseProcessCommandStates();
			return ok;
		}
		try
		{
			await process.Service.TerminateAsync(_lifetimeCts.Token).ConfigureAwait(true);
			process.ViewState = DebuggerViewState.Exited;
			process.ExitCode ??= process.LastSession?.ExitCode;
			RaiseProcessCommandStates();
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Terminate failed for {0}: {1}"), process.ProcessName, ex.Message));
			return false;
		}
	}

	public async Task<bool> BreakAllAsync()
	{
		bool any = false;
		foreach (var process in _processes.ToList())
		{
			if (_disposed)
				break;
			if (!process.IsRunning || process.Service.CurrentSession is null)
				continue;
			try
			{
				await process.Service.PauseAsync(_lifetimeCts.Token).ConfigureAwait(true);
				any = true;
			}
			catch (Exception ex)
			{
				AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Break failed for {0}: {1}"), process.ProcessName, ex.Message));
			}
		}
		if (any)
			SetStatus(Localization.T("Break all requested."));
		return any;
	}

	public async Task<bool> ContinueAllAsync()
	{
		bool any = false;
		foreach (var process in _processes.ToList())
		{
			if (_disposed)
				break;
			if (!process.CanContinue)
				continue;
			if (ReferenceEquals(process, _activeProcess))
			{
				any |= await ContinueAsync().ConfigureAwait(true);
				continue;
			}
			try
			{
				await process.Service.ContinueAsync(_lifetimeCts.Token).ConfigureAwait(true);
				process.ViewState = DebuggerViewState.Running;
				process.PauseReason = "";
				any = true;
			}
			catch (Exception ex)
			{
				AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Continue failed for {0}: {1}"), process.ProcessName, ex.Message));
			}
		}
		RaiseProcessCommandStates();
		return any;
	}

	public async Task<bool> DetachAllAsync()
	{
		bool any = false;
		foreach (var process in _processes.ToList())
		{
			if (_disposed)
				break;
			if (process.IsExited || process.Advanced is null || process.Service.CurrentSession is null)
				continue;
			any |= await DetachProcessAsync(process).ConfigureAwait(true);
		}
		return any;
	}

	public async Task<bool> TerminateAllAsync()
	{
		bool any = false;
		foreach (var process in _processes.ToList())
		{
			if (_disposed)
				break;
			if (process.IsExited || process.Service.CurrentSession is null)
				continue;
			any |= await TerminateProcessAsync(process).ConfigureAwait(true);
		}
		return any;
	}

	private async Task RefreshActiveProcessInspectionAsync()
	{
		var service = _service;
		if (_disposed || service is null || _viewState != DebuggerViewState.Paused)
			return;
		int serial = ++_stopSerial;
		int tree = ++_variableTreeGeneration;
		try
		{
			var threads = await service.GetThreadsAsync(_lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed || serial != _stopSerial)
				return;
			PopulateThreads(threads, preferredThreadId: 0);
			if (SelectedThread is { } thread)
			{
				var frames = await service.GetStackTraceAsync(thread.Id, _lifetimeCts.Token).ConfigureAwait(true);
				if (_disposed || serial != _stopSerial)
					return;
				PopulateStackFrames(frames);
				if (SelectedFrame is { } frame)
					await LoadScopesForFrameAsync(frame.Id, serial, tree).ConfigureAwait(true);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load inspection for {0}: {1}"), _activeProcess?.ProcessName ?? Localization.T("process"), ex.Message));
		}
	}

	public async Task<bool> RefreshInspectionAsync()
	{
		if (_disposed || _service is null || _viewState != DebuggerViewState.Paused)
			return false;
		if (_selectedFrame is { } frame)
		{
			int tree = ++_variableTreeGeneration;
			await LoadScopesForFrameAsync(frame.Id, _stopSerial, tree).ConfigureAwait(true);
		}
		await ReevaluateAllWatchesAsync().ConfigureAwait(true);
		await RefreshAutosAsync().ConfigureAwait(true);
		if (_showStaticFieldsPane)
			await RefreshStaticFieldsAsync().ConfigureAwait(true);
		return true;
	}

	private async Task ApplySessionBreakAtAsync(IDapDebuggerService service, DapLaunchRequest request)
	{
		if (request.BreakAt is not (DapBreakAtKind.ModuleCctorOrEntryPoint or DapBreakAtKind.CreateProcess))
			return;
		if (service is not IDapFunctionBreakpointService functionService)
		{
			AppendDebugLine("Break at Module .cctor or Entry Point: adapter does not support function breakpoints.");
			return;
		}
		var extra = new List<DapFunctionBreakpointSpec>();
		try
		{
			dnlib.DotNet.ModuleDef? module = _main.Workspace.Assemblies
				.FirstOrDefault(a => string.Equals(NormalizePath(a.Path), NormalizePath(request.ProgramPath), StringComparison.Ordinal))
				?.Module;
			if (module is null)
				module = dnlib.DotNet.ModuleDefMD.Load(request.ProgramPath);
			var entryPoint = module.EntryPoint;
			if (entryPoint is not null)
				extra.Add(new DapFunctionBreakpointSpec(FormatFunctionName(entryPoint), Enabled: true));
			var globalType = module.Types.FirstOrDefault(t => t.Name == "<Module>");
			var moduleCctor = globalType?.FindStaticConstructor();
			if (moduleCctor is not null && moduleCctor.Body is not null)
				extra.Add(new DapFunctionBreakpointSpec(FormatFunctionName(moduleCctor), Enabled: true));
		}
		catch (Exception ex)
		{
			AppendDebugLine($"Break at Module .cctor or Entry Point: could not read entry point metadata: {ex.Message}");
		}
		if (extra.Count == 0)
			return;
		foreach (var entry in extra)
		{
			if (!_sessionFunctionBreakpoints.Any(e => string.Equals(e.Name, entry.Name, StringComparison.Ordinal)))
				_sessionFunctionBreakpoints.Add(entry);
		}
		var combined = Breakpoints.Where(b => b.IsFunctionBreakpoint).Select(b => b.ToFunctionSpec())
			.Concat(_sessionFunctionBreakpoints)
			.ToList();
		try
		{
			await functionService.SetFunctionBreakpointsAsync(combined, _lifetimeCts.Token).ConfigureAwait(true);
			AppendDebugLine($"Break at entry: set {extra.Count} function breakpoint(s): {string.Join(", ", extra.Select(e => e.Name))}");
		}
		catch (Exception ex)
		{
			AppendDebugLine($"Break at entry function breakpoint failed: {ex.Message}");
		}
	}

	private static string FormatFunctionName(dnlib.DotNet.MethodDef method)
	{
		var parts = new Stack<string>();
		for (var type = method.DeclaringType; type is not null; type = type.DeclaringType)
			parts.Push(type.Name?.String ?? "");
		string typeName = string.Join(".", parts);
		string ns = method.DeclaringType?.Namespace?.String ?? "";
		if (ns.Length > 0)
			typeName = ns + "." + typeName;
		if (string.IsNullOrWhiteSpace(typeName))
			typeName = "<Module>";
		return typeName + "::" + method.Name;
	}

	public Task<bool> ContinueAsync()
	{
		_pendingStepKind = 0;
		_autoStepLoops = 0;
		return ResumeAsync(Localization.T("Continuing…"), Localization.T("Continuing"), ct => _service!.ContinueAsync(ct));
	}

	public async Task<bool> PauseAsync()
	{
		if (_disposed)
			return false;
		var service = _service;
		if (service is null)
		{
			ReportUiError(Localization.T("Debugger service is not available."));
			return false;
		}
		if (_viewState != DebuggerViewState.Running)
		{
			SetStatus(Localization.T("The debuggee is not running."));
			return false;
		}
		try
		{
			SetStatus(Localization.T("Pausing…"));
			await service.PauseAsync(_lifetimeCts.Token).ConfigureAwait(true);
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Pause failed: {0}"), ex.Message));
			return false;
		}
	}

	public Task<bool> StepOverAsync()
	{
		_pendingStepKind = 1;
		_autoStepLoops = 0;
		return ResumeAsync(Localization.T("Stepping over…"), Localization.T("Step over"), ct => _service!.StepOverAsync(ct));
	}

	public Task<bool> StepIntoAsync()
	{
		_pendingStepKind = 2;
		_autoStepLoops = 0;
		return ResumeAsync(Localization.T("Stepping into…"), Localization.T("Step into"), ct => _service!.StepIntoAsync(ct));
	}

	public Task<bool> StepOutAsync()
	{
		_pendingStepKind = 3;
		_autoStepLoops = 0;
		return ResumeAsync(Localization.T("Stepping out…"), Localization.T("Step out"), ct => _service!.StepOutAsync(ct));
	}

	private async Task<bool> ResumeAsync(string statusText, string logText, Func<CancellationToken, Task> action)
	{
		if (_disposed)
			return false;
		var service = _service;
		if (service is null)
		{
			ReportUiError(Localization.T("Debugger service is not available."));
			return false;
		}
		if (_viewState != DebuggerViewState.Paused)
		{
			SetStatus(Localization.T("The debuggee is not paused."));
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
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("{0} failed: {1}"), logText, ex.Message));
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
				SetStatus(Localization.T("Stopping process…"));
				AppendDebugLine("Stopping process (no debugging)…");
				await _extendedExtension.StopAsync(noDebugId, _lifetimeCts.Token).ConfigureAwait(true);
				if (_disposed)
					return true;
				var noDebugSession = _lastSession;
				_noDebugMode = false;
				_noDebugSessionId = null;
				SetExited(noDebugSession);
				SetStatus(Localization.T("Process stopped."));
				return true;
			}
			catch (Exception ex)
			{
				ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Stop failed: {0}"), ex.Message));
				return false;
			}
		}
		var service = _service;
		if (service is null)
		{
			ReportUiError(Localization.T("Debugger service is not available."));
			return false;
		}
		if (_viewState is DebuggerViewState.NotDebugging or DebuggerViewState.Exited && service.CurrentSession is null)
			return false;

		try
		{
			SetStatus(Localization.T("Stopping debug session…"));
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
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Stop failed: {0}"), ex.Message));
			return false;
		}
	}

	public async Task<bool> DetachAsync()
	{
		if (_disposed)
			return false;
		if (_noDebugMode)
		{
			ReportUiError(Localization.T("Detach is only available for a debug session."));
			return false;
		}
		var advanced = _advancedService;
		if (_service is null || advanced is null)
		{
			ReportUiError(Localization.T("Detach is not supported by the current debugger adapter."));
			return false;
		}
		if (_viewState is not (DebuggerViewState.Running or DebuggerViewState.Paused))
		{
			SetStatus(Localization.T("The debuggee is not running."));
			return false;
		}
		try
		{
			SetStatus(Localization.T("Detaching from debuggee…"));
			await advanced.DetachAsync(_lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return true;
			var session = _service.CurrentSession ?? _lastSession;
			SetExited(session);
			SetStatus(Localization.T("Detached — the debuggee continues running without the debugger."));
			AppendDebugLine("Detached from debuggee (debuggee left running).");
			LogMain("Debugger: detached (debuggee left running).");
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Detach failed: {0}"), ex.Message));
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
			ReportUiError(Localization.T("Debugger service is not available."));
			return false;
		}
		if (_noDebugMode)
		{
			ReportUiError(Localization.T("Restart is only available for a debug session."));
			return false;
		}
		var request = _lastLaunchRequest;
		if (request is null)
		{
			ReportUiError(Localization.T("Restart is only available after launching a program (not after attaching)."));
			return false;
		}
		if (_isBusy)
		{
			SetStatus(Localization.T("A debug operation is already in progress."));
			return false;
		}
		try
		{
			if (service.CurrentSession is not null)
			{
				SetStatus(Localization.T("Restarting debug session…"));
				AppendDebugLine(Localization.T("Restarting debug session…"));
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
			ReportUiError(envError ?? Localization.T("Invalid environment variables."));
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
			ReportUiError(Localization.T("Start Without Debugging requires the debugger extension."));
			return false;
		}
		if (string.IsNullOrWhiteSpace(programPath))
		{
			ReportUiError(Localization.T("Enter a program path to launch (a .dll or executable)."));
			return false;
		}
		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(programPath.Trim());
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid program path: {0}"), ex.Message));
			return false;
		}
		if (Directory.Exists(fullPath))
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("The program path is a directory, not a program: {0}"), fullPath));
			return false;
		}
		if (!File.Exists(fullPath))
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Program not found: {0}"), fullPath));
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
				ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid working directory: {0}"), ex.Message));
				return false;
			}
			if (!Directory.Exists(resolvedWorkingDirectory))
			{
				ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Working directory not found: {0}"), resolvedWorkingDirectory));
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
					ReportUiError(Localization.T("Environment variable names cannot be empty."));
					return false;
				}
				if (pair.Key.Contains('=', StringComparison.Ordinal))
				{
					ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Environment variable name '{0}' cannot contain '='."), pair.Key));
					return false;
				}
				envCopy[pair.Key] = pair.Value ?? "";
			}
		}
		if (_isBusy)
		{
			SetStatus(Localization.T("A debug operation is already in progress."));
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
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Starting {0} without debugging…"), Path.GetFileName(fullPath)));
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
				FailSession(Localization.T("Start without debugging failed"), ex);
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
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Running without debugging — {0} (PID {1})"), Path.GetFileName(fullPath), info.ProcessId));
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
			ReportUiError(Localization.T("Enter one or more positive line numbers (for example 13 or 13; 14)."));
			return false;
		}
		if (string.IsNullOrWhiteSpace(SourceFilePath))
		{
			ReportUiError(Localization.T("Enter a source file path for the breakpoint(s)."));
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
			ReportUiError(Localization.T("Enter a source file path for the breakpoint(s)."));
			return false;
		}
		if (lines is null || lines.Count == 0)
		{
			ReportUiError(Localization.T("Enter at least one line number for the breakpoint(s)."));
			return false;
		}
		var cleanLines = new List<int>();
		foreach (int line in lines)
		{
			if (line <= 0)
			{
				ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid breakpoint line '{0}'. Line numbers must be positive."), line));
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
			ReportUiError(Localization.T("Enter a source file path for the breakpoint(s)."));
			return false;
		}
		if (specs is null || specs.Count == 0)
		{
			ReportUiError(Localization.T("Enter at least one line number for the breakpoint(s)."));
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
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid breakpoint line '{0}'. Line numbers must be positive."), line));
			return false;
		}
		if (string.IsNullOrWhiteSpace(filePath))
		{
			ReportUiError(Localization.T("Enter a source file path for the breakpoint(s)."));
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
		if (breakpoint.IsFunctionBreakpoint)
		{
			var functionSpec = new DapFunctionBreakpointSpec(
				breakpoint.FunctionName,
				spec.Enabled,
				spec.Condition,
				spec.HitCondition,
				spec.Labels);
			breakpoint.ApplyFunctionSpec(functionSpec);
			RaiseBreakpointState();
			return await SyncFunctionBreakpointsAsync().ConfigureAwait(true);
		}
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
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid source file path: {0}"), ex.Message));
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

	/// <summary>Adds or replaces a DAP function breakpoint (netcoredbg setFunctionBreakpoints).</summary>
	public async Task<bool> AddFunctionBreakpointAsync(DapFunctionBreakpointSpec spec)
	{
		if (_disposed || spec is null || string.IsNullOrWhiteSpace(spec.Name))
			return false;
		string name = spec.Name.Trim();
		var existing = Breakpoints.FirstOrDefault(b => b.IsFunctionBreakpoint &&
			string.Equals(b.FunctionName, name, StringComparison.Ordinal));
		if (existing is not null)
		{
			existing.ApplyFunctionSpec(spec with { Name = name });
		}
		else
		{
			Breakpoints.Add(BreakpointItemViewModel.ForFunction(spec with { Name = name }, pending: true));
		}
		RaiseBreakpointState();
		await SyncFunctionBreakpointsAsync().ConfigureAwait(true);
		return true;
	}

	public async Task<bool> UpdateFunctionBreakpointAsync(BreakpointItemViewModel breakpoint, DapFunctionBreakpointSpec spec)
	{
		if (_disposed || breakpoint is null || !breakpoint.IsFunctionBreakpoint)
			return false;
		if (string.IsNullOrWhiteSpace(spec.Name))
			return false;
		if (!string.Equals(breakpoint.FunctionName, spec.Name.Trim(), StringComparison.Ordinal))
		{
			// Replacing the function name is an add/remove pair.
			Breakpoints.Remove(breakpoint);
			var replacement = BreakpointItemViewModel.ForFunction(spec with { Name = spec.Name.Trim() }, pending: true);
			Breakpoints.Add(replacement);
		}
		else
		{
			breakpoint.ApplyFunctionSpec(spec with { Name = spec.Name.Trim() });
		}
		RaiseBreakpointState();
		return await SyncFunctionBreakpointsAsync().ConfigureAwait(true);
	}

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

		if (breakpoint.IsFunctionBreakpoint)
		{
			await SyncFunctionBreakpointsAsync().ConfigureAwait(true);
			return true;
		}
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

	public void ResetAllHitCounts()
	{
		foreach (var bp in Breakpoints)
			bp.ResetHitCount();
		if (_service is IDapHitCountResetService resetService)
			resetService.ResetHitCounts();
		SetStatus(Localization.T("Breakpoint hit counts reset."));
	}

	public void ResetHitCount(BreakpointItemViewModel? bp)
	{
		if (bp is null)
			return;
		bp.ResetHitCount();
		if (!bp.IsFunctionBreakpoint && _service is IDapHitCountResetService resetService)
			resetService.ResetHitCounts(bp.FilePath, bp.Line);
		SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Reset hit count for {0}."), bp.LocationText));
	}

	public string GetBreakpointRowCopyText(BreakpointItemViewModel? bp)
	{
		if (bp is null)
			return "";
		return string.Join("\t", bp.NameText, bp.LabelsText, bp.ConditionText, bp.HitCountValueText, bp.FilterText, bp.WhenHitText, bp.ModuleText, bp.StatusText);
	}

	public string BuildBreakpointsExportText()
	{
		var sb = new System.Text.StringBuilder();
		sb.AppendLine(Localization.T("Name\tLabels\tCondition\tHit Count\tFilter\tWhen Hit\tModule\tStatus"));
		foreach (var bp in Breakpoints)
			sb.AppendLine(GetBreakpointRowCopyText(bp));
		return sb.ToString();
	}

	public void CopySelectedOrAllBreakpoints()
	{
		string text = SelectedBreakpoint is not null ? GetBreakpointRowCopyText(SelectedBreakpoint) : BuildBreakpointsExportText();
		RaiseCopyText(text);
	}

	public void RequestExportBreakpoints() => SaveTextFileRequested?.Invoke(this, BuildBreakpointsExportText());

	public void SetSelectedBreakpoints(IEnumerable<BreakpointItemViewModel>? items)
	{
		SelectedBreakpoints.Clear();
		if (items is not null)
		{
			foreach (var item in items)
			{
				if (item is not null && Breakpoints.Contains(item))
					SelectedBreakpoints.Add(item);
			}
		}
		if (SelectedBreakpoints.Count > 0)
			SelectedBreakpoint = SelectedBreakpoints[0];
	}

	private List<BreakpointItemViewModel> GetSelectedOrDefaultBreakpoints(bool requireSelection)
	{
		var list = SelectedBreakpoints.ToList();
		if (list.Count == 0 && SelectedBreakpoint is not null)
			list.Add(SelectedBreakpoint);
		if (list.Count == 0)
			list = Breakpoints.ToList();
		if (requireSelection && SelectedBreakpoints.Count == 0 && SelectedBreakpoint is null)
			return new List<BreakpointItemViewModel>();
		return list;
	}

	public IReadOnlyList<BreakpointItemViewModel> GetMatchingBreakpoints() => VisibleBreakpoints.ToList();

	private List<SavedDebugBreakpoint> ToSavedBreakpoints(IEnumerable<BreakpointItemViewModel> items) =>
		items.Select(bp => bp.ToSaved()).Where(bp => bp is not null && (!string.IsNullOrWhiteSpace(bp.FilePath) || !string.IsNullOrWhiteSpace(bp.FunctionName))).Select(bp => bp!).ToList();

	public string ExportSelectedBreakpointsXml() =>
		DebugBreakpointXml.Serialize(ToSavedBreakpoints(GetSelectedOrDefaultBreakpoints(requireSelection: true)), Array.Empty<SavedDebuggerModuleBreakpoint>());

	public string ExportMatchingBreakpointsXml() =>
		DebugBreakpointXml.Serialize(ToSavedBreakpoints(VisibleBreakpoints), Array.Empty<SavedDebuggerModuleBreakpoint>());

	public string ExportAllBreakpointsXml() =>
		DebugBreakpointXml.Serialize(ToSavedBreakpoints(Breakpoints), Array.Empty<SavedDebuggerModuleBreakpoint>());

	public async Task<bool> ExportBreakpointsXmlToAsync(string path, bool selectedOnly, bool includeModuleBreakpoints = false)
	{
		if (string.IsNullOrWhiteSpace(path))
			return false;
		var items = selectedOnly ? GetSelectedOrDefaultBreakpoints(requireSelection: true) : VisibleBreakpoints.ToList();
		if (items.Count == 0 && selectedOnly)
			items = VisibleBreakpoints.ToList();
		var code = ToSavedBreakpoints(items);
		var modules = includeModuleBreakpoints ? _moduleBreakpoints.ExportSaved().ToList() : new List<SavedDebuggerModuleBreakpoint>();
		string xml = DebugBreakpointXml.Serialize(code, modules);
		try
		{
			await File.WriteAllTextAsync(path, xml).ConfigureAwait(true);
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Exported {0} code and {1} module breakpoint(s) to {2}."), code.Count, modules.Count, path));
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not export breakpoints: {0}"), ex.Message));
			return false;
		}
	}

	public string ExportMatchingModuleBreakpointsXml() =>
		DebugBreakpointXml.Serialize(Array.Empty<SavedDebugBreakpoint>(), _moduleBreakpoints.ExportSaved());

	public async Task<DebugBreakpointImportResult> ImportBreakpointsXmlAsync(string xml)
	{
		var result = DebugBreakpointXml.Deserialize(xml, ResolveLegacyBreakpointLocation);
		if (result.CodeBreakpoints.Count > 0)
		{
			// Group by file so each file's breakpoint list is replaced/merged through the normal sync path.
			var byFile = new Dictionary<string, List<BreakpointItemViewModel>>(PathComparer);
			foreach (var saved in result.CodeBreakpoints)
			{
				if (string.IsNullOrWhiteSpace(saved.FilePath) && string.IsNullOrWhiteSpace(saved.FunctionName))
					continue;
				if (!string.IsNullOrWhiteSpace(saved.FunctionName) && string.IsNullOrWhiteSpace(saved.FilePath))
				{
					var fspec = saved.ToFunctionSpec();
					if (!Breakpoints.Any(b => b.IsFunctionBreakpoint && string.Equals(b.FunctionName, fspec.Name, StringComparison.Ordinal)))
						Breakpoints.Add(BreakpointItemViewModel.ForFunction(fspec, pending: true));
					continue;
				}
				string fullPath;
				try { fullPath = Path.GetFullPath(saved.FilePath); }
				catch { fullPath = saved.FilePath; }
				if (!byFile.TryGetValue(fullPath, out var list))
				{
					list = Breakpoints.Where(b => !b.IsFunctionBreakpoint && PathsEqual(b.FilePath, fullPath)).ToList();
					byFile[fullPath] = list;
				}
				var spec = saved.ToSpec();
				int existing = list.FindIndex(b => b.Line == spec.Line);
				if (existing >= 0)
				{
					list[existing].ApplySpec(spec);
				}
				else
				{
					var item = new BreakpointItemViewModel(fullPath, spec.Line, pending: true);
					item.ApplySpec(spec);
					list.Add(item);
					Breakpoints.Add(item);
				}
			}
			_trackedBreakpointFiles.UnionWith(byFile.Keys);
			_dirtyBreakpointFiles.UnionWith(byFile.Keys);
			RaiseBreakpointState();
			foreach (var file in byFile.Keys)
				await SyncBreakpointFileAsync(file).ConfigureAwait(true);
			await SyncFunctionBreakpointsAsync().ConfigureAwait(true);
		}
		if (result.ModuleBreakpoints.Count > 0)
		{
			_moduleBreakpoints.ImportSaved(result.ModuleBreakpoints);
			PersistModuleBreakpoints();
		}
		if (result.Errors.Count > 0 && result.ImportedCount == 0)
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Breakpoint import failed: {0}"), string.Join("; ", result.Errors)));
		else
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Imported {0} code and {1} module breakpoint(s){2}."), result.CodeBreakpoints.Count, result.ModuleBreakpoints.Count, (result.Errors.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Localization.T(" ({0} skipped)"), result.Errors.Count) : "")));
		return result;
	}

	private SavedDebugBreakpoint? ResolveLegacyBreakpointLocation(string? moduleName, string? assemblyFullName, uint token, uint offset)
	{
		if (token == 0)
			return null;
		try
		{
			var assemblies = _main.Workspace.Assemblies;
			var assembly = assemblies.FirstOrDefault(a =>
				(!string.IsNullOrWhiteSpace(moduleName) && (PathsEqual(a.FileName, moduleName) || PathsEqual(a.ModuleName, moduleName) ||
					string.Equals(a.FileName, Path.GetFileName(moduleName), StringComparison.OrdinalIgnoreCase))) ||
				(!string.IsNullOrWhiteSpace(assemblyFullName) && string.Equals(a.Assembly?.FullName, assemblyFullName, StringComparison.Ordinal)));
			if (assembly is null)
				return null;
			var locations = new DebugCodeMappingService().GetMethodEntryLocations(assembly, new[] { (int)token });
			if (locations.Count == 0)
				return null;
			var location = locations[0];
			return new SavedDebugBreakpoint
			{
				FilePath = location.SourcePath,
				Line = location.SourceLine,
				Enabled = true,
			};
		}
		catch
		{
			return null;
		}
	}

	public async Task<bool> RemoveMatchingBreakpointsAsync()
	{
		var items = VisibleBreakpoints.ToList();
		if (items.Count == 0)
		{
			SetStatus(Localization.T("No matching breakpoints to remove."));
			return false;
		}
		foreach (var bp in items)
			await RemoveBreakpointAsync(bp).ConfigureAwait(true);
		SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Removed {0} matching breakpoint(s)."), items.Count));
		return true;
	}

	public async Task<bool> ToggleMatchingBreakpointsAsync()
	{
		var items = VisibleBreakpoints.ToList();
		if (items.Count == 0)
		{
			SetStatus(Localization.T("No matching breakpoints to toggle."));
			return false;
		}
		bool enable = !items.All(b => b.Enabled);
		foreach (var bp in items)
		{
			if (bp.Enabled == enable)
				continue;
			await SetBreakpointEnabledAsync(bp, enable).ConfigureAwait(true);
		}
		SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("{0} {1} matching breakpoint(s)."), (enable ? Localization.T("Enabled") : Localization.T("Disabled")), items.Count));
		return true;
	}

	public async Task<bool> SetBreakpointsEnabledAsync(bool enabled, bool selectedOnly)
	{
		var items = selectedOnly ? GetSelectedOrDefaultBreakpoints(requireSelection: false) : Breakpoints.ToList();
		if (items.Count == 0)
			return false;
		foreach (var bp in items)
		{
			if (bp.Enabled != enabled)
				await SetBreakpointEnabledAsync(bp, enabled).ConfigureAwait(true);
		}
		SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("{0} {1} breakpoint(s)."), (enabled ? Localization.T("Enabled") : Localization.T("Disabled")), items.Count));
		return true;
	}

	public Task<bool> RemoveSelectedBreakpointsAsync()
	{
		var items = GetSelectedOrDefaultBreakpoints(requireSelection: false);
		return RemoveBreakpointsCoreAsync(items);
	}

	private async Task<bool> RemoveBreakpointsCoreAsync(IReadOnlyList<BreakpointItemViewModel> items)
	{
		if (items.Count == 0)
			return false;
		foreach (var bp in items.ToList())
			await RemoveBreakpointAsync(bp).ConfigureAwait(true);
		return true;
	}

	public void GoToBreakpointSource(BreakpointItemViewModel? bp)
	{
		if (bp is null || bp.IsFunctionBreakpoint)
			return;
		GoToSourceRequested?.Invoke(this, (bp.FilePath, bp.Line, false));
	}

	public async Task<bool> ClearBreakpointsAsync()
	{
		if (_disposed)
			return false;
		if (Breakpoints.Count == 0)
			return true;
		var files = new HashSet<string>(_trackedBreakpointFiles, PathComparer);
		bool hadFunction = false;
		foreach (var bp in Breakpoints)
		{
			if (bp.IsFunctionBreakpoint)
				hadFunction = true;
			else
				files.Add(bp.FilePath);
		}
		Breakpoints.Clear();
		SelectedBreakpoint = null;
		RaiseBreakpointState();
		foreach (var file in files)
		{
			_trackedBreakpointFiles.Add(file);
			_dirtyBreakpointFiles.Add(file);
			await SyncBreakpointFileAsync(file).ConfigureAwait(true);
		}
		if (hadFunction || _sessionFunctionBreakpoints.Count > 0)
			await SyncFunctionBreakpointsAsync().ConfigureAwait(true);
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
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid source file path: {0}"), ex.Message));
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
				ReportUiError(Localization.T("Breakpoint entries cannot be empty."));
				return false;
			}
			if (spec.Line <= 0)
			{
				ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid breakpoint line '{0}'. Line numbers must be positive."), spec.Line));
				return false;
			}
			if (!seen.Add(spec.Line))
			{
				ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Duplicate breakpoint line {0}."), spec.Line));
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
		{
			if (!bp.IsFunctionBreakpoint && !string.IsNullOrWhiteSpace(bp.FilePath))
				files.Add(bp.FilePath);
		}
		foreach (var file in files)
			await SyncBreakpointFileAsync(file).ConfigureAwait(true);
		await SyncFunctionBreakpointsAsync().ConfigureAwait(true);
	}

	private async Task<bool> SyncFunctionBreakpointsAsync()
	{
		var items = Breakpoints.Where(b => b.IsFunctionBreakpoint).ToList();
		var specs = items.Select(b => b.ToFunctionSpec())
			.Concat(_sessionFunctionBreakpoints)
			.ToList();
		var service = _service;
		if (service is not IDapFunctionBreakpointService functionService)
		{
			foreach (var item in items)
				item.Update(new DebugBreakpointInfo(0, item.FunctionName, 0, false, Localization.T("Pending — adapter does not support setFunctionBreakpoints")), pending: true);
			if (items.Count > 0)
				SetStatus(Localization.T("Function breakpoints are unsupported by the current adapter."));
			RaiseBreakpointState();
			return false;
		}
		bool live = IsLiveSessionState(service.CurrentSession?.State);
		try
		{
			var result = await functionService.SetFunctionBreakpointsAsync(specs, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return false;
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
						info = info with { FilePath = item.FunctionName };
					if (info.Id == 0 && live && !info.Verified && string.IsNullOrWhiteSpace(info.Message))
						info = info with { Verified = true };
				}
				else
				{
					info = new DebugBreakpointInfo(0, item.FunctionName, 0, false, null);
				}
				item.Update(info, pending: !live && info.Id == 0 && !info.Verified);
				enabledIndex++;
			}
			if (items.Count > 0)
			{
				int verified = items.Count(i => i.Verified);
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Function breakpoints: {0} of {1} verified."), verified, items.Count));
			}
			RaiseBreakpointState();
			return true;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			foreach (var item in items)
				item.Update(new DebugBreakpointInfo(0, item.FunctionName, 0, false, string.Format(CultureInfo.CurrentCulture, Localization.T("Pending — {0}"), ex.Message)), pending: true);
			AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not set function breakpoints: {0}"), ex.Message));
			RaiseBreakpointState();
			return false;
		}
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
			AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not set breakpoints for {0}: {1}"), Path.GetFileName(filePath), ex.Message));
			if (specs.Count > 0)
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Breakpoints stored as pending for {0} ({1})."), Path.GetFileName(filePath), ex.Message), isError: false);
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
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Breakpoints set for {0}: {1} of {2} verified."), Path.GetFileName(filePath), verifiedCount, result.Count));
			else
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Breakpoints queued for {0}: {1} line(s). They bind when a session starts."), Path.GetFileName(filePath), enabledCount));
		}
		else if (items.Count > 0)
		{
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("All breakpoints for {0} are disabled."), Path.GetFileName(filePath)));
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
				match = Breakpoints.FirstOrDefault(b => !b.IsFunctionBreakpoint && PathsEqual(b.FilePath, hit.FilePath) && b.Line == hit.Line);
			if (match is null && hit.Line == 0 && !string.IsNullOrWhiteSpace(hit.FilePath))
				match = Breakpoints.FirstOrDefault(b => b.IsFunctionBreakpoint && string.Equals(b.FunctionName, hit.FilePath, StringComparison.Ordinal));
			if (match is null && hit.Id > 0 && !string.IsNullOrWhiteSpace(hit.FilePath) && hit.Line > 0)
				match = Breakpoints.FirstOrDefault(b => !b.IsFunctionBreakpoint && PathsEqual(b.FilePath, hit.FilePath) && b.Id == 0);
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
			var empty = new DebugEvaluateResult(false, null, null, 0, Localization.T("Enter an expression to evaluate."));
			SetEvaluateResult(expr, empty);
			return empty;
		}

		DebugEvaluateResult result;
		var service = _service;
		var frame = _selectedFrame;
		int frameId = frame?.Id ?? 0;
		if (service is null)
		{
			result = new DebugEvaluateResult(false, null, null, 0, Localization.T("Debugger service is not available."));
		}
		else if (_viewState != DebuggerViewState.Paused || frame is null)
		{
			result = new DebugEvaluateResult(false, null, null, 0, Localization.T("No paused stack frame is available to evaluate the expression."));
		}
		else
		{
			try
			{
				result = await EvaluateExpressionWithLanguageAsync(service, frameId, expr).ConfigureAwait(true);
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

	private async Task<DebugEvaluateResult> EvaluateExpressionWithLanguageAsync(IDapDebuggerService service, int frameId, string expression)
	{
		string trimmed = (expression ?? "").Trim();
		if (trimmed.StartsWith("$", StringComparison.Ordinal))
		{
			int index = 1;
			while (index < trimmed.Length && char.IsDigit(trimmed[index]))
				index++;
			if (index > 1 && uint.TryParse(trimmed.AsSpan(1, index - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint objectId))
			{
				if (!_objectIds.TryGetValue(objectId, out var entry))
					return new DebugEvaluateResult(false, null, null, 0, string.Format(CultureInfo.CurrentCulture, Localization.T("Unknown object ID '${0}'."), objectId));
				string suffix = trimmed[index..].Trim();
				if (suffix.Length == 0)
					return new DebugEvaluateResult(true, entry.Value ?? "", entry.Type, entry.VariablesReference, null, entry.MemoryReference);
				if (string.IsNullOrWhiteSpace(entry.Expression))
					return new DebugEvaluateResult(false, null, null, 0, Localization.T("This object ID has no expression that can be evaluated."));
				return await EvaluateExpressionWithLanguageCoreAsync(service, frameId, entry.Expression + suffix).ConfigureAwait(true);
			}
		}
		return await EvaluateExpressionWithLanguageCoreAsync(service, frameId, expression ?? "").ConfigureAwait(true);
	}

	private async Task<DebugEvaluateResult> EvaluateExpressionWithLanguageCoreAsync(IDapDebuggerService service, int frameId, string expression)
	{
		if (service is IDapEvaluatorLanguageService languageService)
			return await languageService.EvaluateInLanguageAsync(frameId, expression, _selectedEvaluatorLanguage, _lifetimeCts.Token).ConfigureAwait(true);
		if (string.Equals(_selectedEvaluatorLanguage, "Visual Basic", StringComparison.OrdinalIgnoreCase))
			return new DebugEvaluateResult(false, null, null, 0, Localization.T("Visual Basic evaluation is not supported by the current debugger service."));
		return await service.EvaluateAsync(frameId, expression, _lifetimeCts.Token).ConfigureAwait(true);
	}

	private void SetEvaluateResult(string expression, DebugEvaluateResult result)
	{
		_evaluateRawSuccess = result.Success;
		_evaluateRawValue = result.Result;
		_evaluateRawType = result.Type;
		if (result.Success)
		{
			EvaluateResultText = _applySettingsBehavior
				? FormatResultText(result.Result ?? "", result.Type ?? "")
				: FormatResultValue(result.Result ?? "", result.Type ?? "");
			IsEvaluateError = false;
		}
		else
		{
			EvaluateResultText = string.IsNullOrWhiteSpace(result.Error) ? Localization.T("Evaluation failed.") : result.Error!;
			IsEvaluateError = true;
		}
		HasEvaluateResult = true;
		if (!string.IsNullOrWhiteSpace(expression))
			SetStatus(result.Success ? string.Format(CultureInfo.CurrentCulture, Localization.T("Evaluated '{0}'."), expression) : string.Format(CultureInfo.CurrentCulture, Localization.T("Evaluation failed: {0}"), EvaluateResultText));
	}

	private void ReformatEvaluateResult()
	{
		if (!_hasEvaluateResult || !_evaluateRawSuccess)
			return;
		EvaluateResultText = _applySettingsBehavior
			? FormatResultText(_evaluateRawValue ?? "", _evaluateRawType ?? "")
			: FormatResultValue(_evaluateRawValue ?? "", _evaluateRawType ?? "");
	}

	private string FormatDisplayValue(string? value, string? type)
	{
		if (!_applySettingsBehavior)
			return value ?? "";
		string text = DebuggerValueFormatter.FormatValue(value, type, _debuggerSettings);
		if (!_debuggerSettings.FullString && IsStringType(type) && text.Length > 200)
			text = text[..197] + "...";
		return text;
	}

	private string FormatResultText(string? value, string? type)
	{
		string text = FormatDisplayValue(value, type);
		if (!_applySettingsBehavior && value is null)
			text = "null";
		if (string.IsNullOrWhiteSpace(type))
			return text;
		return $"{text} : {type}";
	}

	private static bool IsStringType(string? type) =>
		string.Equals(type, "string", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(type, "System.String", StringComparison.OrdinalIgnoreCase) ||
		string.Equals(type, "string?", StringComparison.OrdinalIgnoreCase);

	private IEnumerable<DebugVariableInfo> FilterAndSortVariables(IEnumerable<DebugVariableInfo>? variables, string scopeName, string? parentTypeName)
	{
		var list = variables?.ToList() ?? new List<DebugVariableInfo>();
		if (!_applySettingsBehavior)
			return list;
		bool localsScope = scopeName.Contains("Local", StringComparison.OrdinalIgnoreCase) ||
			scopeName.Contains("Argument", StringComparison.OrdinalIgnoreCase) ||
			scopeName.Contains("Param", StringComparison.OrdinalIgnoreCase);
		if (!_debuggerSettings.ShowRawLocals || !localsScope)
		{
			if (!localsScope || !_debuggerSettings.ShowRawLocals)
			{
				if (!_debuggerSettings.ShowCompilerGeneratedVariables || !_debuggerSettings.ShowDecompilerGeneratedVariables)
				{
					if (!(localsScope && _debuggerSettings.ShowRawLocals))
						list = list.Where(v => !IsCompilerGeneratedVariable(v.Name)).ToList();
				}
			}
		}
		if (!_debuggerSettings.ShowRawStructureOfObjects)
			list = list.Where(v => !(v.Name ?? "").Contains(">k__BackingField", StringComparison.Ordinal)).ToList();
		if (_debuggerSettings.ShowOnlyPublicMembers && !localsScope)
			list = list.Where(v => !IsNonPublicMemberName(v.Name)).ToList();
		if (_debuggerSettings.HideDeprecatedError && !localsScope && !string.IsNullOrWhiteSpace(parentTypeName))
			list = list.Where(v => !IsDeprecatedErrorVariable(parentTypeName!, v.Name)).ToList();
		bool sortLocals = _debuggerSettings.SortLocals &&
			scopeName.Contains("Local", StringComparison.OrdinalIgnoreCase);
		bool sortParameters = _debuggerSettings.SortParameters &&
			(scopeName.Contains("Argument", StringComparison.OrdinalIgnoreCase) ||
			 scopeName.Contains("Param", StringComparison.OrdinalIgnoreCase));
		if (sortLocals || sortParameters)
			list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
		return list;
	}

	private static bool IsNonPublicMemberName(string? name)
	{
		if (string.IsNullOrEmpty(name))
			return false;
		return name!.StartsWith("_", StringComparison.Ordinal) ||
			name.StartsWith("<", StringComparison.Ordinal) ||
			name.Contains("__", StringComparison.Ordinal) ||
			name.Contains(">k__BackingField", StringComparison.Ordinal);
	}

	private static bool IsCompilerGeneratedVariable(string? name)
	{
		if (string.IsNullOrEmpty(name))
			return false;
		return name!.StartsWith("<", StringComparison.Ordinal) ||
			name.StartsWith("CS$", StringComparison.Ordinal) ||
			name.Contains(">k__BackingField", StringComparison.Ordinal);
	}

	private bool IsDeprecatedErrorVariable(string typeName, string? memberName)
	{
		if (string.IsNullOrWhiteSpace(typeName) || string.IsNullOrWhiteSpace(memberName))
			return false;
		string member = memberName!.Trim();
		int paren = member.IndexOf('(');
		if (paren > 0)
			member = member[..paren];
		string key = typeName + "\0" + member;
		if (_deprecatedMemberCache.TryGetValue(key, out bool cached))
			return cached;
		bool hide = false;
		foreach (var assembly in _main.Workspace.Assemblies)
		{
			try
			{
				foreach (var type in assembly.Module.GetTypes())
				{
					string fullName = type.FullName ?? "";
					string simpleName = type.Name?.String ?? "";
					if (!string.Equals(fullName, typeName, StringComparison.Ordinal) &&
						!string.Equals(simpleName, typeName, StringComparison.Ordinal) &&
						!string.Equals(fullName, typeName.Replace('+', '.'), StringComparison.Ordinal))
						continue;
					foreach (var field in type.Fields)
					{
						if (!string.Equals(field.Name?.String, member, StringComparison.Ordinal))
							continue;
						hide = IsDeprecatedErrorMember(field);
						goto Found;
					}
					foreach (var property in type.Properties)
					{
						if (!string.Equals(property.Name?.String, member, StringComparison.Ordinal))
							continue;
						hide = property.CustomAttributes.Any(IsObsoleteErrorAttribute);
						goto Found;
					}
				}
			}
			catch
			{
				// Unreadable modules are skipped; the variable is shown unchanged.
			}
		}
	Found:
		_deprecatedMemberCache[key] = hide;
		return hide;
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
		var list = Watches;
		var existing = list.FirstOrDefault(w => string.Equals(w.Expression, expression, StringComparison.Ordinal));
		if (existing is not null)
		{
			list.Remove(existing);
			existing.ResultFormatter = _applySettingsBehavior ? FormatResultText : null;
			existing.Update(result);
			list.Insert(0, existing);
		}
		else
		{
			var item = new WatchItemViewModel(expression)
			{
				ResultFormatter = _applySettingsBehavior ? FormatResultText : null,
			};
			item.Update(result);
			list.Insert(0, item);
		}
		while (list.Count > 30)
			list.RemoveAt(list.Count - 1);
		RaiseWatchState();
		SaveWatchListsToSettings();
	}

	public void ClearWatches()
	{
		Watches.Clear();
		RaiseWatchState();
		SaveWatchListsToSettings();
	}

	public bool RemoveWatch(WatchItemViewModel? watch)
	{
		if (watch is null)
			return false;
		bool removed = false;
		foreach (var list in _watchLists)
			removed |= list.Remove(watch);
		if (!removed)
			return false;
		RaiseWatchState();
		SaveWatchListsToSettings();
		return true;
	}

	public async Task<bool> EditWatchAsync(WatchItemViewModel? watch, string? newExpression)
	{
		if (_disposed || watch is null)
			return false;
		string expression = (newExpression ?? "").Trim();
		if (expression.Length == 0)
		{
			ReportUiError(Localization.T("Enter an expression for the watch."));
			return false;
		}
		watch.UpdateExpression(expression);
		SaveWatchListsToSettings();
		return await EvaluateWatchAsync(watch).ConfigureAwait(true);
	}

	public async Task<bool> ReevaluateAllWatchesAsync()
	{
		if (_disposed)
			return true;
		var all = _watchLists.SelectMany(l => l).ToList();
		if (all.Count == 0)
			return true;
		if (_service is null || _viewState != DebuggerViewState.Paused || _selectedFrame is null)
			return false;
		bool allSucceeded = true;
		foreach (var watch in all)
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
			ReportUiError(Localization.T("Debugger service is not available."));
			return false;
		}
		if (!node.IsEditable || node.ParentVariablesReference <= 0)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("'{0}' cannot be edited."), node.Name));
			return false;
		}
		if (_viewState != DebuggerViewState.Paused)
		{
			ReportUiError(Localization.T("Wait until the debuggee is paused to edit variable values."));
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
				result = new DebugSetVariableResult(ok, ok ? newValue : null, null, ok ? null : Localization.T("The debugger rejected the new value."));
			}
			if (_disposed)
				return false;
			if (result.Success)
			{
				node.UpdateValue(result.Value ?? newValue, result.Type);
				string shown = result.Value ?? newValue;
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Set {0} = {1}."), node.Name, shown));
				AppendDebugLine($"Set variable {node.Name} = {shown}");
				return true;
			}
			string error = result.Error ?? Localization.T("The debugger rejected the new value.");
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not set {0}: {1}"), node.Name, error), isError: true);
			AppendDebugLine($"Could not set variable {node.Name}: {error}");
			return false;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not set {0}: {1}"), node.Name, ex.Message));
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

	public async Task<bool> EditWatchResultAsync(WatchItemViewModel? watch, string? newValue)
	{
		if (_disposed || watch is null)
			return false;
		if (!CanEditWatchResult || _service is not IDapExpressionDebuggerService expressionService)
		{
			ReportUiError(EditWatchResultNote);
			return false;
		}
		if (_viewState != DebuggerViewState.Paused || _selectedFrame is null)
		{
			ReportUiError(Localization.T("Wait until the debuggee is paused to edit a watch result."));
			return false;
		}
		if (newValue is null)
			return false;
		try
		{
			var result = await expressionService.SetExpressionAsync(_selectedFrame.Id, watch.Expression, newValue, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return false;
			if (!result.Success)
			{
				ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not set '{0}': {1}"), watch.Expression, result.Error ?? Localization.T("The debugger rejected the new value.")));
				return false;
			}
			watch.Update(new DebugEvaluateResult(true, result.Value ?? newValue, result.Type, 0, null));
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Set {0} = {1}."), watch.Expression, result.Value ?? newValue));
			return true;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not set '{0}': {1}"), watch.Expression, ex.Message));
			return false;
		}
	}

	public string BuildVariablesText()
	{
		var sb = new System.Text.StringBuilder();
		void Append(IEnumerable<VariableNodeViewModel> nodes, int indent)
		{
			foreach (var node in nodes)
			{
				if (node.IsPlaceholder)
					continue;
				sb.Append(new string(' ', indent));
				if (node.IsScope)
				{
					sb.AppendLine(node.Name);
				}
				else
				{
					sb.Append(node.Name).Append(" = ").Append(node.DisplayValue);
					if (!string.IsNullOrWhiteSpace(node.Type))
						sb.Append(" : ").Append(node.Type);
					sb.AppendLine();
				}
				if (node.Children.Count > 0)
					Append(node.Children, indent + 2);
			}
		}
		Append(RootVariables, 0);
		if (sb.Length == 0)
		{
			foreach (var watch in _watchLists.SelectMany(l => l))
				sb.Append(watch.Expression).Append(" = ").AppendLine(watch.ResultText);
		}
		return sb.ToString();
	}

	public void RequestSaveVariables() => SaveVariablesRequested?.Invoke(this, EventArgs.Empty);

	public void ExpandAllVariables()
	{
		foreach (var node in FlattenVariables(RootVariables).Where(n => n.IsValueNode && n.HasChildren && !n.IsPlaceholder))
			node.Expand();
	}

	public void CollapseAllVariables()
	{
		foreach (var scope in RootVariables)
		{
			foreach (var child in scope.Children)
				child.Collapse();
		}
	}

	public void ExpandChildrenOfSelected() => ExpandVariable(SelectedVariable);
	public void CollapseChildrenOfSelected() => CollapseVariable(SelectedVariable);

	public void CopyEvaluateExpression() => RaiseCopyText(EvaluateExpression);
	public void CopyWatchResult(WatchItemViewModel? watch) => CopyWatchValue(watch);
	public void PasteExpression(string? text)
	{
		if (!string.IsNullOrWhiteSpace(text))
			EvaluateExpression = text.Trim();
	}

	public BreakpointItemViewModel? FindBreakpointForFrame(StackFrameItemViewModel? frame)
	{
		if (frame is null || string.IsNullOrWhiteSpace(frame.SourcePath) || frame.Line <= 0)
			return null;
		return FindBreakpoint(frame.SourcePath!, frame.Line);
	}

	public async Task<bool> AddBreakpointAtFrameAsync(StackFrameItemViewModel? frame, DapBreakpointSpec? options = null)
	{
		if (frame is null || string.IsNullOrWhiteSpace(frame.SourcePath) || frame.Line <= 0)
		{
			ReportUiError(Localization.T("The selected frame has no source location."));
			return false;
		}
		return await AddBreakpointAsync(frame.SourcePath!, frame.Line, options).ConfigureAwait(true);
	}

	public async Task<bool> ToggleBreakpointAtFrameAsync(StackFrameItemViewModel? frame)
	{
		var existing = FindBreakpointForFrame(frame);
		if (existing is not null)
			return await RemoveBreakpointAsync(existing).ConfigureAwait(true);
		return await AddBreakpointAtFrameAsync(frame).ConfigureAwait(true);
	}

	public async Task<bool> RemoveBreakpointAtFrameAsync(StackFrameItemViewModel? frame)
	{
		var existing = FindBreakpointForFrame(frame);
		if (existing is null)
			return false;
		return await RemoveBreakpointAsync(existing).ConfigureAwait(true);
	}

	public void GoToFrameSource(StackFrameItemViewModel? frame, bool newTab)
	{
		if (frame is null || string.IsNullOrWhiteSpace(frame.SourcePath))
		{
			ReportUiError(Localization.T("The selected frame has no source location."));
			return;
		}
		GoToSourceRequested?.Invoke(this, (frame.SourcePath!, Math.Max(1, frame.Line), newTab));
	}

	public async Task<bool> GoToFrameDisassemblyAsync(StackFrameItemViewModel? frame)
	{
		if (frame is null || _disposed)
			return false;
		try
		{
			var assembly = _main.Workspace.Assemblies.FirstOrDefault(a =>
				string.Equals(a.FileName, frame.ModuleName, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(a.ModuleName, frame.ModuleName, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(a.Name + ".dll", frame.ModuleName, StringComparison.OrdinalIgnoreCase));
			if (assembly is null && !string.IsNullOrWhiteSpace(frame.SourcePath))
			{
				var dir = Path.GetDirectoryName(frame.SourcePath);
				assembly = _main.Workspace.Assemblies.FirstOrDefault(a => string.Equals(Path.GetDirectoryName(a.Path), dir, StringComparison.OrdinalIgnoreCase));
			}
			if (assembly is null)
			{
				ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Disassembly (IL fallback) unavailable: module '{0}' is not loaded in the workspace."), frame.ModuleName));
				return false;
			}
			CodeDocumentViewModel? doc = null;
			if (frame.Token != 0)
				doc = await _main.OpenTokenAsync(assembly, frame.Token, DecompilerLanguage.IL, recordHistory: true).ConfigureAwait(true);
			if (doc is null)
				doc = await _main.OpenModuleAsync(assembly, DecompilerLanguage.IL).ConfigureAwait(true);
			if (doc is null)
				return false;
			_main.ActivateDocument(doc);
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Opened IL disassembly (fallback for native disassembly; the active engine returned no native disassembly) for {0}."), frame.FunctionName));
			return true;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Go to disassembly failed: {0}"), ex.Message));
			return false;
		}
	}

	public async Task<bool> RunToCursorOnFrameAsync(StackFrameItemViewModel? frame)
	{
		if (frame is null || string.IsNullOrWhiteSpace(frame.SourcePath) || frame.Line <= 0)
		{
			ReportUiError(Localization.T("The selected frame has no source location for Run To Cursor."));
			return false;
		}
		if (!(_main is { } && TryRelayRunToCursor(frame.SourcePath!, frame.Line)))
			ReportUiError(Localization.T("Run To Cursor requires a paused debug session and an open document."));
		return await Task.FromResult(false).ConfigureAwait(true);
	}

	private bool TryRelayRunToCursor(string sourcePath, int line)
	{
		RunToCursorRequested?.Invoke(this, (sourcePath, line));
		return true;
	}

	public event EventHandler<(string SourcePath, int Line)>? RunToCursorRequested;

	public async Task<bool> FreezeThreadAsync(ThreadItemViewModel? thread)
	{
		if (_disposed || thread is null)
			return false;
		if (!CanFreezeThreads)
		{
			ReportUiError(Localization.T("Thread freeze is not supported by this debug adapter (missing supportsFreezeThread capability)."));
			return false;
		}
		if (_service is not IDapThreadFreezeService freezeService)
		{
			ReportUiError(Localization.T("Thread freeze is not available: debugger service does not implement IDapThreadFreezeService."));
			return false;
		}
		try
		{
			var result = await freezeService.FreezeThreadAsync(thread.Id, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return false;
			if (!result.Success)
			{
				ReportUiError(result.Error ?? Localization.T("The adapter rejected the thread freeze request."));
				return false;
			}
			thread.IsFrozen = true;
			_frozenThreadIds.Add(thread.Id);
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Froze thread #{0}."), thread.Id));
			AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Froze thread #{0}."), thread.Id));
			return true;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Freeze thread failed: {0}"), ex.Message));
			return false;
		}
	}

	public async Task<bool> ThawThreadAsync(ThreadItemViewModel? thread)
	{
		if (_disposed || thread is null)
			return false;
		if (!CanThawThreads)
		{
			ReportUiError(Localization.T("Thread thaw is not supported by this debug adapter (missing supportsThawThread capability)."));
			return false;
		}
		if (_service is not IDapThreadFreezeService freezeService)
		{
			ReportUiError(Localization.T("Thread thaw is not available: debugger service does not implement IDapThreadFreezeService."));
			return false;
		}
		try
		{
			var result = await freezeService.ThawThreadAsync(thread.Id, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return false;
			if (!result.Success)
			{
				ReportUiError(result.Error ?? Localization.T("The adapter rejected the thread thaw request."));
				return false;
			}
			thread.IsFrozen = false;
			_frozenThreadIds.Remove(thread.Id);
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Thawed thread #{0}."), thread.Id));
			AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Thawed thread #{0}."), thread.Id));
			return true;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Thaw thread failed: {0}"), ex.Message));
			return false;
		}
	}

	public async Task<DebugMemoryReadResult?> ShowInMemoryCoreAsync(VariableNodeViewModel? node)
	{
		if (_disposed || node is null)
			return null;
		if (!CanShowInMemoryCore || _service is not IDapExtendedDebuggerService memoryService)
		{
			ReportUiError(ShowInMemoryNote);
			return null;
		}
		if (string.IsNullOrWhiteSpace(node.MemoryReference))
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("'{0}' has no DAP memoryReference."), node.Name));
			return null;
		}
		if (!TryParseMemoryReferenceAddress(node.MemoryReference!, out ulong address))
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Unsupported memoryReference format: '{0}'."), node.MemoryReference));
			return null;
		}
		try
		{
			var result = await memoryService.ReadMemoryAsync(address, 128, _lifetimeCts.Token).ConfigureAwait(true);
			if (_disposed)
				return result;
			if (!result.Success)
			{
				ReportUiError(result.Error ?? Localization.T("Memory read failed."));
				return result;
			}
			_lastMemoryRead = result;
			_lastMemoryText = FormatMemoryRead(result);
			OnPropertyChanged(nameof(LastMemoryRead));
			OnPropertyChanged(nameof(LastMemoryText));
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Read {0} bytes at 0x{1:X} for {2}."), result.Count, result.Address, node.Name));
			AppendDebugLine($"Memory {node.Name} @ 0x{result.Address:X}: {_lastMemoryText}");
			return result;
		}
		catch (OperationCanceledException)
		{
			return null;
		}
		catch (Exception ex)
		{
			ReportUiError(string.Format(CultureInfo.CurrentCulture, Localization.T("Memory read failed: {0}"), ex.Message));
			return null;
		}
	}

	public static bool TryParseMemoryReferenceAddress(string? text, out ulong address)
	{
		address = 0;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		string value = text!.Trim();
		if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return ulong.TryParse(value[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out address);
		if (ulong.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out address))
			return true;
		return ulong.TryParse(value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out address);
	}

	private static string FormatMemoryRead(DebugMemoryReadResult result)
	{
		var sb = new System.Text.StringBuilder(result.Bytes.Length * 3);
		for (int i = 0; i < result.Bytes.Length; i++)
		{
			if (i > 0)
				sb.Append(' ');
			sb.Append(result.Bytes[i].ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
		}
		return sb.ToString();
	}

	// ---------------------------------------------------------------------
	// Exception settings
	// ---------------------------------------------------------------------

	private void OnExceptionSettingsChanged(object? sender, DapExceptionSettings settings)
	{
		if (ReferenceEquals(sender, ExceptionSettings))
			SaveExceptionSettingsToSettings();
		_ = ApplyExceptionSettingsAsync();
	}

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
				AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not apply exception settings: {0}"), ex.Message));
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Exception settings failed: {0}"), ex.Message), isError: true);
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
		DebugOutputCategory.ModuleLoad => _showModuleLoadEvents,
		DebugOutputCategory.ModuleUnload => _showModuleUnloadEvents,
		DebugOutputCategory.StepFilter => _showStepFilteringMessages,
		DebugOutputCategory.MDA => _showMdaMessages,
		DebugOutputCategory.ProcessExit => _showProcessExitEvents,
		DebugOutputCategory.ThreadExit => _showThreadExitEvents,
		_ => true,
	};

	private void AppendOutput(string? text) => AppendOutputLine(text, DebugOutputCategory.Debugger);

	public void AppendMdaLine(string? text)
	{
		if (!string.IsNullOrWhiteSpace(text))
			AppendOutputLine($"[MDA] {text!.TrimEnd()}\n", DebugOutputCategory.MDA);
	}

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
			if (!_main.DebuggerLogSessionOutput)
				return;
			if (!_showDebuggerMessages && message.StartsWith("Debugger:", StringComparison.Ordinal))
				return;
			_main.Output?.Add(message, level, Localization.T("Debugger"));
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
				? string.Format(CultureInfo.CurrentCulture, Localization.T("Process exited with code {0} (no debugging)."), code)
				: Localization.T("Process exited (no debugging).");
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
		bool moduleLoadStop = false;
		string? moduleLoadMessage = null;
		if (_pendingModuleLoadMessage is not null && ReferenceEquals(_pendingModuleLoadProcess, _activeProcess))
		{
			_pauseReason = "module load";
			moduleLoadStop = true;
			moduleLoadMessage = _pendingModuleLoadMessage;
			AppendDebugLine(_pendingModuleLoadMessage, DebugOutputCategory.Module);
			_pendingModuleLoadMessage = null;
			_pendingModuleLoadProcess = null;
		}
		string status = moduleLoadStop
			? string.Format(CultureInfo.CurrentCulture, Localization.T("Paused (module load) — {0}"), moduleLoadMessage ?? stop.Text ?? Localization.T("module loaded"))
			: DescribeStop(stop);
		SetExceptionStopInfo(stop);
		if (_hasExceptionStop && !string.IsNullOrWhiteSpace(ExceptionStopText))
			status = string.Format(CultureInfo.CurrentCulture, Localization.T("Paused (exception) — {0}"), ExceptionStopText);
		if (!string.IsNullOrWhiteSpace(stop.ReturnValue) && _applySettingsBehavior && _debuggerSettings.ShowReturnValues)
		{
			AppendDebugLine($"Return value: {stop.ReturnValue}", DebugOutputCategory.Debugger);
			status += string.Format(CultureInfo.CurrentCulture, Localization.T(" — return value: {0}"), stop.ReturnValue);
		}
		SetState(DebuggerViewState.Paused);
		OnPropertyChanged(nameof(StateText));
		MarkHitBreakpoints(stop);
		MarkBreakpointsLive();
		SetStatus(status);
		AppendDebugLine(status, _hasExceptionStop || string.Equals(_pauseReason, "exception", StringComparison.OrdinalIgnoreCase) || _hasExceptionStop
			? DebugOutputCategory.Exception
			: DebugOutputCategory.Debugger);
		LogMain($"Debugger: {status}");
		if (_debuggerSettings.FocusDebuggerWhenProcessBreaks)
			FocusRequested?.Invoke(this, EventArgs.Empty);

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
						AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load threads: {0}"), ex.Message));
						SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("{0} — could not load threads: {1}"), status, ex.Message));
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
							AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load call stack: {0}"), ex.Message));
							SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("{0} — could not load call stack: {1}"), status, ex.Message));
						}
					}
					if (_disposed || serial != _stopSerial || stackSerial != _stackSerial)
						return;

					if (string.Equals(stop.Reason, "step", StringComparison.OrdinalIgnoreCase) &&
						_pendingStepKind != 0 && frames.Count > 0)
					{
						string? filterReason = ComputeAutoStepFilter(frames[0]);
						if (filterReason is not null &&
							await AutoStepFilteredAsync(service, filterReason, serial).ConfigureAwait(true))
							return;
					}
					_pendingStepKind = 0;
					_autoStepLoops = 0;

					PopulateStackFrames(frames);
					if (frames.Count > 0 && stop.HitBreakpoints is { Count: > 0 } moduleHits)
					{
						string topModule = frames[0].ModuleName ?? "";
						if (!string.IsNullOrWhiteSpace(topModule))
						{
							foreach (var hit in moduleHits)
							{
								var hitItem = Breakpoints.FirstOrDefault(b =>
									(hit.Id > 0 && b.Id == hit.Id) ||
									(hit.Line > 0 && PathsEqual(b.FilePath, hit.FilePath) && b.Line == hit.Line) ||
									(hit.Line == 0 && b.IsFunctionBreakpoint && string.Equals(b.FunctionName, hit.FilePath, StringComparison.Ordinal)));
								hitItem?.SetModuleName(topModule);
							}
						}
					}
					if (SelectedFrame is { } frame)
						await LoadScopesForFrameAsync(frame.Id, serial, treeGeneration).ConfigureAwait(true);
					if (!_disposed && serial == _stopSerial && _watchLists.Any(l => l.Count > 0))
						await ReevaluateAllWatchesAsync().ConfigureAwait(true);
					if (!_disposed && serial == _stopSerial && _showDisassemblyPane && _disassemblyFollowFrame && SelectedFrame is not null)
						_ = ShowDisassemblyForCurrentFrameAsync();

					if (!_disposed && serial == _stopSerial && _showAutosPane)
					{
						try { await RefreshAutosAsync().ConfigureAwait(true); } catch (Exception ex) when (ex is not OperationCanceledException) { AppendDebugLine($"Autos failed: {ex.Message}"); }
					}
					if (!_disposed && serial == _stopSerial && _showStaticFieldsPane)
					{
						try { await RefreshStaticFieldsAsync().ConfigureAwait(true); } catch (Exception ex) when (ex is not OperationCanceledException) { AppendDebugLine($"Static fields failed: {ex.Message}"); }
					}
				}
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			if (!_disposed && serial == _stopSerial)
			{
				AppendDebugLine($"Inspection failed: {ex}");
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("{0} — inspection failed: {1}"), status, ex.Message));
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

	private void SetExceptionStopInfo(DebugStopEvent stop)
	{
		bool isException = string.Equals(stop.Reason, "exception", StringComparison.OrdinalIgnoreCase) ||
			!string.IsNullOrWhiteSpace(stop.ExceptionType) || !string.IsNullOrWhiteSpace(stop.ExceptionMessage);
		if (!isException)
		{
			ClearExceptionStopInfo();
			return;
		}
		string? type = stop.ExceptionType;
		string? message = stop.ExceptionMessage;
		if (string.IsNullOrWhiteSpace(type) && !string.IsNullOrWhiteSpace(stop.Text))
		{
			string text = stop.Text!.Trim();
			int colon = text.IndexOf(':');
			if (colon > 0)
			{
				type = text[..colon].Trim();
				message = text[(colon + 1)..].Trim();
			}
			else
			{
				type = text;
			}
		}
		ExceptionTypeText = type ?? "";
		ExceptionMessageText = message ?? "";
		ExceptionModuleText = stop.ExceptionModule ?? "";
		HasExceptionStop = true;
		OnPropertyChanged(nameof(ExceptionStopText));
		OnPropertyChanged(nameof(HasExceptionStopText));
	}

	private void ClearExceptionStopInfo()
	{
		if (!_hasExceptionStop && string.IsNullOrEmpty(_exceptionTypeText) && string.IsNullOrEmpty(_exceptionMessageText) && string.IsNullOrEmpty(_exceptionModuleText))
			return;
		ExceptionTypeText = "";
		ExceptionMessageText = "";
		ExceptionModuleText = "";
		HasExceptionStop = false;
		OnPropertyChanged(nameof(ExceptionStopText));
		OnPropertyChanged(nameof(HasExceptionStopText));
	}

	private string? ComputeAutoStepFilter(DebugStackFrameInfo top)
	{
		if (!_applySettingsBehavior)
			return null;
		if (_autoStepLoops >= 50)
			return null;
		_autoStepLoops++;
		string function = top.FunctionName ?? "";
		string method = function;
		int paren = method.IndexOf('(');
		if (paren >= 0)
			method = method[..paren];
		int dot = method.LastIndexOf('.');
		if (dot >= 0)
			method = method[(dot + 1)..];
		if (_debuggerSettings.StepOverPropertiesAndOperators &&
			(method.StartsWith("get_", StringComparison.Ordinal) || method.StartsWith("set_", StringComparison.Ordinal) ||
			 method.StartsWith("add_", StringComparison.Ordinal) || method.StartsWith("remove_", StringComparison.Ordinal) ||
			 method.StartsWith("op_", StringComparison.Ordinal)))
			return string.Format(CultureInfo.CurrentCulture, Localization.T("property/operator method {0}"), method);
		bool systemModule = IsSystemModuleFrame(top);
		if (_debuggerSettings.EnableJustMyCodeDebugging)
		{
			if (systemModule)
				return string.Format(CultureInfo.CurrentCulture, Localization.T("Just My Code system module {0}"), top.ModuleName);
		}
		if (_debuggerSettings.StepOverCodeInSystemModules && systemModule)
			return string.Format(CultureInfo.CurrentCulture, Localization.T("system module {0}"), top.ModuleName);
		if (_debuggerSettings.OnlyStepIntoCodeInPrimaryModule && _pendingStepKind == 2 && !IsPrimaryModuleFrame(top))
			return string.Format(CultureInfo.CurrentCulture, Localization.T("non-primary module {0}"), top.ModuleName);
		return null;
	}

	private static bool IsSystemModuleFrame(DebugStackFrameInfo top)
	{
		string module = top.ModuleName ?? "";
		string path = top.SourcePath ?? "";
		if (module.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
			module.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(module, "netstandard.dll", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(module, "mscorlib.dll", StringComparison.OrdinalIgnoreCase))
			return true;
		return path.Contains("/shared/Microsoft.NETCore.App/", StringComparison.OrdinalIgnoreCase) ||
			path.Contains("\\shared\\Microsoft.NETCore.App\\", StringComparison.OrdinalIgnoreCase);
	}

	private bool IsPrimaryModuleFrame(DebugStackFrameInfo top)
	{
		string? primaryPath = _lastLaunchRequest?.ProgramPath ?? _activeProcess?.LastSession?.FilePath;
		if (string.IsNullOrWhiteSpace(primaryPath) || primaryPath!.StartsWith("process:", StringComparison.Ordinal))
			return false;
		string primaryFile = Path.GetFileName(primaryPath);
		string module = top.ModuleName ?? "";
		if (!string.IsNullOrWhiteSpace(module) &&
			(string.Equals(module, primaryFile, StringComparison.OrdinalIgnoreCase) ||
			 string.Equals(module, Path.GetFileNameWithoutExtension(primaryPath), StringComparison.OrdinalIgnoreCase)))
			return true;
		if (!string.IsNullOrWhiteSpace(top.SourcePath))
		{
			try
			{
				string? dir = Path.GetDirectoryName(primaryPath);
				return !string.IsNullOrWhiteSpace(dir) && top.SourcePath!.StartsWith(dir!, StringComparison.OrdinalIgnoreCase);
			}
			catch
			{
			}
		}
		return false;
	}

	private async Task<bool> AutoStepFilteredAsync(IDapDebuggerService service, string reason, int serial)
	{
		try
		{
			AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Step filtered: {0}; stepping out…"), reason), DebugOutputCategory.StepFilter);
			SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Step filtered ({0}) — stepping out…"), reason));
			ClearInspection(clearThreads: true);
			_pauseReason = "";
			SetState(DebuggerViewState.Running);
			OnPropertyChanged(nameof(StateText));
			await service.StepOutAsync(_lifetimeCts.Token).ConfigureAwait(true);
			return true;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			if (!_disposed && serial == _stopSerial)
			{
				AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Step filter failed: {0}"), ex.Message));
				SetState(DebuggerViewState.Paused);
			}
			return false;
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
		ClearExceptionStopInfo();
		ClearInspection(clearThreads: true);
		SetState(DebuggerViewState.Running);
		OnPropertyChanged(nameof(StateText));
		SetStatus(Localization.T("Running"));
		AppendDebugLine(Localization.T("Continued"));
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
			{
				var item = new ThreadItemViewModel(thread);
				if (_threadAliases.TryGetValue(thread.Id, out string? alias))
					item.Alias = alias;
				if (_frozenThreadIds.Contains(thread.Id))
					item.IsFrozen = true;
				Threads.Add(item);
			}
			SelectedThread = Threads.FirstOrDefault(t => t.Id == preferredThreadId) ?? Threads.FirstOrDefault();
		}
		finally
		{
			_suppressSelectionRefresh = false;
		}
		RebuildVisibleThreads();
		RaiseInspectionState();
	}

	private void PopulateStackFrames(IReadOnlyList<DebugStackFrameInfo> frames)
	{
		_suppressSelectionRefresh = true;
		try
		{
			StackFrames.Clear();
			foreach (var frame in frames)
			{
				var item = new StackFrameItemViewModel(frame)
				{
					DisplayFormatter = f => FormatStackFrame(f, _callStackDisplayOptions),
				};
				EnrichFrameMetadata(item);
				StackFrames.Add(item);
			}
			SelectedFrame = StackFrames.FirstOrDefault();
		}
		finally
		{
			_suppressSelectionRefresh = false;
		}
		RebuildVisibleStackFrames();
		RaiseInspectionState();
	}

	private void EnrichFrameMetadata(StackFrameItemViewModel item)
	{
		try
		{
			string moduleName = item.ModuleName;
			if (string.IsNullOrWhiteSpace(moduleName))
				return;
			var assembly = _main.Workspace.Assemblies.FirstOrDefault(a =>
				string.Equals(a.FileName, moduleName, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(a.ModuleName, moduleName, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(a.Name + ".dll", moduleName, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(a.Name + ".exe", moduleName, StringComparison.OrdinalIgnoreCase));
			if (assembly is null)
				return;
			string raw = item.FunctionName;
			int paren = raw.IndexOf('(');
			string head = paren >= 0 ? raw[..paren] : raw;
			int lastDot = head.LastIndexOf('.');
			string methodName = lastDot >= 0 ? head[(lastDot + 1)..] : head;
			char last = methodName.Length > 0 ? methodName[^1] : '\0';
			foreach (var type in assembly.Module.GetTypes())
			{
				foreach (var method in type.Methods)
				{
					string candidate = method.Name?.String ?? "";
					if (!string.Equals(candidate, methodName, StringComparison.Ordinal) &&
						!(candidate.Length == methodName.Length + 2 && candidate.StartsWith(methodName, StringComparison.Ordinal) && candidate[methodName.Length] == '`'))
						continue;
					if (method.MethodSig is { Params.Count: int count } && item.Parameters.Count > 0 && count != item.Parameters.Count)
						continue;
					string declaring = type.Name?.String ?? "";
					string ns = type.Namespace?.String ?? "";
					string returnType = method.ReturnType?.FullName ?? "";
					if (returnType.StartsWith("System.", StringComparison.Ordinal))
						returnType = returnType["System.".Length..];
					string intrinsic = DebuggerIntrinsicMetadata.GetIntrinsicKeywords(method);
					item.SetMetadata(declaring, ns, returnType, (int)method.MDToken.Raw, intrinsic);
					return;
				}
			}
		}
		catch
		{
			// Token mapping is best effort for frames whose module is not loaded in the workspace.
		}
	}

	public void SwitchThread(ThreadItemViewModel? thread)
	{
		if (thread is not null)
			SelectedThread = thread;
	}

	public void RenameThread(ThreadItemViewModel? thread, string? alias)
	{
		if (thread is null)
			return;
		string trimmed = (alias ?? "").Trim();
		thread.Alias = trimmed;
		if (trimmed.Length == 0)
			_threadAliases.Remove(thread.Id);
		else
			_threadAliases[thread.Id] = trimmed;
		RebuildVisibleThreads();
	}

	public void CopyAllThreads() => RaiseCopyText(string.Join(Environment.NewLine, Threads.Select(t => t.CopyText)));

	public void CopyAllStackFrames() => RaiseCopyText(string.Join(Environment.NewLine, StackFrames.Select(f => f.DisplayText)));

	public void SwitchToFrame(StackFrameItemViewModel? frame)
	{
		if (frame is not null)
			SelectedFrame = frame;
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
			VisibleStackFrames.Clear();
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
				AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load call stack: {0}"), ex.Message));
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load call stack: {0}"), ex.Message));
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
				AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load scopes: {0}"), ex.Message));
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load scopes: {0}"), ex.Message));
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
					scopeNode.SetChildrenError(Localization.T("unavailable"));
					AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load variables for {0}: {1}"), scopeNode.Name, ex.Message));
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
			foreach (var v in FilterAndSortVariables(variables, scopeNode.Name, null))
			{
				if (_selectedFrame is not null)
					_selectedFrame.SetParameterValue(v.Name, v.Value);
				var childNode = new VariableNodeViewModel(
					v,
					node => LoadVariableChildrenAsync(node, treeGeneration),
					scopeNode.VariablesReference,
					v.Name,
					rootFormatter);
				childNode.UpdateMemorySupport(CanShowInMemoryCore);
				childNode.IsChanged = UpdateVariableChanged(scopeNode.Name + "\0" + v.Name, v.Value);
				ApplyObjectIdToNode(childNode);
				rootNodes.Add(childNode);
			}
			scopeNode.SetChildren(rootNodes);
			RaiseInspectionState();
		}
		if (_applySettingsBehavior && _debuggerSettings.GroupParametersAndLocalsTogether)
			GroupParametersAndLocalsScopes();
		if (_selectedFrame is not null)
			OnPropertyChanged(nameof(SelectedFrameDisplay));
	}

	private void GroupParametersAndLocalsScopes()
	{
		var groups = RootVariables.Where(n => n.IsScope &&
			(n.Name.Contains("Local", StringComparison.OrdinalIgnoreCase) ||
			 n.Name.Contains("Argument", StringComparison.OrdinalIgnoreCase) ||
			 n.Name.Contains("Param", StringComparison.OrdinalIgnoreCase))).ToList();
		if (groups.Count < 2)
			return;
		var combined = new List<VariableNodeViewModel>();
		foreach (var group in groups)
		{
			foreach (var child in group.Children.ToList())
			{
				if (!child.IsPlaceholder)
					combined.Add(child);
			}
		}
		string mergedName = groups.Any(g => g.Name.Contains("Local", StringComparison.OrdinalIgnoreCase))
			? Localization.T("Locals")
			: Localization.T("Parameters & Locals");
		var merged = new VariableNodeViewModel(new DebugScopeInfo(mergedName, 0, false));
		merged.SetChildren(combined);
		int insertAt = RootVariables.IndexOf(groups[0]);
		foreach (var group in groups)
			RootVariables.Remove(group);
		if (insertAt < 0 || insertAt > RootVariables.Count)
			insertAt = 0;
		RootVariables.Insert(insertAt, merged);
		RaiseInspectionState();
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
		foreach (var v in FilterAndSortVariables(variables, node.Name, node.Type))
		{
			string path = string.IsNullOrWhiteSpace(node.ExpressionPath) ? v.Name : $"{node.ExpressionPath}.{v.Name}";
			var childNode = new VariableNodeViewModel(
				v,
				child => LoadVariableChildrenAsync(child, treeGeneration),
				node.VariablesReference,
				path,
				nestedFormatter);
			childNode.UpdateMemorySupport(CanShowInMemoryCore);
			childNode.IsChanged = UpdateVariableChanged(path, v.Value);
			ApplyObjectIdToNode(childNode);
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
		_pendingStepKind = 0;
		_pendingModuleLoadMessage = null;
		_pendingModuleLoadProcess = null;
		_sessionFunctionBreakpoints.Clear();
		_seenModuleIds.Clear();
		_frozenThreadIds.Clear();
		_lastMemoryRead = null;
		_lastMemoryText = "";
		ClearExceptionStopInfo();
		_noDebugSessionId = null;
		_previousVariableValues.Clear();
		_objectIds.Clear();
		_nextObjectId = 1;
		SelectedVariable = null;
		UpdateProcessInfo(null, exited: false);
		ClearInspection(clearThreads: true);
		ClearExtendedPaneState();
		SetEvaluateError(false);
		HasEvaluateResult = false;
		EvaluateResultText = "";
		_evaluateRawSuccess = false;
		_evaluateRawValue = null;
		_evaluateRawType = null;
		RaiseCommandStates();
	}

	private void ClearExtendedPaneState()
	{
		foreach (var buffer in _memoryWindows)
		{
			SetMemoryDocument(buffer, null);
			buffer.ErrorText = "";
			buffer.StatusText = "";
			buffer.SourceText = "";
			buffer.AddressText = "";
			buffer.BaseAddress = 0;
			buffer.IsLocalOnly = false;
			buffer.LastSearchOffset = -1;
		}
		MemorySearchStatus = "";
		_memoryStates.Clear();
		RaiseActiveMemoryPropertiesChanged();
		MemoryModules.Clear();
		MemoryModulesStatusText = "";
		SelectedMemoryModule = null;
		DisassemblyLines.Clear();
		DisassemblyAddressText = "";
		DisassemblySourceText = "";
		DisassemblyStatusText = "";
		DisassemblyIsError = false;
		DisassemblyIsManagedIL = false;
		_disassemblyFollowFrame = true;
		_disassemblySettingsRefreshGeneration++;
		_disassemblyIsNative = false;
		_lastDisassemblyAddress = 0;
		_lastDisassemblyInputs = null;
		_lastDisassemblyManagedIlText = null;
		OnPropertyChanged(nameof(IsDisassemblyEmpty));
		OnPropertyChanged(nameof(HasDisassemblyLines));
		OnPropertyChanged(nameof(DisassemblyCountText));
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
		OnPropertyChanged(nameof(SupportsSetNextStatement));
		OnPropertyChanged(nameof(SupportsUnwindToFrame));
		OnPropertyChanged(nameof(SupportsEditAndContinue));
		OnPropertyChanged(nameof(SupportsReloadAllMethodBodies));
		OnPropertyChanged(nameof(CanReloadAllMethodBodies));
		OnPropertyChanged(nameof(ReloadAllMethodBodiesSupportText));
		OnPropertyChanged(nameof(SetNextStatementSupportText));
		OnPropertyChanged(nameof(UnwindToFrameSupportText));
		OnPropertyChanged(nameof(EditAndContinueSupportText));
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
				VisibleThreads.Clear();
				SelectedThread = null;
			}
			StackFrames.Clear();
			VisibleStackFrames.Clear();
			SelectedFrame = null;
			RootVariables.Clear();
			Autos.Clear();
			StaticFields.Clear();
			_scopes = Array.Empty<DebugScopeInfo>();
			OnPropertyChanged(nameof(Scopes));
			OnPropertyChanged(nameof(HasAutos));
			OnPropertyChanged(nameof(IsAutosEmpty));
			OnPropertyChanged(nameof(HasStaticFields));
			OnPropertyChanged(nameof(IsStaticFieldsEmpty));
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
		ClearExceptionStopInfo();
		StopElapsed();
		++_stopSerial;
		++_stackSerial;
		++_scopeSerial;
		++_variableTreeGeneration;
		ClearInspection(clearThreads: true);
		ClearExtendedPaneState();
		UpdateProcessInfo(session ?? _lastSession, exited: true);
		SetState(DebuggerViewState.Exited);
		OnPropertyChanged(nameof(StateText));
		_stopTcs.TrySetResult(false);

		if (wasExited)
		{
			if (exitCodeChanged && _exitCode is { } updatedCode)
				SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("Debug session exited with code {0}."), updatedCode));
			_exitTcs.TrySetResult(true);
			return;
		}

		string status = _exitCode is { } code ? string.Format(CultureInfo.CurrentCulture, Localization.T("Debug session exited with code {0}."), code) : Localization.T("Debug session terminated.");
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
		SetStatus(string.Format(CultureInfo.CurrentCulture, Localization.T("{0}: {1}"), prefix, message), isError: true);
		AppendDebugLine(string.Format(CultureInfo.CurrentCulture, Localization.T("{0}: {1}"), prefix, message));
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
		string threadPart = stop.ThreadId > 0 ? string.Format(CultureInfo.CurrentCulture, Localization.T(" at thread {0}"), stop.ThreadId) : "";
		string label = reason.Length == 0 ? Localization.T("paused") : reason;
		string status = string.Format(CultureInfo.CurrentCulture, Localization.T("Paused ({0}){1}"), label, threadPart);
		if (stop.HitBreakpoints is { Count: > 0 } hits)
		{
			var first = hits[0];
			string file = string.IsNullOrWhiteSpace(first.FilePath) ? Localization.T("unknown") : SafeFileName(first.FilePath);
			status += string.Format(CultureInfo.CurrentCulture, Localization.T(" — hit {0}:{1}"), file, first.Line);
		}
		else if (!string.IsNullOrWhiteSpace(stop.Text))
		{
			status += string.Format(CultureInfo.CurrentCulture, Localization.T(" — {0}"), stop.Text!.Trim());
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
			text = Localization.T("No process");
		}
		else if (session.ProcessId > 0)
		{
			text = string.Format(CultureInfo.CurrentCulture, Localization.T("PID {0} · {1}{2}"), session.ProcessId, SafeFileName(session.FilePath), (exited ? Localization.T(" · exited") : ""));
		}
		else
		{
			text = exited ? Localization.T("Exited") : string.Format(CultureInfo.CurrentCulture, Localization.T("Launching {0}…"), SafeFileName(session.FilePath));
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
		RebuildVisibleBreakpoints();
		SaveBreakpointsToSettings();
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
		OnPropertyChanged(nameof(CanShowSelectedVariableInMemory));
		OnPropertyChanged(nameof(SupportsSetNextStatement));
		OnPropertyChanged(nameof(SupportsUnwindToFrame));
		OnPropertyChanged(nameof(SupportsEditAndContinue));
		OnPropertyChanged(nameof(SupportsReloadAllMethodBodies));
		OnPropertyChanged(nameof(CanReloadAllMethodBodies));
		OnPropertyChanged(nameof(ReloadAllMethodBodiesSupportText));
		OnPropertyChanged(nameof(SetNextStatementSupportText));
		OnPropertyChanged(nameof(UnwindToFrameSupportText));
		OnPropertyChanged(nameof(EditAndContinueSupportText));
		RaiseCommandStates();
	}

	private void RaiseAdapterCapabilityState()
	{
		OnPropertyChanged(nameof(CanFreezeThreads));
		OnPropertyChanged(nameof(CanThawThreads));
		OnPropertyChanged(nameof(CanShowInMemoryCore));
		OnPropertyChanged(nameof(CanShowInMemorySelected));
		OnPropertyChanged(nameof(ShowInMemoryNote));
		foreach (var node in FlattenVariables(RootVariables))
			node.UpdateMemorySupport(CanShowInMemoryCore);
	}

	private void RaiseProcessCommandStates()
	{
		_continueAllCommand?.RaiseCanExecuteChanged();
		_breakAllCommand?.RaiseCanExecuteChanged();
		_detachAllCommand?.RaiseCanExecuteChanged();
		_terminateAllCommand?.RaiseCanExecuteChanged();
		OnPropertyChanged(nameof(HasProcessesRunning));
		OnPropertyChanged(nameof(HasProcessesPaused));
		OnPropertyChanged(nameof(HasDetachableProcesses));
		OnPropertyChanged(nameof(HasActiveProcesses));
		OnPropertyChanged(nameof(SelectedProcessDisplay));
		OnPropertyChanged(nameof(ProcessCountText));
	}

	private Task HandleModuleLoadedAsync(DebugProcessSessionViewModel entry, DebuggerModuleInfo module)
	{
		if (_disposed || module is null)
			return Task.CompletedTask;
		var specs = _moduleBreakpoints.GetSpecs();
		if (specs.Any(s => s.Enabled && DapModuleBreakpointMatcher.Matches(s, module.Name, module.Path, module)))
			AppendDebugLine($"Module loaded: {module.Name}", DebugOutputCategory.Module);
		return Task.CompletedTask;
	}

	public async Task RefreshAutosAsync()
	{
		if (_disposed || _service is null || _viewState != DebuggerViewState.Paused || _selectedFrame is null)
		{
			Autos.Clear();
			AutosStatus = Localization.T("Autos appear when paused in a frame.");
			OnPropertyChanged(nameof(HasAutos));
			OnPropertyChanged(nameof(IsAutosEmpty));
			return;
		}
		var service = _service;
		var frame = _selectedFrame;
		int frameId = frame.Id;
		var results = new List<WatchItemViewModel>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		try
		{
			var scopes = await service.GetScopesAsync(frameId, _lifetimeCts.Token).ConfigureAwait(true);
			foreach (var scope in scopes)
			{
				if (_disposed || _viewState != DebuggerViewState.Paused || !ReferenceEquals(service, _service) || !ReferenceEquals(frame, _selectedFrame))
					return;
				if (scope.VariablesReference == 0)
					continue;
				var variables = await service.GetVariablesAsync(scope.VariablesReference, _lifetimeCts.Token).ConfigureAwait(true);
				foreach (var variable in variables)
				{
					if (string.IsNullOrWhiteSpace(variable.Name))
						continue;
					string key = scope.Name + "\0" + variable.Name;
					if (!seen.Add(key))
						continue;
					var item = new WatchItemViewModel(variable.Name)
					{
						IsDerived = true,
						Note = scope.Name,
						ResultFormatter = _applySettingsBehavior ? FormatResultText : null,
					};
					item.Update(new DebugEvaluateResult(true, variable.Value, variable.Type, variable.VariablesReference, null, variable.MemoryReference));
					results.Add(item);
				}
			}
		}
		catch (OperationCanceledException)
		{
			return;
		}
		catch (Exception ex)
		{
			AutosStatus = string.Format(CultureInfo.CurrentCulture, Localization.T("Autos failed: {0}"), ex.Message);
			OnPropertyChanged(nameof(AutosStatus));
			return;
		}
		if (_disposed || _viewState != DebuggerViewState.Paused || !ReferenceEquals(service, _service) || !ReferenceEquals(frame, _selectedFrame))
			return;
		Autos.Clear();
		foreach (var item in results)
			Autos.Add(item);
		AutosStatus = results.Count == 0
			? Localization.T("The engine returned no auto variables for the current frame.")
			: string.Format(CultureInfo.CurrentCulture, Localization.T("{0} auto variables from engine scopes (uncapped)"), results.Count);
		OnPropertyChanged(nameof(HasAutos));
		OnPropertyChanged(nameof(IsAutosEmpty));
	}

	private static IEnumerable<VariableNodeViewModel> FlattenVariables(IEnumerable<VariableNodeViewModel> nodes)
	{
		foreach (var node in nodes)
		{
			yield return node;
			foreach (var child in FlattenVariables(node.Children))
				yield return child;
		}
	}

	private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';
	private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

	private static readonly HashSet<string> CSharpKeywords = new(StringComparer.Ordinal)
	{
		"abstract","as","base","bool","break","byte","case","catch","char","checked","class","const","continue",
		"decimal","default","delegate","do","double","else","enum","event","explicit","extern","false","finally",
		"fixed","float","for","foreach","goto","if","implicit","in","int","interface","internal","is","lock","long",
		"namespace","new","null","object","operator","out","override","params","private","protected","public",
		"readonly","ref","return","sbyte","sealed","short","sizeof","stackalloc","static","string","struct","switch",
		"this","throw","true","try","typeof","uint","ulong","unchecked","unsafe","ushort","using","virtual","void",
		"volatile","while","var","await","async","nameof","when","where","yield","get","set","value",
	};

	public async Task RefreshStaticFieldsAsync()
	{
		if (_disposed || _service is null || _viewState != DebuggerViewState.Paused || _selectedFrame is null)
		{
			StaticFields.Clear();
			StaticFieldsStatus = Localization.T("Static fields appear when paused in a frame with loaded workspace assemblies.");
			OnPropertyChanged(nameof(HasStaticFields));
			OnPropertyChanged(nameof(IsStaticFieldsEmpty));
			return;
		}
		var service = _service;
		var frame = _selectedFrame;
		int frameId = frame.Id;
		var fields = new List<(string TypeName, string FieldName, string Expression, bool IsLiteral, string? FieldType)>();
		var seenFields = new HashSet<string>(StringComparer.Ordinal);
		void AddField(LoadedAssembly assembly, dnlib.DotNet.TypeDef type, dnlib.DotNet.FieldDef field)
		{
			if (!field.IsStatic)
				return;
			if (_applySettingsBehavior)
			{
				if (_debuggerSettings.ShowOnlyPublicMembers && !field.IsPublic)
					return;
				if (_debuggerSettings.RespectHideMemberAttributes && IsHiddenByAttribute(field))
					return;
				if (_debuggerSettings.HideDeprecatedError && IsDeprecatedErrorMember(field))
					return;
				if (_debuggerSettings.HideCompilerGeneratedMembers &&
					(field.Name?.String?.StartsWith("<", StringComparison.Ordinal) == true || IsCompilerGeneratedMember(field)))
					return;
			}
			string typeName = GetTypeExpressionName(type);
			string fieldName = field.Name?.String ?? "";
			string expression = typeName + "." + fieldName;
			if (!seenFields.Add(expression))
				return;
			fields.Add((typeName, fieldName, expression, field.IsLiteral, field.FieldType?.FullName));
		}
		// Baseline Static Fields order: static fields referenced by the current method body IL first,
		// then all static fields of the current method's declaring type.
		var frameAssembly = FindFrameAssembly(frame);
		var resolved = TryResolveFrameMethod(frame, frameAssembly);
		if (resolved is not null)
		{
			var (assembly, method) = resolved.Value;
			try
			{
				if (method.Body is { } body)
				{
					foreach (var instr in body.Instructions)
					{
						if (instr.OpCode.Code is not (dnlib.DotNet.Emit.Code.Ldsfld or dnlib.DotNet.Emit.Code.Ldsflda or dnlib.DotNet.Emit.Code.Stsfld))
							continue;
						if (instr.Operand is dnlib.DotNet.IField operand)
						{
							var field = operand as dnlib.DotNet.FieldDef ?? (operand as dnlib.DotNet.MemberRef)?.ResolveField();
							if (field?.DeclaringType is not null)
								AddField(assembly, field.DeclaringType, field);
						}
					}
				}
			}
			catch
			{
			}
			try
			{
				if (method.DeclaringType is { } declaringType)
				{
					foreach (var field in declaringType.Fields)
						AddField(assembly, declaringType, field);
				}
			}
			catch
			{
			}
		}
		else
		{
			// No source mapping for the frame: enumerate every static field of the frame's module (or
			// the workspace when the module is unknown), uncapped, matching the baseline provider.
			var assemblies = frameAssembly is not null ? new List<LoadedAssembly> { frameAssembly } : _main.Workspace.Assemblies.ToList();
			foreach (var assembly in assemblies)
			{
				try
				{
					foreach (var type in assembly.Module.GetTypes())
					{
						if (type.IsGlobalModuleType)
							continue;
						if (_applySettingsBehavior && _debuggerSettings.HideCompilerGeneratedMembers && IsCompilerGeneratedType(type))
							continue;
						foreach (var field in type.Fields)
							AddField(assembly, type, field);
					}
				}
				catch
				{
				}
			}
		}
		var results = new List<StaticFieldItemViewModel>();
		foreach (var (typeName, fieldName, expression, isLiteral, fieldType) in fields)
		{
			if (_disposed || _viewState != DebuggerViewState.Paused || !ReferenceEquals(service, _service) || !ReferenceEquals(frame, _selectedFrame))
				return;
			var item = new StaticFieldItemViewModel(typeName, fieldName, expression)
			{
				FieldTypeName = fieldType,
				IsLiteral = isLiteral,
				ValueFormatter = _applySettingsBehavior ? FormatDisplayValue : null,
			};
			try
			{
				var eval = await EvaluateExpressionWithLanguageAsync(service, frameId, expression).ConfigureAwait(true);
				if (eval.Success)
					item.Update(eval.Result, eval.Type ?? fieldType);
				else
					item.UpdateError(eval.Error ?? Localization.T("Evaluation failed."));
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (Exception ex)
			{
				item.UpdateError(ex.Message);
			}
			results.Add(item);
		}
		StaticFields.Clear();
		foreach (var item in results)
			StaticFields.Add(item);
		StaticFieldsStatus = fields.Count == 0
			? Localization.T("No static fields found for the current frame.")
			: string.Format(CultureInfo.CurrentCulture, Localization.T("{0} static fields from engine evaluation (uncapped, {1})"), results.Count, (resolved is null ? Localization.T("module") : Localization.T("current method + declaring type")));
		OnPropertyChanged(nameof(HasStaticFields));
		OnPropertyChanged(nameof(IsStaticFieldsEmpty));
	}

	private LoadedAssembly? FindFrameAssembly(StackFrameItemViewModel frame)
	{
		string? module = frame.ModuleName;
		var matching = _main.Workspace.Assemblies.Where(a =>
			string.Equals(a.FileName, module, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(a.ModuleName, module, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(a.Name + ".dll", module, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(a.Name + ".exe", module, StringComparison.OrdinalIgnoreCase)).ToList();
		if (matching.Count > 0)
			return matching[0];
		if (!string.IsNullOrWhiteSpace(frame.SourcePath))
		{
			try
			{
				var map = new DebugCodeMappingService();
				foreach (var assembly in _main.Workspace.Assemblies)
				{
					try
					{
						foreach (var type in assembly.Module.GetTypes())
						{
							foreach (var method in type.Methods)
							{
								if (method.Body is null)
									continue;
								// Cheap name match first.
								string full = type.FullName + "." + method.Name;
								string frameFn = frame.FunctionName ?? "";
								if (frameFn.StartsWith(full, StringComparison.Ordinal))
									return assembly;
							}
						}
					}
					catch
					{
					}
				}
			}
			catch
			{
			}
		}
		return null;
	}

	private static (LoadedAssembly Assembly, dnlib.DotNet.MethodDef Method)? TryResolveFrameMethod(StackFrameItemViewModel frame, LoadedAssembly? assembly)
	{
		if (assembly is null || string.IsNullOrWhiteSpace(frame.FunctionName))
			return null;
		string fn = frame.FunctionName.Trim();
		int paren = fn.IndexOf('(');
		string head = paren >= 0 ? fn[..paren] : fn;
		try
		{
			foreach (var type in assembly.Module.GetTypes())
			{
				foreach (var method in type.Methods)
				{
					string full = type.FullName + "." + method.Name;
					if (string.Equals(full, head, StringComparison.Ordinal) ||
						head.EndsWith("." + type.Name + "." + method.Name, StringComparison.Ordinal) ||
						string.Equals(method.Name, head, StringComparison.Ordinal) && method.MDToken.Raw != 0)
					{
						if (string.Equals(full, head, StringComparison.Ordinal) ||
							head.EndsWith("." + type.FullName + "." + method.Name, StringComparison.Ordinal) ||
							type.Name.String + "." + method.Name == head)
							return (assembly, method);
					}
					string signature = full;

				}
			}
			// Fallback: match method name only when unique in the module.
			string simple = head[(head.LastIndexOf('.') + 1)..];
			var candidates = new List<dnlib.DotNet.MethodDef>();
			foreach (var type in assembly.Module.GetTypes())
				foreach (var method in type.Methods)
					if (string.Equals(method.Name, simple, StringComparison.Ordinal))
						candidates.Add(method);
			if (candidates.Count == 1)
				return (assembly, candidates[0]);
		}
		catch
		{
		}
		return null;
	}

	private static string GetTypeExpressionName(dnlib.DotNet.TypeDef type)
	{
		var parts = new Stack<string>();
		for (var current = type; current is not null; current = current.DeclaringType)
			parts.Push(current.Name?.String ?? "");
		string nested = string.Join(".", parts);
		string ns = type.Namespace?.String ?? "";
		return ns.Length == 0 ? nested : ns + "." + nested;
	}

	private static bool IsCompilerGeneratedType(dnlib.DotNet.TypeDef type) =>
		type.Name?.String?.StartsWith("<", StringComparison.Ordinal) == true ||
		type.CustomAttributes.Any(a => string.Equals(a.TypeFullName, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", StringComparison.Ordinal)) ||
		type.Name?.String?.Contains(">d__", StringComparison.Ordinal) == true ||
		type.Name?.String?.Contains("__DisplayClass", StringComparison.Ordinal) == true;

	private static bool IsCompilerGeneratedMember(dnlib.DotNet.FieldDef field) =>
		field.CustomAttributes.Any(a => string.Equals(a.TypeFullName, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", StringComparison.Ordinal));

	private static bool IsHiddenByAttribute(dnlib.DotNet.FieldDef field)
	{
		foreach (var attribute in field.CustomAttributes)
		{
			string name = attribute.TypeFullName;
			if (name is "System.Diagnostics.DebuggerBrowsableAttribute" or "System.Diagnostics.DebuggerHiddenAttribute" or "System.Diagnostics.DebuggerNonUserCodeAttribute")
				return true;
		}
		return false;
	}

	internal static bool IsObsoleteErrorAttribute(dnlib.DotNet.CustomAttribute attribute)
	{
		if (!string.Equals(attribute.TypeFullName, "System.ObsoleteAttribute", StringComparison.Ordinal))
			return false;
		try
		{
			var args = attribute.ConstructorArguments;
			if (args.Count >= 2 && args[1].Value is bool isError && isError)
				return true;
		}
		catch
		{
			// Malformed custom attribute blobs are treated as non-error obsolete attributes.
		}
		return false;
	}

	internal static bool IsDeprecatedErrorMember(dnlib.DotNet.FieldDef field)
	{
		if (field.CustomAttributes.Any(IsObsoleteErrorAttribute))
			return true;
		for (var type = field.DeclaringType; type is not null; type = type.DeclaringType)
		{
			if (type.CustomAttributes.Any(IsObsoleteErrorAttribute))
				return true;
		}
		return false;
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
		OnPropertyChanged(nameof(CanUseMemoryPanes));
		OnPropertyChanged(nameof(CanShowSelectedVariableInMemory));
		OnPropertyChanged(nameof(CanSetNextStatement));
		OnPropertyChanged(nameof(CanUnwindToFrame));
		OnPropertyChanged(nameof(CanEditAndContinue));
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
		_memoryGoCommand.RaiseCanExecuteChanged();
		_memoryRefreshModulesCommand.RaiseCanExecuteChanged();
		_disassemblyGoCommand.RaiseCanExecuteChanged();
		_disassemblyFrameCommand.RaiseCanExecuteChanged();
		_setNextStatementCommand.RaiseCanExecuteChanged();
		_unwindToFrameCommand.RaiseCanExecuteChanged();
		_editAndContinueCommand.RaiseCanExecuteChanged();
		_reloadAllMethodBodiesCommand?.RaiseCanExecuteChanged();
		_makeObjectIdCommand?.RaiseCanExecuteChanged();
		_deleteObjectIdCommand?.RaiseCanExecuteChanged();
		_memoryShowInMemoryCommand.RaiseCanExecuteChanged();

		_continueAllCommand?.RaiseCanExecuteChanged();
		_breakAllCommand?.RaiseCanExecuteChanged();
		_detachAllCommand?.RaiseCanExecuteChanged();
		_terminateAllCommand?.RaiseCanExecuteChanged();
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
		_main.PropertyChanged -= OnMainWindowPropertyChanged;
		DisassemblerSettingsStore.Changed -= OnDisassemblerSettingsChanged;
		ReleaseModulesViewModel();
		foreach (var buffer in _memoryWindows)
		{
			if (buffer.Tag is EventHandler<HexDocumentEditedEventArgs> handler && buffer.Document is not null)
				buffer.Document.Edited -= handler;
			buffer.Tag = null;
			buffer.Document = null;
		}
		_memoryStates.Clear();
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
		else
		{
			var activeServices = _processes
				.Where(p => p.Service.CurrentSession is not null && !p.IsExited)
				.Select(p => p.Service)
				.Distinct()
				.ToList();
			if (activeServices.Count == 0 && wasActive && service is not null)
				activeServices.Add(service);
			foreach (var activeService in activeServices)
				_ = TerminateOnDisposeAsync(activeService);
		}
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
