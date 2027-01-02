using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;
using DnSpy.App.Services;
using DnSpy.Extensions;

namespace DnSpy.App.ViewModels;

// -------------------------------------------------------------------------
// Baseline search column syntax (ported from SearchColumnCommandParser /
// SearchMatcher, dnSpy baseline, GPLv3): "-p <text>" column search,
// "-p! <text>" negated column search, quoted/escaped tokens and plain
// substring searches across all columns. Prefix "p:<text>" is also accepted.
// -------------------------------------------------------------------------

internal static class DebuggerColumnSearch
{
	public static string GetHelpText(IReadOnlyList<(string Short, string Display)> columns)
	{
		var sb = new StringBuilder();
		foreach (var (shortName, display) in columns)
			sb.Append('-').Append(shortName).Append(" <text> ").AppendLine(display);
		if (columns.Count > 0)
		{
			sb.AppendLine();
			sb.AppendLine(string.Format(CultureInfo.CurrentCulture, Localization.T("Use -option! <text> to match everything that does NOT contain the text (for example -{0}! <text>)."), columns[0].Short));
			sb.AppendLine(Localization.T("Prefix tokens like p:<text> are accepted as aliases for -p <text>."));
		}
		return sb.ToString();
	}

	public static IReadOnlyList<string> Tokenize(string? filter)
	{
		var tokens = new List<string>();
		string text = filter ?? "";
		int pos = 0;
		while (pos < text.Length)
		{
			while (pos < text.Length && char.IsWhiteSpace(text[pos]))
				pos++;
			if (pos >= text.Length)
				break;
			bool quoted = text[pos] == '"';
			if (quoted)
				pos++;
			var sb = new StringBuilder();
			while (pos < text.Length)
			{
				char c = text[pos++];
				if (quoted)
				{
					if (c == '"')
						break;
				}
				else if (char.IsWhiteSpace(c))
				{
					break;
				}
				if (c == '\\' && pos < text.Length)
					c = text[pos++];
				sb.Append(c);
			}
			tokens.Add(sb.ToString());
		}
		return tokens;
	}

	public static bool Matches(string? filter, IReadOnlyList<string> values, IReadOnlyList<string> shortNames)
	{
		var tokens = Tokenize(filter);
		if (tokens.Count == 0)
			return true;
		var commands = new List<(int Column, string Text, bool Negate)>();
		for (int i = 0; i < tokens.Count; i++)
		{
			string token = tokens[i];
			if (TryParseOption(token, shortNames, out int column, out bool negate))
			{
				if (i + 1 < tokens.Count)
				{
					i++;
					commands.Add((column, tokens[i], negate));
				}
				continue;
			}
			if (TryParsePrefix(token, shortNames, out column, out negate, out string? rest))
			{
				commands.Add((column, rest ?? "", negate));
				continue;
			}
			commands.Add((-1, token, false));
		}
		foreach (var (column, searchText, negate) in commands)
		{
			if (column < 0)
			{
				bool matched = false;
				foreach (string value in values)
				{
					if (value.IndexOf(searchText, StringComparison.CurrentCultureIgnoreCase) >= 0)
					{
						matched = true;
						break;
					}
				}
				if (negate)
					matched = !matched;
				if (!matched)
					return false;
			}
			else
			{
				string value = column < values.Count ? values[column] : "";
				bool matched = value.IndexOf(searchText, StringComparison.CurrentCultureIgnoreCase) >= 0;
				if (negate)
					matched = !matched;
				if (!matched)
					return false;
			}
		}
		return true;
	}

	private static bool TryParseOption(string token, IReadOnlyList<string> shortNames, out int column, out bool negate)
	{
		column = -1;
		negate = false;
		if (token.Length < 2 || token[0] != '-')
			return false;
		string name = token[1..];
		if (name.EndsWith("!", StringComparison.Ordinal))
		{
			negate = true;
			name = name[..^1];
		}
		for (int i = 0; i < shortNames.Count; i++)
		{
			if (string.Equals(shortNames[i], name, StringComparison.Ordinal))
			{
				column = i;
				return true;
			}
		}
		return false;
	}

	private static bool TryParsePrefix(string token, IReadOnlyList<string> shortNames, out int column, out bool negate, out string? rest)
	{
		column = -1;
		negate = false;
		rest = null;
		int sep = token.IndexOfAny(new[] { ':', '=' });
		if (sep <= 0)
			return false;
		string name = token[..sep];
		if (name.EndsWith("!", StringComparison.Ordinal))
		{
			negate = true;
			name = name[..^1];
		}
		for (int i = 0; i < shortNames.Count; i++)
		{
			if (string.Equals(shortNames[i], name, StringComparison.Ordinal))
			{
				column = i;
				rest = token[(sep + 1)..];
				return true;
			}
		}
		return false;
	}
}

// -------------------------------------------------------------------------
// Breakpoint settings dialog
// -------------------------------------------------------------------------

/// <summary>
/// View model for the baseline "Breakpoint Settings" dialog: enabled state, conditional expression
/// (Is true / When changed), hit count (= / Is a multiple of / &gt;=), dnSpy filter expression with
/// validation/help, and log message + Continue execution with help/validation.
/// </summary>
public sealed class BreakpointSettingsViewModel : ObservableObject
{
	private readonly bool _isNew;
	private readonly int _fixedLine;
	private string _filePath = "";
	private string _lineText = "";
	private bool _enabled = true;
	private bool _conditionEnabled;
	private int _conditionKindIndex;
	private string _conditionText = "";
	private bool _hitCountEnabled;
	private int _hitCountKindIndex;
	private string _hitCountText = "1";
	private bool _filterEnabled;
	private string _filterText = "";
	private string? _filterExpressionError;
	private bool _traceEnabled;
	private bool _traceContinue = true;
	private string _traceText = "";
	private string? _errorText;
	private bool _isFunctionBreakpoint;
	private string _functionName = "";
	private string _labelsText = "";

	public BreakpointSettingsViewModel(DapBreakpointSpec spec, string filePath = "", bool isNew = false, bool isFunctionBreakpoint = false, string? functionName = null)
	{
		_isNew = isNew;
		_filePath = filePath ?? "";
		_isFunctionBreakpoint = isFunctionBreakpoint || spec.Line <= 0 && !string.IsNullOrWhiteSpace(functionName);
		_functionName = functionName ?? (isFunctionBreakpoint ? filePath ?? "" : "");
		if (isFunctionBreakpoint)
			_filePath = "";
		FixedLine = spec.Line;
		_fixedLine = spec.Line;
		_lineText = spec.Line > 0 ? spec.Line.ToString(CultureInfo.InvariantCulture) : "";
		_labelsText = spec.Labels ?? "";
		_enabled = spec.Enabled;
		_conditionEnabled = !string.IsNullOrWhiteSpace(spec.Condition);
		_conditionKindIndex = spec.ConditionKind == DapBreakpointConditionKind.WhenChanged ? 1 : 0;
		_conditionText = spec.Condition ?? "";
		if (DapHitCount.TryParse(spec.HitCondition, out var kind, out int count))
		{
			_hitCountEnabled = true;
			_hitCountKindIndex = (int)kind;
			_hitCountText = count.ToString(CultureInfo.InvariantCulture);
		}
		else
		{
			_hitCountEnabled = false;
			_hitCountKindIndex = 0;
			_hitCountText = "1";
		}
		_filterEnabled = !string.IsNullOrWhiteSpace(spec.Filter);
		_filterText = spec.Filter ?? "";
		_traceEnabled = !string.IsNullOrWhiteSpace(spec.LogMessage);
		_traceText = spec.LogMessage ?? "";
		_traceContinue = spec.ContinueOnHit;
		Validate();
	}

	public static BreakpointSettingsViewModel ForNew(string? filePath, int? line = null)
	{
		var spec = new DapBreakpointSpec(line ?? 1, Enabled: true);
		return new BreakpointSettingsViewModel(spec, filePath ?? "", isNew: true);
	}

	public static BreakpointSettingsViewModel ForNewFunction(string? functionName = null)
	{
		var spec = new DapBreakpointSpec(0, Enabled: true);
		return new BreakpointSettingsViewModel(spec, "", isNew: true, isFunctionBreakpoint: true, functionName: functionName);
	}

	public static BreakpointSettingsViewModel ForEdit(string filePath, int line, DapBreakpointSpec spec) =>
		new(spec with { Line = line }, filePath, isNew: false);

	public static BreakpointSettingsViewModel ForEditFunction(string functionName, DapBreakpointSpec spec) =>
		new(spec with { Line = 0 }, "", isNew: false, isFunctionBreakpoint: true, functionName: functionName);

	public bool IsNew => _isNew;
	public bool IsEdit => !_isNew;
	public bool IsFunctionBreakpoint
	{
		get => _isFunctionBreakpoint;
		set
		{
			if (SetProperty(ref _isFunctionBreakpoint, value))
			{
				OnPropertyChanged(nameof(IsSourceBreakpoint));
				OnPropertyChanged(nameof(LocationText));
				Validate();
			}
		}
	}
	public bool IsSourceBreakpoint => !_isFunctionBreakpoint;
	public bool IsNewSourceBreakpoint => _isNew && !_isFunctionBreakpoint;
	public bool IsNewFunctionBreakpoint => _isNew && _isFunctionBreakpoint;
	public string FunctionName
	{
		get => _functionName;
		set
		{
			if (SetProperty(ref _functionName, value ?? ""))
				Validate();
		}
	}
	public string LabelsText
	{
		get => _labelsText;
		set => SetProperty(ref _labelsText, value ?? "");
	}
	public string SourceFileLabel => Localization.T("Break at function");
	public int FixedLine { get; }

	public string FilePath
	{
		get => _filePath;
		set
		{
			if (SetProperty(ref _filePath, value ?? ""))
				Validate();
		}
	}

	public string LineText
	{
		get => _lineText;
		set
		{
			if (SetProperty(ref _lineText, value ?? ""))
				Validate();
		}
	}

	public string LocationText
	{
		get
		{
			if (_isFunctionBreakpoint)
				return string.IsNullOrWhiteSpace(_functionName) ? Localization.T("(no function)") : _functionName.Trim();
			string name;
			try
			{
				name = string.IsNullOrWhiteSpace(_filePath) ? Localization.T("(no file)") : (Path.GetFileName(_filePath) is { Length: > 0 } n ? n : _filePath);
			}
			catch
			{
				name = _filePath;
			}
			return $"{name}:{_fixedLine}";
		}
	}

	public bool Enabled
	{
		get => _enabled;
		set => SetProperty(ref _enabled, value);
	}

	// ---- Conditional expression ----

	public static IReadOnlyList<string> ConditionKinds => new[] { Localization.T("Is true"), Localization.T("When changed") };

	public bool ConditionEnabled
	{
		get => _conditionEnabled;
		set
		{
			if (SetProperty(ref _conditionEnabled, value))
			{
				if (value && string.IsNullOrEmpty(_conditionText))
					ConditionText = "";
				Validate();
			}
		}
	}

	public int ConditionKindIndex
	{
		get => _conditionKindIndex;
		set
		{
			if (value < 0 || value >= ConditionKinds.Count)
				value = 0;
			SetProperty(ref _conditionKindIndex, value);
		}
	}

	public DapBreakpointConditionKind ConditionKind =>
		_conditionKindIndex == 1 ? DapBreakpointConditionKind.WhenChanged : DapBreakpointConditionKind.IsTrue;

	public string ConditionText
	{
		get => _conditionText;
		set
		{
			if (SetProperty(ref _conditionText, value ?? ""))
				Validate();
		}
	}

	// ---- Hit count ----

	public bool HitCountEnabled
	{
		get => _hitCountEnabled;
		set
		{
			if (SetProperty(ref _hitCountEnabled, value))
			{
				if (value && string.IsNullOrWhiteSpace(_hitCountText))
					HitCountText = "1";
				Validate();
			}
		}
	}

	/// <summary>Baseline hit count labels in baseline combo order: "=", "Is a multiple of", "&gt;=".</summary>
	public static IReadOnlyList<string> HitCountKinds => new[] { "=", Localization.T("Is a multiple of"), ">=" };

	private static readonly DapHitCountKind[] HitCountOptionKinds =
	{
		DapHitCountKind.Equal,
		DapHitCountKind.MultipleOf,
		DapHitCountKind.GreaterOrEqual,
	};

	/// <summary>DapHitCountKind enum index (kept for callers/tests that use the enum values).</summary>
	public int HitCountKindIndex
	{
		get => _hitCountKindIndex;
		set
		{
			if (value < 0 || value >= 3)
				value = 0;
			if (SetProperty(ref _hitCountKindIndex, value))
			{
				OnPropertyChanged(nameof(HitCountKindOptionIndex));
				OnPropertyChanged(nameof(HitCountKind));
				Validate();
			}
		}
	}

	/// <summary>Baseline combo option index ("=", "Is a multiple of", "&gt;=").</summary>
	public int HitCountKindOptionIndex
	{
		get
		{
			var kind = HitCountKind;
			for (int i = 0; i < HitCountOptionKinds.Length; i++)
			{
				if (HitCountOptionKinds[i] == kind)
					return i;
			}
			return 0;
		}
		set
		{
			int index = value < 0 || value >= HitCountOptionKinds.Length ? 0 : value;
			var kind = HitCountOptionKinds[index];
			HitCountKindIndex = (int)kind;
		}
	}

	public DapHitCountKind HitCountKind =>
		_hitCountKindIndex >= 0 && _hitCountKindIndex < 3
			? (DapHitCountKind)_hitCountKindIndex
			: DapHitCountKind.Equal;

	public string HitCountText
	{
		get => _hitCountText;
		set
		{
			if (SetProperty(ref _hitCountText, value ?? ""))
				Validate();
		}
	}

	// ---- Filter expression ----

	public static string FilterHelpText => DapBreakpointFilter.HelpText;

	public bool FilterEnabled
	{
		get => _filterEnabled;
		set
		{
			if (SetProperty(ref _filterEnabled, value))
				Validate();
		}
	}

	public string FilterText
	{
		get => _filterText;
		set
		{
			if (SetProperty(ref _filterText, value ?? ""))
				Validate();
		}
	}

	/// <summary>Validation error of the filter expression (null when disabled or valid).</summary>
	public string? FilterExpressionError
	{
		get => _filterExpressionError;
		private set
		{
			if (SetProperty(ref _filterExpressionError, value))
			{
				OnPropertyChanged(nameof(HasFilterExpressionError));
				OnPropertyChanged(nameof(CanAccept));
				OnPropertyChanged(nameof(FooterErrorText));
				OnPropertyChanged(nameof(HasFooterError));
			}
		}
	}

	public bool HasFilterExpressionError => !string.IsNullOrEmpty(_filterExpressionError);

	// ---- Log message / tracepoint ----

	public static string TracepointHelpText
	{
		get
		{
			const string nl = "\n";
			return Localization.T("Example: $CALLERTOKEN: string: {s}") + nl + nl +
				Localization.T("Use {xxx} to evaluate expression xxx") + nl + nl +
				Localization.T("Escape sequences: \\\\ \\$ \\{ \\} \\a \\b \\f \\n \\r \\t \\v") + nl + nl +
				Localization.T("The following keywords can be used:") + nl + nl +
				"$ADDRESS $ADDRESS1 $ADDRESS2 $ADDRESS3 $ADDRESS4 $ADDRESS5" + nl +
				"$ADID" + nl +
				"$BPADDR" + nl +
				"$CALLER $CALLER1 $CALLER2 $CALLER3 $CALLER4 $CALLER5" + nl +
				"$CALLERMODULE $CALLERMODULE1 $CALLERMODULE2 $CALLERMODULE3 $CALLERMODULE4 $CALLERMODULE5" + nl +
				"$CALLEROFFSET $CALLEROFFSET1 $CALLEROFFSET2 $CALLEROFFSET3 $CALLEROFFSET4 $CALLEROFFSET5" + nl +
				"$CALLERTOKEN $CALLERTOKEN1 $CALLERTOKEN2 $CALLERTOKEN3 $CALLERTOKEN4 $CALLERTOKEN5" + nl +
				"$CALLSTACK $CALLSTACK5 $CALLSTACK10 $CALLSTACK15 $CALLSTACK20" + nl +
				"$FUNCTION $FUNCTION1 $FUNCTION2 $FUNCTION3 $FUNCTION4 $FUNCTION5" + nl +
				"$MID" + nl +
				"$PID" + nl +
				"$PNAME" + nl +
				"$TID" + nl +
				"$TNAME" + nl + nl +
				Localization.T("{expression} placeholders are evaluated in the current frame. $PID, $PNAME, $TID, $TNAME, $FUNCTION, $CALLER and $CALLSTACK are formatted client-side from the live debug session; $ADDRESS*, $ADID, $BPADDR and $MID have no DAP equivalent and emit empty.");
		}
	}

	public bool TraceEnabled
	{
		get => _traceEnabled;
		set
		{
			if (SetProperty(ref _traceEnabled, value))
				Validate();
		}
	}

	public bool TraceContinue
	{
		get => _traceContinue;
		set
		{
			if (SetProperty(ref _traceContinue, value))
				OnPropertyChanged(nameof(TracepointBehaviorText));
		}
	}

	public string TracepointBehaviorText => _traceContinue
		? Localization.T("Writes the message (with {expression} values evaluated in the current frame) to the Output panel and continues execution.")
		: Localization.T("Writes the message and stops at the breakpoint (Break and print message).");

	public string TraceText
	{
		get => _traceText;
		set
		{
			if (SetProperty(ref _traceText, value ?? ""))
				Validate();
		}
	}

