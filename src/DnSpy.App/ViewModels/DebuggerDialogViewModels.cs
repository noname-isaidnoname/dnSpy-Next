using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows.Input;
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
			sb.AppendLine("Use -option! <text> to match everything that does NOT contain the text (for example -" + columns[0].Short + "! <text>).");
			sb.AppendLine("Prefix tokens like p:<text> are accepted as aliases for -p <text>.");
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

	public BreakpointSettingsViewModel(DapBreakpointSpec spec, string filePath = "", bool isNew = false)
	{
		_isNew = isNew;
		_filePath = filePath ?? "";
		FixedLine = spec.Line;
		_fixedLine = spec.Line;
		_lineText = spec.Line > 0 ? spec.Line.ToString(CultureInfo.InvariantCulture) : "";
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

	public static BreakpointSettingsViewModel ForEdit(string filePath, int line, DapBreakpointSpec spec) =>
		new(spec with { Line = line }, filePath, isNew: false);

	public bool IsNew => _isNew;
	public bool IsEdit => !_isNew;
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
			string name;
			try
			{
				name = string.IsNullOrWhiteSpace(_filePath) ? "(no file)" : (Path.GetFileName(_filePath) is { Length: > 0 } n ? n : _filePath);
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

	public static IReadOnlyList<string> ConditionKinds { get; } = new[] { "Is true", "When changed" };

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
	public static IReadOnlyList<string> HitCountKinds { get; } = new[] { "=", "Is a multiple of", ">=" };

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
			return "Example: $CALLERTOKEN: string: {s}" + nl + nl +
				"Use {xxx} to evaluate expression xxx" + nl + nl +
				@"Escape sequences: \\ \$ \{ \} \a \b \f \n \r \t \v" + nl + nl +
				"The following keywords can be used:" + nl + nl +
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
				"netcoredbg evaluates {expression} placeholders; the $KEYWORD placeholders are shown in the baseline help and are formatted best-effort client-side.";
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
		? "Writes the message (with {expression} values evaluated in the current frame) to the Output panel and continues execution."
		: "Writes the message and stops at the breakpoint (Break and print message).";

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
		if (_isNew)
		{
			if (string.IsNullOrWhiteSpace(_filePath))
				focusError = "Enter a source file path.";
			else if (!int.TryParse((_lineText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int line) || line <= 0)
				focusError = "Line must be a positive number.";
		}
		if (focusError is null && _conditionEnabled && string.IsNullOrWhiteSpace(_conditionText))
			focusError = "Enter a condition expression or uncheck Conditional Expression.";
		if (focusError is null && _hitCountEnabled &&
			(!int.TryParse((_hitCountText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hitCount) || hitCount <= 0))
			focusError = "Hit count must be a positive integer (for example 3).";
		if (focusError is null && _traceEnabled && string.IsNullOrWhiteSpace(_traceText))
			focusError = "Enter a log message or uncheck Log Message.";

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
		if (_isNew)
		{
			if (!int.TryParse((_lineText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out line) || line <= 0)
			{
				error = "Line must be a positive number.";
				return false;
			}
		}
		string? condition = _conditionEnabled ? _conditionText.Trim() : null;
		string? hitCondition = null;
		if (_hitCountEnabled)
		{
			if (!int.TryParse((_hitCountText ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || count <= 0)
			{
				error = "Hit count must be a positive integer (for example 3).";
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
			continueOnHit);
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
		RemoveSelectedCommand = new RelayCommand(() => { RemoveSelected(); }, () => SelectedItem is not null);
		ClearCommand = new RelayCommand(() => { Clear(); }, () => _items.Count > 0);
	}

	public ObservableCollection<EnvironmentVariableItemViewModel> Items { get; }

	public EnvironmentVariableItemViewModel? SelectedItem
	{
		get => _selectedItem;
		set
		{
			if (SetProperty(ref _selectedItem, value))
			{
				RemoveSelectedCommand.RaiseCanExecuteChanged();
				OnPropertyChanged(nameof(HasSelection));
			}
		}
	}

	public bool HasSelection => _selectedItem is not null;
	public bool IsEmpty => _items.Count == 0;
	public int Count => _items.Count;
	public string SummaryText => _items.Count == 0
		? "No environment variables"
		: _items.Count == 1 ? "1 environment variable" : $"{_items.Count} environment variables";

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
		if (_selectedItem is null)
			return false;
		return Remove(_selectedItem);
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
				error = "Environment variable names cannot be empty.";
				ErrorText = error;
				return false;
			}
			if (key.Contains('=', StringComparison.Ordinal))
			{
				error = $"Environment variable name '{key}' cannot contain '='.";
				ErrorText = error;
				return false;
			}
			if (key.Any(char.IsWhiteSpace))
			{
				error = $"Environment variable name '{key}' cannot contain whitespace.";
				ErrorText = error;
				return false;
			}
			if (!seen.Add(key))
			{
				error = $"Duplicate environment variable '{key}'.";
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
	private string? _programPathError;
	private string? _hostPathError;
	private string? _errorText;
	private bool _suppressCacheApply;

	public const string AutodetectRuntimeVersion = "Autodetect";

	public static IReadOnlyList<string> BreakAtKinds { get; } = new[]
	{
		"Don't Break",
		"CreateProcess",
		"Entry Point",
		"Module .cctor or Entry Point",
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
		RuntimeVersions.Add(AutodetectRuntimeVersion);
		IEnumerable<string> versions = runtimeVersions ?? DiscoveredRuntimeVersions.Value;
		foreach (string version in versions)
		{
			if (!string.IsNullOrWhiteSpace(version) && !RuntimeVersions.Contains(version))
				RuntimeVersions.Add(version);
		}
		_runtimeVersionIndex = 0;
		if (!string.IsNullOrWhiteSpace(_programPath))
			TryApplyCachedOptions(_programPath);
		Validate();
	}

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
				OnPropertyChanged(nameof(IsUnavailableEngine));
				OnPropertyChanged(nameof(EngineNote));
				Validate();
			}
		}
	}

	public DebugProgramEngineDefinition SelectedEngine => Engines[_selectedEngineIndex];
	public string SelectedEngineName => SelectedEngine.Id;
	public bool IsNetEnginePage => string.Equals(SelectedEngine.Id, DebugProgramEngines.DotNet, StringComparison.Ordinal);
	public bool IsUnavailableEngine => !SelectedEngine.IsAvailable;

	public string EngineNote => SelectedEngine.IsAvailable
		? "Debug engine: .NET programs are launched through the netcoredbg DAP adapter (dotnet host)."
		: SelectedEngine.UnavailableReason ?? "This debug engine is not available in this build.";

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
		DapBreakAtKind.DontBreak => "Starts the program without stopping at entry.",
		DapBreakAtKind.EntryPoint => "Stops at the program entry point (DAP stopAtEntry=true).",
		DapBreakAtKind.CreateProcess => "netcoredbg only supports one early stop; CreateProcess maps to stopAtEntry=true.",
		DapBreakAtKind.ModuleCctorOrEntryPoint => "netcoredbg has no separate module .cctor break; this maps to stopAtEntry=true.",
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
				return "(not set)";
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
				return "(not set)";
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
		string fullPath = Path.GetFullPath(_programPath.Trim());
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
			timeout);
		_optionsCache.Store(fullPath, new DebugProgramCachedOptions(
			request.Arguments,
			request.WorkingDirectory,
			request.EnvironmentVariables,
			request.BreakAt,
			request.RuntimeVersion,
			request.DebugEngine ?? SelectedEngine.Id,
			request.UseHost,
			request.HostPath,
			request.HostArguments,
			request.ConnectionTimeoutSeconds));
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

		if (string.IsNullOrWhiteSpace(_programPath))
		{
			programPathError = "Missing filename";
			if (error is null)
				error = "Enter a program path (a .dll or executable).";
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
				programPathError = "The file doesn't exist";
				if (error is null)
					error = $"Invalid program path: {ex.Message}";
			}
			if (error is null && Directory.Exists(fullPath))
				error = "The program path is a directory, not a program.";
			else if (error is null && !File.Exists(fullPath))
				error = $"Program not found: {fullPath}";
			if (programPathError is null && (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)))
				programPathError = "The file doesn't exist";
		}
		ProgramPathError = programPathError;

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
				hostPathError = "The file doesn't exist";
				if (error is null)
					error = $"Invalid host path: {ex.Message}";
			}
			if (hostPathError is null && !File.Exists(fullHost))
			{
				hostPathError = "The file doesn't exist";
				if (error is null)
					error = $"Host executable not found: {fullHost}";
			}
		}
		HostPathError = hostPathError;

		if (error is null && !string.IsNullOrWhiteSpace(_workingDirectory))
		{
			try
			{
				string fullDir = Path.GetFullPath(_workingDirectory.Trim());
				if (!Directory.Exists(fullDir))
					error = $"Working directory not found: {fullDir}";
			}
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
			{
				error = $"Invalid working directory: {ex.Message}";
			}
		}

		if (error is null && !string.IsNullOrWhiteSpace(_connectionTimeoutText))
		{
			if (!int.TryParse(_connectionTimeoutText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeout) || timeout < 0)
				error = "Timeout must be a non-negative integer number of seconds.";
		}

		if (error is null && !Environment.TryGetVariables(out _, out string? envError))
			error = envError;
		ErrorText = error;
		return error is null;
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
		new ExceptionConditionTypeOption(DebuggerExceptionConditionKind.ModuleNameEquals, "Module name equals"),
		new ExceptionConditionTypeOption(DebuggerExceptionConditionKind.ModuleNameNotEquals, "Module name not equals"),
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
		: string.Join(" And ", _conditions.Select(c => $"{c.KindDisplayName} '{c.ModuleName}'"));

	public string ConditionsToolTip =>
		_conditions.Count == 0
			? "No conditions. Per-exception conditions (module name equals/not equals) are stored in the exception model. " +
			  "netcoredbg DAP filters only support full exception type names, so conditions are not enforced by the adapter yet."
			: ConditionsText + "\nPer-exception conditions are stored in the exception model; netcoredbg DAP filters only support full exception type names, so module conditions are informational.";
}