	public string? ErrorText
	{
		get => _errorText;
		private set
		{
			if (SetProperty(ref _errorText, value))
			{
				OnPropertyChanged(nameof(HasError));
				OnPropertyChanged(nameof(CanAccept));
				OnPropertyChanged(nameof(FooterErrorText));
				OnPropertyChanged(nameof(HasFooterError));
			}
		}
	}

	public bool HasError => !string.IsNullOrEmpty(_errorText);
	public bool CanAccept => !HasError;
	public string? FooterErrorText => _filterExpressionError ?? _errorText;
	public bool HasFooterError => !string.IsNullOrEmpty(FooterErrorText);

	/// <summary>Validates all enabled options and updates <see cref="ErrorText"/> and <see cref="FilterExpressionError"/>.</summary>
	public bool Validate()
	{
		string? focusError = null;
		if (_isFunctionBreakpoint)
		{
			string name = (_functionName ?? "").Trim();
			if (name.Length == 0)
				focusError = Localization.T("Enter a function name (for example Namespace.Type::Method or Namespace.Type.Method).");
			else if (name.Any(char.IsWhiteSpace))
				focusError = Localization.T("Function names cannot contain whitespace.");
		}
		else if (_isNew)
		{
			if (string.IsNullOrWhiteSpace(_filePath))
				focusError = Localization.T("Enter a source file path.");
			else if (!int.TryParse((_lineText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int line) || line <= 0)
				focusError = Localization.T("Line must be a positive number.");
		}
		if (focusError is null && _conditionEnabled && string.IsNullOrWhiteSpace(_conditionText))
			focusError = Localization.T("Enter a condition expression or uncheck Conditional Expression.");
		if (focusError is null && _hitCountEnabled &&
			(!int.TryParse((_hitCountText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hitCount) || hitCount <= 0))
			focusError = Localization.T("Hit count must be a positive integer (for example 3).");
		if (focusError is null && _traceEnabled)
		{
			if (string.IsNullOrWhiteSpace(_traceText))
				focusError = Localization.T("Enter a log message or uncheck Log Message.");
			else
			{
				string? traceError = TracepointMessageParser.Validate(_traceText);
				if (traceError is not null)
					focusError = string.Format(CultureInfo.CurrentCulture, Localization.T("Log message: {0}"), traceError);
			}
		}

		string? filterError = null;
		if (_filterEnabled)
			filterError = DapBreakpointFilter.Validate(_filterText);
		FilterExpressionError = filterError;

		ErrorText = focusError ?? filterError;
		return ErrorText is null;
	}

	/// <summary>Builds the resulting breakpoint spec. Returns false with an error when invalid.</summary>
	public bool TryGetSpec(out DapBreakpointSpec spec, out int line, out string? error)
	{
		spec = new DapBreakpointSpec(_fixedLine);
		line = _fixedLine;
		if (!Validate())
		{
			error = ErrorText;
			return false;
		}
		if (_isFunctionBreakpoint)
		{
			line = 0;
		}
		else if (_isNew)
		{
			if (!int.TryParse((_lineText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out line) || line <= 0)
			{
				error = Localization.T("Line must be a positive number.");
				return false;
			}
		}
		string? condition = _conditionEnabled ? _conditionText.Trim() : null;
		string? hitCondition = null;
		if (_hitCountEnabled)
		{
			if (!int.TryParse((_hitCountText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || count <= 0)
			{
				error = Localization.T("Hit count must be a positive integer (for example 3).");
				return false;
			}
			hitCondition = DapHitCount.Format(HitCountKind, count);
		}
		string? filter = _filterEnabled ? _filterText.Trim() : null;
		string? logMessage = _traceEnabled ? _traceText : null;
		bool continueOnHit = _traceEnabled ? _traceContinue : true;
		spec = new DapBreakpointSpec(
			line,
			condition,
			hitCondition,
			logMessage,
			_enabled,
			filter,
			ConditionKind,
			continueOnHit,
			string.IsNullOrWhiteSpace(_labelsText) ? null : _labelsText.Trim());
		error = null;
		return true;
	}

	/// <summary>Builds a DAP function breakpoint spec (used when <see cref="IsFunctionBreakpoint"/> is true).</summary>
	public bool TryGetFunctionBreakpoint(out DapFunctionBreakpointSpec spec, out string? error)
	{
		spec = new DapFunctionBreakpointSpec(_functionName);
		if (!Validate())
		{
			error = ErrorText;
			return false;
		}
		string? condition = _conditionEnabled ? _conditionText.Trim() : null;
		string? hitCondition = null;
		if (_hitCountEnabled && int.TryParse((_hitCountText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) && count > 0)
			hitCondition = DapHitCount.Format(HitCountKind, count);
		spec = new DapFunctionBreakpointSpec(
			_functionName.Trim(),
			_enabled,
			condition,
			hitCondition,
			string.IsNullOrWhiteSpace(_labelsText) ? null : _labelsText.Trim());
		error = null;
		return true;
	}
}

// -------------------------------------------------------------------------
// Environment variables editor
// -------------------------------------------------------------------------

public sealed class EnvironmentVariableItemViewModel : ObservableObject
{
	private string _key;
	private string _value;

	public EnvironmentVariableItemViewModel(string key = "", string value = "")
	{
		_key = key ?? "";
		_value = value ?? "";
	}

	public string Key
	{
		get => _key;
		set => SetProperty(ref _key, value ?? "");
	}

	public string Value
	{
		get => _value;
		set => SetProperty(ref _value, value ?? "");
	}
}

/// <summary>Editable key/value list used by the Start Debugging dialog and Edit Environment dialog.</summary>
public sealed class EnvironmentVariablesViewModel : ObservableObject
{
	private readonly ObservableCollection<EnvironmentVariableItemViewModel> _items = new();
	private EnvironmentVariableItemViewModel? _selectedItem;
	private string? _errorText;

	public EnvironmentVariablesViewModel()
	{
		Items = _items;
		_items.CollectionChanged += OnItemsChanged;
		AddCommand = new RelayCommand(() => { Add(); });
		RemoveSelectedCommand = new RelayCommand(() => { RemoveSelected(); }, () => SelectedItem is not null || SelectedItems.Count > 0);
		ClearCommand = new RelayCommand(() => { Clear(); }, () => _items.Count > 0);
	}

	public ObservableCollection<EnvironmentVariableItemViewModel> Items { get; }

	/// <summary>All selected rows (multi-select remove in the Edit Environment dialog).</summary>
	public List<EnvironmentVariableItemViewModel> SelectedItems { get; } = new();

	public void SetSelectedItems(IEnumerable<EnvironmentVariableItemViewModel>? items)
	{
		SelectedItems.Clear();
		if (items is not null)
			SelectedItems.AddRange(items.Where(i => i is not null).Distinct());
		RemoveSelectedCommand.RaiseCanExecuteChanged();
		OnPropertyChanged(nameof(HasSelection));
		OnPropertyChanged(nameof(SelectionCount));
	}

	public int SelectionCount => SelectedItems.Count > 0 ? SelectedItems.Count : (_selectedItem is not null ? 1 : 0);

	public EnvironmentVariableItemViewModel? SelectedItem
	{
		get => _selectedItem;
		set
		{
			if (SetProperty(ref _selectedItem, value))
			{
				RemoveSelectedCommand.RaiseCanExecuteChanged();
				OnPropertyChanged(nameof(HasSelection));
				OnPropertyChanged(nameof(SelectionCount));
			}
		}
	}

	public bool HasSelection => _selectedItem is not null || SelectedItems.Count > 0;
	public bool IsEmpty => _items.Count == 0;
	public int Count => _items.Count;
	public string SummaryText => _items.Count == 0
		? Localization.T("No environment variables")
		: _items.Count == 1 ? Localization.T("1 environment variable") : string.Format(CultureInfo.CurrentCulture, Localization.T("{0} environment variables"), _items.Count);

	/// <summary>Baseline environment text preview: KEY=value;KEY2=value2;</summary>
	public string EnvironmentString
	{
		get
		{
			var sb = new StringBuilder();
			foreach (var item in _items)
			{
				sb.Append(item.Key);
				sb.Append('=');
				sb.Append(item.Value);
				sb.Append(';');
			}
			return sb.ToString();
		}
	}

	public string? ErrorText
	{
		get => _errorText;
		private set
		{
			if (SetProperty(ref _errorText, value))
			{
				OnPropertyChanged(nameof(HasError));
				OnPropertyChanged(nameof(CanAccept));
			}
		}
	}

	public bool HasError => !string.IsNullOrEmpty(_errorText);
	public bool CanAccept => !HasError;

	public RelayCommand AddCommand { get; }
	public RelayCommand RemoveSelectedCommand { get; }
	public RelayCommand ClearCommand { get; }

	public EnvironmentVariableItemViewModel Add()
	{
		var item = new EnvironmentVariableItemViewModel();
		_items.Add(item);
		SelectedItem = item;
		Validate();
		return item;
	}

	public bool RemoveSelected()
	{
		if (SelectedItems.Count > 0)
		{
			bool any = false;
			foreach (var item in SelectedItems.ToList())
				any |= Remove(item);
			SelectedItems.Clear();
			RemoveSelectedCommand.RaiseCanExecuteChanged();
			OnPropertyChanged(nameof(SelectionCount));
			return any;
		}
		if (_selectedItem is null)
			return false;
		return Remove(_selectedItem);
	}

	/// <summary>Adds entries from a baseline environment string (quoted values, ';' separators).</summary>
	public bool TryAddMany(string? text, out string? error)
	{
		var parsed = EnvironmentStringParser.Parse(text);
		if (!parsed.Success)
		{
			error = parsed.Error ?? Localization.T("Invalid environment string.");
			ErrorText = error;
			return false;
		}
		int added = 0;
		foreach (var pair in parsed.Variables)
		{
			var existing = _items.FirstOrDefault(i => string.Equals((i.Key ?? "").Trim(), pair.Key, StringComparison.OrdinalIgnoreCase));
			if (existing is not null)
			{
				existing.Value = pair.Value;
				continue;
			}
			var item = new EnvironmentVariableItemViewModel(pair.Key, pair.Value);
			_items.Add(item);
			added++;
		}
		ErrorText = null;
		Validate();
		error = null;
		return added >= 0;
	}

	public bool Remove(EnvironmentVariableItemViewModel item)
	{
		if (item is null || !_items.Remove(item))
			return false;
		if (ReferenceEquals(SelectedItem, item))
			SelectedItem = _items.LastOrDefault();
		Validate();
		return true;
	}

	public void Clear()
	{
		_items.Clear();
		SelectedItem = null;
		Validate();
	}

	public void Load(IEnumerable<KeyValuePair<string, string>>? variables)
	{
		_items.Clear();
		if (variables is not null)
		{
			foreach (var pair in variables.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
				_items.Add(new EnvironmentVariableItemViewModel(pair.Key, pair.Value));
		}
		SelectedItem = null;
		Validate();
	}

	public EnvironmentVariablesViewModel Clone()
	{
		var clone = new EnvironmentVariablesViewModel();
		foreach (var item in _items)
			clone._items.Add(new EnvironmentVariableItemViewModel(item.Key, item.Value));
		clone.Validate();
		return clone;
	}

	public void CopyFrom(EnvironmentVariablesViewModel other)
	{
		ArgumentNullException.ThrowIfNull(other);
		_items.Clear();
		foreach (var item in other._items)
			_items.Add(new EnvironmentVariableItemViewModel(item.Key, item.Value));
		SelectedItem = null;
		Validate();
	}

	/// <summary>Validates and returns the environment dictionary.</summary>
	public bool TryGetVariables(out Dictionary<string, string> variables, out string? error)
	{
		variables = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		foreach (var item in _items)
		{
			string key = (item.Key ?? "").Trim();
			if (key.Length == 0)
			{
				error = Localization.T("Environment variable names cannot be empty.");
				ErrorText = error;
				return false;
			}
			if (key.Contains('=', StringComparison.Ordinal))
			{
				error = string.Format(CultureInfo.CurrentCulture, Localization.T("Environment variable name '{0}' cannot contain '='."), key);
				ErrorText = error;
				return false;
			}
			if (key.Any(char.IsWhiteSpace))
			{
				error = string.Format(CultureInfo.CurrentCulture, Localization.T("Environment variable name '{0}' cannot contain whitespace."), key);
				ErrorText = error;
				return false;
			}
			if (!seen.Add(key))
			{
				error = string.Format(CultureInfo.CurrentCulture, Localization.T("Duplicate environment variable '{0}'."), key);
				ErrorText = error;
				return false;
			}
			variables[key] = item.Value ?? "";
		}
		error = null;
		ErrorText = null;
		return true;
	}

	public bool Validate() => TryGetVariables(out _, out _);

	private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		if (e.OldItems is not null)
		{
			foreach (EnvironmentVariableItemViewModel item in e.OldItems)
				item.PropertyChanged -= OnItemPropertyChanged;
		}
		if (e.NewItems is not null)
		{
			foreach (EnvironmentVariableItemViewModel item in e.NewItems)
				item.PropertyChanged += OnItemPropertyChanged;
		}
		OnPropertyChanged(nameof(IsEmpty));
		OnPropertyChanged(nameof(Count));
		OnPropertyChanged(nameof(SummaryText));
		OnPropertyChanged(nameof(EnvironmentString));
		ClearCommand.RaiseCanExecuteChanged();
		Validate();
	}

	private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is nameof(EnvironmentVariableItemViewModel.Key) or nameof(EnvironmentVariableItemViewModel.Value))
		{
			OnPropertyChanged(nameof(EnvironmentString));
			Validate();
		}
	}
}

// -------------------------------------------------------------------------
// Start Debugging dialog (Debug Program)
// -------------------------------------------------------------------------

/// <summary>View model for the baseline-style Debug Program (Start Debugging) dialog.</summary>
public sealed class DebugProgramDialogViewModel : ObservableObject
{
	private static readonly Lazy<IReadOnlyList<string>> DiscoveredRuntimeVersions =
		new(() => DebugProgramEngines.DiscoverRuntimeVersions(), LazyThreadSafetyMode.ExecutionAndPublication);

	private readonly ObservableCollection<string> _recentPrograms;
	private readonly DebugProgramOptionsCache _optionsCache;
	private string _programPath = "";
	private string _arguments = "";
	private string _workingDirectory = "";
	private int _breakAtKindIndex;
	private int _selectedEngineIndex;
	private string? _selectedRecentProgram;
	private int _runtimeVersionIndex;
	private bool _useHost;
	private string _hostPath = "";
	private string _hostArguments = "exec";
	private string _connectionTimeoutText = "0";
	private string _connectionAddress = "127.0.0.1";
	private string _connectionPortText = "0";
	private bool _processIsSuspended;
	private string _monoExecutablePath = "";
	private string? _programPathError;
	private string? _hostPathError;
	private string? _errorText;
	private string? _machineWarningText;
	private bool _suppressCacheApply;

	public const string AutodetectRuntimeVersion = "Autodetect";

	public static IReadOnlyList<string> BreakAtKinds => new[]
	{
		Localization.T("Don't Break"),
		Localization.T("CreateProcess"),
		Localization.T("Entry Point"),
		Localization.T("Module .cctor or Entry Point"),
	};

	public DebugProgramDialogViewModel(
		string? programPath = null,
		string? arguments = null,
		string? workingDirectory = null,
		bool stopAtEntry = false,
		IEnumerable<KeyValuePair<string, string>>? environmentVariables = null,
		IEnumerable<string>? recentPrograms = null,
		IEnumerable<string>? runtimeVersions = null,
		DebugProgramOptionsCache? optionsCache = null,
		string? engineId = null)
	{
		_optionsCache = optionsCache ?? new DebugProgramOptionsCache();
		_programPath = programPath ?? "";
		_arguments = arguments ?? "";
		_workingDirectory = workingDirectory ?? "";
		_breakAtKindIndex = stopAtEntry ? (int)DapBreakAtKind.EntryPoint : (int)DapBreakAtKind.DontBreak;
		Environment = new EnvironmentVariablesViewModel();
		Environment.Load(environmentVariables);
		Environment.PropertyChanged += OnEnvironmentPropertyChanged;
		_recentPrograms = new ObservableCollection<string>(recentPrograms ?? Array.Empty<string>());
		AddRecentCommand = new RelayCommand(() =>
		{
			if (!string.IsNullOrWhiteSpace(_programPath) && !_recentPrograms.Contains(_programPath))
			{
				_recentPrograms.Insert(0, _programPath.Trim());
				OnPropertyChanged(nameof(HasRecentPrograms));
			}
		}, () => !string.IsNullOrWhiteSpace(_programPath));

		Engines = DebugProgramEngines.All;
		string requestedEngine = engineId ?? _optionsCache.LastEngineId ?? DebugProgramEngines.DotNet;
		int engineIndex = -1;
		for (int i = 0; i < Engines.Count; i++)
		{
			if (string.Equals(Engines[i].Id, requestedEngine, StringComparison.Ordinal))
			{
				engineIndex = i;
				break;
			}
		}
		if (engineIndex < 0 || !Engines[engineIndex].IsAvailable)
			engineIndex = FindEngineIndex(DebugProgramEngines.DotNet);
		_selectedEngineIndex = engineIndex < 0 ? 0 : engineIndex;

		RuntimeVersions = new ObservableCollection<string>();
		RuntimeVersions.Add(Localization.T("Autodetect"));
		IEnumerable<string> versions = runtimeVersions ?? DiscoveredRuntimeVersions.Value;
		foreach (string version in versions)
		{
			if (!string.IsNullOrWhiteSpace(version) && !RuntimeVersions.Contains(version))
				RuntimeVersions.Add(version);
		}
		_runtimeVersionIndex = 0;
		if (!string.IsNullOrWhiteSpace(_programPath))
			TryApplyCachedOptions(_programPath);
		else if (IsConnectEnginePage)
			TryApplyCachedOptions(ConnectCachePath(SelectedEngine.Id));
		Validate();
	}

	private static string ConnectCachePath(string engineId) => "process:" + engineId;

	public EnvironmentVariablesViewModel Environment { get; }
	public ObservableCollection<string> RecentPrograms => _recentPrograms;
	public bool HasRecentPrograms => _recentPrograms.Count > 0;
	public RelayCommand AddRecentCommand { get; }

	public IReadOnlyList<DebugProgramEngineDefinition> Engines { get; }
	public ObservableCollection<string> RuntimeVersions { get; }
	public DebugProgramOptionsCache OptionsCache => _optionsCache;

	// ---- Debug engine combo ----

	public int SelectedEngineIndex
	{
		get => _selectedEngineIndex;
		set
		{
			if (value < 0 || value >= Engines.Count)
				value = 0;
			if (SetProperty(ref _selectedEngineIndex, value))
			{
				_optionsCache.LastEngineId = SelectedEngine.Id;
				OnPropertyChanged(nameof(SelectedEngine));
				OnPropertyChanged(nameof(SelectedEngineName));
				OnPropertyChanged(nameof(IsNetEnginePage));
				OnPropertyChanged(nameof(IsFrameworkEnginePage));
				OnPropertyChanged(nameof(IsUnityEnginePage));
				OnPropertyChanged(nameof(IsUnityConnectEnginePage));
				OnPropertyChanged(nameof(IsMonoEnginePage));
				OnPropertyChanged(nameof(IsConnectEnginePage));
				OnPropertyChanged(nameof(RequiresProgramPath));
				OnPropertyChanged(nameof(ShowMonoExecutableField));
				OnPropertyChanged(nameof(ShowProcessSuspendedField));
				OnPropertyChanged(nameof(ShowConnectionPortField));
				OnPropertyChanged(nameof(IsUnavailableEngine));
				OnPropertyChanged(nameof(EngineNote));
				if (IsUnityConnectEnginePage && _connectionPortText == "0")
					ConnectionPortText = "55555";
				Validate();
			}
		}
	}

	public DebugProgramEngineDefinition SelectedEngine => Engines[_selectedEngineIndex];
	public string SelectedEngineName => SelectedEngine.Id;
	public bool IsNetEnginePage => string.Equals(SelectedEngine.Id, DebugProgramEngines.DotNet, StringComparison.Ordinal);
	public bool IsFrameworkEnginePage => string.Equals(SelectedEngine.Id, DebugProgramEngines.DotNetFramework, StringComparison.Ordinal);
	public bool IsUnityEnginePage => string.Equals(SelectedEngine.Id, DebugProgramEngines.Unity, StringComparison.Ordinal);
	public bool IsUnityConnectEnginePage => string.Equals(SelectedEngine.Id, DebugProgramEngines.UnityConnect, StringComparison.Ordinal);
	public bool IsMonoEnginePage => !IsNetEnginePage;
	public bool IsConnectEnginePage => IsUnityConnectEnginePage || IsFrameworkEnginePage && !OperatingSystem.IsWindows();
	/// <summary>True when a program file must be entered (false for connect engines such as Unity Connect).</summary>
	public bool RequiresProgramPath => !IsConnectEnginePage;
	public bool IsUnavailableEngine => false;
	public bool ShowMonoExecutableField => IsUnityEnginePage || IsFrameworkEnginePage && !OperatingSystem.IsWindows();
	public bool ShowProcessSuspendedField => IsUnityConnectEnginePage;
	public bool ShowConnectionPortField => IsMonoEnginePage && !IsConnectEnginePage;

	public string EngineNote => SelectedEngine.Id switch
	{
		DebugProgramEngines.DotNet => Localization.T("Debug engine: .NET programs are launched through the netcoredbg DAP adapter (dotnet host)."),
		DebugProgramEngines.DotNetFramework => OperatingSystem.IsWindows()
			? Localization.T("Debug engine: .NET Framework programs are debugged through the Windows CLR CorDebug engine.")
			: Localization.T("Debug engine: .NET Framework assemblies run on Mono and are debugged through Mono's soft debugger."),
		DebugProgramEngines.Unity => Localization.T("Debug engine: launches the Unity player with Mono debugger-agent environment variables (DNSPY_UNITY_DBG/DNSPY_UNITY_DBG2) and connects to its soft debugger."),
		DebugProgramEngines.UnityConnect => Localization.T("Debug engine: connects to a running Unity/Mono debugger agent (default port 55555, the Unity patched mono.dll port)."),
		_ => SelectedEngine.UnavailableReason ?? Localization.T("This debug engine is not available in this build."),
	};

	// ---- Runtime Version ----

	public int RuntimeVersionIndex
	{
		get => _runtimeVersionIndex;
		set
		{
			if (value < 0 || value >= RuntimeVersions.Count)
				value = 0;
			if (SetProperty(ref _runtimeVersionIndex, value))
			{
				OnPropertyChanged(nameof(SelectedRuntimeVersion));
				Validate();
			}
		}
	}

	public string? SelectedRuntimeVersion
	{
		get
		{
			if (_runtimeVersionIndex <= 0 || _runtimeVersionIndex >= RuntimeVersions.Count)
				return null;
			return RuntimeVersions[_runtimeVersionIndex];
		}
	}

	// ---- Break at ----

	public int BreakAtKindIndex
	{
		get => _breakAtKindIndex;
		set
		{
			if (value < 0 || value >= BreakAtKinds.Count)
				value = 0;
			if (SetProperty(ref _breakAtKindIndex, value))
			{
				OnPropertyChanged(nameof(BreakAtKind));
				OnPropertyChanged(nameof(StopAtEntry));
				OnPropertyChanged(nameof(BreakAtNote));
			}
		}
	}

	public DapBreakAtKind BreakAtKind =>
		_breakAtKindIndex >= 0 && _breakAtKindIndex <= (int)DapBreakAtKind.ModuleCctorOrEntryPoint
			? (DapBreakAtKind)_breakAtKindIndex
			: DapBreakAtKind.DontBreak;

	public string BreakAtNote => BreakAtKind switch
	{
		DapBreakAtKind.DontBreak => Localization.T("Starts the program without stopping at entry."),
		DapBreakAtKind.EntryPoint => Localization.T("Stops at the program entry point (stopAtEntry=true / VM start)."),
		DapBreakAtKind.CreateProcess => Localization.T("Stops at process creation: the active debug engine pauses as early as it can (process creation event for CorDebug/Mono, earliest launch stop for the .NET adapter)."),
		DapBreakAtKind.ModuleCctorOrEntryPoint => Localization.T("Stops at entry (stopAtEntry=true) and sets a real function breakpoint on the program entry point / module .cctor derived from the workspace metadata."),
		_ => "",
	};

	/// <summary>Legacy stop-at-entry checkbox mapping (true = Entry Point, false = Don't Break).</summary>
	public bool StopAtEntry
	{
		get => BreakAtKind != DapBreakAtKind.DontBreak;
		set => BreakAtKindIndex = value ? (int)DapBreakAtKind.EntryPoint : (int)DapBreakAtKind.DontBreak;
	}

	// ---- .NET page host options ----

	public bool UseHost
	{
		get => _useHost;
		set
		{
			if (SetProperty(ref _useHost, value))
				Validate();
		}
	}

	public string HostPath
	{
		get => _hostPath;
		set
		{
			if (SetProperty(ref _hostPath, value ?? ""))
			{
				OnPropertyChanged(nameof(HostFileName));
				Validate();
			}
		}
	}

	public string HostFileName
	{
		get
		{
			if (string.IsNullOrWhiteSpace(_hostPath))
				return Localization.T("(not set)");
			try
			{
				return Path.GetFileName(_hostPath) is { Length: > 0 } name ? name : _hostPath;
			}
			catch
			{
				return _hostPath;
			}
		}
	}

	public string HostArguments
	{
		get => _hostArguments;
		set => SetProperty(ref _hostArguments, value ?? "");
	}

	public string ConnectionTimeoutText
	{
		get => _connectionTimeoutText;
		set
		{
			if (SetProperty(ref _connectionTimeoutText, value ?? ""))
				Validate();
		}
	}

	public string ConnectionAddress
	{
		get => _connectionAddress;
		set
		{
			if (SetProperty(ref _connectionAddress, value ?? ""))
				Validate();
		}
	}

	public string ConnectionPortText
	{
		get => _connectionPortText;
		set
		{
			if (SetProperty(ref _connectionPortText, value ?? ""))
				Validate();
		}
	}

	public bool ProcessIsSuspended
	{
		get => _processIsSuspended;
		set => SetProperty(ref _processIsSuspended, value);
	}

	public string MonoExecutablePath
	{
		get => _monoExecutablePath;
		set
		{
			if (SetProperty(ref _monoExecutablePath, value ?? ""))
				Validate();
		}
	}

	public string ProgramPath
	{
		get => _programPath;
		set
		{
			if (SetProperty(ref _programPath, value ?? ""))
			{
				OnPropertyChanged(nameof(ProgramFileName));
				OnPropertyChanged(nameof(HasProgramPath));
				AddRecentCommand?.RaiseCanExecuteChanged();
				if (!_suppressCacheApply && !string.IsNullOrWhiteSpace(_programPath) && TryApplyCachedOptions(_programPath))
				{
					// Cached per-file options restored (baseline per-file cached options).
				}
				else if (!_suppressCacheApply && !string.IsNullOrWhiteSpace(_programPath))
				{
					string? dir = GetDirectory(_programPath);
					if (!string.IsNullOrWhiteSpace(dir))
						WorkingDirectory = dir!;
				}
				Validate();
			}
		}
	}

	private static string? GetDirectory(string file)
	{
		try
		{
			return Path.GetDirectoryName(file);
		}
		catch
		{
			return null;
		}
	}

	private bool TryApplyCachedOptions(string programPath)
	{
		if (!_optionsCache.TryGet(programPath, out var cached))
			return false;
		_suppressCacheApply = true;
		try
		{
			_arguments = cached.Arguments ?? "";
			OnPropertyChanged(nameof(Arguments));
			_workingDirectory = cached.WorkingDirectory ?? "";
			OnPropertyChanged(nameof(WorkingDirectory));
			Environment.Load(cached.EnvironmentVariables);
			_breakAtKindIndex = (int)cached.BreakAt;
			OnPropertyChanged(nameof(BreakAtKindIndex));
			OnPropertyChanged(nameof(BreakAtKind));
			OnPropertyChanged(nameof(StopAtEntry));
			OnPropertyChanged(nameof(BreakAtNote));
			int runtimeIndex = 0;
			if (!string.IsNullOrWhiteSpace(cached.RuntimeVersion))
			{
				for (int i = 0; i < RuntimeVersions.Count; i++)
				{
					if (string.Equals(RuntimeVersions[i], cached.RuntimeVersion, StringComparison.OrdinalIgnoreCase))
					{
						runtimeIndex = i;
						break;
					}
				}
			}
			_runtimeVersionIndex = runtimeIndex;
			OnPropertyChanged(nameof(RuntimeVersionIndex));
			OnPropertyChanged(nameof(SelectedRuntimeVersion));
			int engineIndex = FindEngineIndex(cached.EngineId);
			if (engineIndex >= 0 && Engines[engineIndex].IsAvailable)
			{
				_selectedEngineIndex = engineIndex;
				OnPropertyChanged(nameof(SelectedEngineIndex));
				OnPropertyChanged(nameof(SelectedEngine));
				OnPropertyChanged(nameof(SelectedEngineName));
				OnPropertyChanged(nameof(IsNetEnginePage));
				OnPropertyChanged(nameof(IsUnavailableEngine));
				OnPropertyChanged(nameof(EngineNote));
			}
			_useHost = cached.UseHost;
			OnPropertyChanged(nameof(UseHost));
			_hostPath = cached.HostPath ?? "";
			OnPropertyChanged(nameof(HostPath));
			OnPropertyChanged(nameof(HostFileName));
			_hostArguments = cached.HostArguments ?? "exec";
			OnPropertyChanged(nameof(HostArguments));
			_connectionTimeoutText = cached.ConnectionTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
			OnPropertyChanged(nameof(ConnectionTimeoutText));
			_connectionAddress = cached.ConnectionAddress ?? "127.0.0.1";
			OnPropertyChanged(nameof(ConnectionAddress));
			_connectionPortText = (cached.ConnectionPort ?? 0).ToString(CultureInfo.InvariantCulture);
			OnPropertyChanged(nameof(ConnectionPortText));
			_processIsSuspended = cached.ProcessIsSuspended;
			OnPropertyChanged(nameof(ProcessIsSuspended));
			_monoExecutablePath = cached.MonoExecutablePath ?? "";
			OnPropertyChanged(nameof(MonoExecutablePath));
		}
		finally
		{
			_suppressCacheApply = false;
		}
		return true;
	}

	public string Arguments
	{
		get => _arguments;
		set => SetProperty(ref _arguments, value ?? "");
	}

	public string WorkingDirectory
	{
		get => _workingDirectory;
		set
		{
			if (SetProperty(ref _workingDirectory, value ?? ""))
				Validate();
		}
	}

	public string? SelectedRecentProgram
	{
		get => _selectedRecentProgram;
		set
		{
			if (SetProperty(ref _selectedRecentProgram, value) && !string.IsNullOrWhiteSpace(value))
				ProgramPath = value!;
		}
	}

	public string ProgramFileName
	{
		get
		{
			if (string.IsNullOrWhiteSpace(_programPath))
				return Localization.T("(not set)");
			try
			{
				return Path.GetFileName(_programPath) is { Length: > 0 } name ? name : _programPath;
			}
			catch
			{
				return _programPath;
			}
		}
	}

	public bool HasProgramPath => !string.IsNullOrWhiteSpace(_programPath);
	public string EnvironmentSummaryText => Environment.SummaryText;
	public string EnvironmentText => Environment.EnvironmentString;

	/// <summary>Baseline field validation message for the Executable field: Missing filename / The file doesn't exist.</summary>
	public string? ProgramPathError
	{
		get => _programPathError;
		private set
		{
			if (SetProperty(ref _programPathError, value))
			{
				OnPropertyChanged(nameof(HasProgramPathError));
				OnPropertyChanged(nameof(ProgramPathErrorTip));
			}
		}
	}

	public bool HasProgramPathError => !string.IsNullOrEmpty(_programPathError);
	public string ProgramPathErrorTip => _programPathError ?? "";

	public string? HostPathError
	{
		get => _hostPathError;
		private set
		{
			if (SetProperty(ref _hostPathError, value))
				OnPropertyChanged(nameof(HasHostPathError));
		}
	}

	public bool HasHostPathError => !string.IsNullOrEmpty(_hostPathError);

	/// <summary>Warning shown when the program PE machine does not match the host architecture.</summary>
	public string? MachineWarningText
	{
		get => _machineWarningText;
		private set
		{
			if (SetProperty(ref _machineWarningText, value))
				OnPropertyChanged(nameof(HasMachineWarning));
		}
	}

	public bool HasMachineWarning => !string.IsNullOrEmpty(_machineWarningText);

	public string? ErrorText
	{
		get => _errorText;
		private set
		{
			if (SetProperty(ref _errorText, value))
			{
				OnPropertyChanged(nameof(HasError));
				OnPropertyChanged(nameof(CanStart));
			}
		}
	}

	public bool HasError => !string.IsNullOrEmpty(_errorText);
	public bool CanStart => !HasError;

	/// <summary>Validates fields and builds a full launch request.</summary>
	public bool TryBuildRequest(out DapLaunchRequest request, out string? error)
	{
		request = new DapLaunchRequest("");
		if (!Validate())
		{
			error = ErrorText;
			return false;
		}
		bool connectWithoutProgram = IsConnectEnginePage && string.IsNullOrWhiteSpace(_programPath);
		string fullPath = connectWithoutProgram
			? ConnectCachePath(SelectedEngine.Id)
			: Path.GetFullPath(_programPath.Trim());
		string? fullWorkingDirectory = string.IsNullOrWhiteSpace(_workingDirectory)
			? null
			: Path.GetFullPath(_workingDirectory.Trim());
		Environment.TryGetVariables(out var variables, out _);
		int timeout = int.TryParse((_connectionTimeoutText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedTimeout) ? parsedTimeout : 0;
		string? hostPath = null;
		if (_useHost && !string.IsNullOrWhiteSpace(_hostPath))
		{
			try
			{
				hostPath = Path.GetFullPath(_hostPath.Trim());
			}
			catch
			{
				hostPath = _hostPath.Trim();
			}
		}
		int? connectionPort = int.TryParse((_connectionPortText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPort) ? parsedPort : null;
		string? monoPath = null;
		if (ShowMonoExecutableField && !string.IsNullOrWhiteSpace(_monoExecutablePath))
		{
			try { monoPath = Path.GetFullPath(_monoExecutablePath.Trim()); }
			catch { monoPath = _monoExecutablePath.Trim(); }
		}
		request = new DapLaunchRequest(
			fullPath,
			string.IsNullOrWhiteSpace(_arguments) ? null : _arguments,
			fullWorkingDirectory,
			variables.Count == 0 ? null : variables,
			StopAtEntry,
			SelectedEngine.Id,
			SelectedRuntimeVersion,
			BreakAtKind,
			_useHost,
			hostPath,
			string.IsNullOrWhiteSpace(_hostArguments) ? null : _hostArguments,
			timeout)
		{
			ConnectionAddress = string.IsNullOrWhiteSpace(_connectionAddress) ? "127.0.0.1" : _connectionAddress.Trim(),
			ConnectionPort = connectionPort,
			ProcessIsSuspended = _processIsSuspended,
			MonoExecutablePath = monoPath,
		};
		_optionsCache.Store(connectWithoutProgram ? ConnectCachePath(SelectedEngine.Id) : fullPath, new DebugProgramCachedOptions(
			request.Arguments,
			request.WorkingDirectory,
			request.EnvironmentVariables,
			request.BreakAt,
			request.RuntimeVersion,
			request.DebugEngine ?? SelectedEngine.Id,
			request.UseHost,
			request.HostPath,
			request.HostArguments,
			request.ConnectionTimeoutSeconds)
		{
			ConnectionAddress = request.ConnectionAddress,
			ConnectionPort = request.ConnectionPort,
			ProcessIsSuspended = request.ProcessIsSuspended,
			MonoExecutablePath = request.MonoExecutablePath,
		});
		error = null;
		return true;
	}

	public bool Validate()
	{
		string? error = null;
		string? programPathError = null;
		string? hostPathError = null;

		if (!SelectedEngine.IsAvailable)
			error = EngineNote;

		if (string.IsNullOrWhiteSpace(_programPath) && IsConnectEnginePage)
		{
			// Connect engines attach to an already-running Mono/Unity debugger agent; no program file
			// is required (baseline Unity Connect page has only address/port).
		}
		else if (string.IsNullOrWhiteSpace(_programPath))
		{
			programPathError = Localization.T("Missing filename");
			if (error is null)
				error = Localization.T("Enter a program path (a .dll or executable).");
		}
		else
		{
			string fullPath;
			try
			{
				fullPath = Path.GetFullPath(_programPath.Trim());
			}
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
			{
				fullPath = "";
				programPathError = Localization.T("The file doesn't exist");
				if (error is null)
					error = string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid program path: {0}"), ex.Message);
			}
			if (error is null && Directory.Exists(fullPath))
				error = Localization.T("The program path is a directory, not a program.");
			else if (error is null && !File.Exists(fullPath))
				error = string.Format(CultureInfo.CurrentCulture, Localization.T("Program not found: {0}"), fullPath);
			if (programPathError is null && (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)))
				programPathError = Localization.T("The file doesn't exist");
		}
		ProgramPathError = programPathError;

		string? machineWarning = null;
		if (!string.IsNullOrWhiteSpace(_programPath))
		{
			try
			{
				string candidate = Path.GetFullPath(_programPath.Trim());
				if (File.Exists(candidate))
					machineWarning = CheckMachineCompatibility(candidate);
			}
			catch
			{
			}
		}
		MachineWarningText = machineWarning;

		if (_useHost && !string.IsNullOrWhiteSpace(_hostPath))
		{
			string fullHost;
			try
			{
				fullHost = Path.GetFullPath(_hostPath.Trim());
			}
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
			{
				fullHost = "";
				hostPathError = Localization.T("The file doesn't exist");
				if (error is null)
					error = string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid host path: {0}"), ex.Message);
			}
			if (hostPathError is null && !File.Exists(fullHost))
			{
				hostPathError = Localization.T("The file doesn't exist");
				if (error is null)
					error = string.Format(CultureInfo.CurrentCulture, Localization.T("Host executable not found: {0}"), fullHost);
			}
		}
		HostPathError = hostPathError;

		if (error is null && !string.IsNullOrWhiteSpace(_workingDirectory))
		{
			try
			{
				string fullDir = Path.GetFullPath(_workingDirectory.Trim());
				if (!Directory.Exists(fullDir))
					error = string.Format(CultureInfo.CurrentCulture, Localization.T("Working directory not found: {0}"), fullDir);
			}
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
			{
				error = string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid working directory: {0}"), ex.Message);
			}
		}

		if (error is null && !string.IsNullOrWhiteSpace(_connectionTimeoutText))
		{
			if (!int.TryParse(_connectionTimeoutText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeout) || timeout < 0)
				error = Localization.T("Timeout must be a non-negative integer number of seconds.");
		}

		if (error is null && IsMonoEnginePage)
		{
			if (!int.TryParse((_connectionPortText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) || port < 0 || port > 65535)
				error = Localization.T("Connection port must be between 0 (auto) and 65535.");
			if (error is null && IsUnityConnectEnginePage && port <= 0)
				error = Localization.T("Unity Connect requires a positive connection port (default 55555).");
			if (error is null && IsConnectEnginePage && string.IsNullOrWhiteSpace(_connectionAddress))
				error = Localization.T("Enter the debugger agent address (for example 127.0.0.1).");
			if (error is null && ShowMonoExecutableField && !string.IsNullOrWhiteSpace(_monoExecutablePath))
			{
				try
				{
					string fullMono = Path.GetFullPath(_monoExecutablePath.Trim());
					if (!File.Exists(fullMono))
						error = string.Format(CultureInfo.CurrentCulture, Localization.T("Mono executable not found: {0}"), fullMono);
				}
				catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
				{
					error = string.Format(CultureInfo.CurrentCulture, Localization.T("Invalid mono executable path: {0}"), ex.Message);
				}
			}
		}

		if (error is null && !Environment.TryGetVariables(out _, out string? envError))
			error = envError;
		ErrorText = error;
		return error is null;
	}

	private static string? CheckMachineCompatibility(string path)
	{
		try
		{
			using var stream = File.OpenRead(path);
			using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
			var headers = pe.PEHeaders;
			if (headers.CoffHeader == null)
				return null;
			var machine = headers.CoffHeader.Machine;
			bool is64 = machine is System.Reflection.PortableExecutable.Machine.Amd64 or
				System.Reflection.PortableExecutable.Machine.IA64 or
				System.Reflection.PortableExecutable.Machine.Arm64;
			bool is32 = machine is System.Reflection.PortableExecutable.Machine.I386 or
				System.Reflection.PortableExecutable.Machine.Arm or
				System.Reflection.PortableExecutable.Machine.Thumb;
			bool host64 = RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;
			if ((is64 && !host64) || (is32 && host64))
			{
				string peKind = $"{machine} ({(is64 ? Localization.T("64-bit") : Localization.T("32-bit"))})";
				string hostKind = $"{RuntimeInformation.ProcessArchitecture} ({(host64 ? Localization.T("64-bit") : Localization.T("32-bit"))})";
				return string.Format(CultureInfo.CurrentCulture, Localization.T("Architecture mismatch: the program is {0} but the debugger host is {1}."), peKind, hostKind);
			}
			if (headers.PEHeader == null)
				return Localization.T("The file is not a valid PE image.");
			if (headers.CorHeader == null && (machine is System.Reflection.PortableExecutable.Machine.I386 or System.Reflection.PortableExecutable.Machine.Amd64))
			{
				// Native executable: the selected managed debug engine only debugs managed .NET code.
				return Localization.T("The program does not contain a CLR header; the selected debug engine only debugs managed .NET assemblies.");
			}
		}
		catch (BadImageFormatException)
		{
			return Localization.T("The file is not a valid PE image.");
		}
		catch
		{
		}
		return null;
	}

	private int FindEngineIndex(string? engineId)
	{
		if (string.IsNullOrWhiteSpace(engineId))
			return -1;
		for (int i = 0; i < Engines.Count; i++)
		{
			if (string.Equals(Engines[i].Id, engineId, StringComparison.Ordinal))
				return i;
		}
		return -1;
	}

	private void OnEnvironmentPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is nameof(EnvironmentVariablesViewModel.SummaryText) or nameof(EnvironmentVariablesViewModel.ErrorText) or nameof(EnvironmentVariablesViewModel.EnvironmentString))
		{
			OnPropertyChanged(nameof(EnvironmentSummaryText));
			OnPropertyChanged(nameof(EnvironmentText));
			if (e.PropertyName != nameof(EnvironmentVariablesViewModel.EnvironmentString))
				Validate();
		}
	}
}

// -------------------------------------------------------------------------
// Exception conditions dialog
// -------------------------------------------------------------------------

public sealed class ExceptionConditionTypeOption
{
	public ExceptionConditionTypeOption(DebuggerExceptionConditionKind kind, string displayName)
	{
		Kind = kind;
		DisplayName = displayName;
	}

	public DebuggerExceptionConditionKind Kind { get; }
	public string DisplayName { get; }
}

public sealed class ExceptionConditionItemViewModel : ObservableObject
{
	private readonly EditExceptionConditionsViewModel _owner;
	private bool _isNotFirst;
	private string _conditionText;
	private ExceptionConditionTypeOption _selectedConditionType;

	public static IReadOnlyList<ExceptionConditionTypeOption> ConditionTypes { get; } = new[]
	{
		new ExceptionConditionTypeOption(DebuggerExceptionConditionKind.ModuleNameEquals, Localization.T("Module name equals")),
		new ExceptionConditionTypeOption(DebuggerExceptionConditionKind.ModuleNameNotEquals, Localization.T("Module name not equals")),
	};

	public ExceptionConditionItemViewModel(EditExceptionConditionsViewModel owner, DebuggerExceptionCondition condition)
	{
		_owner = owner;
		_conditionText = condition.ModuleName ?? "";
		_selectedConditionType = ConditionTypes.FirstOrDefault(t => t.Kind == condition.Kind) ?? ConditionTypes[0];
		RemoveCommand = new RelayCommand(() => _owner.RemoveCondition(this));
	}

	public ExceptionConditionItemViewModel(EditExceptionConditionsViewModel owner)
		: this(owner, new DebuggerExceptionCondition(DebuggerExceptionConditionKind.ModuleNameNotEquals, ""))
	{
	}

	public IReadOnlyList<ExceptionConditionTypeOption> ConditionTypeOptions => ConditionTypes;
	public RelayCommand RemoveCommand { get; }

	public bool IsNotFirst
	{
		get => _isNotFirst;
		set => SetProperty(ref _isNotFirst, value);
	}

	public string ConditionText
	{
		get => _conditionText;
		set
		{
			if (SetProperty(ref _conditionText, value ?? ""))
				OnPropertyChanged(nameof(IsEmpty));
		}
	}

	public bool IsEmpty => string.IsNullOrWhiteSpace(_conditionText);

	public ExceptionConditionTypeOption SelectedConditionType
	{
		get => _selectedConditionType;
		set
		{
			if (value is not null)
				SetProperty(ref _selectedConditionType, value);
		}
	}

	public DebuggerExceptionCondition ToCondition() =>
		new(_selectedConditionType.Kind, _conditionText.Trim());
}

/// <summary>View model for the baseline Edit Conditions dialog (per-exception module name conditions).</summary>
public sealed class EditExceptionConditionsViewModel : ObservableObject
{
	private readonly ObservableCollection<ExceptionConditionItemViewModel> _conditions;

	public EditExceptionConditionsViewModel()
		: this(null)
	{
	}

	public EditExceptionConditionsViewModel(IEnumerable<DebuggerExceptionCondition>? conditions)
	{
		_conditions = new ObservableCollection<ExceptionConditionItemViewModel>();
		Conditions = _conditions;
		if (conditions is not null)
		{
			foreach (var condition in conditions)
				_conditions.Add(new ExceptionConditionItemViewModel(this, condition));
		}
		if (_conditions.Count == 0)
			AddCondition();
		UpdateFirstFlags();
		AddConditionCommand = new RelayCommand(() => { AddCondition(); });
	}

	public ObservableCollection<ExceptionConditionItemViewModel> Conditions { get; }
	public RelayCommand AddConditionCommand { get; }
	public bool HasError => false;
	public bool CanAccept => true;
	public bool IsEmpty => _conditions.Count == 0;

	public ExceptionConditionItemViewModel AddCondition()
	{
		var item = new ExceptionConditionItemViewModel(this);
		_conditions.Add(item);
		UpdateFirstFlags();
		OnPropertyChanged(nameof(IsEmpty));
		return item;
	}

	internal void RemoveCondition(ExceptionConditionItemViewModel item)
	{
		_conditions.Remove(item);
		UpdateFirstFlags();
		OnPropertyChanged(nameof(IsEmpty));
	}

	public IReadOnlyList<DebuggerExceptionCondition> GetConditions() =>
		_conditions.Where(c => !c.IsEmpty).Select(c => c.ToCondition()).ToList();

	private void UpdateFirstFlags()
	{
		for (int i = 0; i < _conditions.Count; i++)
			_conditions[i].IsNotFirst = i != 0;
	}
}

// -------------------------------------------------------------------------
// Exception settings
// -------------------------------------------------------------------------

public sealed class ExceptionSettingItemViewModel : ObservableObject
{
	private readonly Action? _changed;
	private bool _breakWhenThrown;
	private IReadOnlyList<DebuggerExceptionCondition> _conditions = Array.Empty<DebuggerExceptionCondition>();

	public ExceptionSettingItemViewModel(
		string name,
		string category,
		bool isDefault,
		bool breakWhenThrown,
		Action? changed = null,
		string? description = null,
		int? code = null,
		string? dapCondition = null)
	{
		Name = name ?? "";
		Category = category ?? "";
		IsDefault = isDefault;
		_breakWhenThrown = breakWhenThrown;
		_changed = changed;
		Description = description;
		Code = code;
		DapCondition = string.IsNullOrWhiteSpace(dapCondition) ? Name : dapCondition!;
	}

	public string Name { get; }
	public string Category { get; }
	public bool IsDefault { get; }
	public bool IsCustom => !IsDefault;
	public string? Description { get; }
	public int? Code { get; }

	/// <summary>Full exception type name sent to DAP filterOptions (COM codes map to COMException).</summary>
	public string DapCondition { get; }

	public bool BreakWhenThrown
	{
		get => _breakWhenThrown;
		set
		{
			if (SetProperty(ref _breakWhenThrown, value))
			{
				OnPropertyChanged(nameof(ConditionsText));
				_changed?.Invoke();
			}
		}
	}

	public IReadOnlyList<DebuggerExceptionCondition> Conditions => _conditions;
	public bool HasConditions => _conditions.Count > 0;

	internal void SetConditions(IReadOnlyList<DebuggerExceptionCondition> conditions)
	{
		_conditions = conditions ?? Array.Empty<DebuggerExceptionCondition>();
		OnPropertyChanged(nameof(Conditions));
		OnPropertyChanged(nameof(HasConditions));
		OnPropertyChanged(nameof(ConditionsText));
		OnPropertyChanged(nameof(ConditionsToolTip));
	}

	public string ConditionsText => _conditions.Count == 0
		? "—"
		: string.Join(Localization.T(" And "), _conditions.Select(c => $"{Localization.T(c.KindDisplayName)} '{c.ModuleName}'"));

	public string ConditionsToolTip =>
		_conditions.Count == 0
			? Localization.T("No conditions. Module name equals/not equals conditions are enforced by the active debug engine after an exception stop; DAP type filters only support full exception type names.")
			: string.Format(CultureInfo.CurrentCulture, Localization.T("{0}\nModule conditions are enforced by the active debug engine when the exception is thrown; DAP type filters only support full exception type names."), ConditionsText);
}

public sealed class ExceptionSettingsViewModel : ObservableObject
{
	public const string AllCategories = "All";
	public const string DotNetCategory = "Common Language Runtime Exceptions";
	public const string CustomCategory = "Custom";
	public const string ComHResultCategory = "COM / HRESULT Exceptions";

	private static string DisplayCategory(string category)
	{
		return CanonicalCategory(category) switch
		{
			AllCategories => Localization.T("All"),
			DotNetCategory => Localization.T("Common Language Runtime Exceptions"),
			ComHResultCategory => Localization.T("COM / HRESULT Exceptions"),
			CustomCategory => Localization.T("Custom"),
			var other => other,
		};
	}

	private static string CanonicalCategory(string? category)
	{
		string value = category ?? "";
		if (value.Length == 0 || string.Equals(value, AllCategories, StringComparison.OrdinalIgnoreCase) || string.Equals(value, Localization.T("All"), StringComparison.OrdinalIgnoreCase))
			return AllCategories;
		if (string.Equals(value, DotNetCategory, StringComparison.OrdinalIgnoreCase) || string.Equals(value, Localization.T("Common Language Runtime Exceptions"), StringComparison.OrdinalIgnoreCase))
			return DotNetCategory;
		if (string.Equals(value, ComHResultCategory, StringComparison.OrdinalIgnoreCase) || string.Equals(value, Localization.T("COM / HRESULT Exceptions"), StringComparison.OrdinalIgnoreCase))
			return ComHResultCategory;
		if (string.Equals(value, CustomCategory, StringComparison.OrdinalIgnoreCase) || string.Equals(value, Localization.T("Custom"), StringComparison.OrdinalIgnoreCase))
			return CustomCategory;
		return value;
	}

	private readonly List<ExceptionSettingItemViewModel> _allItems = new();
	private readonly ObservableCollection<ExceptionSettingItemViewModel> _items = new();
	private ExceptionSettingItemViewModel? _selectedItem;
	private string _filterText = "";
	private string _selectedCategory = AllCategories;
	private string _selectedAddCategory = DotNetCategory;
	private bool _showOnlyEnabled;
	private bool _breakOnAllExceptions;
	private bool _ignoreUnhandledExceptions;
	private string _addNameText = "";
	private string? _addErrorText;
	private DebuggerAdapterCapabilities? _capabilities;
	private bool _suppressNotifications;

	public ExceptionSettingsViewModel()
	{
		Items = _items;
		Categories = new ObservableCollection<string>
		{
			DisplayCategory(AllCategories),
			DisplayCategory(DotNetCategory),
			DisplayCategory(ComHResultCategory),
			DisplayCategory(CustomCategory),
		};
		AddCategories = new ObservableCollection<string>
		{
			DisplayCategory(DotNetCategory),
			DisplayCategory(ComHResultCategory),
			DisplayCategory(CustomCategory),
		};
		_selectedCategory = DisplayCategory(AllCategories);
		_selectedAddCategory = DisplayCategory(DotNetCategory);
		AddExceptionCommand = new RelayCommand(() => { AddExceptionInCategory(AddNameText, SelectedAddCategory); });
		RemoveSelectedCommand = new RelayCommand(() => { RemoveSelected(); }, () => SelectedItem is not null);
		RestoreDefaultsCommand = new RelayCommand(() => { RestoreDefaults(); });
		EditConditionsCommand = new RelayCommand(
			() =>
			{
				if (SelectedItem is { } item)
					EditConditionsRequested?.Invoke(this, item);
			},
			() => SelectedItem is not null);
		ResetSearchCommand = new RelayCommand(() =>
		{
			FilterText = "";
			ShowOnlyEnabled = false;
			SelectedCategory = AllCategories;
		});
		ToggleMatchingCommand = new RelayCommand(() => ToggleMatching());
		LoadDefaults();
		ApplyFilter();
	}

	public ObservableCollection<ExceptionSettingItemViewModel> Items { get; }
	public ObservableCollection<string> Categories { get; }
	public ObservableCollection<string> AddCategories { get; }
	public event EventHandler<DapExceptionSettings>? SettingsChanged;
	public event EventHandler<ExceptionSettingItemViewModel>? EditConditionsRequested;

	public ExceptionSettingItemViewModel? SelectedItem
	{
		get => _selectedItem;
		set
		{
			if (SetProperty(ref _selectedItem, value))
			{
				OnPropertyChanged(nameof(HasSelectedItem));
				RemoveSelectedCommand.RaiseCanExecuteChanged();
				EditConditionsCommand.RaiseCanExecuteChanged();
			}
		}
	}

	public bool HasSelectedItem => _selectedItem is not null;

	public string FilterText
	{
		get => _filterText;
		set
		{
			if (SetProperty(ref _filterText, value ?? ""))
				ApplyFilter();
		}
	}

	/// <summary>Category filter ("All" or a baseline category display name).</summary>
	public string SelectedCategory
	{
		get => _selectedCategory;
		set
		{
			string normalized = DisplayCategory(string.IsNullOrWhiteSpace(value) ? AllCategories : value!);
			if (SetProperty(ref _selectedCategory, normalized))
				ApplyFilter();
		}
	}

	/// <summary>Category used by the Add row (DotNet / COM-HRESULT / Custom).</summary>
	public string SelectedAddCategory
	{
		get => _selectedAddCategory;
		set
		{
			string normalized = DisplayCategory(string.IsNullOrWhiteSpace(value) ? DotNetCategory : value!);
			if (SetProperty(ref _selectedAddCategory, normalized))
			{
				OnPropertyChanged(nameof(AddCategoryAcceptsCode));
				OnPropertyChanged(nameof(AddNamePlaceholder));
				AddErrorText = null;
			}
		}
	}

	public bool AddCategoryAcceptsCode =>
		DebuggerExceptionCategories.Find(CanonicalCategory(_selectedAddCategory))?.AcceptsCode == true;

	public string AddNamePlaceholder => AddCategoryAcceptsCode
		? Localization.T("Exception code (e.g. 0x80004005 or -2147467259)")
		: Localization.T("Exception type name (e.g. System.ArgumentException)");

	public bool ShowOnlyEnabled
	{
		get => _showOnlyEnabled;
		set
		{
			if (SetProperty(ref _showOnlyEnabled, value))
				ApplyFilter();
		}
	}

	public bool BreakOnAllExceptions
	{
		get => _breakOnAllExceptions;
		set
		{
			if (SetProperty(ref _breakOnAllExceptions, value))
			{
				OnPropertyChanged(nameof(AdapterNote));
				RaiseSettingsChanged();
			}
		}
	}

	/// <summary>When true, unhandled exception stops are ignored (client-side, wired to the debugger setting).</summary>
	public bool IgnoreUnhandledExceptions
	{
		get => _ignoreUnhandledExceptions;
		set
		{
			if (SetProperty(ref _ignoreUnhandledExceptions, value))
			{
				OnPropertyChanged(nameof(AdapterNote));
				RaiseSettingsChanged();
			}
		}
	}

	public string AddNameText
	{
		get => _addNameText;
		set
		{
			if (SetProperty(ref _addNameText, value ?? ""))
			{
				AddErrorText = null;
				OnPropertyChanged(nameof(CanAddException));
			}
		}
	}

	public string? AddErrorText
	{
		get => _addErrorText;
		private set
		{
			if (SetProperty(ref _addErrorText, value))
			{
				OnPropertyChanged(nameof(HasAddError));
				OnPropertyChanged(nameof(CanAddException));
			}
		}
	}

	public bool HasAddError => !string.IsNullOrEmpty(_addErrorText);
	public bool CanAddException => !string.IsNullOrWhiteSpace(_addNameText);

	public RelayCommand AddExceptionCommand { get; }
	public RelayCommand RemoveSelectedCommand { get; }
	public RelayCommand RestoreDefaultsCommand { get; }
	public RelayCommand EditConditionsCommand { get; }
	public RelayCommand ResetSearchCommand { get; }
	public RelayCommand ToggleMatchingCommand { get; }

	public int TotalCount => _allItems.Count;
	public int EnabledCount => _allItems.Count(item => item.BreakWhenThrown);
	public bool SomethingMatched => _items.Count > 0;
	public bool NothingMatched => _items.Count == 0;
	public string CountText => string.Format(CultureInfo.CurrentCulture, Localization.T("{0} enabled of {1} exception types"), EnabledCount, TotalCount);
	public string MatchText => _items.Count == TotalCount ? string.Format(CultureInfo.CurrentCulture, Localization.T("{0} types"), TotalCount) : string.Format(CultureInfo.CurrentCulture, Localization.T("{0} of {1} types"), _items.Count, TotalCount);
	public int VisibleCount => _items.Count;

	public string SearchToolTip => Localization.T("Search for an exception");
	public string SearchHelpToolTip => Localization.T("Help");
	public string SearchHelpText => DebuggerColumnSearch.GetHelpText(ExceptionSearchColumns.Select(c => (c.Short, Localization.T(c.Display))).ToArray());

	private static readonly (string Short, string Display)[] ExceptionSearchColumns =
	{
		("n", "Exception Type"),
		("cat", "Category"),
		("c", "Conditions"),
	};

	public string AdapterNote
	{
		get
		{
			if (_breakOnAllExceptions)
				return Localization.T("Adapter: the 'all' filter stops on every exception thrown (including caught exceptions). Per-exception module conditions are enforced by the active engine.");
			if (_capabilities is { SupportsExceptionFilterOptions: true })
			{
				var labels = _capabilities.ExceptionFilters.Count > 0
					? string.Join(", ", _capabilities.ExceptionFilters.Select(f => f.Filter))
					: "all";
				return string.Format(CultureInfo.CurrentCulture, Localization.T("Adapter: exception type filters are supported through filterOptions (filters: {0}). Checked types stop when thrown (even if caught). Per-type module conditions are enforced client-side by dnSpy Next after the stop ($exception evaluation + auto-continue)."), labels);
			}
			if (_capabilities is { SupportsExceptionFilterOptions: false })
				return Localization.T("Adapter: filterOptions (per-type exception filters) are not supported by this adapter. Only the 'all' filter is available.");
			return Localization.T("Adapter capabilities are read when a debug session starts. The adapter reports exception type filters and the 'all' filter; module conditions are enforced by the active engine.");
		}
	}

	public void ApplyCapabilities(DebuggerAdapterCapabilities? capabilities)
	{
		_capabilities = capabilities;
		OnPropertyChanged(nameof(AdapterNote));
	}

	/// <summary>Builds the DAP settings for the current grid state.</summary>
	public DapExceptionSettings BuildSettings()
	{
		var filters = _breakOnAllExceptions ? new List<string> { "all" } : new List<string>();
		var options = new List<DapExceptionFilterOption>();
		var conditions = new List<DapExceptionConditionSpec>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var item in _allItems)
		{
			if (!item.BreakWhenThrown)
				continue;
			string condition = item.DapCondition;
			if (string.IsNullOrWhiteSpace(condition) || !seen.Add(condition))
				continue;
			options.Add(new DapExceptionFilterOption("all", condition));
			if (item.Conditions.Count > 0)
				conditions.Add(new DapExceptionConditionSpec(item.DapCondition, true, item.Conditions.ToList()));
		}
		return new DapExceptionSettings(
			filters,
			options.Count == 0 ? null : options,
			conditions.Count == 0 ? null : conditions,
			_ignoreUnhandledExceptions);
	}

	/// <summary>Exports the entire exception list for persistence in AppSettings.</summary>
	public (List<SavedDebuggerExceptionSetting> Items, bool BreakOnAll) ExportSavedSettings()
	{
		var list = new List<SavedDebuggerExceptionSetting>(_allItems.Count);
		foreach (var item in _allItems)
		{
			list.Add(new SavedDebuggerExceptionSetting
			{
				Name = item.Name,
				Category = item.Category,
				IsDefault = item.IsDefault,
				BreakWhenThrown = item.BreakWhenThrown,
				Description = item.Description,
				Code = item.Code,
				DapCondition = item.DapCondition,
				Conditions = item.Conditions.ToList(),
			});
		}
		return (list, _breakOnAllExceptions);
	}

	/// <summary>Restores a persisted exception list (null/empty restores the default list).</summary>
	public void LoadSavedSettings(IReadOnlyList<SavedDebuggerExceptionSetting>? items, bool breakOnAll)
	{
		if (items is null || items.Count == 0)
		{
			_suppressNotifications = true;
			try
			{
				_breakOnAllExceptions = breakOnAll;
				OnPropertyChanged(nameof(BreakOnAllExceptions));
			}
			finally
			{
				_suppressNotifications = false;
			}
			return;
		}
		_suppressNotifications = true;
		try
		{
			_allItems.Clear();
			_breakOnAllExceptions = breakOnAll;
			OnPropertyChanged(nameof(BreakOnAllExceptions));
			bool hasCustom = false;
			var names = new HashSet<string>(StringComparer.Ordinal);
			foreach (var saved in items)
			{
				if (saved is null || string.IsNullOrWhiteSpace(saved.Name) || !names.Add(saved.Name))
					continue;
				bool isDefault = saved.IsDefault || DebuggerDefaultExceptionTypes.All.Contains(saved.Name, StringComparer.Ordinal);
				string category = string.IsNullOrWhiteSpace(saved.Category)
					? DisplayCategory(isDefault ? DotNetCategory : CustomCategory)
					: DisplayCategory(saved.Category);
				if (!isDefault)
					hasCustom = true;
				var item = new ExceptionSettingItemViewModel(
					saved.Name,
					category,
					isDefault,
					saved.BreakWhenThrown,
					changed: RaiseSettingsChanged,
					description: saved.Description,
					code: saved.Code,
					dapCondition: saved.DapCondition);
				item.SetConditions((saved.Conditions ?? new List<DebuggerExceptionCondition>()).ToList());
				_allItems.Add(item);
			}
			// Ensure every built-in default remains available if an older profile stored a partial list.
			if (!hasCustom)
			{
				var existing = new HashSet<string>(_allItems.Select(i => i.Name), StringComparer.Ordinal);
				foreach (string typeName in DebuggerDefaultExceptionTypes.All)
				{
					if (existing.Contains(typeName))
						continue;
					_allItems.Add(new ExceptionSettingItemViewModel(
						typeName,
						DisplayCategory(DotNetCategory),
						isDefault: true,
						breakWhenThrown: false,
						changed: RaiseSettingsChanged));
				}
			}
			int enabledCustom = _allItems.Count(i => i.BreakWhenThrown);
			var hasEnabled = _allItems.Where(i => i.BreakWhenThrown).ToList();
			SelectedItem = null;
			SelectedCategory = AllCategories;
			ApplyFilter();
		}
		finally
		{
			_suppressNotifications = false;
		}
		RaiseSettingsChanged();
	}

	/// <summary>Legacy/API add: adds a custom exception type (checked) using the Custom category.</summary>
	public bool AddException(string? name) => AddExceptionInCategory(name, CustomCategory);

	/// <summary>
	/// Adds an exception type name or an int/0x exception code in the selected category. COM/HRESULT
	/// codes resolve through <see cref="DebuggerComExceptionCodes"/> to a described entry whose DAP
	/// condition is System.Runtime.InteropServices.COMException.
	/// </summary>
	public bool AddExceptionInCategory(string? input, string? categoryDisplayName)
	{
		string trimmed = (input ?? "").Trim();
		if (trimmed.Length == 0)
		{
			string message = AddCategoryAcceptsCode || DebuggerExceptionCategories.Find(CanonicalCategory(categoryDisplayName))?.AcceptsCode == true
				? Localization.T("Enter an exception code (for example 0x80004005).")
				: Localization.T("Enter an exception type name (for example System.ArgumentException).");
			AddErrorText = message;
			return false;
		}
		var categoryDefinition = DebuggerExceptionCategories.Find(CanonicalCategory(categoryDisplayName));
		string category = categoryDefinition is not null && categoryDefinition.Name != DebuggerExceptionCategories.DotNet
			? DisplayCategory(categoryDefinition.DisplayName)
			: categoryDefinition?.Name == DebuggerExceptionCategories.DotNet ? DisplayCategory(DotNetCategory) : DisplayCategory(CustomCategory);

		bool looksLikeCode = categoryDefinition?.AcceptsCode == true ||
			trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
			trimmed.StartsWith("&H", StringComparison.OrdinalIgnoreCase) ||
			(trimmed.Length > 0 && (char.IsDigit(trimmed[0]) || (trimmed[0] == '-' && trimmed.Length > 1 && char.IsDigit(trimmed[1]))));
		if (looksLikeCode)
		{
			if (!DebuggerComExceptionCodes.TryParseCode(trimmed, out int code, out string? codeError))
			{
				AddErrorText = codeError;
				return false;
			}
			string canonical = $"0x{unchecked((uint)code):X8}";
			if (_allItems.Any(item => string.Equals(item.Name, canonical, StringComparison.OrdinalIgnoreCase)))
			{
				AddErrorText = string.Format(CultureInfo.CurrentCulture, Localization.T("'{0}' is already in the exception list."), canonical);
				return false;
			}
			DebuggerComExceptionCodes.TryDescribe(code, out string codeName, out string codeDescription);
			string description = $"{codeName}: {codeDescription} (System.Runtime.InteropServices.COMException)";
			var addedCode = new ExceptionSettingItemViewModel(
				canonical,
				category,
				isDefault: false,
				breakWhenThrown: true,
				changed: RaiseSettingsChanged,
				description: description,
				code: code,
				dapCondition: "System.Runtime.InteropServices.COMException");
			_allItems.Add(addedCode);
			AddErrorText = null;
			AddNameText = "";
			ApplyFilter();
			if (Items.Contains(addedCode))
				SelectedItem = addedCode;
			RaiseSettingsChanged();
			return true;
		}

		if (trimmed.Any(char.IsWhiteSpace))
		{
			AddErrorText = Localization.T("Exception type names cannot contain whitespace.");
			return false;
		}
		if (_allItems.Any(item => string.Equals(item.Name, trimmed, StringComparison.Ordinal) ||
			string.Equals(item.DapCondition, trimmed, StringComparison.Ordinal)))
		{
			AddErrorText = string.Format(CultureInfo.CurrentCulture, Localization.T("'{0}' is already in the exception list."), trimmed);
			return false;
		}
		var added = new ExceptionSettingItemViewModel(trimmed, category, isDefault: false, breakWhenThrown: true, RaiseSettingsChanged);
		_allItems.Add(added);
		AddErrorText = null;
		AddNameText = "";
		ApplyFilter();
		if (Items.Contains(added))
			SelectedItem = added;
		RaiseSettingsChanged();
		return true;
	}

	public bool RemoveSelected()
	{
		if (_selectedItem is null)
			return false;
		return Remove(_selectedItem);
	}

	public bool Remove(ExceptionSettingItemViewModel item)
	{
		if (item is null || !_allItems.Remove(item))
			return false;
		_items.Remove(item);
		if (ReferenceEquals(SelectedItem, item))
			SelectedItem = null;
		RaiseFilterState();
		RaiseSettingsChanged();
		return true;
	}

	public void SetConditions(ExceptionSettingItemViewModel item, IEnumerable<DebuggerExceptionCondition> conditions)
	{
		if (item is null)
			return;
		var list = (conditions ?? Array.Empty<DebuggerExceptionCondition>())
			.Where(c => !string.IsNullOrWhiteSpace(c.ModuleName))
			.ToList();
		item.SetConditions(list);
		RaiseSettingsChanged();
	}

	public void RestoreDefaults()
	{
		_suppressNotifications = true;
		try
		{
			_allItems.Clear();
			_breakOnAllExceptions = false;
			OnPropertyChanged(nameof(BreakOnAllExceptions));
			LoadDefaults();
			SelectedItem = null;
			SelectedCategory = AllCategories;
			ApplyFilter();
		}
		finally
		{
			_suppressNotifications = false;
		}
		RaiseSettingsChanged();
	}

	public void SetAllVisible(bool enabled)
	{
		_suppressNotifications = true;
		try
		{
			foreach (var item in _items)
				item.BreakWhenThrown = enabled;
		}
		finally
		{
			_suppressNotifications = false;
		}
		RaiseFilterState();
		RaiseSettingsChanged();
	}

	public void ToggleMatching()
	{
		if (_items.Count == 0)
			return;
		bool allEnabled = _items.All(item => item.BreakWhenThrown);
		SetAllVisible(!allEnabled);
	}

	private void LoadDefaults()
	{
		foreach (string typeName in DebuggerDefaultExceptionTypes.All)
		{
			_allItems.Add(new ExceptionSettingItemViewModel(
				typeName,
				DisplayCategory(DotNetCategory),
				isDefault: true,
				breakWhenThrown: false,
				changed: RaiseSettingsChanged));
		}
	}

	private void ApplyFilter()
	{
		var previousSelection = _selectedItem;
		_items.Clear();
		foreach (var item in _allItems)
		{
			if (_showOnlyEnabled && !item.BreakWhenThrown)
				continue;
			if (!string.Equals(CanonicalCategory(_selectedCategory), AllCategories, StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(CanonicalCategory(item.Category), CanonicalCategory(_selectedCategory), StringComparison.OrdinalIgnoreCase))
				continue;
			var values = new[] { item.Name, item.Category, item.ConditionsText, item.Description ?? "" };
			if (!DebuggerColumnSearch.Matches(_filterText, values, new[] { "n", "cat", "c", "" }))
				continue;
			_items.Add(item);
		}
		if (previousSelection is not null && _items.Contains(previousSelection))
			_selectedItem = previousSelection;
		else
			_selectedItem = null;
		OnPropertyChanged(nameof(SelectedItem));
		OnPropertyChanged(nameof(HasSelectedItem));
		RemoveSelectedCommand.RaiseCanExecuteChanged();
		EditConditionsCommand.RaiseCanExecuteChanged();
		RaiseFilterState();
	}

	private void RaiseFilterState()
	{
		OnPropertyChanged(nameof(TotalCount));
		OnPropertyChanged(nameof(EnabledCount));
		OnPropertyChanged(nameof(SomethingMatched));
		OnPropertyChanged(nameof(NothingMatched));
		OnPropertyChanged(nameof(CountText));
		OnPropertyChanged(nameof(MatchText));
		OnPropertyChanged(nameof(VisibleCount));
		AddExceptionCommand.RaiseCanExecuteChanged();
		RemoveSelectedCommand.RaiseCanExecuteChanged();
		ToggleMatchingCommand.RaiseCanExecuteChanged();
	}

	private void RaiseSettingsChanged()
	{
		if (_suppressNotifications)
			return;
		OnPropertyChanged(nameof(EnabledCount));
		OnPropertyChanged(nameof(CountText));
		SettingsChanged?.Invoke(this, BuildSettings());
	}
}

// -------------------------------------------------------------------------
// Attach to Process dialog
// -------------------------------------------------------------------------

public sealed class AttachProcessItemViewModel
{
	private static readonly (string Short, string Display)[] Columns =
	{
		("p", "Process"),
		("i", "ID"),
		("t", "Title"),
		("T", "Type"),
		("a", "Architecture"),
		("f", "Filename"),
		("c", "Command Line"),
	};

	private static readonly string[] ColumnShortNames = Columns.Select(c => c.Short).ToArray();

	private readonly string? _title;
	private readonly string? _architecture;
	private readonly string? _fileName;
	private readonly bool _isMono;
	private readonly bool _isUnity;
	private readonly string? _engineId;
	private readonly string? _agentText;

	public AttachProcessItemViewModel(ProcessSummary process)
		: this(new DebuggerProcessDetails(process))
	{
	}

	public AttachProcessItemViewModel(DebuggerProcessDetails details)
	{
		ArgumentNullException.ThrowIfNull(details);
		Details = details;
		Process = details.Summary;
		_title = details.Title;
		_architecture = details.Architecture;
		_fileName = details.FileName;
		_isMono = details.IsMono || string.Equals(details.DetectedEngineId, DebugProgramEngines.DotNetFramework, StringComparison.Ordinal) ||
			(!string.IsNullOrWhiteSpace(details.Summary.Name) && details.Summary.Name.StartsWith("mono", StringComparison.OrdinalIgnoreCase));
		_isUnity = details.IsUnity || string.Equals(details.DetectedEngineId, DebugProgramEngines.UnityConnect, StringComparison.Ordinal) ||
			string.Equals(details.DetectedEngineId, DebugProgramEngines.Unity, StringComparison.Ordinal);
		_engineId = details.DetectedEngineId;
		if (details.DebuggerAgentPort is { } agentPort)
			_agentText = (string.IsNullOrWhiteSpace(details.DebuggerAgentAddress) ? "127.0.0.1" : details.DebuggerAgentAddress) + ":" + agentPort.ToString(CultureInfo.InvariantCulture);
	}

	public DebuggerProcessDetails Details { get; }
	public ProcessSummary Process { get; }
	public int Id => Process.Id;
	public string Name => Process.Name ?? "";
	public string CommandLine => Process.CommandLine ?? "";
	public bool IsDotNet => Process.IsDotNet;
	public bool IsMono => _isMono;
	public bool IsUnity => _isUnity;
	public string? DetectedEngineId => _engineId;
	public bool IsAttachable => (Process.IsDotNet || _isMono || _isUnity) && Process.Id > 0;
	public string DisabledReason => IsAttachable
		? ""
		: Localization.T("Not a managed .NET, Mono, Unity or .NET Framework process. Supported attach targets are CoreCLR (.NET), Mono, Unity players/editors, and Windows .NET Framework CLR processes.");
	public string? RuntimeVersion => Process.RuntimeVersion;
	public string IdText => Process.Id.ToString(CultureInfo.InvariantCulture);
	public string TypeText => _isUnity ? Localization.T("Unity (Mono)") : _isMono ? Localization.T("Mono (.NET Framework)") : Process.IsDotNet ? Localization.T("Managed (.NET)") : Localization.T("Native");
	public string RuntimeText => !string.IsNullOrWhiteSpace(_agentText)
		? (_engineId ?? Localization.T("Debugger agent")) + " @ " + _agentText
		: string.IsNullOrWhiteSpace(Process.RuntimeVersion)
			? (Process.IsDotNet ? ".NET" : _isUnity ? DebugProgramEngines.UnityConnect : _isMono ? DebugProgramEngines.DotNetFramework : "—")
			: Process.RuntimeVersion!;
	public string CommandLineText => string.IsNullOrWhiteSpace(Process.CommandLine) ? "—" : Process.CommandLine!;
	public string TitleText => string.IsNullOrWhiteSpace(_title) ? "—" : _title!;
	public string ArchitectureText => string.IsNullOrWhiteSpace(_architecture) ? "—" : _architecture!;
	public string FilenameText => string.IsNullOrWhiteSpace(_fileName) ? "—" : _fileName!;
	public string DisplayText => $"{Name} ({Process.Id})";

	public string[] SearchValues => new[]
	{
		Name,
		IdText,
		TitleText,
		TypeText + " " + RuntimeText,
		ArchitectureText,
		FilenameText,
		CommandLine,
	};

	public static IReadOnlyList<(string Short, string Display)> SearchColumns => Columns.Select(c => (c.Short, Localization.T(c.Display))).ToArray();

	public bool Matches(string? filter) => DebuggerColumnSearch.Matches(filter, SearchValues, ColumnShortNames);

	public bool Matches(IReadOnlyList<string> tokens)
	{
		foreach (string token in tokens)
		{
			if (SearchValues.Any(v => v.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0))
				continue;
			return false;
		}
		return true;
	}
}

/// <summary>View model for the Attach to Process dialog with process enumeration/filter/refresh.</summary>
public sealed class AttachToProcessDialogViewModel : ObservableObject
{
	private readonly Func<IReadOnlyList<ProcessSummary>>? _processProvider;
	private readonly Func<IReadOnlyList<DebuggerProcessDetails>>? _detailsProvider;
	private readonly List<AttachProcessItemViewModel> _allItems = new();
	private readonly ObservableCollection<AttachProcessItemViewModel> _items = new();
	private AttachProcessItemViewModel? _selectedItem;
	private readonly List<AttachProcessItemViewModel> _selectedItems = new();
	private string _filterText = "";
	private string? _errorText;
	private bool _onlyManaged;
	private int _refreshCount;

	public AttachToProcessDialogViewModel(Func<IReadOnlyList<ProcessSummary>> processProvider, bool refreshOnConstruct = true)
	{
		_processProvider = processProvider ?? throw new ArgumentNullException(nameof(processProvider));
		Init(refreshOnConstruct);
	}

	public AttachToProcessDialogViewModel(Func<IReadOnlyList<DebuggerProcessDetails>> processProvider, bool refreshOnConstruct = true)
	{
		_detailsProvider = processProvider ?? throw new ArgumentNullException(nameof(processProvider));
		Init(refreshOnConstruct);
	}

	private void Init(bool refreshOnConstruct)
	{
		Items = _items;
		RefreshCommand = new RelayCommand(Refresh);
		AttachCommand = new RelayCommand(() => { }, () => CanAttach);
		InfoLinkCommand = new RelayCommand(() => InfoLinkRequested?.Invoke(this, EventArgs.Empty));
		SearchHelpCommand = new RelayCommand(() => SearchHelpRequested?.Invoke(this, EventArgs.Empty));
		if (refreshOnConstruct)
			Refresh();
	}

	public ObservableCollection<AttachProcessItemViewModel> Items { get; private set; } = null!;
	public IReadOnlyList<AttachProcessItemViewModel> AllItems => _allItems;
	public RelayCommand RefreshCommand { get; private set; } = null!;
	public RelayCommand AttachCommand { get; private set; } = null!;
	public RelayCommand InfoLinkCommand { get; private set; } = null!;
	public RelayCommand SearchHelpCommand { get; private set; } = null!;
	public event EventHandler? InfoLinkRequested;
	public event EventHandler? SearchHelpRequested;

	public AttachProcessItemViewModel? SelectedItem
	{
		get => _selectedItem;
		set
		{
			if (SetProperty(ref _selectedItem, value))
			{
				if (value is not null && _selectedItems.Count == 0)
					_selectedItems.Add(value);
				else if (value is not null && !_selectedItems.Contains(value))
				{
					_selectedItems.Clear();
					_selectedItems.Add(value);
				}
				OnPropertyChanged(nameof(SelectedProcessId));
				OnPropertyChanged(nameof(SelectedProcessIds));
				OnPropertyChanged(nameof(CanAttach));
				OnPropertyChanged(nameof(HasSelection));
				OnPropertyChanged(nameof(SelectedCountText));
				AttachCommand.RaiseCanExecuteChanged();
			}
		}
	}

	/// <summary>All selected rows (multi-select attach). Only managed rows are attachable.</summary>
	public void SetSelectedItems(IEnumerable<AttachProcessItemViewModel>? items)
	{
		_selectedItems.Clear();
		if (items is not null)
			_selectedItems.AddRange(items.Where(i => i is not null).Distinct());
		_selectedItem = _selectedItems.LastOrDefault();
		OnPropertyChanged(nameof(SelectedItem));
		OnPropertyChanged(nameof(SelectedProcessId));
		OnPropertyChanged(nameof(SelectedProcessIds));
		OnPropertyChanged(nameof(CanAttach));
		OnPropertyChanged(nameof(HasSelection));
		OnPropertyChanged(nameof(SelectedCountText));
		AttachCommand.RaiseCanExecuteChanged();
	}

	public bool OnlyManaged
	{
		get => _onlyManaged;
		set
		{
			if (SetProperty(ref _onlyManaged, value))
				ApplyFilter();
		}
	}

	public IReadOnlyList<AttachProcessItemViewModel> SelectedItems => _selectedItems;
	private IReadOnlyList<AttachProcessItemViewModel> EffectiveSelection => _selectedItems.Count > 0
		? _selectedItems
		: (_selectedItem is not null ? new List<AttachProcessItemViewModel> { _selectedItem } : new List<AttachProcessItemViewModel>());
	public IReadOnlyList<int> SelectedProcessIds => EffectiveSelection.Select(i => i.Id).Distinct().ToList();
	public IReadOnlyList<DebuggerProcessDetails> SelectedProcessDetails => EffectiveSelection.Select(i => i.Details).ToList();

	/// <summary>Builds full attach requests (engine id, agent address/port) for the selected rows.</summary>
	public bool TryAcceptAttachRequests(out IReadOnlyList<DebuggerAttachRequest> requests)
	{
		var seen = new HashSet<int>();
		var result = new List<DebuggerAttachRequest>();
		foreach (var item in EffectiveSelection)
		{
			if (!seen.Add(item.Id))
				continue;
			var details = item.Details;
			result.Add(new DebuggerAttachRequest(
				item.Id,
				item.DetectedEngineId ?? details.DetectedEngineId,
				details.DebuggerAgentAddress,
				details.DebuggerAgentPort,
				ProcessIsSuspended: false));
		}
		requests = result;
		return requests.Count > 0;
	}
	public string SelectedCountText => _selectedItems.Count > 1 ? string.Format(CultureInfo.CurrentCulture, Localization.T("{0} selected"), _selectedItems.Count) : "";
	public int? SelectedProcessId => _selectedItem?.Id;
	public bool CanAttach => SelectedProcessIds.Count > 0;
	public bool HasSelection => _selectedItem is not null || _selectedItems.Count > 0;
	public int RefreshCount => _refreshCount;
	public int TotalCount => _allItems.Count;
	public int VisibleCount => _items.Count;
	public bool HasItems => _items.Count > 0;
	public bool IsEmpty => _items.Count == 0;
	public bool HasError => !string.IsNullOrWhiteSpace(_errorText);

	public string? ErrorText
	{
		get => _errorText;
		private set
		{
			if (SetProperty(ref _errorText, value))
				OnPropertyChanged(nameof(HasError));
		}
	}

	public string CountText => _items.Count == _allItems.Count
		? _allItems.Count == 1 ? Localization.T("1 process") : string.Format(CultureInfo.CurrentCulture, Localization.T("{0} processes"), _allItems.Count)
		: string.Format(CultureInfo.CurrentCulture, Localization.T("{0} of {1} processes"), _items.Count, _allItems.Count);

	public string Title => Localization.T("Attach to Process");

	public string MessageText => IntPtr.Size == 4
		? Localization.T("Use 64-bit dnSpy to attach to 64-bit processes.")
		: Localization.T("Use 32-bit dnSpy to attach to 32-bit processes.");

	public string InfoLinkToolTip => Localization.T("Making an Image Easier to Debug");
	public string InfoLinkUrl => "https://github.com/dnSpyEx/dnSpy/wiki/Making-an-Image-Easier-to-Debug";
	public bool HasInfoLink => true;
	public string SearchHelpToolTip => Localization.T("Help");
	public string SearchToolTip => Localization.T("Search for a process");
	public string GetSearchHelpText() => DebuggerColumnSearch.GetHelpText(AttachProcessItemViewModel.SearchColumns);
	public string SearchHelpText => GetSearchHelpText();

	public string FilterText
	{
		get => _filterText;
		set
		{
			if (SetProperty(ref _filterText, value ?? ""))
				ApplyFilter();
		}
	}

	public string HelpText =>
		Localization.T("Filter matches columns with -p (process), -i (ID), -t (title), -T (type), -a (architecture), -f (filename), -c (command line) or plain text. Refresh re-enumerates running processes.");

	public void Refresh()
	{
		int? previousPid = _selectedItem?.Id;
		IReadOnlyList<DebuggerProcessDetails> processes;
		try
		{
			if (_detailsProvider is not null)
			{
				processes = _detailsProvider() ?? Array.Empty<DebuggerProcessDetails>();
			}
			else
			{
				var summaries = _processProvider?.Invoke() ?? Array.Empty<ProcessSummary>();
				processes = summaries.Select(s => new DebuggerProcessDetails(s)).ToList();
			}
			ErrorText = null;
		}
		catch (Exception ex)
		{
			processes = Array.Empty<DebuggerProcessDetails>();
			ErrorText = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
		}
		_allItems.Clear();
		foreach (var process in processes)
			_allItems.Add(new AttachProcessItemViewModel(process));
		_refreshCount++;
		OnPropertyChanged(nameof(RefreshCount));
		ApplyFilter();
		SelectedItem = previousPid is { } pid ? _items.FirstOrDefault(item => item.Id == pid) : null;
	}

	public bool TryAccept(out int processId)
	{
		var ids = SelectedProcessIds;
		if (ids.Count == 0)
		{
			processId = 0;
			return false;
		}
		processId = ids[0];
		return true;
	}

	/// <summary>Returns every selected managed process id (multi-select attach).</summary>
	public bool TryAcceptMany(out IReadOnlyList<int> processIds)
	{
		processIds = SelectedProcessIds;
		return processIds.Count > 0;
	}

	private void ApplyFilter()
	{
		var previous = _selectedItem;
		_items.Clear();
		foreach (var item in _allItems)
		{
			if (_onlyManaged && !item.IsAttachable)
				continue;
			if (item.Matches(_filterText))
				_items.Add(item);
		}
		_selectedItems.RemoveAll(i => !_items.Contains(i));
		if (previous is not null && _items.Contains(previous))
			_selectedItem = previous;
		else
			_selectedItem = _selectedItems.LastOrDefault();
		OnPropertyChanged(nameof(SelectedItem));
		OnPropertyChanged(nameof(SelectedProcessId));
		OnPropertyChanged(nameof(SelectedProcessIds));
		OnPropertyChanged(nameof(CanAttach));
		OnPropertyChanged(nameof(HasSelection));
		OnPropertyChanged(nameof(SelectedCountText));
		OnPropertyChanged(nameof(TotalCount));
		OnPropertyChanged(nameof(VisibleCount));
		OnPropertyChanged(nameof(HasItems));
		OnPropertyChanged(nameof(IsEmpty));
		OnPropertyChanged(nameof(CountText));
		AttachCommand.RaiseCanExecuteChanged();
	}
}

// -------------------------------------------------------------------------
// Modules window
// -------------------------------------------------------------------------

public sealed class ModuleRowViewModel : ObservableObject
{
	private DebuggerModuleInfo _module;
	private string _resolvedPath;

	public ModuleRowViewModel(DebuggerModuleInfo module)
	{
		_module = module ?? throw new ArgumentNullException(nameof(module));
		_resolvedPath = module.Path ?? "";
	}

	public DebuggerModuleInfo Module => _module;
	public void UpdateModule(DebuggerModuleInfo module)
	{
		if (module is null)
			return;
		_module = module;
		_resolvedPath = module.Path ?? "";
		foreach (string property in new[]
		{
			nameof(Name), nameof(Path), nameof(SymbolStatusText), nameof(OptimizedText), nameof(UserCodeText),
			nameof(VersionText), nameof(AddressText), nameof(SizeText), nameof(DynamicText), nameof(LoadOrderText),
			nameof(AppDomainText), nameof(ProcessText), nameof(CanShowInMemory), nameof(CanLoadFromMemory), nameof(LoadMemoryNote),
		})
			OnPropertyChanged(property);
	}

	public string Id => _module.Id;
	public string Name => string.IsNullOrWhiteSpace(_module.Name) ? Localization.T("(unnamed)") : _module.Name;
	public string Path => string.IsNullOrWhiteSpace(_resolvedPath) ? "—" : _resolvedPath;
	public string SymbolStatusText => string.IsNullOrWhiteSpace(_module.SymbolStatus) ? "—" : _module.SymbolStatus!;
	public string OptimizedText => _module.IsOptimized switch { true => Localization.T("Yes"), false => Localization.T("No"), _ => "—" };
	public string UserCodeText => _module.IsUserCode switch { true => Localization.T("Yes"), false => Localization.T("No"), _ => "—" };
	public string VersionText => string.IsNullOrWhiteSpace(_module.Version) ? "—" : _module.Version!;
	public string AddressText => _module.Address is { } address && address != 0 ? "0x" + address.ToString("X") : "—";
	public string SizeText => _module.Size is { } size && size != 0 ? "0x" + size.ToString("X") : "—";
	public string DynamicText => _module.IsDynamic switch { true => Localization.T("Yes"), false => Localization.T("No"), _ => "—" };
	public string LoadOrderText => _module.LoadOrder is { } order ? order.ToString(CultureInfo.InvariantCulture) : "—";
	public string AppDomainText => string.IsNullOrWhiteSpace(_module.AppDomainName) ? "—" : _module.AppDomainName!;
	public string ProcessText => string.IsNullOrWhiteSpace(_module.ProcessName)
		? (_module.ProcessId > 0 ? _module.ProcessId.ToString(CultureInfo.InvariantCulture) : "—")
		: _module.ProcessId > 0 ? $"{_module.ProcessName} ({_module.ProcessId})" : _module.ProcessName!;
	public bool CanShowInMemory => _module.Address is { } address && address != 0;
	public bool CanLoadFromMemory => CanShowInMemory && _module.Size is > 0;
	public string LoadMemoryNote => CanShowInMemory
		? string.Format(CultureInfo.CurrentCulture, Localization.T("Open {0} from process memory at 0x{1:X}."), Name, _module.Address)
		: Localization.T("Open a debug session and refresh with module ranges to resolve a live module address.");

	public string[] SearchValues => new[]
	{
		Name, Path, SymbolStatusText, VersionText, AddressText, SizeText, DynamicText,
		AppDomainText, ProcessText, LoadOrderText,
	};

	public bool Matches(string? filter) =>
		DebuggerColumnSearch.Matches(filter, SearchValues, new[] { "n", "p", "s", "v", "a", "z", "d", "ad", "pr", "o" });
}

/// <summary>One editable module breakpoint row.</summary>
public sealed class ModuleBreakpointRowViewModel : ObservableObject
{
	private string _namePattern = "";
	private string _pathPattern = "";
	private bool _enabled = true;
	private int _order;
	private int _kindIndex;
	private string _functionName = "";
	private bool? _isDynamic;
	private bool? _isInMemory;
	private bool? _isLoaded;
	private int? _moduleLoadOrder;
	private string _appDomainName = "";
	private string _processName = "";
	private readonly Action? _changed;

	public ModuleBreakpointRowViewModel(Action? changed = null)
	{
		_changed = changed;
	}

	public ModuleBreakpointRowViewModel(DapModuleBreakpointSpec spec, Action? changed = null)
	{
		_changed = changed;
		_namePattern = spec.NamePattern ?? "";
		_pathPattern = spec.PathPattern ?? "";
		_enabled = spec.Enabled;
		_order = spec.Order;
		_kindIndex = spec.Kind == DapModuleBreakpointKind.FunctionBreakpoint ? 1 : 0;
		_functionName = spec.FunctionName ?? "";
		_isDynamic = spec.IsDynamic;
		_isInMemory = spec.IsInMemory;
		_isLoaded = spec.IsLoaded;
		_moduleLoadOrder = spec.ModuleLoadOrder;
		_appDomainName = spec.AppDomainName ?? "";
		_processName = spec.ProcessName ?? "";
	}

	public static IReadOnlyList<string> Kinds => new[]
	{
		Localization.T("Pause when module loads"),
		Localization.T("Function breakpoint (.cctor / entry)"),
	};
	public static IReadOnlyList<string> TriStateOptions => new[] { Localization.T("Any"), Localization.T("Yes"), Localization.T("No") };

	public IReadOnlyList<string> KindsList => Kinds;
	public IReadOnlyList<string> TriStateList => TriStateOptions;

	public string NamePattern
	{
		get => _namePattern;
		set { if (SetProperty(ref _namePattern, value ?? "")) _changed?.Invoke(); }
	}

	public string PathPattern
	{
		get => _pathPattern;
		set { if (SetProperty(ref _pathPattern, value ?? "")) _changed?.Invoke(); }
	}

	public bool Enabled
	{
		get => _enabled;
		set { if (SetProperty(ref _enabled, value)) _changed?.Invoke(); }
	}

	public int Order
	{
		get => _order;
		set { if (SetProperty(ref _order, value)) _changed?.Invoke(); }
	}

	public int KindIndex
	{
		get => _kindIndex;
		set { if (SetProperty(ref _kindIndex, Math.Clamp(value, 0, 1))) { OnPropertyChanged(nameof(IsFunctionKind)); _changed?.Invoke(); } }
	}

	public bool IsFunctionKind => _kindIndex == 1;

	public string FunctionName
	{
		get => _functionName;
		set { if (SetProperty(ref _functionName, value ?? "")) _changed?.Invoke(); }
	}

	public bool? IsDynamic
	{
		get => _isDynamic;
		set { if (_isDynamic != value) { _isDynamic = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsDynamicIndex)); _changed?.Invoke(); } }
	}

	public int IsDynamicIndex
	{
		get => _isDynamic switch { true => 1, false => 2, null => 0 };
		set => IsDynamic = IndexToNullable(value);
	}

	public bool? IsInMemory
	{
		get => _isInMemory;
		set { if (_isInMemory != value) { _isInMemory = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsInMemoryIndex)); _changed?.Invoke(); } }
	}

	public int IsInMemoryIndex
	{
		get => _isInMemory switch { true => 1, false => 2, null => 0 };
		set => IsInMemory = IndexToNullable(value);
	}

	public bool? IsLoaded
	{
		get => _isLoaded;
		set { if (_isLoaded != value) { _isLoaded = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsLoadedIndex)); _changed?.Invoke(); } }
	}

	public int IsLoadedIndex
	{
		get => _isLoaded switch { true => 1, false => 2, null => 0 };
		set => IsLoaded = IndexToNullable(value);
	}

	public int? ModuleLoadOrder
	{
		get => _moduleLoadOrder;
		set
		{
			if (_moduleLoadOrder != value)
			{
				_moduleLoadOrder = value;
				OnPropertyChanged();
				OnPropertyChanged(nameof(ModuleLoadOrderText));
				_changed?.Invoke();
			}
		}
	}

	public string ModuleLoadOrderText
	{
		get => _moduleLoadOrder?.ToString(CultureInfo.InvariantCulture) ?? "";
		set
		{
			int? parsed = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : null;
			ModuleLoadOrder = parsed;
		}
	}

	public string AppDomainName
	{
		get => _appDomainName;
		set { if (SetProperty(ref _appDomainName, value ?? "")) _changed?.Invoke(); }
	}

	public string ProcessName
	{
		get => _processName;
		set { if (SetProperty(ref _processName, value ?? "")) _changed?.Invoke(); }
	}

	public DapModuleBreakpointSpec ToSpec() => new(
		NamePattern.Trim(),
		string.IsNullOrWhiteSpace(PathPattern) ? null : PathPattern.Trim(),
		Enabled,
		Order,
		_kindIndex == 1 ? DapModuleBreakpointKind.FunctionBreakpoint : DapModuleBreakpointKind.PauseOnLoad,
		string.IsNullOrWhiteSpace(_functionName) ? null : _functionName.Trim(),
		IsDynamic,
		IsInMemory,
		IsLoaded,
		ModuleLoadOrder,
		string.IsNullOrWhiteSpace(AppDomainName) ? null : AppDomainName.Trim(),
		string.IsNullOrWhiteSpace(ProcessName) ? null : ProcessName.Trim());

	private static bool? IndexToNullable(int index) => index switch { 1 => true, 2 => false, _ => null };
}