public sealed class ExceptionSettingsViewModel : ObservableObject
{
	public const string AllCategories = "All";
	public const string DotNetCategory = "Common Language Runtime Exceptions";
	public const string CustomCategory = "Custom";
	public const string ComHResultCategory = "COM / HRESULT Exceptions";

	private readonly List<ExceptionSettingItemViewModel> _allItems = new();
	private readonly ObservableCollection<ExceptionSettingItemViewModel> _items = new();
	private ExceptionSettingItemViewModel? _selectedItem;
	private string _filterText = "";
	private string _selectedCategory = AllCategories;
	private string _selectedAddCategory = DotNetCategory;
	private bool _showOnlyEnabled;
	private bool _breakOnAllExceptions;
	private string _addNameText = "";
	private string? _addErrorText;
	private DebuggerAdapterCapabilities? _capabilities;
	private bool _suppressNotifications;

	public ExceptionSettingsViewModel()
	{
		Items = _items;
		Categories = new ObservableCollection<string>
		{
			AllCategories,
			DotNetCategory,
			ComHResultCategory,
			CustomCategory,
		};
		AddCategories = new ObservableCollection<string>
		{
			DotNetCategory,
			ComHResultCategory,
			CustomCategory,
		};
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
			string normalized = string.IsNullOrWhiteSpace(value) ? AllCategories : value!;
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
			string normalized = string.IsNullOrWhiteSpace(value) ? DotNetCategory : value!;
			if (SetProperty(ref _selectedAddCategory, normalized))
			{
				OnPropertyChanged(nameof(AddCategoryAcceptsCode));
				OnPropertyChanged(nameof(AddNamePlaceholder));
				AddErrorText = null;
			}
		}
	}

	public bool AddCategoryAcceptsCode =>
		DebuggerExceptionCategories.Find(_selectedAddCategory)?.AcceptsCode == true;

	public string AddNamePlaceholder => AddCategoryAcceptsCode
		? "Exception code (e.g. 0x80004005 or -2147467259)"
		: "Exception type name (e.g. System.ArgumentException)";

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
	public string CountText => $"{EnabledCount} enabled of {TotalCount} exception types";
	public string MatchText => _items.Count == TotalCount ? $"{TotalCount} types" : $"{_items.Count} of {TotalCount} types";
	public int VisibleCount => _items.Count;

	public string SearchToolTip => "Search for an exception";
	public string SearchHelpToolTip => "Help";
	public string SearchHelpText => DebuggerColumnSearch.GetHelpText(ExceptionSearchColumns);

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
				return "Adapter: the 'all' filter stops on every exception thrown (including caught exceptions). Per-exception conditions are stored in the model but are not supported by netcoredbg DAP.";
			if (_capabilities is { SupportsExceptionFilterOptions: true })
			{
				var labels = _capabilities.ExceptionFilters.Count > 0
					? string.Join(", ", _capabilities.ExceptionFilters.Select(f => f.Filter))
					: "all";
				return $"Adapter: exception type filters are supported through filterOptions (filters: {labels}). " +
					"Checked types stop when thrown (even if caught); unhandled exceptions always stop by default. Per-type conditions are not supported by netcoredbg.";
			}
			if (_capabilities is { SupportsExceptionFilterOptions: false })
				return "Adapter: filterOptions (per-type exception filters) are not supported by this adapter. Only the 'all' filter is available.";
			return "Adapter capabilities are read when a debug session starts. netcoredbg supports per-type exception filters " +
				"(filterId \"all\" + full type name) and the 'all' filter; fine-grained conditions are not supported.";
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
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var item in _allItems)
		{
			if (!item.BreakWhenThrown)
				continue;
			string condition = item.DapCondition;
			if (string.IsNullOrWhiteSpace(condition) || !seen.Add(condition))
				continue;
			options.Add(new DapExceptionFilterOption("all", condition));
		}
		return new DapExceptionSettings(filters, options.Count == 0 ? null : options);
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
			string message = AddCategoryAcceptsCode || DebuggerExceptionCategories.Find(categoryDisplayName)?.AcceptsCode == true
				? "Enter an exception code (for example 0x80004005)."
				: "Enter an exception type name (for example System.ArgumentException).";
			AddErrorText = message;
			return false;
		}
		var categoryDefinition = DebuggerExceptionCategories.Find(categoryDisplayName);
		string category = categoryDefinition is not null && categoryDefinition.Name != DebuggerExceptionCategories.DotNet
			? categoryDefinition.DisplayName
			: categoryDefinition?.Name == DebuggerExceptionCategories.DotNet ? DotNetCategory : CustomCategory;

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
				AddErrorText = $"'{canonical}' is already in the exception list.";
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
			AddErrorText = "Exception type names cannot contain whitespace.";
			return false;
		}
		if (_allItems.Any(item => string.Equals(item.Name, trimmed, StringComparison.Ordinal) ||
			string.Equals(item.DapCondition, trimmed, StringComparison.Ordinal)))
		{
			AddErrorText = $"'{trimmed}' is already in the exception list.";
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
				DotNetCategory,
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
			if (!string.Equals(_selectedCategory, AllCategories, StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(item.Category, _selectedCategory, StringComparison.OrdinalIgnoreCase))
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

	public AttachProcessItemViewModel(ProcessSummary process)
		: this(new DebuggerProcessDetails(process))
	{
	}

	public AttachProcessItemViewModel(DebuggerProcessDetails details)
	{
		ArgumentNullException.ThrowIfNull(details);
		Process = details.Summary;
		_title = details.Title;
		_architecture = details.Architecture;
		_fileName = details.FileName;
	}

	public ProcessSummary Process { get; }
	public int Id => Process.Id;
	public string Name => Process.Name ?? "";
	public string CommandLine => Process.CommandLine ?? "";
	public bool IsDotNet => Process.IsDotNet;
	public string? RuntimeVersion => Process.RuntimeVersion;
	public string IdText => Process.Id.ToString(CultureInfo.InvariantCulture);
	public string TypeText => Process.IsDotNet ? "Managed (.NET)" : "Native";
	public string RuntimeText => string.IsNullOrWhiteSpace(Process.RuntimeVersion)
		? (Process.IsDotNet ? ".NET" : "—")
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

	public static IReadOnlyList<(string Short, string Display)> SearchColumns => Columns;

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
	private string _filterText = "";
	private string? _errorText;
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
				OnPropertyChanged(nameof(SelectedProcessId));
				OnPropertyChanged(nameof(CanAttach));
				OnPropertyChanged(nameof(HasSelection));
				AttachCommand.RaiseCanExecuteChanged();
			}
		}
	}

	public int? SelectedProcessId => _selectedItem?.Id;
	public bool CanAttach => _selectedItem is not null;
	public bool HasSelection => _selectedItem is not null;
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
		? _allItems.Count == 1 ? "1 process" : $"{_allItems.Count} processes"
		: $"{_items.Count} of {_allItems.Count} processes";

	public string Title => "Attach to Process";

	public string MessageText => IntPtr.Size == 4
		? "Use 64-bit dnSpy to attach to 64-bit processes."
		: "Use 32-bit dnSpy to attach to 32-bit processes.";

	public string InfoLinkToolTip => "Making an Image Easier to Debug";
	public string InfoLinkUrl => "https://github.com/dnSpyEx/dnSpy/wiki/Making-an-Image-Easier-to-Debug";
	public bool HasInfoLink => true;
	public string SearchHelpToolTip => "Help";
	public string SearchToolTip => "Search for a process";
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
		"Filter matches columns with -p (process), -i (ID), -t (title), -T (type), -a (architecture), -f (filename), -c (command line) or plain text. Refresh re-enumerates running processes.";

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
		if (_selectedItem is null)
		{
			processId = 0;
			return false;
		}
		processId = _selectedItem.Id;
		return true;
	}

	private void ApplyFilter()
	{
		var previous = _selectedItem;
		_items.Clear();
		foreach (var item in _allItems)
		{
			if (item.Matches(_filterText))
				_items.Add(item);
		}
		if (previous is not null && _items.Contains(previous))
			_selectedItem = previous;
		else
			_selectedItem = null;
		OnPropertyChanged(nameof(SelectedItem));
		OnPropertyChanged(nameof(SelectedProcessId));
		OnPropertyChanged(nameof(CanAttach));
		OnPropertyChanged(nameof(HasSelection));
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

public sealed class ModuleRowViewModel
{
	public ModuleRowViewModel(DebuggerModuleInfo module)
	{
		Module = module;
	}

	public DebuggerModuleInfo Module { get; }
	public string Id => Module.Id;
	public string Name => string.IsNullOrWhiteSpace(Module.Name) ? "(unnamed)" : Module.Name;
	public string Path => string.IsNullOrWhiteSpace(Module.Path) ? "—" : Module.Path;
	public string SymbolStatusText => string.IsNullOrWhiteSpace(Module.SymbolStatus) ? "—" : Module.SymbolStatus!;
	public string OptimizedText => Module.IsOptimized switch { true => "Yes", false => "No", _ => "—" };
	public string UserCodeText => Module.IsUserCode switch { true => "Yes", false => "No", _ => "—" };
	public string VersionText => string.IsNullOrWhiteSpace(Module.Version) ? "—" : Module.Version!;

	public string[] SearchValues => new[] { Name, Path, SymbolStatusText, VersionText };

	public bool Matches(string? filter) =>
		DebuggerColumnSearch.Matches(filter, SearchValues, new[] { "n", "p", "s", "v" });
}

/// <summary>View model for the Modules window populated from DAP module events.</summary>
public sealed class ModulesDialogViewModel : ObservableObject, IDisposable
{
	private readonly IDapModuleDebuggerService? _service;
	private readonly List<ModuleRowViewModel> _allItems = new();
	private readonly ObservableCollection<ModuleRowViewModel> _items = new();
	private string _filterText = "";
	private bool _disposed;

	public ModulesDialogViewModel(IDapModuleDebuggerService? service, bool subscribe = true)
	{
		_service = service;
		if (_service is not null && subscribe)
			_service.ModulesChanged += OnModulesChanged;
		Items = _items;
		RefreshCommand = new RelayCommand(Refresh);
		Refresh();
	}

	public ObservableCollection<ModuleRowViewModel> Items { get; }
	public RelayCommand RefreshCommand { get; }
	public bool HasService => _service is not null;
	public string SourceNote => _service is null
		? "Modules are collected from DAP module events while a debug session is active. Start or attach to a session, then click Refresh."
		: "Modules are collected from DAP module events (netcoredbg does not implement the DAP 'modules' request: E_NOTIMPL 0x80004001).";
	public string SearchHelpText => DebuggerColumnSearch.GetHelpText(Columns);
	public string SearchToolTip => "Search for a module";
	public string SearchHelpToolTip => "Help";
	private static readonly (string Short, string Display)[] Columns =
	{
		("n", "Module"),
		("p", "Path"),
		("s", "Symbol Status"),
		("v", "Version"),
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

	public int TotalCount => _allItems.Count;
	public int VisibleCount => _items.Count;
	public bool IsEmpty => _items.Count == 0;
	public bool HasItems => _items.Count > 0;
	public string CountText => _items.Count == _allItems.Count
		? _allItems.Count == 1 ? "1 module" : $"{_allItems.Count} modules"
		: $"{_items.Count} of {_allItems.Count} modules";

	public void Refresh()
	{
		_allItems.Clear();
		if (_service is not null)
		{
			foreach (var module in _service.Modules)
				_allItems.Add(new ModuleRowViewModel(module));
			_allItems.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
		}
		ApplyFilter();
	}

	private void OnModulesChanged(object? sender, EventArgs e) => Refresh();

	private void ApplyFilter()
	{
		_items.Clear();
		foreach (var item in _allItems)
		{
			if (item.Matches(_filterText))
				_items.Add(item);
		}
		OnPropertyChanged(nameof(TotalCount));
		OnPropertyChanged(nameof(VisibleCount));
		OnPropertyChanged(nameof(IsEmpty));
		OnPropertyChanged(nameof(HasItems));
		OnPropertyChanged(nameof(CountText));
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