/// <summary>Editable module breakpoint list persisted in AppSettings.</summary>
public sealed class ModuleBreakpointsViewModel : ObservableObject
{
	private readonly ObservableCollection<ModuleBreakpointRowViewModel> _items = new();
	private bool _suppressChanged;

	public ModuleBreakpointsViewModel()
	{
		Items = _items;
		AddCommand = new RelayCommand(() => Add());
		RemoveCommand = new RelayCommand(p => { if (p is ModuleBreakpointRowViewModel row) Remove(row); }, p => p is ModuleBreakpointRowViewModel);
	}

	public ObservableCollection<ModuleBreakpointRowViewModel> Items { get; }
	public RelayCommand AddCommand { get; }
	public RelayCommand RemoveCommand { get; }
	public event EventHandler? Changed;
	public bool IsEmpty => _items.Count == 0;

	public ModuleBreakpointRowViewModel Add()
	{
		var row = new ModuleBreakpointRowViewModel(RaiseChanged) { NamePattern = "*.dll", Order = _items.Count };
		_items.Add(row);
		OnPropertyChanged(nameof(IsEmpty));
		RaiseChanged();
		return row;
	}

	public void Remove(ModuleBreakpointRowViewModel row)
	{
		if (_items.Remove(row))
		{
			OnPropertyChanged(nameof(IsEmpty));
			RaiseChanged();
		}
	}

	public IReadOnlyList<DapModuleBreakpointSpec> GetSpecs() =>
		_items.OrderBy(i => i.Order).Select(i => i.ToSpec())
			.Where(s => !string.IsNullOrWhiteSpace(s.NamePattern) || !string.IsNullOrWhiteSpace(s.PathPattern) ||
				s.IsDynamic is not null || s.IsInMemory is not null || s.IsLoaded is not null || s.ModuleLoadOrder is not null ||
				!string.IsNullOrWhiteSpace(s.AppDomainName) || !string.IsNullOrWhiteSpace(s.ProcessName))
			.ToList();

	public List<SavedDebuggerModuleBreakpoint> ExportSaved() =>
		GetSpecs().Select(SavedDebuggerModuleBreakpoint.FromSpec).ToList();

	/// <summary>Appends imported module breakpoints preserving their metadata/order (import XML).</summary>
	public int ImportSaved(IEnumerable<SavedDebuggerModuleBreakpoint> imported)
	{
		int added = 0;
		if (imported is null)
			return 0;
		foreach (var entry in imported)
		{
			if (entry is null)
				continue;
			var spec = entry.ToSpec();
			if (string.IsNullOrWhiteSpace(spec.NamePattern) && string.IsNullOrWhiteSpace(spec.PathPattern) &&
				spec.IsDynamic is null && spec.IsInMemory is null && spec.IsLoaded is null &&
				spec.ModuleLoadOrder is null && string.IsNullOrWhiteSpace(spec.AppDomainName) && string.IsNullOrWhiteSpace(spec.ProcessName))
				continue;
			_items.Add(new ModuleBreakpointRowViewModel(spec, RaiseChanged));
			added++;
		}
		if (added > 0)
		{
			OnPropertyChanged(nameof(IsEmpty));
			RaiseChanged();
		}
		return added;
	}

	public void LoadSaved(IEnumerable<SavedDebuggerModuleBreakpoint>? saved)
	{
		_suppressChanged = true;
		try
		{
			_items.Clear();
			if (saved is not null)
			{
				foreach (var entry in saved)
				{
					if (entry is null)
						continue;
					var spec = entry.ToSpec();
					if (string.IsNullOrWhiteSpace(spec.NamePattern) && string.IsNullOrWhiteSpace(spec.PathPattern) &&
						spec.IsDynamic is null && spec.IsInMemory is null && spec.IsLoaded is null &&
						spec.ModuleLoadOrder is null && string.IsNullOrWhiteSpace(spec.AppDomainName) && string.IsNullOrWhiteSpace(spec.ProcessName))
						continue;
					_items.Add(new ModuleBreakpointRowViewModel(spec, RaiseChanged));
				}
			}
		}
		finally
		{
			_suppressChanged = false;
		}
		OnPropertyChanged(nameof(IsEmpty));
	}

	private void RaiseChanged()
	{
		if (!_suppressChanged)
			Changed?.Invoke(this, EventArgs.Empty);
	}
}

/// <summary>View model for the Modules window populated from DAP module events.</summary>
public sealed class ModulesDialogViewModel : ObservableObject, IDisposable
{
	private readonly IDapModuleDebuggerService? _service;
	private readonly IDapExtendedDebuggerService? _extendedService;
	private readonly MainWindowViewModel? _main;
	private readonly List<ModuleRowViewModel> _allItems = new();
	private readonly ObservableCollection<ModuleRowViewModel> _items = new();
	private readonly Dictionary<string, DebugModuleRangeInfo> _rangesByPath = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, DebugModuleRangeInfo> _rangesByName = new(StringComparer.OrdinalIgnoreCase);
	private string _filterText = "";
	private ModuleRowViewModel? _selectedItem;
	private ModuleBreakpointRowViewModel? _selectedModuleBreakpoint;
	private string _statusText = "";
	private int _sortColumn;
	private bool _sortAscending = true;
	private bool _disposed;

	public ModulesDialogViewModel(IDapModuleDebuggerService? service, bool subscribe = true, MainWindowViewModel? main = null, ModuleBreakpointsViewModel? moduleBreakpoints = null)
	{
		_service = service;
		_extendedService = service as IDapExtendedDebuggerService;
		_main = main;
		ModuleBreakpoints = moduleBreakpoints ?? new ModuleBreakpointsViewModel();
		if (_service is not null && subscribe)
			_service.ModulesChanged += OnModulesChanged;
		Items = _items;
		RefreshCommand = new RelayCommand(() => _ = RefreshAsync());
		SortColumns = new[] { Localization.T("Module"), Localization.T("Path"), Localization.T("Symbol Status"), Localization.T("Version"), Localization.T("Address"), Localization.T("Load Order") };
		AddModuleBreakpointCommand = ModuleBreakpoints.AddCommand;
		RemoveModuleBreakpointCommand = ModuleBreakpoints.RemoveCommand;
		Refresh();
		if (_extendedService is not null)
			_ = RefreshModuleRangesAsync();
	}

	public MainWindowViewModel? Main => _main;
	public ObservableCollection<ModuleRowViewModel> Items { get; }
	public RelayCommand RefreshCommand { get; }
	public ModuleBreakpointsViewModel ModuleBreakpoints { get; }
	public RelayCommand AddModuleBreakpointCommand { get; }
	public RelayCommand RemoveModuleBreakpointCommand { get; }
	public IReadOnlyList<string> SortColumns { get; }
	public bool HasService => _service is not null;
	public bool SupportsModuleRanges => _extendedService is not null;
	public string SourceNote => _service is null
		? Localization.T("Modules are collected from DAP module events while a debug session is active. Start or attach to a session, then click Refresh.")
		: Localization.T("Modules are collected from the active debug engine (DAP module events, CorDebug module callbacks or Mono assembly loads). Module addresses/sizes are resolved from live module ranges when available; missing fields are shown as —.");
	public string SearchHelpText => DebuggerColumnSearch.GetHelpText(Columns.Select(c => (c.Short, Localization.T(c.Display))).ToArray());
	public string SearchToolTip => Localization.T("Search for a module");
	public string SearchHelpToolTip => Localization.T("Help");
	public string ShowInMemoryNote => _selectedItem?.CanShowInMemory == true
		? string.Format(CultureInfo.CurrentCulture, Localization.T("Open {0} at 0x{1:X} in a Memory window; editable buffers write back when the engine supports memory writes."), _selectedItem.Name, _selectedItem.Module.Address)
		: Localization.T("Show in Memory needs a loaded module address. Refresh module ranges while a debug session is active; then choose Memory 1-4.");
	private static readonly (string Short, string Display)[] Columns =
	{
		("n", "Module"),
		("p", "Path"),
		("s", "Symbol Status"),
		("v", "Version"),
		("a", "Address"),
		("z", "Size"),
		("d", "Dynamic"),
		("ad", "AppDomain"),
		("pr", "Process"),
		("o", "Load Order"),
	};

	public string FilterText
	{
		get => _filterText;
		set
		{
			if (SetProperty(ref _filterText, value ?? ""))
				ApplyFilter();
		}
	}

	public ModuleRowViewModel? SelectedItem
	{
		get => _selectedItem;
		set
		{
			if (SetProperty(ref _selectedItem, value))
			{
				OnPropertyChanged(nameof(HasSelectedItem));
				OnPropertyChanged(nameof(SelectedModule));
				OnPropertyChanged(nameof(CanShowInMemory));
				OnPropertyChanged(nameof(ShowInMemoryNote));
			}
		}
	}

	public bool HasSelectedItem => _selectedItem is not null;
	public ModuleRowViewModel? SelectedModule => _selectedItem;
	public bool CanShowInMemory => _selectedItem?.CanShowInMemory == true;
	public bool CanLoadFromMemory => _selectedItem?.CanLoadFromMemory == true;

	public ModuleBreakpointRowViewModel? SelectedModuleBreakpoint
	{
		get => _selectedModuleBreakpoint;
		set => SetProperty(ref _selectedModuleBreakpoint, value);
	}

	public string StatusText
	{
		get => _statusText;
		set => SetProperty(ref _statusText, value ?? "");
	}

	public int SortColumn
	{
		get => _sortColumn;
		set
		{
			if (SetProperty(ref _sortColumn, Math.Clamp(value, 0, 5)))
				ApplyFilter();
		}
	}

	public bool SortAscending
	{
		get => _sortAscending;
		set
		{
			if (SetProperty(ref _sortAscending, value))
				ApplyFilter();
		}
	}

	public int TotalCount => _allItems.Count;
	public int VisibleCount => _items.Count;
	public bool IsEmpty => _items.Count == 0;
	public bool HasItems => _items.Count > 0;
	public string CountText => _items.Count == _allItems.Count
		? _allItems.Count == 1 ? Localization.T("1 module") : string.Format(CultureInfo.CurrentCulture, Localization.T("{0} modules"), _allItems.Count)
		: string.Format(CultureInfo.CurrentCulture, Localization.T("{0} of {1} modules"), _items.Count, _allItems.Count);

	public async Task RefreshAsync()
	{
		Refresh();
		await RefreshModuleRangesAsync().ConfigureAwait(true);
	}

	/// <summary>Queries ClrMD module base/size ranges and enriches module rows with addresses/sizes.</summary>
	public async Task RefreshModuleRangesAsync()
	{
		if (_disposed || _extendedService is null)
			return;
		try
		{
			var result = await _extendedService.GetModuleRangesAsync().ConfigureAwait(true);
			if (_disposed)
				return;
			if (!result.Success)
			{
				StatusText = result.Error ?? Localization.T("Module ranges are unavailable.");
				return;
			}
			_rangesByPath.Clear();
			_rangesByName.Clear();
			foreach (var range in result.Modules)
			{
				if (!string.IsNullOrWhiteSpace(range.FileName))
				{
					_rangesByPath[range.FileName] = range;
					string fileName = Path.GetFileName(range.FileName);
					if (!string.IsNullOrWhiteSpace(fileName))
						_rangesByName[fileName] = range;
				}
			}
			foreach (var row in _allItems)
			{
				if (TryMatchRange(row.Module) is { } range)
					row.UpdateModule(row.Module with { Address = range.BaseAddress, Size = range.Size });
			}
			if (_allItems.Count > 0 && _allItems.Any(r => r.Module.Address is not null))
				StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Resolved addresses for {0} of {1} module(s) from ClrMD."), _allItems.Count(r => r.Module.Address is not null), _allItems.Count);
			ApplyFilter();
		}
		catch (Exception ex)
		{
			if (!_disposed)
				StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Module ranges failed: {0}"), ex.Message);
		}
	}

	private DebugModuleRangeInfo? TryMatchRange(DebuggerModuleInfo module)
	{
		if (module.Address is { } existingAddress && existingAddress != 0 && module.Size is { } existingSize && existingSize != 0)
			return new DebugModuleRangeInfo(existingAddress, existingSize, module.Path ?? module.Name);
		if (!string.IsNullOrWhiteSpace(module.Path) && _rangesByPath.TryGetValue(module.Path, out var byPath))
			return byPath;
		string name = module.Name ?? "";
		if (_rangesByName.TryGetValue(name, out var byName))
			return byName;
		string pathName = string.IsNullOrWhiteSpace(module.Path) ? "" : Path.GetFileName(module.Path);
		if (!string.IsNullOrWhiteSpace(pathName) && _rangesByName.TryGetValue(pathName, out var byFileName))
			return byFileName;
		return null;
	}

	public void Refresh()
	{
		_allItems.Clear();
		if (_service is not null)
		{
			foreach (var module in _service.Modules)
			{
				var normalized = module;
				if (TryMatchRange(module) is { } range && (module.Address is null || module.Size is null))
					normalized = module with { Address = module.Address ?? range.BaseAddress, Size = module.Size ?? range.Size };
				_allItems.Add(new ModuleRowViewModel(normalized));
			}
		}
		ApplyFilter();
	}

	private void OnModulesChanged(object? sender, EventArgs e) => Refresh();

	private void ApplyFilter()
	{
		var previous = _selectedItem;
		_items.Clear();
		var filtered = _allItems.Where(item => item.Matches(_filterText));
		filtered = (_sortColumn, _sortAscending) switch
		{
			(1, true) => filtered.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase),
			(1, false) => filtered.OrderByDescending(i => i.Path, StringComparer.OrdinalIgnoreCase),
			(2, true) => filtered.OrderBy(i => i.SymbolStatusText, StringComparer.OrdinalIgnoreCase),
			(2, false) => filtered.OrderByDescending(i => i.SymbolStatusText, StringComparer.OrdinalIgnoreCase),
			(3, true) => filtered.OrderBy(i => i.VersionText, StringComparer.OrdinalIgnoreCase),
			(3, false) => filtered.OrderByDescending(i => i.VersionText, StringComparer.OrdinalIgnoreCase),
			(4, true) => filtered.OrderBy(i => i.Module.Address ?? ulong.MaxValue),
			(4, false) => filtered.OrderByDescending(i => i.Module.Address ?? 0),
			(5, true) => filtered.OrderBy(i => i.Module.LoadOrder ?? int.MaxValue),
			(5, false) => filtered.OrderByDescending(i => i.Module.LoadOrder ?? 0),
			(_, true) => filtered.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
			_ => filtered.OrderByDescending(i => i.Name, StringComparer.OrdinalIgnoreCase),
		};
		foreach (var item in filtered)
			_items.Add(item);
		if (previous is not null && _items.Contains(previous))
			_selectedItem = previous;
		else if (_selectedItem is not null && !_items.Contains(_selectedItem))
			_selectedItem = null;
		OnPropertyChanged(nameof(SelectedItem));
		OnPropertyChanged(nameof(HasSelectedItem));
		OnPropertyChanged(nameof(SelectedModule));
		OnPropertyChanged(nameof(CanShowInMemory));
		OnPropertyChanged(nameof(CanLoadFromMemory));
		OnPropertyChanged(nameof(ShowInMemoryNote));
		OnPropertyChanged(nameof(TotalCount));
		OnPropertyChanged(nameof(VisibleCount));
		OnPropertyChanged(nameof(IsEmpty));
		OnPropertyChanged(nameof(HasItems));
		OnPropertyChanged(nameof(CountText));
	}

	// ---- Context menu actions ----

	public string GetCopyText(ModuleRowViewModel? row) => row is null
		? ""
		: $"{row.Name}\t{row.Path}\t{row.SymbolStatusText}\t{row.OptimizedText}\t{row.UserCodeText}\t{row.VersionText}\t{row.AddressText}\t{row.SizeText}\t{row.DynamicText}\t{row.AppDomainText}\t{row.ProcessText}\t{row.LoadOrderText}";

	public string GetAllText() => string.Join(Environment.NewLine, _items.Select(GetCopyText));

	public string? GetCopyFilenameText(ModuleRowViewModel? row) =>
		row is null ? null : (string.IsNullOrWhiteSpace(row.Module.Path) ? row.Name : Path.GetFileName(row.Module.Path));

	public string OpenContainingFolder(ModuleRowViewModel? row)
	{
		if (row is null || string.IsNullOrWhiteSpace(row.Module.Path))
			return Localization.T("The module has no file path.");
		string? directory;
		try
		{
			directory = Path.GetDirectoryName(row.Module.Path);
		}
		catch
		{
			directory = null;
		}
		if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Containing folder not found for {0}."), row.Name);
		try
		{
			var psi = OperatingSystem.IsLinux()
				? new System.Diagnostics.ProcessStartInfo("xdg-open", directory) { UseShellExecute = false }
				: new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true };
			System.Diagnostics.Process.Start(psi);
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Opened folder {0}."), directory);
		}
		catch (Exception ex)
		{
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Could not open folder: {0}"), ex.Message);
		}
	}

	public async Task<string> GoToModuleAsync(ModuleRowViewModel? row)
	{
		if (row is null)
			return Localization.T("No module selected.");
		if (_main is null)
			return Localization.T("Workspace navigation is not available in this window.");
		string? path = string.IsNullOrWhiteSpace(row.Module.Path) ? null : row.Module.Path;
		if (path is null)
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Module {0} has no path to open."), row.Name);
		var existing = _main.Workspace.Assemblies.FirstOrDefault(a =>
			string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(a.FileName, row.Name, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(a.ModuleName, row.Name, StringComparison.OrdinalIgnoreCase));
		if (existing is null)
		{
			if (!File.Exists(path))
				return string.Format(CultureInfo.CurrentCulture, Localization.T("Module file not found: {0}. Use 'Open Module from Memory' to load the live image."), path);
			if (!await _main.OpenAssemblyAsync(path, showErrors: false).ConfigureAwait(true))
				return string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load module {0} into the workspace."), path);
			existing = _main.Workspace.Assemblies.FirstOrDefault(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
		}
		if (existing is null)
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Module {0} is not loaded in the workspace."), row.Name);
		_main.Explorer.SelectNodeIfLoaded(existing.Tree);
		return string.Format(CultureInfo.CurrentCulture, Localization.T("Selected module {0} in Assembly Explorer."), row.Name);
	}

	public async Task<string> LoadModuleAsync(ModuleRowViewModel? row)
	{
		if (row is null)
			return Localization.T("No module selected.");
		if (_main is null)
			return Localization.T("Workspace loading is not available in this window.");
		if (string.IsNullOrWhiteSpace(row.Module.Path) || !File.Exists(row.Module.Path))
			return await OpenModuleFromMemoryAsync(row).ConfigureAwait(true);
		bool ok = await _main.OpenAssemblyAsync(row.Module.Path, showErrors: false).ConfigureAwait(true);
		return ok ? string.Format(CultureInfo.CurrentCulture, Localization.T("Loaded {0} into the workspace."), row.Name) : string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load {0}."), row.Name);
	}

	/// <summary>Reads the loaded module's live image from process memory and opens it in Assembly Explorer.</summary>
	public async Task<string> OpenModuleFromMemoryAsync(ModuleRowViewModel? row)
	{
		if (row is null)
			return Localization.T("No module selected.");
		if (_main is null)
			return Localization.T("Workspace loading is not available in this window.");
		if (!CanShowInMemory)
			await RefreshModuleRangesAsync().ConfigureAwait(true);
		var selected = row;
		if (selected.Module.Address is not { } address || address == 0)
			return string.Format(CultureInfo.CurrentCulture, Localization.T("{0} has no in-memory address. Refresh while a debug session is paused."), selected.Name);
		if (selected.Module.Size is not { } size || size == 0)
			return string.Format(CultureInfo.CurrentCulture, Localization.T("{0} has no known in-memory image size. Refresh module ranges first."), selected.Name);
		if (_extendedService is null)
			return Localization.T("Reading process memory requires a debug engine with extended memory support.");
		int capped = (int)Math.Min(size, 64UL * 1024 * 1024);
		var read = await _extendedService.ReadMemoryAsync(address, capped).ConfigureAwait(true);
		if (_disposed)
			return Localization.T("Cancelled.");
		if (!read.Success || read.Bytes.Length == 0)
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Could not read {0} from memory: {1}"), selected.Name, read.Error ?? Localization.T("no bytes returned"));
		try
		{
			var assembly = _main.Workspace.LoadAssemblyFromMemory(read.Bytes, string.IsNullOrWhiteSpace(selected.Module.Path) ? selected.Name : selected.Module.Path);
			_main.Explorer.SelectNodeIfLoaded(assembly.Tree);
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Loaded {0} from process memory ({1} bytes)."), selected.Name, read.Bytes.Length);
		}
		catch (Exception ex)
		{
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Could not load {0} from memory: {1}"), selected.Name, ex.Message);
		}
	}

	public async Task<int> LoadAllAsync()
	{
		if (_main is null)
			return 0;
		int loaded = 0;
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var row in _items)
		{
			string path = row.Module.Path;
			if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !seen.Add(path))
				continue;
			try
			{
				if (await _main.OpenAssemblyAsync(path, showErrors: false).ConfigureAwait(true))
					loaded++;
			}
			catch
			{
			}
		}
		return loaded;
	}

	/// <summary>Opens Show in Memory in the Debugger window for the selected module (windowIndex 0-3).</summary>
	public async Task<string> ShowInMemoryAsync(ModuleRowViewModel? row = null, int windowIndex = 0)
	{
		row ??= _selectedItem;
		if (row is null)
			return Localization.T("No module selected.");
		if (row.Module.Address is not { } address || address == 0)
		{
			await RefreshModuleRangesAsync().ConfigureAwait(true);
			if (row.Module.Address is { } refreshed && refreshed != 0)
				address = refreshed;
			else
				return string.Format(CultureInfo.CurrentCulture, Localization.T("{0} has no in-memory address. Refresh while a debug session is active."), row.Name);
		}
		if (_main is null)
			return Localization.T("The Debugger window is not available in this window.");
		if (await _main.ShowModuleInMemoryAsync(address, row.Name, windowIndex).ConfigureAwait(true))
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Showing {0} at 0x{1:X} in Memory {2}."), row.Name, address, windowIndex + 1);
		return string.Format(CultureInfo.CurrentCulture, Localization.T("Could not open Memory {0} for {1}."), windowIndex + 1, row.Name);
	}

	public async Task<string> SaveModuleAsync(ModuleRowViewModel? row)
	{
		if (row is null)
			return Localization.T("No module selected.");
		if (_main is null)
			return Localization.T("Save is not available in this window.");
		string? path = row.Module.Path;
		bool hasDiskFile = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
		bool useMemory = !hasDiskFile || row.Module.IsInMemory == true || (row.Module.Address is not null && row.Module.Size is > 0 && row.Module.IsDynamic == true);
		if (useMemory)
		{
			ulong address = row.Module.Address ?? 0;
			ulong size = row.Module.Size ?? 0;
			if (address == 0 || size == 0)
			{
				if (hasDiskFile)
					useMemory = false;
				else
					return string.Format(CultureInfo.CurrentCulture, Localization.T("{0} has no disk path and no in-memory range to save from."), row.Name);
			}
			if (useMemory && _extendedService is not null)
			{
				string ext = !string.IsNullOrEmpty(path) ? Path.GetExtension(path) : Path.GetExtension(row.Name);
				string? destination = await _main.Dialogs.PickSaveFileAsync(Localization.T("Save Module"), Path.GetFileNameWithoutExtension(row.Name) + (string.IsNullOrEmpty(ext) ? ".dll" : ext), string.IsNullOrEmpty(ext) ? ".dll" : ext).ConfigureAwait(true);
				if (string.IsNullOrWhiteSpace(destination))
					return Localization.T("Save cancelled.");
				int capped = (int)Math.Min(size, 64UL * 1024 * 1024);
				var read = await _extendedService.ReadMemoryAsync(address, capped).ConfigureAwait(true);
				if (!read.Success || read.Bytes.Length == 0)
					return string.Format(CultureInfo.CurrentCulture, Localization.T("Could not read {0} from memory: {1}"), row.Name, read.Error ?? Localization.T("no bytes returned"));
				try
				{
					await File.WriteAllBytesAsync(destination, read.Bytes).ConfigureAwait(true);
					return string.Format(CultureInfo.CurrentCulture, Localization.T("Saved {0} from process memory ({1} bytes) to {2}."), row.Name, read.Bytes.Length, destination);
				}
				catch (Exception ex)
				{
					return string.Format(CultureInfo.CurrentCulture, Localization.T("Save failed: {0}"), ex.Message);
				}
			}
		}
		if (!hasDiskFile)
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Module file not found: {0}"), row.Module.Path);
		string extension = Path.GetExtension(row.Module.Path);
		string? savePath = await _main.Dialogs.PickSaveFileAsync(Localization.T("Save Module"), row.Name, string.IsNullOrEmpty(extension) ? ".dll" : extension).ConfigureAwait(true);
		if (string.IsNullOrWhiteSpace(savePath))
			return Localization.T("Save cancelled.");
		try
		{
			File.Copy(row.Module.Path, savePath, overwrite: true);
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Saved {0} to {1}."), row.Name, savePath);
		}
		catch (Exception ex)
		{
			return string.Format(CultureInfo.CurrentCulture, Localization.T("Save failed: {0}"), ex.Message);
		}
	}

	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;
		if (_service is not null)
			_service.ModulesChanged -= OnModulesChanged;
	}
}
