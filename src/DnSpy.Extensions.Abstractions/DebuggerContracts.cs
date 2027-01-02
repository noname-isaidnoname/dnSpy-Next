// New debugger parity contracts for dnSpy Next.
// GPLv3 — adapted from dnSpy baseline concepts (dnSpy.Debugger) and the Debug Adapter Protocol.

using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace DnSpy.Extensions;

/// <summary>Categories used to filter debugger output in the Debugger window.</summary>
public enum DebugOutputCategory
{
	ProgramStdout,
	ProgramStderr,
	Debugger,
	Module,
	Thread,
	Process,
	Exception,
	ModuleLoad,
	ModuleUnload,
	ThreadExit,
	ProcessExit,
	StepFilter,
	MDA,
}

/// <summary>One categorized line/chunk of debugger output.</summary>
public sealed record DebugOutputEvent(string Text, DebugOutputCategory Category);

/// <summary>How the conditional expression of a breakpoint is evaluated.</summary>
public enum DapBreakpointConditionKind
{
	/// <summary>Stop when the expression evaluates to true (dnSpy baseline <c>Is true</c>).</summary>
	IsTrue,
	/// <summary>Stop when the expression value differs from its value at the previous hit (dnSpy baseline <c>When changed</c>).</summary>
	WhenChanged,
}

/// <summary>Break-at options from the Debug Program dialog (baseline <c>CorDebugStartDebuggingOptions.BreakKind</c>).</summary>
public enum DapBreakAtKind
{
	DontBreak,
	CreateProcess,
	EntryPoint,
	ModuleCctorOrEntryPoint,
}

/// <summary>One source breakpoint, including condition/filter/hit count/tracepoint options.</summary>
/// <param name="Line">1-based source line.</param>
/// <param name="Condition">Conditional expression (for <see cref="ConditionKind"/>).</param>
/// <param name="HitCondition">DAP-formatted hit count (<c>N</c>, <c>&gt;= N</c>, <c>% N</c>).</param>
/// <param name="LogMessage">Tracepoint message with <c>{expr}</c> interpolation.</param>
/// <param name="Enabled">Whether the breakpoint is active.</param>
/// <param name="Filter">dnSpy filter expression (<c>MachineName</c>, <c>ProcessId</c>, <c>ProcessName</c>, <c>ThreadId</c>, <c>ThreadName</c>).</param>
/// <param name="ConditionKind">Whether the condition stops when true or when the value changes.</param>
/// <param name="ContinueOnHit">When a tracepoint is enabled, true logs and continues; false logs and stops.</param>
public sealed record DapBreakpointSpec(
	int Line,
	string? Condition = null,
	string? HitCondition = null,
	string? LogMessage = null,
	bool Enabled = true,
	string? Filter = null,
	DapBreakpointConditionKind ConditionKind = DapBreakpointConditionKind.IsTrue,
	bool ContinueOnHit = true,
	string? Labels = null,
	bool IsTemporary = false)
{
	public bool IsTracepoint => !string.IsNullOrWhiteSpace(LogMessage);

	/// <summary>Comma/space separated labels shown in the Breakpoints window and exported with saved breakpoints.</summary>
	public IReadOnlyList<string> LabelList => string.IsNullOrWhiteSpace(Labels)
		? Array.Empty<string>()
		: Labels!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>One DAP function breakpoint (setFunctionBreakpoints). netcoredbg supports function breakpoints natively.</summary>
public sealed record DapFunctionBreakpointSpec(
	string Name,
	bool Enabled = true,
	string? Condition = null,
	string? HitCondition = null,
	string? Labels = null);

/// <summary>Function breakpoint support layered on top of the DAP debugger service (netcoredbg advertises supportsFunctionBreakpoints).</summary>
public interface IDapFunctionBreakpointService
{
	Task<IReadOnlyList<DebugBreakpointInfo>> SetFunctionBreakpointsAsync(
		IReadOnlyList<DapFunctionBreakpointSpec> breakpoints,
		CancellationToken cancellationToken = default);
}

/// <summary>Hit-count reset API (baseline Breakpoints window Reset Hit Count).</summary>
public interface IDapHitCountResetService
{
	/// <summary>Resets client-side hit counts for a file (or every file when null) and optional line.</summary>
	void ResetHitCounts(string? filePath = null, int? line = null);
}

/// <summary>DAP setExpression support (edit a watch result when the adapter advertises supportsSetExpression).</summary>
public interface IDapExpressionDebuggerService
{
	Task<DebugSetVariableResult> SetExpressionAsync(
		int frameId,
		string expression,
		string value,
		CancellationToken cancellationToken = default);
}

/// <summary>Real DAP module load notification (from module events) for module breakpoints.</summary>
public interface IDapModuleLoadEventService
{
	event EventHandler<DebuggerModuleInfo>? ModuleLoaded;
}

/// <summary>Creates independent DAP debugger sessions so one netcoredbg process can be used per debuggee.</summary>
public interface IMultiProcessDebuggerExtension
{
	IDapDebuggerService CreateDebugSession();
	/// <summary>Creates a debug session for a specific engine id (defaults to the standard session).</summary>
	IDapDebuggerService CreateDebugSession(string engineId) => CreateDebugSession();
}

/// <summary>
/// Full attach request carrying the engine/agent metadata detected by the Attach to Process
/// dialog or --attach routing (engine, Mono/Unity agent address/port, suspended state and Mono
/// executable). Kept separate from <see cref="IDapDebuggerService.AttachAsync(int)"/> so existing
/// services and fakes stay source-compatible.
/// </summary>
public sealed record DebuggerAttachRequest(
	int ProcessId,
	string? EngineId = null,
	string? ConnectionAddress = null,
	int? ConnectionPort = null,
	bool ProcessIsSuspended = false,
	string? MonoExecutablePath = null);

/// <summary>Debugger service able to attach using the full <see cref="DebuggerAttachRequest"/> metadata.</summary>
public interface IDapAttachRequestService
{
	Task<DebugSessionInfo> AttachAsync(DebuggerAttachRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Engine-level module breakpoints (pause on load / module entry function breakpoints).</summary>
public interface IDapModuleBreakpointService
{
	Task SetModuleBreakpointsAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default);
}

/// <summary>Engine-level "Reload All Method Bodies" operation (baseline ModuleDefDocument.UpdateMemory).</summary>
public interface IDapReloadAllMethodBodiesService
{
	/// <summary>
	/// Reloads all method bodies for <paramref name="modulePath"/> (or every loaded module when null)
	/// from the live debuggee where the engine can read them, or re-applies all pending EnC edits
	/// where the engine is an edit-and-continue engine. Returns an honest unsupported result when
	/// the engine cannot perform the operation.
	/// </summary>
	Task<DebugEngineOperationResult> ReloadAllMethodBodiesAsync(string? modulePath = null, CancellationToken cancellationToken = default);
}

/// <summary>Map of source file path to breakpoint specs in a shared configuration snapshot.</summary>
public sealed record DebuggerCodeBreakpointSet(string FilePath, IReadOnlyList<DapBreakpointSpec> Breakpoints);

/// <summary>Snapshot of the shared multi-process debugger configuration.</summary>
public sealed record DebuggerConfigurationSnapshot(
	IReadOnlyList<DebuggerCodeBreakpointSet> CodeBreakpoints,
	IReadOnlyList<DapFunctionBreakpointSpec> FunctionBreakpoints,
	IReadOnlyList<DapModuleBreakpointSpec> ModuleBreakpoints,
	DapExceptionSettings? ExceptionSettings);

/// <summary>Engine/session service that accepts the shared multi-process configuration hub.</summary>
public interface IDebuggerConfigurationHubAttacher
{
	void AttachConfigurationHub(DebuggerConfigurationHub hub);
}

/// <summary>Receives configuration broadcast by <see cref="DebuggerConfigurationHub"/>.</summary>
public interface IDebuggerConfigurationTarget
{
	Task ApplyCodeBreakpointsFromHubAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default);
	Task ApplyFunctionBreakpointsFromHubAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default);
	Task ApplyModuleBreakpointsFromHubAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default);
	Task ApplyExceptionSettingsFromHubAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default);

	/// <summary>Imports persisted hub state synchronously before a session starts (no I/O).</summary>
	void ImportConfigurationSnapshot(DebuggerConfigurationSnapshot snapshot);
}

/// <summary>
/// Shared multi-process debugger configuration. Breakpoints, function breakpoints, module
/// breakpoints and exception settings are global across every process/session created by one
/// Debugger extension, matching the baseline multi-process debugging promise; edits made in one
/// process propagate to every live engine and are applied to newly launched/attached engines.
/// </summary>
public sealed class DebuggerConfigurationHub
{
	private readonly object _gate = new();
	private readonly List<IDebuggerConfigurationTarget> _targets = new();
	private readonly Dictionary<string, List<DapBreakpointSpec>> _codeBreakpoints = new(StringComparer.Ordinal);
	private List<DapFunctionBreakpointSpec> _functionBreakpoints = new();
	private List<DapModuleBreakpointSpec> _moduleBreakpoints = new();
	private DapExceptionSettings? _exceptionSettings;

	public DebuggerConfigurationSnapshot Snapshot
	{
		get
		{
			lock (_gate)
				return SnapshotLocked();
		}
	}

	private DebuggerConfigurationSnapshot SnapshotLocked()
	{
		var code = _codeBreakpoints.Select(pair => new DebuggerCodeBreakpointSet(pair.Key, pair.Value.ToList())).ToList();
		return new DebuggerConfigurationSnapshot(
			code,
			_functionBreakpoints.ToList(),
			_moduleBreakpoints.ToList(),
			_exceptionSettings);
	}

	private static string NormalizeFile(string filePath)
	{
		if (string.IsNullOrWhiteSpace(filePath))
			return "";
		try { return Path.GetFullPath(filePath); }
		catch { return filePath; }
	}

	public void Register(IDebuggerConfigurationTarget target)
	{
		ArgumentNullException.ThrowIfNull(target);
		DebuggerConfigurationSnapshot snapshot;
		lock (_gate)
		{
			if (!_targets.Contains(target))
				_targets.Add(target);
			snapshot = SnapshotLocked();
		}
		try
		{
			target.ImportConfigurationSnapshot(snapshot);
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine("Debugger configuration import failed: " + ex);
		}
	}

	public void Unregister(IDebuggerConfigurationTarget target)
	{
		lock (_gate)
			_targets.Remove(target);
	}

	public async Task PublishCodeBreakpointsAsync(IDebuggerConfigurationTarget? origin, string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		string key = NormalizeFile(filePath);
		var specs = breakpoints?.ToList() ?? new List<DapBreakpointSpec>();
		IDebuggerConfigurationTarget[] targets;
		lock (_gate)
		{
			_codeBreakpoints[key] = specs;
			targets = _targets.Where(t => !ReferenceEquals(t, origin)).ToArray();
		}
		foreach (var target in targets)
			await target.ApplyCodeBreakpointsFromHubAsync(key, specs, cancellationToken).ConfigureAwait(false);
	}

	public async Task PublishFunctionBreakpointsAsync(IDebuggerConfigurationTarget? origin, IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		var specs = breakpoints?.ToList() ?? new List<DapFunctionBreakpointSpec>();
		IDebuggerConfigurationTarget[] targets;
		lock (_gate)
		{
			_functionBreakpoints = specs;
			targets = _targets.Where(t => !ReferenceEquals(t, origin)).ToArray();
		}
		foreach (var target in targets)
			await target.ApplyFunctionBreakpointsFromHubAsync(specs, cancellationToken).ConfigureAwait(false);
	}

	public async Task PublishModuleBreakpointsAsync(IDebuggerConfigurationTarget? origin, IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		var specs = breakpoints?.ToList() ?? new List<DapModuleBreakpointSpec>();
		IDebuggerConfigurationTarget[] targets;
		lock (_gate)
		{
			_moduleBreakpoints = specs;
			targets = _targets.Where(t => !ReferenceEquals(t, origin)).ToArray();
		}
		foreach (var target in targets)
			await target.ApplyModuleBreakpointsFromHubAsync(specs, cancellationToken).ConfigureAwait(false);
	}

	public async Task PublishExceptionSettingsAsync(IDebuggerConfigurationTarget? origin, DapExceptionSettings settings, CancellationToken cancellationToken = default)
	{
		IDebuggerConfigurationTarget[] targets;
		lock (_gate)
		{
			_exceptionSettings = settings;
			targets = _targets.Where(t => !ReferenceEquals(t, origin)).ToArray();
		}
		foreach (var target in targets)
			await target.ApplyExceptionSettingsFromHubAsync(settings, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Applies the current hub configuration to one target (used when switching engines).</summary>
	public async Task ApplySnapshotAsync(IDebuggerConfigurationTarget target, CancellationToken cancellationToken = default)
	{
		var snapshot = Snapshot;
		foreach (var set in snapshot.CodeBreakpoints)
			await target.ApplyCodeBreakpointsFromHubAsync(set.FilePath, set.Breakpoints, cancellationToken).ConfigureAwait(false);
		if (snapshot.FunctionBreakpoints.Count > 0)
			await target.ApplyFunctionBreakpointsFromHubAsync(snapshot.FunctionBreakpoints, cancellationToken).ConfigureAwait(false);
		if (snapshot.ModuleBreakpoints.Count > 0)
			await target.ApplyModuleBreakpointsFromHubAsync(snapshot.ModuleBreakpoints, cancellationToken).ConfigureAwait(false);
		if (snapshot.ExceptionSettings is not null)
			await target.ApplyExceptionSettingsFromHubAsync(snapshot.ExceptionSettings, cancellationToken).ConfigureAwait(false);
	}
}

/// <summary>Context in which a breakpoint filter expression is evaluated.</summary>
public sealed record DapFilterContext(
	string MachineName,
	int ProcessId,
	string ProcessName,
	ulong ThreadId,
	string? ThreadName);

/// <summary>Result of evaluating a breakpoint filter expression.</summary>
public readonly record struct DapFilterResult(bool Success, bool Result, string? Error)
{
	public static DapFilterResult FromError(string error) => new(false, false, error);
}

/// <summary>
/// Validates and evaluates dnSpy baseline breakpoint filter expressions
/// (<c>ProcessId == 0x1234 &amp;&amp; ThreadName == "Main Thread"</c>), ported from the baseline
/// C# Roslyn filter evaluator (<c>DbgFilterExpressionEvaluatorImpl</c>, dnSpy, GPLv3) without a Roslyn
/// dependency. Supports boolean logic, comparisons, integer/string literals, parentheses, unary
/// <c>!</c>/<c>-</c>, arithmetic and common string members (<c>Length</c>, <c>Contains</c>,
/// <c>StartsWith</c>, <c>EndsWith</c>) over the five baseline variables. The netcoredbg DAP
/// adapter has no breakpoint filter support, so <see cref="DapDebuggerService"/> evaluates filters
/// client-side at each hit; invalid expressions behave like the baseline: the error is reported and
/// the breakpoint still stops.
/// </summary>
public static class DapBreakpointFilter
{
	public static IReadOnlyList<string> Variables { get; } = new[]
	{
		"MachineName", "ProcessId", "ProcessName", "ThreadId", "ThreadName",
	};

	public static string HelpText
	{
		get
		{
			const string nl = "\n";
			return "Example: ProcessId == 0x1234 && ThreadName == \"Main Thread\"" + nl + nl +
				"Variables that can be used:" + nl + nl +
				"MachineName" + nl +
				"ProcessId" + nl +
				"ProcessName" + nl +
				"ThreadId" + nl +
				"ThreadName" + nl + nl +
				"Filters are evaluated by dnSpy Next when a breakpoint is hit; the netcoredbg DAP adapter does not expose a native breakpoint filter field.";
		}
	}

	/// <summary>Returns null when <paramref name="expression"/> is a valid filter expression, otherwise an error message.</summary>
	public static string? Validate(string? expression)
	{
		string text = expression ?? string.Empty;
		if (string.IsNullOrWhiteSpace(text))
			return "Filter expression cannot be empty.";
		try
		{
			var parser = new Parser(text);
			var node = parser.Parse();
			var error = node.Check();
			return error;
		}
		catch (FilterParseException ex)
		{
			return ex.Message;
		}
	}

	/// <summary>Evaluates a filter expression.</summary>
	public static DapFilterResult Evaluate(string? expression, DapFilterContext context)
	{
		string? error = Validate(expression);
		if (error is not null)
			return DapFilterResult.FromError(error);
		try
		{
			var parser = new Parser(expression ?? string.Empty);
			var node = parser.Parse();
			object? value;
			try
			{
				value = node.Evaluate(context);
			}
			catch (FilterEvaluationException ex)
			{
				return DapFilterResult.FromError(ex.Message);
			}
			if (value is bool b)
				return new DapFilterResult(true, b, null);
			return DapFilterResult.FromError("The filter expression must return a boolean value.");
		}
		catch (FilterParseException ex)
		{
			return DapFilterResult.FromError(ex.Message);
		}
	}

	private sealed class FilterParseException : Exception
	{
		public FilterParseException(string message) : base(message) { }
	}

	private sealed class FilterEvaluationException : Exception
	{
		public FilterEvaluationException(string message) : base(message) { }
	}

	private enum TokenKind
	{
		End, Identifier, Number, String,
		True, False, Null,
		OrOr, AndAnd, Bang, EqEq, NotEq, Lt, Le, Gt, Ge,
		Plus, Minus, Star, Slash, Percent, Amp, Pipe, Caret,
		LParen, RParen, Dot, Comma,
	}

	private readonly record struct Token(TokenKind Kind, string Text, object? Value = null);

	private sealed class Lexer
	{
		private readonly string _text;
		private int _pos;

		public Lexer(string text) => _text = text;

		public Token Next()
		{
			while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
				_pos++;
			if (_pos >= _text.Length)
				return new Token(TokenKind.End, "");
			char c = _text[_pos];
			if (char.IsLetter(c) || c == '_')
			{
				int start = _pos++;
				while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_'))
					_pos++;
				string word = _text[start.._pos];
				return word switch
				{
					"true" => new Token(TokenKind.True, word, true),
					"false" => new Token(TokenKind.False, word, false),
					"null" => new Token(TokenKind.Null, word, null),
					_ => new Token(TokenKind.Identifier, word),
				};
			}
			if (char.IsDigit(c))
			{
				int start = _pos;
				if (c == '0' && _pos + 1 < _text.Length && (_text[_pos + 1] == 'x' || _text[_pos + 1] == 'X'))
				{
					_pos += 2;
					int digitsStart = _pos;
					while (_pos < _text.Length && Uri.IsHexDigit(_text[_pos]))
						_pos++;
					if (_pos == digitsStart)
						throw new FilterParseException($"Invalid hexadecimal literal at position {start}.");
					string hex = _text[digitsStart.._pos].Replace("_", "", StringComparison.Ordinal);
					if (!ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out ulong unsignedValue))
						throw new FilterParseException($"Hexadecimal literal '{_text[start.._pos]}' is too large.");
					return new Token(TokenKind.Number, _text[start.._pos], unsignedValue <= long.MaxValue ? (object)(long)unsignedValue : unsignedValue);
				}
				while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '_'))
					_pos++;
				if (_pos < _text.Length && _text[_pos] == '.' && _pos + 1 < _text.Length && char.IsDigit(_text[_pos + 1]))
				{
					_pos++;
					while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '_'))
						_pos++;
					string raw = _text[start.._pos].Replace("_", "", StringComparison.Ordinal);
					if (!double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d))
						throw new FilterParseException($"Invalid number '{_text[start.._pos]}'.");
					return new Token(TokenKind.Number, _text[start.._pos], d);
				}
				string number = _text[start.._pos].Replace("_", "", StringComparison.Ordinal);
				if (!long.TryParse(number, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long integer))
					throw new FilterParseException($"Invalid number '{_text[start.._pos]}'.");
				return new Token(TokenKind.Number, _text[start.._pos], integer);
			}
			if (c == '"')
			{
				_pos++;
				var sb = new System.Text.StringBuilder();
				while (true)
				{
					if (_pos >= _text.Length)
						throw new FilterParseException("Unterminated string literal.");
					char ch = _text[_pos++];
					if (ch == '"')
						break;
					if (ch != '\\')
					{
						sb.Append(ch);
						continue;
					}
					if (_pos >= _text.Length)
						throw new FilterParseException("Unterminated escape sequence in string literal.");
					char esc = _text[_pos++];
					sb.Append(esc switch
					{
						'n' => '\n',
						'r' => '\r',
						't' => '\t',
						'\\' => '\\',
						'"' => '"',
						'0' => '\0',
						_ => esc,
					});
				}
				return new Token(TokenKind.String, sb.ToString(), sb.ToString());
			}
			_pos++;
			switch (c)
			{
				case '|' when Peek('|'): _pos++; return new Token(TokenKind.OrOr, "||");
				case '&' when Peek('&'): _pos++; return new Token(TokenKind.AndAnd, "&&");
				case '=' when Peek('='): _pos++; return new Token(TokenKind.EqEq, "==");
				case '!' when Peek('='): _pos++; return new Token(TokenKind.NotEq, "!=");
				case '<' when Peek('='): _pos++; return new Token(TokenKind.Le, "<=");
				case '>' when Peek('='): _pos++; return new Token(TokenKind.Ge, ">=");
				case '!': return new Token(TokenKind.Bang, "!");
				case '<': return new Token(TokenKind.Lt, "<");
				case '>': return new Token(TokenKind.Gt, ">");
				case '+': return new Token(TokenKind.Plus, "+");
				case '-': return new Token(TokenKind.Minus, "-");
				case '*': return new Token(TokenKind.Star, "*");
				case '/': return new Token(TokenKind.Slash, "/");
				case '%': return new Token(TokenKind.Percent, "%");
				case '&': return new Token(TokenKind.Amp, "&");
				case '|': return new Token(TokenKind.Pipe, "|");
				case '^': return new Token(TokenKind.Caret, "^");
				case '(': return new Token(TokenKind.LParen, "(");
				case ')': return new Token(TokenKind.RParen, ")");
				case '.': return new Token(TokenKind.Dot, ".");
				case ',': return new Token(TokenKind.Comma, ",");
				default:
					throw new FilterParseException($"Unexpected character '{c}' at position {_pos - 1}.");
			}
		}

		private bool Peek(char c) => _pos < _text.Length && _text[_pos] == c;
	}

	private abstract class Node
	{
		public abstract object? Evaluate(DapFilterContext context);
		public abstract string? Check();
		protected static string? CheckNode(Node node) => node.Check();
	}

	private sealed class LiteralNode : Node
	{
		private readonly object? _value;
		public LiteralNode(object? value) => _value = value;
		public override object? Evaluate(DapFilterContext context) => _value;
		public override string? Check() => null;
	}

	private sealed class VariableNode : Node
	{
		private readonly string _name;
		public VariableNode(string name) => _name = name;

		public override string? Check()
		{
			if (Variables.Contains(_name, StringComparer.Ordinal))
				return null;
			return $"Unknown filter variable '{_name}'. Valid variables: {string.Join(", ", Variables)}.";
		}

		public override object? Evaluate(DapFilterContext context) => _name switch
		{
			"MachineName" => context.MachineName,
			"ProcessId" => (long)context.ProcessId,
			"ProcessName" => context.ProcessName,
			"ThreadId" => context.ThreadId,
			"ThreadName" => context.ThreadName,
			_ => throw new FilterEvaluationException($"Unknown filter variable '{_name}'."),
		};
	}

	private sealed class UnaryNode : Node
	{
		private readonly TokenKind _op;
		private readonly Node _operand;
		public UnaryNode(TokenKind op, Node operand) { _op = op; _operand = operand; }
		public override string? Check() => _operand.Check();
		public override object? Evaluate(DapFilterContext context)
		{
			object? value = _operand.Evaluate(context);
			return _op switch
			{
				TokenKind.Bang => !ToBool(value),
				TokenKind.Minus => Negate(value),
				TokenKind.Plus => value,
				_ => throw new FilterEvaluationException("Unsupported unary operator."),
			};
		}
	}

	private sealed class BinaryNode : Node
	{
		private readonly TokenKind _op;
		private readonly Node _left;
		private readonly Node _right;
		public BinaryNode(TokenKind op, Node left, Node right) { _op = op; _left = left; _right = right; }

		public override string? Check()
		{
			string? leftError = _left.Check();
			if (leftError is not null)
				return leftError;
			string? rightError = _right.Check();
			return rightError;
		}

		public override object? Evaluate(DapFilterContext context)
		{
			if (_op == TokenKind.AndAnd)
			{
				if (!ToBool(_left.Evaluate(context)))
					return false;
				return ToBool(_right.Evaluate(context));
			}
			if (_op == TokenKind.OrOr)
			{
				if (ToBool(_left.Evaluate(context)))
					return true;
				return ToBool(_right.Evaluate(context));
			}
			object? left = _left.Evaluate(context);
			object? right = _right.Evaluate(context);
			switch (_op)
			{
				case TokenKind.EqEq: return AreEqual(left, right);
				case TokenKind.NotEq: return !AreEqual(left, right);
				case TokenKind.Lt: return Compare(left, right) < 0;
				case TokenKind.Le: return Compare(left, right) <= 0;
				case TokenKind.Gt: return Compare(left, right) > 0;
				case TokenKind.Ge: return Compare(left, right) >= 0;
				case TokenKind.Plus:
					if (left is string ls && right is string rs)
						return ls + rs;
					return Arithmetic(_op, left, right);
				case TokenKind.Minus: return Arithmetic(_op, left, right);
				case TokenKind.Star: return Arithmetic(_op, left, right);
				case TokenKind.Slash: return Arithmetic(_op, left, right);
				case TokenKind.Percent: return Arithmetic(_op, left, right);
				case TokenKind.Amp: return Bitwise(left, right, (a, b) => a & b);
				case TokenKind.Pipe: return Bitwise(left, right, (a, b) => a | b);
				case TokenKind.Caret: return Bitwise(left, right, (a, b) => a ^ b);
				default: throw new FilterEvaluationException("Unsupported binary operator.");
			}
		}
	}

	private sealed class MemberNode : Node
	{
		private readonly Node _target;
		private readonly string _member;
		private readonly List<Node>? _arguments;
		public MemberNode(Node target, string member, List<Node>? arguments) { _target = target; _member = member; _arguments = arguments; }

		public override string? Check()
		{
			string? error = _target.Check();
			if (error is not null)
				return error;
			if (_arguments is null)
			{
				if (_member is not ("Length" or "ToUpper" or "ToLower"))
					return $"Unknown member '{_member}'.";
				return null;
			}
			if (_arguments.Count != 1)
				return $"Method '{_member}' expects one argument.";
			foreach (var arg in _arguments)
			{
				error = arg.Check();
				if (error is not null)
					return error;
			}
			if (_member is not ("Contains" or "StartsWith" or "EndsWith"))
				return $"Unknown method '{_member}'.";
			return null;
		}

		public override object? Evaluate(DapFilterContext context)
		{
			object? target = _target.Evaluate(context);
			if (target is null)
				throw new FilterEvaluationException($"Cannot access '{_member}' on null.");
			if (_arguments is null)
			{
				if (target is string s)
				{
					return _member switch
					{
						"Length" => (long)s.Length,
						"ToUpper" => s.ToUpperInvariant(),
						"ToLower" => s.ToLowerInvariant(),
						_ => throw new FilterEvaluationException($"Unknown member '{_member}'."),
					};
				}
				throw new FilterEvaluationException($"Member '{_member}' is only supported on strings.");
			}
			if (target is string str)
			{
				object? arg = _arguments[0].Evaluate(context);
				if (arg is not string text)
					throw new FilterEvaluationException($"Method '{_member}' requires a string argument.");
				return _member switch
				{
					"Contains" => str.Contains(text, StringComparison.Ordinal),
					"StartsWith" => str.StartsWith(text, StringComparison.Ordinal),
					"EndsWith" => str.EndsWith(text, StringComparison.Ordinal),
					_ => throw new FilterEvaluationException($"Unknown method '{_member}'."),
				};
			}
			throw new FilterEvaluationException($"Method '{_member}' is only supported on strings.");
		}
	}

	private sealed class Parser
	{
		private readonly Lexer _lexer;
		private Token _current;

		public Parser(string text)
		{
			_lexer = new Lexer(text);
			_current = _lexer.Next();
		}

		public Node Parse()
		{
			if (_current.Kind == TokenKind.End)
				throw new FilterParseException("Filter expression cannot be empty.");
			var node = ParseOr();
			if (_current.Kind != TokenKind.End)
				throw new FilterParseException($"Unexpected token '{_current.Text}'.");
			return node;
		}

		private void Advance() => _current = _lexer.Next();

		private bool Accept(TokenKind kind)
		{
			if (_current.Kind != kind)
				return false;
			Advance();
			return true;
		}

		private void Expect(TokenKind kind, string description)
		{
			if (_current.Kind != kind)
				throw new FilterParseException($"Expected {description} but found '{_current.Text}'.");
			Advance();
		}

		private Node ParseOr()
		{
			var left = ParseAnd();
			while (_current.Kind == TokenKind.OrOr)
			{
				Advance();
				left = new BinaryNode(TokenKind.OrOr, left, ParseAnd());
			}
			return left;
		}

		private Node ParseAnd()
		{
			var left = ParseEquality();
			while (_current.Kind == TokenKind.AndAnd)
			{
				Advance();
				left = new BinaryNode(TokenKind.AndAnd, left, ParseEquality());
			}
			return left;
		}

		private Node ParseEquality()
		{
			var left = ParseRelational();
			while (_current.Kind is TokenKind.EqEq or TokenKind.NotEq)
			{
				var op = _current.Kind;
				Advance();
				left = new BinaryNode(op, left, ParseRelational());
			}
			return left;
		}

		private Node ParseRelational()
		{
			var left = ParseAdditive();
			while (_current.Kind is TokenKind.Lt or TokenKind.Le or TokenKind.Gt or TokenKind.Ge)
			{
				var op = _current.Kind;
				Advance();
				left = new BinaryNode(op, left, ParseAdditive());
			}
			return left;
		}

		private Node ParseAdditive()
		{
			var left = ParseMultiplicative();
			while (_current.Kind is TokenKind.Plus or TokenKind.Minus)
			{
				var op = _current.Kind;
				Advance();
				left = new BinaryNode(op, left, ParseMultiplicative());
			}
			return left;
		}

		private Node ParseMultiplicative()
		{
			var left = ParseUnary();
			while (_current.Kind is TokenKind.Star or TokenKind.Slash or TokenKind.Percent or TokenKind.Amp or TokenKind.Pipe or TokenKind.Caret)
			{
				var op = _current.Kind;
				Advance();
				left = new BinaryNode(op, left, ParseUnary());
			}
			return left;
		}

		private Node ParseUnary()
		{
			if (_current.Kind is TokenKind.Bang or TokenKind.Minus or TokenKind.Plus)
			{
				var op = _current.Kind;
				Advance();
				return new UnaryNode(op, ParseUnary());
			}
			return ParsePostfix();
		}

		private Node ParsePostfix()
		{
			var node = ParsePrimary();
			while (_current.Kind == TokenKind.Dot)
			{
				Advance();
				if (_current.Kind != TokenKind.Identifier)
					throw new FilterParseException("Expected member name after '.'.");
				string member = _current.Text;
				Advance();
				List<Node>? args = null;
				if (_current.Kind == TokenKind.LParen)
				{
					Advance();
					args = new List<Node>();
					if (_current.Kind != TokenKind.RParen)
					{
						args.Add(ParseOr());
						while (Accept(TokenKind.Comma))
							args.Add(ParseOr());
					}
					Expect(TokenKind.RParen, "')'");
				}
				node = new MemberNode(node, member, args);
			}
			return node;
		}

		private Node ParsePrimary()
		{
			switch (_current.Kind)
			{
				case TokenKind.Number:
				case TokenKind.String:
				{
					var literal = new LiteralNode(_current.Value);
					Advance();
					return literal;
				}
				case TokenKind.True:
				case TokenKind.False:
				{
					var literal = new LiteralNode(_current.Value);
					Advance();
					return literal;
				}
				case TokenKind.Null:
					Advance();
					return new LiteralNode(null);
				case TokenKind.Identifier:
				{
					var variable = new VariableNode(_current.Text);
					Advance();
					return variable;
				}
				case TokenKind.LParen:
					Advance();
					var inner = ParseOr();
					Expect(TokenKind.RParen, "')'");
					return inner;
				default:
					throw new FilterParseException($"Unexpected token '{_current.Text}'.");
			}
		}
	}

	private static bool ToBool(object? value)
	{
		if (value is bool b)
			return b;
		throw new FilterEvaluationException("The filter expression must be a boolean expression.");
	}

	private static object Negate(object? value)
	{
		return value switch
		{
			long l => -l,
			ulong ul => unchecked(-(long)ul),
			double d => -d,
			_ => throw new FilterEvaluationException("Unary '-' requires a numeric value."),
		};
	}

	private static bool AreEqual(object? left, object? right)
	{
		if (left is null || right is null)
			return left is null && right is null;
		if (left is string ls && right is string rs)
			return string.Equals(ls, rs, StringComparison.Ordinal);
		if (left is bool lb && right is bool rb)
			return lb == rb;
		if (IsNumeric(left) && IsNumeric(right))
			return ToDouble(left) == ToDouble(right);
		return left.Equals(right);
	}

	private static int Compare(object? left, object? right)
	{
		if (left is string ls && right is string rs)
			return string.CompareOrdinal(ls, rs);
		if (IsNumeric(left) && IsNumeric(right))
			return ToDouble(left).CompareTo(ToDouble(right));
		throw new FilterEvaluationException("Comparison requires two numbers or two strings.");
	}

	private static bool IsNumeric(object? value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

	private static double ToDouble(object? value) => value switch
	{
		long l => l,
		ulong ul => ul,
		int i => i,
		uint ui => ui,
		double d => d,
		float f => f,
		decimal m => (double)m,
		sbyte sb => sb,
		byte b => b,
		short s => s,
		ushort us => us,
		_ => throw new FilterEvaluationException("Expected a numeric value."),
	};

	private static object Arithmetic(TokenKind op, object? left, object? right)
	{
		if (left is double || right is double)
		{
			double a = ToDouble(left);
			double b = ToDouble(right);
			return op switch
			{
				TokenKind.Plus => a + b,
				TokenKind.Minus => a - b,
				TokenKind.Star => a * b,
				TokenKind.Slash => b == 0 ? throw new FilterEvaluationException("Division by zero.") : a / b,
				TokenKind.Percent => b == 0 ? throw new FilterEvaluationException("Division by zero.") : a % b,
				_ => throw new FilterEvaluationException("Unsupported operator."),
			};
		}
		long l = ToLong(left);
		long r = ToLong(right);
		return op switch
		{
			TokenKind.Plus => l + r,
			TokenKind.Minus => l - r,
			TokenKind.Star => l * r,
			TokenKind.Slash => r == 0 ? throw new FilterEvaluationException("Division by zero.") : l / r,
			TokenKind.Percent => r == 0 ? throw new FilterEvaluationException("Division by zero.") : l % r,
			_ => throw new FilterEvaluationException("Unsupported operator."),
		};
	}

	private static object Bitwise(object? left, object? right, Func<long, long, long> op) =>
		op(ToLong(left), ToLong(right));

	private static long ToLong(object? value) => value switch
	{
		long l => l,
		ulong ul => unchecked((long)ul),
		int i => i,
		uint ui => ui,
		short s => s,
		ushort us => us,
		sbyte sb => sb,
		byte b => b,
		double d => (long)d,
		float f => (long)f,
		decimal m => (long)m,
		_ => throw new FilterEvaluationException("Expected a numeric value."),
	};
}

public enum DapHitCountKind
{
	Equal,
	GreaterOrEqual,
	MultipleOf,
}

/// <summary>
/// Formats/parses the DAP <c>hitCondition</c> strings used by the breakpoint settings dialog.
/// The netcoredbg adapter ignores hitCondition, so <see cref="DapDebuggerService"/> also evaluates
/// the same format client-side while a debuggee is paused at the breakpoint.
/// </summary>
public static class DapHitCount
{
	public static string Format(DapHitCountKind kind, int count)
	{
		count = Math.Max(1, count);
		return kind switch
		{
			DapHitCountKind.Equal => count.ToString(CultureInfo.InvariantCulture),
			DapHitCountKind.GreaterOrEqual => ">= " + count.ToString(CultureInfo.InvariantCulture),
			DapHitCountKind.MultipleOf => "% " + count.ToString(CultureInfo.InvariantCulture),
			_ => count.ToString(CultureInfo.InvariantCulture),
		};
	}

	public static bool TryParse(string? text, out DapHitCountKind kind, out int count)
	{
		kind = DapHitCountKind.Equal;
		count = 0;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		string value = text.Trim();
		bool multiple = false;
		bool greaterOrEqual = false;
		if (value.StartsWith("%", StringComparison.Ordinal))
		{
			multiple = true;
			value = value[1..].Trim();
		}
		else if (value.StartsWith(">=", StringComparison.Ordinal))
		{
			greaterOrEqual = true;
			value = value[2..].Trim();
		}
		else if (value.StartsWith("==", StringComparison.Ordinal))
		{
			value = value[2..].Trim();
		}
		else if (value.StartsWith("=", StringComparison.Ordinal))
		{
			value = value[1..].Trim();
		}
		if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed <= 0)
			return false;
		kind = multiple ? DapHitCountKind.MultipleOf : greaterOrEqual ? DapHitCountKind.GreaterOrEqual : DapHitCountKind.Equal;
		count = parsed;
		return true;
	}

	/// <summary>Returns whether a breakpoint stop with the given 1-based hit count should stop.</summary>
	public static bool IsSatisfied(string? hitCondition, int hitCount)
	{
		if (hitCount < 1)
			hitCount = 1;
		if (string.IsNullOrWhiteSpace(hitCondition))
			return true;
		if (!TryParse(hitCondition, out var kind, out int count))
			return true;
		return kind switch
		{
			DapHitCountKind.Equal => hitCount == count,
			DapHitCountKind.GreaterOrEqual => hitCount >= count,
			DapHitCountKind.MultipleOf => hitCount % count == 0,
			_ => true,
		};
	}
}

/// <summary>Full launch options passed to the advanced DAP service.</summary>
/// <param name="ProgramPath">Executable or managed assembly to debug.</param>
/// <param name="Arguments">Command-line arguments.</param>
/// <param name="WorkingDirectory">Working directory (null = program folder).</param>
/// <param name="EnvironmentVariables">Environment variables merged into the debuggee environment.</param>
/// <param name="StopAtEntry">DAP <c>stopAtEntry</c>.</param>
/// <param name="DebugEngine">Selected baseline Debug engine display name (informational; netcoredbg handles .NET).</param>
/// <param name="RuntimeVersion">Selected Runtime Version (null/Autodetect or an installed runtime version).</param>
/// <param name="BreakAt">Break-at choice; <see cref="DapBreakAtKind.DontBreak"/> keeps <paramref name="StopAtEntry"/> false.</param>
/// <param name="UseHost">Baseline .NET page "Use host executable".</param>
/// <param name="HostPath">Baseline .NET host executable path.</param>
/// <param name="HostArguments">Baseline .NET host arguments (default <c>exec</c>).</param>
/// <param name="ConnectionTimeoutSeconds">Baseline .NET connection timeout in seconds.</param>
public sealed record DapLaunchRequest(
	string ProgramPath,
	string? Arguments = null,
	string? WorkingDirectory = null,
	IReadOnlyDictionary<string, string>? EnvironmentVariables = null,
	bool StopAtEntry = false,
	string? DebugEngine = null,
	string? RuntimeVersion = null,
	DapBreakAtKind BreakAt = DapBreakAtKind.DontBreak,
	bool UseHost = false,
	string? HostPath = null,
	string? HostArguments = null,
	int ConnectionTimeoutSeconds = 0,
	bool JustMyCode = false)
{
	/// <summary>True when the request asks the adapter to stop at entry (either directly or through Break at).</summary>
	public bool EffectiveStopAtEntry => StopAtEntry || BreakAt != DapBreakAtKind.DontBreak || BreakAt == DapBreakAtKind.CreateProcess;

	// Engine-specific connection and launch options (Mono/Unity soft debugger and CorDebug).
	public string? ConnectionAddress { get; init; }
	public int? ConnectionPort { get; init; }
	public bool ProcessIsSuspended { get; init; }
	public string? MonoExecutablePath { get; init; }
	public bool PropertyEvalAndFunctionCalls { get; init; } = true;
	public bool UseStringConversionFunction { get; init; } = true;
	public bool EnableManagedDebuggingAssistants { get; init; }
	public bool IgnoreBreakInstructions { get; init; }
	public bool AsyncDebugging { get; init; } = true;
	public bool StepOverPropertiesAndOperators { get; init; } = true;
	public bool SuppressJitOptimizationProgramModules { get; init; }
	public bool SuppressJitOptimizationSystemModules { get; init; }
	public bool UseMemoryModules { get; init; }
	public bool PreventManagedDebuggerDetection { get; init; } = true;
	public bool AntiIsDebuggerPresent { get; init; } = true;
	public bool AntiCheckRemoteDebuggerPresent { get; init; } = true;
	public bool AntiNtRaiseHardError { get; init; }
	public bool AntiCloseHandle { get; init; } = true;
	public bool BreakAllProcesses { get; init; } = true;
	public string EvaluatorLanguage { get; init; } = "C#";
}

/// <summary>One entry of the DAP <c>setExceptionBreakpoints.filterOptions</c> array.</summary>
public sealed record DapExceptionFilterOption(string FilterId, string? Condition = null);

/// <summary>Per-exception client-side module conditions (netcoredbg DAP cannot evaluate predicates).</summary>
public sealed record DapExceptionConditionSpec(
	string ExceptionType,
	bool BreakWhenThrown,
	IReadOnlyList<DebuggerExceptionCondition> Conditions,
	string? ExceptionModule = null);

/// <summary>DAP exception breakpoint configuration.</summary>
public sealed record DapExceptionSettings(
	IReadOnlyList<string> Filters,
	IReadOnlyList<DapExceptionFilterOption>? FilterOptions = null,
	IReadOnlyList<DapExceptionConditionSpec>? Conditions = null,
	bool IgnoreUnhandledExceptions = false)
{
	/// <summary>True when the "all" filter is enabled (break on every exception, caught or unhandled).</summary>
	public bool BreakOnAll => (Filters ?? Array.Empty<string>()).Any(f =>
		string.Equals(f, "all", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Engine-independent enforcement of <see cref="DapExceptionSettings"/> (baseline dnSpy
/// <c>ExceptionConditionsChecker</c> semantics): unhandled exceptions always stop unless
/// <see cref="DapExceptionSettings.IgnoreUnhandledExceptions"/> is set; caught/first-chance
/// exceptions stop when break-on-all is enabled or their type matches a filter/condition, after
/// all per-type module conditions pass.
/// </summary>
public static class DapExceptionSettingsMatcher
{
	public static bool ShouldBreak(
		DapExceptionSettings? settings,
		string? exceptionType,
		bool isUnhandled,
		string? thrownModuleName,
		string? exceptionDefiningModule = null,
		bool isUserUnhandled = false)
	{
		settings ??= new DapExceptionSettings(Array.Empty<string>());
		if (isUnhandled)
			return !settings.IgnoreUnhandledExceptions;

		string? type = string.IsNullOrWhiteSpace(exceptionType) ? null : exceptionType!.Trim();
		var filters = settings.Filters ?? Array.Empty<string>();
		var options = settings.FilterOptions ?? Array.Empty<DapExceptionFilterOption>();
		var conditionSpecs = settings.Conditions ?? Array.Empty<DapExceptionConditionSpec>();

		bool breakAll = settings.BreakOnAll;
		bool typeMatched = false;
		bool hasTypeFilters = false;
		bool userUnhandledFilter = false;

		foreach (string rawFilter in filters)
		{
			if (string.IsNullOrWhiteSpace(rawFilter))
				continue;
			string filter = rawFilter.Trim();
			if (string.Equals(filter, "all", StringComparison.OrdinalIgnoreCase))
				continue; // handled by breakAll
			if (string.Equals(filter, "unhandled", StringComparison.OrdinalIgnoreCase))
				continue; // unhandled exceptions are handled above
			if (string.Equals(filter, "user-unhandled", StringComparison.OrdinalIgnoreCase))
			{
				userUnhandledFilter = true;
				continue;
			}
			hasTypeFilters = true;
			if (TypeFilterMatches(filter, type))
				typeMatched = true;
		}

		foreach (var option in options)
		{
			if (option is null)
				continue;
			string filterId = (option.FilterId ?? "").Trim();
			string condition = (option.Condition ?? "").Trim();
			if (string.Equals(filterId, "all", StringComparison.OrdinalIgnoreCase) &&
				(string.IsNullOrEmpty(condition) || condition == "*"))
			{
				breakAll = true;
				continue;
			}
			if (string.Equals(filterId, "all", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(filterId, "unhandled", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(filterId, "user-unhandled", StringComparison.OrdinalIgnoreCase))
			{
				// DAP filterOptions shape used by netcoredbg: filterId "all" + condition "Full.Type.Name".
				if (!string.IsNullOrEmpty(condition))
				{
					hasTypeFilters = true;
					if (TypeFilterMatches(condition, type))
						typeMatched = true;
				}
				continue;
			}
			hasTypeFilters = true;
			if (TypeFilterMatches(filterId, type) || TypeFilterMatches(condition, type))
				typeMatched = true;
		}

		DapExceptionConditionSpec? conditionSpec = null;
		if (type is not null)
		{
			conditionSpec = conditionSpecs.FirstOrDefault(c => c is not null &&
				string.Equals((c.ExceptionType ?? "").Trim(), type, StringComparison.Ordinal));
			if (conditionSpec is null)
			{
				conditionSpec = conditionSpecs.FirstOrDefault(c => c is not null && c.BreakWhenThrown &&
					TypeFilterMatches((c.ExceptionType ?? "").Trim(), type));
			}
		}
		if (conditionSpec is not null && conditionSpec.BreakWhenThrown)
		{
			hasTypeFilters = true;
			if (conditionSpec.Conditions is { Count: > 0 })
			{
				if (!EvaluateExceptionConditions(conditionSpec.Conditions, thrownModuleName, exceptionDefiningModule,
					conditionSpec.ExceptionModule, type))
					return false;
			}
		}
		else if (conditionSpec is not null && !conditionSpec.BreakWhenThrown && !breakAll)
		{
			// Explicitly disabled per-type condition entry suppresses the stop for that type.
			if (typeMatched)
				typeMatched = false;
			return false;
		}

		if (breakAll)
			return true;
		if (userUnhandledFilter && (isUserUnhandled || typeMatched))
			return true;
		_ = hasTypeFilters;
		return typeMatched;
	}

	public static bool TypeFilterMatches(string? filter, string? typeName)
	{
		string pattern = (filter ?? "").Trim();
		if (pattern.Length == 0)
			return false;
		if (string.IsNullOrWhiteSpace(typeName))
			return false;
		string type = typeName!.Trim();
		if (pattern.Contains('*') || pattern.Contains('?'))
			return DapModuleBreakpointMatcher.IsMatch(pattern, type) || DapModuleBreakpointMatcher.IsMatch(pattern, type.Split('.').Last());
		if (string.Equals(pattern, type, StringComparison.OrdinalIgnoreCase))
			return true;
		// Baseline exception definitions use full names; accept a unique short name as a convenience.
		if (!pattern.Contains('.') && type.EndsWith("." + pattern, StringComparison.OrdinalIgnoreCase))
			return true;
		return false;
	}

	public static bool EvaluateExceptionConditions(
		IReadOnlyList<DebuggerExceptionCondition> conditions,
		string? thrownModuleName,
		string? exceptionDefiningModule,
		string? configuredExceptionModule,
		string? exceptionType)
	{
		if (conditions is null || conditions.Count == 0)
			return true;
		string moduleName = !string.IsNullOrWhiteSpace(thrownModuleName) ? thrownModuleName!
			: !string.IsNullOrWhiteSpace(exceptionDefiningModule) ? exceptionDefiningModule!
			: configuredExceptionModule ?? "";
		if (string.IsNullOrWhiteSpace(moduleName))
		{
			// The module could not be resolved: do not silently hide a real stop.
			return true;
		}
		static string NormalizeModule(string value)
		{
			string v = value.Trim();
			if (v.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				v = v[..^4];
			if (v.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
				v = v[..^4];
			return v;
		}
		string module = NormalizeModule(moduleName);
		foreach (var condition in conditions)
		{
			if (condition is null)
				continue;
			string expected = condition.ModuleName ?? "";
			bool match;
			if (expected.Contains('*') || expected.Contains('?'))
				match = DapModuleBreakpointMatcher.IsMatch(expected, module) ||
					DapModuleBreakpointMatcher.IsMatch(expected, moduleName);
			else
				match = string.Equals(NormalizeModule(expected), module, StringComparison.OrdinalIgnoreCase);
			switch (condition.Kind)
			{
				case DebuggerExceptionConditionKind.ModuleNameEquals:
					if (!match)
						return false;
					break;
				case DebuggerExceptionConditionKind.ModuleNameNotEquals:
					if (match)
						return false;
					break;
			}
		}
		_ = exceptionType;
		return true;
	}
}

public sealed record DebuggerExceptionFilter(string Filter, string Label);

/// <summary>Capabilities reported by the debug adapter during <c>initialize</c>.</summary>
public sealed record DebuggerAdapterCapabilities(
	bool SupportsConditionalBreakpoints = false,
	bool SupportsExceptionFilterOptions = false,
	bool SupportsLogPoints = false,
	bool SupportsFunctionBreakpoints = false,
	bool SupportsSetVariable = false,
	IReadOnlyList<DebuggerExceptionFilter>? ExceptionFilters = null)
{
	public IReadOnlyList<DebuggerExceptionFilter> ExceptionFilters { get; init; } =
		ExceptionFilters ?? Array.Empty<DebuggerExceptionFilter>();
	/// <summary>True when the adapter advertises DAP <c>supportsSetExpression</c>.</summary>
	public bool SupportsSetExpression { get; init; }
	/// <summary>True when the adapter advertises DAP <c>supportsSetVariable</c>.</summary>
	public bool SupportsTerminateRequest { get; init; }
	/// <summary>True when the adapter advertises DAP <c>supportsStepBack</c>.</summary>
	public bool SupportsStepBack { get; init; }
	/// <summary>True when the adapter advertises DAP <c>supportsExceptionInfoRequest</c>.</summary>
	public bool SupportsExceptionInfoRequest { get; init; }
	/// <summary>True when the adapter advertises DAP <c>supportsModulesRequest</c>.</summary>
	public bool SupportsModulesRequest { get; init; }
	/// <summary>True when the adapter advertises DAP <c>supportsReadMemoryRequest</c>.</summary>
	public bool SupportsReadMemoryRequest { get; init; }
	/// <summary>True when the adapter advertises DAP <c>supportsWriteMemoryRequest</c>.</summary>
	public bool SupportsWriteMemoryRequest { get; init; }
	/// <summary>True when the adapter advertises DAP <c>supportsDisassembleRequest</c>.</summary>
	public bool SupportsDisassembleRequest { get; init; }
	/// <summary>True when the adapter advertises DAP <c>supportsGotoTargetsRequest</c>.</summary>
	public bool SupportsGotoTargetsRequest { get; init; }
	/// <summary>True when the adapter advertises DAP <c>supportsRestartFrame</c>.</summary>
	public bool SupportsRestartFrame { get; init; }
	/// <summary>True when the adapter advertises an engine-level edit-and-continue operation.</summary>
	public bool SupportsEditAndContinue { get; init; }
	/// <summary>True when the adapter advertises an engine-level unwind-to-frame operation.</summary>
	public bool SupportsUnwindToFrame { get; init; }
	/// <summary>True when the adapter advertises <c>supportsFreezeThread</c> (custom DAP request <c>freezeThread</c>).</summary>
	public bool SupportsFreezeThread { get; init; }
	/// <summary>True when the adapter advertises <c>supportsThawThread</c> (custom DAP request <c>thawThread</c>).</summary>
	public bool SupportsThawThread { get; init; }
	/// <summary>True when the engine implements <see cref="IDapReloadAllMethodBodiesService"/> for the active session.</summary>
	public bool SupportsReloadAllMethodBodies { get; init; }
	/// <summary>True when the engine can create persistent object IDs for evaluated expressions.</summary>
	public bool SupportsObjectIds { get; init; }
}

/// <summary>Result of editing a variable through DAP <c>setVariable</c>.</summary>
public sealed record DebugSetVariableResult(bool Success, string? Value = null, string? Type = null, string? Error = null);

/// <summary>
/// Advanced DAP debugger capabilities layered on top of <see cref="IDapDebuggerService"/>:
/// breakpoint options, exception breakpoints, environment/cwd launch options, detach and structured
/// output categories. The legacy <see cref="IDapDebuggerService"/> API remains valid.
/// </summary>
public interface IAdvancedDapDebuggerService : IDapDebuggerService
{
	/// <summary>Fired with a category for every output/event chunk (stdout, stderr, modules, threads, process, exceptions, debugger).</summary>
	event EventHandler<DebugOutputEvent>? OutputEntryReceived;

	/// <summary>Capabilities reported by the last <c>initialize</c> response (empty before the first session).</summary>
	DebuggerAdapterCapabilities AdapterCapabilities { get; }

	/// <summary>Launch with arguments, working directory, environment variables and stop-at-entry.</summary>
	Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default);

	/// <summary>Sets (replaces) the breakpoints for a file including condition/hitCondition/logMessage/enabled state.</summary>
	Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsAsync(
		string filePath,
		IReadOnlyList<DapBreakpointSpec> breakpoints,
		CancellationToken cancellationToken = default);

	/// <summary>Configures exception breakpoints (buffered until a session starts, or sent immediately to a live session).</summary>
	Task SetExceptionBreakpointsAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default);

	/// <summary>Detaches from the current session using <c>disconnect</c> with <c>terminateDebuggee: false</c>.</summary>
	Task DetachAsync(CancellationToken cancellationToken = default);

	/// <summary>Sets a variable and returns the adapter's updated value/type or error message.</summary>
	Task<DebugSetVariableResult> SetVariableWithResultAsync(
		int variablesReference,
		string name,
		string value,
		CancellationToken cancellationToken = default);
}

/// <summary>Output chunk captured by the non-debug process launcher (Start Without Debugging).</summary>
public sealed record DebugProcessOutputEvent(string Text, DebugOutputCategory Category);

/// <summary>Launch request for the non-debug process launcher.</summary>
public sealed record DebugProcessLaunchRequest(
	string FilePath,
	string? Arguments = null,
	string? WorkingDirectory = null,
	IReadOnlyDictionary<string, string>? EnvironmentVariables = null);

/// <summary>Debugger extension with the full DAP service plus extended process-launch foundation.</summary>
public interface IExtendedDebuggerExtension : IFullDebuggerExtension
{
	/// <summary>Fired for stdout/stderr captured by <see cref="LaunchProcessAsync"/> with category information.</summary>
	event EventHandler<DebugProcessOutputEvent>? ProcessOutputReceived;

	/// <summary>Launches a process without debugging, honoring environment variables and working directory.</summary>
	Task<DebugSessionInfo> LaunchProcessAsync(DebugProcessLaunchRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Default visibility of debugger output categories.</summary>
public sealed record DebuggerOutputCategoryOptions(
	bool ShowProgramStdout = true,
	bool ShowProgramStderr = true,
	bool ShowDebuggerMessages = true,
	bool ShowModuleEvents = true,
	bool ShowThreadEvents = true,
	bool ShowProcessEvents = true,
	bool ShowExceptionEvents = true)
{
	/// <summary>Show module-load messages independently from module-unload messages (baseline Output logger).</summary>
	public bool ShowModuleLoadEvents { get; init; } = true;
	/// <summary>Show module-unload messages independently from module-load messages (baseline Output logger).</summary>
	public bool ShowModuleUnloadEvents { get; init; } = true;
	/// <summary>Show step-filtering messages emitted while stepping over filtered code.</summary>
	public bool ShowStepFilteringMessages { get; init; } = true;
	/// <summary>Show Managed Debugging Assistant (MDA) messages.</summary>
	public bool ShowMdaMessages { get; init; } = true;
	/// <summary>Show process exit messages.</summary>
	public bool ShowProcessExitEvents { get; init; } = true;
	/// <summary>Show thread exit messages.</summary>
	public bool ShowThreadExitEvents { get; init; } = true;
}

/// <summary>
/// Defaults for the Debugger window. The settings page can construct this record to apply user
/// preferences (stop-at-entry default and output category visibility).
/// </summary>
public sealed record DebuggerWindowOptions
{
	public DebuggerWindowOptions()
	{
	}

	public DebuggerWindowOptions(bool stopAtEntryDefault, DebuggerOutputCategoryOptions? outputCategories = null)
	{
		StopAtEntryDefault = stopAtEntryDefault;
		OutputCategories = outputCategories ?? new DebuggerOutputCategoryOptions();
	}

	/// <summary>Creates options from the baseline-style debugger settings record (enables value formatting/filtering).</summary>
	public DebuggerWindowOptions(DebuggerSettingsOptions settings, DebuggerOutputCategoryOptions? outputCategories = null)
	{
		Settings = settings ?? throw new ArgumentNullException(nameof(settings));
		OutputCategories = outputCategories ?? settings.OutputCategories ?? new DebuggerOutputCategoryOptions();
	}

	public bool StopAtEntryDefault { get; init; }
	public DebuggerOutputCategoryOptions OutputCategories { get; init; } = new();
	/// <summary>Baseline debugger settings; null keeps the legacy decimal debugger formatting.</summary>
	public DebuggerSettingsOptions? Settings { get; init; }
}

/// <summary>
/// Full baseline debugger settings model (adapted from dnSpy baseline
/// <c>DebuggerSettingsImpl.cs</c>/<c>DebuggerAppSettingsPage.cs</c>, GPLv3). Property names match the
/// baseline persisted names; the Settings page maps its <c>AppSettings</c> properties to this record
/// (use <see cref="DebuggerSettingsKeys"/> for the recommended AppSettings property names).
/// Defaults match the baseline.
/// </summary>
public sealed record DebuggerSettingsOptions
{
	// Display / value formatting.
	public bool UseHexadecimal { get; init; } = true;
	public bool UseDigitSeparators { get; init; }
	public bool SyntaxHighlight { get; init; } = true;
	public bool AutoOpenLocalsWindow { get; init; } = true;
	public bool FullString { get; init; }

	// Evaluation / launch behavior.
	public bool UseMemoryModules { get; init; }
	public bool PropertyEvalAndFunctionCalls { get; init; } = true;
	public bool UseStringConversionFunction { get; init; } = true;
	public bool PreventManagedDebuggerDetection { get; init; } = true;
	public bool AntiIsDebuggerPresent { get; init; } = true;
	public bool AntiCheckRemoteDebuggerPresent { get; init; } = true;
	public bool AntiNtRaiseHardError { get; init; }
	public bool AntiCloseHandle { get; init; } = true;
	public bool IgnoreBreakInstructions { get; init; }
	public bool BreakAllProcesses { get; init; } = true;
	public bool EnableManagedDebuggingAssistants { get; init; } = true;
	public bool EnableJustMyCodeDebugging { get; init; }
	public bool StepOverCodeInSystemModules { get; init; }
	public bool OnlyStepIntoCodeInPrimaryModule { get; init; }
	public bool ShowRawStructureOfObjects { get; init; }
	public bool SuppressJITOptimization_SystemModules { get; init; } = true;
	public bool SuppressJITOptimization_ProgramModules { get; init; } = true;
	public bool FocusActiveProcess { get; init; } = true;
	public bool FocusDebuggerWhenProcessBreaks { get; init; } = true;
	public bool ShowReturnValues { get; init; } = true;
	public bool RedirectGuiConsoleOutput { get; init; } = true;
	public bool AsyncDebugging { get; init; } = true;
	public bool StepOverPropertiesAndOperators { get; init; } = true;
	public bool IgnoreUnhandledExceptions { get; init; }

	// Variables / Locals window.
	public bool HighlightChangedVariables { get; init; } = true;
	public bool SortParameters { get; init; }
	public bool SortLocals { get; init; }
	public bool GroupParametersAndLocalsTogether { get; init; }
	public bool ShowCompilerGeneratedVariables { get; init; }
	public bool ShowDecompilerGeneratedVariables { get; init; } = true;
	public bool ShowOnlyPublicMembers { get; init; }
	public bool ShowRawLocals { get; init; }

	// Assembly explorer / member display (shared with decompiler-style debugger views).
	public bool HideCompilerGeneratedMembers { get; init; } = true;
	public bool RespectHideMemberAttributes { get; init; } = true;
	public bool HideDeprecatedError { get; init; }

	// Call Stack window display options (persisted with the other debugger settings).
	public bool CallStackShowModuleNames { get; init; } = true;
	public bool CallStackShowParameterTypes { get; init; } = true;
	public bool CallStackShowParameterNames { get; init; } = true;
	public bool CallStackShowParameterValues { get; init; } = true;
	public bool CallStackShowDeclaringType { get; init; } = true;
	public bool CallStackShowNamespace { get; init; } = true;
	public bool CallStackShowReturnType { get; init; } = true;
	public bool CallStackShowTokens { get; init; } = true;
	public bool CallStackShowIntrinsicKeywords { get; init; } = true;
	public bool CallStackShowFunctionOffset { get; init; } = true;
	public string CallStackLanguage { get; init; } = "C#";
	public string EvaluatorLanguage { get; init; } = "C#";
	public string RuntimeLanguage { get; init; } = ".NET";

	/// <summary>Default output category visibility used when creating <see cref="DebuggerWindowOptions"/>.</summary>
	public DebuggerOutputCategoryOptions OutputCategories { get; init; } = new();

	public static DebuggerSettingsOptions Default { get; } = new();
}

/// <summary>
/// Recommended <c>AppSettings</c> property names for persisting <see cref="DebuggerSettingsOptions"/>.
/// The existing settings keys <c>DebuggerStopAtEntryDefault</c> and <c>DebuggerLogSessionOutput</c>
/// remain unchanged.
/// </summary>
public static class DebuggerSettingsKeys
{
	public const string UseHexadecimal = "DebuggerUseHexadecimal";
	public const string UseDigitSeparators = "DebuggerUseDigitSeparators";
	public const string SyntaxHighlight = "DebuggerSyntaxHighlight";
	public const string AutoOpenLocalsWindow = "DebuggerAutoOpenLocalsWindow";
	public const string FullString = "DebuggerFullString";
	public const string UseMemoryModules = "DebuggerUseMemoryModules";
	public const string PropertyEvalAndFunctionCalls = "DebuggerPropertyEvalAndFunctionCalls";
	public const string UseStringConversionFunction = "DebuggerUseStringConversionFunction";
	public const string PreventManagedDebuggerDetection = "DebuggerPreventManagedDebuggerDetection";
	public const string AntiIsDebuggerPresent = "DebuggerAntiIsDebuggerPresent";
	public const string AntiCheckRemoteDebuggerPresent = "DebuggerAntiCheckRemoteDebuggerPresent";
	public const string AntiNtRaiseHardError = "DebuggerAntiNtRaiseHardError";
	public const string AntiCloseHandle = "DebuggerAntiCloseHandle";
	public const string IgnoreBreakInstructions = "DebuggerIgnoreBreakInstructions";
	public const string BreakAllProcesses = "DebuggerBreakAllProcesses";
	public const string EnableManagedDebuggingAssistants = "DebuggerEnableManagedDebuggingAssistants";
	public const string EnableJustMyCodeDebugging = "DebuggerEnableJustMyCodeDebugging";
	public const string StepOverCodeInSystemModules = "DebuggerStepOverCodeInSystemModules";
	public const string OnlyStepIntoCodeInPrimaryModule = "DebuggerOnlyStepIntoCodeInPrimaryModule";
	public const string ShowRawStructureOfObjects = "DebuggerShowRawStructureOfObjects";
	public const string SuppressJITOptimizationSystemModules = "DebuggerSuppressJITOptimizationSystemModules";
	public const string SuppressJITOptimizationProgramModules = "DebuggerSuppressJITOptimizationProgramModules";
	public const string FocusActiveProcess = "DebuggerFocusActiveProcess";
	public const string FocusDebuggerWhenProcessBreaks = "DebuggerFocusDebuggerWhenProcessBreaks";
	public const string ShowReturnValues = "DebuggerShowReturnValues";
	public const string RedirectGuiConsoleOutput = "DebuggerRedirectGuiConsoleOutput";
	public const string AsyncDebugging = "DebuggerAsyncDebugging";
	public const string StepOverPropertiesAndOperators = "DebuggerStepOverPropertiesAndOperators";
	public const string IgnoreUnhandledExceptions = "DebuggerIgnoreUnhandledExceptions";
	public const string HighlightChangedVariables = "DebuggerHighlightChangedVariables";
	public const string SortParameters = "DebuggerSortParameters";
	public const string SortLocals = "DebuggerSortLocals";
	public const string GroupParametersAndLocalsTogether = "DebuggerGroupParametersAndLocalsTogether";
	public const string ShowCompilerGeneratedVariables = "DebuggerShowCompilerGeneratedVariables";
	public const string ShowDecompilerGeneratedVariables = "DebuggerShowDecompilerGeneratedVariables";
	public const string ShowOnlyPublicMembers = "DebuggerShowOnlyPublicMembers";
	public const string ShowRawLocals = "DebuggerShowRawLocals";
	public const string HideCompilerGeneratedMembers = "DebuggerHideCompilerGeneratedMembers";
	public const string RespectHideMemberAttributes = "DebuggerRespectHideMemberAttributes";
	public const string HideDeprecatedError = "DebuggerHideDeprecatedError";
	public const string CallStackShowModuleNames = "DebuggerCallStackShowModuleNames";
	public const string CallStackShowParameterTypes = "DebuggerCallStackShowParameterTypes";
	public const string CallStackShowParameterNames = "DebuggerCallStackShowParameterNames";
	public const string CallStackShowParameterValues = "DebuggerCallStackShowParameterValues";
	public const string CallStackShowDeclaringType = "DebuggerCallStackShowDeclaringType";
	public const string CallStackShowNamespace = "DebuggerCallStackShowNamespace";
	public const string CallStackShowReturnType = "DebuggerCallStackShowReturnType";
	public const string CallStackShowTokens = "DebuggerCallStackShowTokens";
	public const string CallStackShowIntrinsicKeywords = "DebuggerCallStackShowIntrinsicKeywords";
	public const string CallStackShowFunctionOffset = "DebuggerCallStackShowFunctionOffset";
	public const string CallStackLanguage = "DebuggerCallStackLanguage";
}

/// <summary>
/// Formats primitive debugger values the way the baseline C# debugger does: integral values in
/// hexadecimal (<c>0x00000005</c>, optional <c>_</c> digit groups every 4 hex digits) unless
/// <see cref="DebuggerSettingsOptions.UseHexadecimal"/> is false, in which case decimal with
/// optional digit groups every 3 digits.
/// </summary>
public static class DebuggerValueFormatter
{
	public static string FormatValue(string? value, string? type, DebuggerSettingsOptions settings)
	{
		if (settings is null)
			return value ?? "";
		return FormatValue(value, type, settings.UseHexadecimal, settings.UseDigitSeparators);
	}

	public static string FormatValue(string? value, string? type, bool useHexadecimal, bool useDigitSeparators)
	{
		string text = value ?? "";
		if (text.Length == 0)
			return text;
		if (!TryGetIntegerWidth(type, out int hexDigits))
			return text;
		if (!TryParseInteger(text, out long signedValue, out ulong unsignedValue))
			return text;
		if (useHexadecimal)
		{
			string hex = hexDigits switch
			{
				2 => unchecked((byte)signedValue).ToString("X2", System.Globalization.CultureInfo.InvariantCulture),
				4 => unchecked((ushort)signedValue).ToString("X4", System.Globalization.CultureInfo.InvariantCulture),
				8 => unchecked((uint)signedValue).ToString("X8", System.Globalization.CultureInfo.InvariantCulture),
				_ => unsignedValue.ToString("X16", System.Globalization.CultureInfo.InvariantCulture),
			};
			return FormatNumber(useDigitSeparators, "0x", hex, 4);
		}
		string decimalText = (signedValue < 0 ? "-" : "") + (signedValue < 0 ? (ulong)(-(signedValue + 1)) + 1 : (ulong)signedValue).ToString(System.Globalization.CultureInfo.InvariantCulture);
		return FormatNumber(useDigitSeparators, "", decimalText, 3);
	}

	private static string FormatNumber(bool digitSeparators, string prefix, string number, int groupSize)
	{
		if (digitSeparators && number.Length > groupSize)
		{
			var sb = new System.Text.StringBuilder(number.Length + number.Length / groupSize + 2);
			for (int i = 0; i < number.Length; i++)
			{
				int remaining = number.Length - i;
				if (i != 0 && remaining % groupSize == 0 && number[i - 1] != '-')
					sb.Append('_');
				sb.Append(number[i]);
			}
			number = sb.ToString();
		}
		return prefix + number;
	}

	private static bool TryGetIntegerWidth(string? type, out int hexDigits)
	{
		hexDigits = 0;
		if (string.IsNullOrWhiteSpace(type))
			return false;
		string t = type!.Trim();
		if (t.StartsWith("System.", StringComparison.Ordinal))
			t = t["System.".Length..];
		switch (t)
		{
			case "SByte":
			case "sbyte":
				hexDigits = 2;
				return true;
			case "Byte":
			case "byte":
				hexDigits = 2;
				return true;
			case "Int16":
			case "short":
			case "UInt16":
			case "ushort":
			case "Char":
			case "char":
				hexDigits = 4;
				return true;
			case "Int32":
			case "int":
			case "UInt32":
			case "uint":
				hexDigits = 8;
				return true;
			case "Int64":
			case "long":
			case "UInt64":
			case "ulong":
			case "IntPtr":
			case "UIntPtr":
			case "nint":
			case "nuint":
				hexDigits = 16;
				return true;
			default:
				return false;
		}
	}

	private static bool TryParseInteger(string text, out long signed, out ulong unsigned)
	{
		signed = 0;
		unsigned = 0;
		string trimmed = text.Trim();
		if (trimmed.Length == 0)
			return false;
		bool negative = trimmed[0] == '-';
		string body = negative ? trimmed[1..] : trimmed;
		if (body.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			string hex = body[2..].Replace("_", "", StringComparison.Ordinal);
			if (hex.Length == 0 || !ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out unsigned))
				return false;
			signed = unchecked((long)unsigned);
			if (negative)
				signed = -signed;
			return true;
		}
		if (!ulong.TryParse(body.Replace("_", "", StringComparison.Ordinal), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out unsigned))
			return false;
		if (negative)
		{
			if (unsigned > (ulong)long.MaxValue + 1)
				return false;
			signed = unsigned == (ulong)long.MaxValue + 1 ? long.MinValue : -(long)unsigned;
		}
		else
		{
			signed = unchecked((long)unsigned);
		}
		return true;
	}
}

/// <summary>One loaded debugger module, collected from DAP <c>module</c> events.</summary>
public sealed record DebuggerModuleInfo(
	string Id,
	string Name,
	string Path,
	string? SymbolStatus = null,
	bool? IsOptimized = null,
	bool? IsUserCode = null,
	string? Version = null,
	ulong? Address = null,
	ulong? Size = null,
	bool? IsDynamic = null,
	bool? IsInMemory = null,
	int? LoadOrder = null,
	string? AppDomainName = null,
	string? ProcessName = null,
	int ProcessId = 0);

/// <summary>
/// Module list support layered on top of <see cref="IAdvancedDapDebuggerService"/>. netcoredbg
/// rejects the DAP <c>modules</c> request with E_NOTIMPL (0x80004001) but emits <c>module</c>
/// events with id/name/path/symbolStatus for every loaded/unloaded module, so the service tracks
/// them from events.
/// </summary>
public interface IDapModuleDebuggerService
{
	IReadOnlyList<DebuggerModuleInfo> Modules { get; }
	event EventHandler? ModulesChanged;
}

/// <summary>Detailed process information for the Attach to Process window (Linux /proc best effort).</summary>
public sealed record DebuggerProcessDetails(
	ProcessSummary Summary,
	string? Title = null,
	string? Architecture = null,
	string? FileName = null)
{
	/// <summary>True when the process looks like a Unity player/editor (Mono soft debugger target).</summary>
	public bool IsUnity { get; init; }
	/// <summary>True when the process hosts the Mono runtime (Mono soft debugger target).</summary>
	public bool IsMono { get; init; }
	/// <summary>Detected debugger engine id (for example <c>Unity</c>, <c>Unity Connect</c>, <c>.NET</c>).</summary>
	public string? DetectedEngineId { get; init; }
	/// <summary>Debugger agent address/port parsed from the command line or Unity default, when known.</summary>
	public string? DebuggerAgentAddress { get; init; }
	public int? DebuggerAgentPort { get; init; }
	public int Id => Summary.Id;
	public string Name => Summary.Name;
	public string? CommandLine => Summary.CommandLine;
	public bool IsDotNet => Summary.IsDotNet;
	public string? RuntimeVersion => Summary.RuntimeVersion;
}

/// <summary>Extended debugger extension surface providing Attach-to-Process details.</summary>
public interface IDebuggerProcessDetailsProvider
{
	IReadOnlyList<DebuggerProcessDetails> GetProcessDetails();
}

/// <summary>
/// Default .NET exception type names shown in the Exception Settings pane.
/// Names are adapted from the baseline dnSpy <c>DotNet.ex.xml</c> exception definitions
/// (dnSpy, GPLv3); the baseline MDA definitions are not included because they are not CLR exception types.
/// </summary>
public static class DebuggerDefaultExceptionTypes
{
	public static IReadOnlyList<string> All { get; } = new[]
	{
		"Microsoft.JScript.JScriptException",
		"System.AccessViolationException",
		"System.AggregateException",
		"System.AppDomainUnloadedException",
		"System.ApplicationException",
		"System.ArgumentException",
		"System.ArgumentNullException",
		"System.ArgumentOutOfRangeException",
		"System.ArithmeticException",
		"System.ArrayTypeMismatchException",
		"System.BadImageFormatException",
		"System.CannotUnloadAppDomainException",
		"System.Collections.Generic.KeyNotFoundException",
		"System.ComponentModel.Composition.ChangeRejectedException",
		"System.ComponentModel.Composition.CompositionContractMismatchException",
		"System.ComponentModel.Composition.CompositionException",
		"System.ComponentModel.Composition.ImportCardinalityMismatchException",
		"System.ComponentModel.Composition.Primitives.ComposablePartException",
		"System.ComponentModel.DataAnnotations.ValidationException",
		"System.ComponentModel.Design.CheckoutException",
		"System.ComponentModel.Design.ExceptionCollection",
		"System.ComponentModel.Design.Serialization.CodeDomSerializerException",
		"System.ComponentModel.InvalidEnumArgumentException",
		"System.ComponentModel.LicenseException",
		"System.ComponentModel.WarningException",
		"System.ComponentModel.Win32Exception",
		"System.Configuration.ConfigurationErrorsException",
		"System.Configuration.ConfigurationException",
		"System.Configuration.Install.InstallException",
		"System.Configuration.Provider.ProviderException",
		"System.Configuration.SettingsPropertyCannotBeSetForAnonymousUserException",
		"System.Configuration.SettingsPropertyIsReadOnlyException",
		"System.Configuration.SettingsPropertyNotFoundException",
		"System.Configuration.SettingsPropertyWrongTypeException",
		"System.ContextMarshalException",
		"System.Data.Common.DbException",
		"System.Data.ConstraintException",
		"System.Data.DataException",
		"System.Data.DBConcurrencyException",
		"System.Data.DeletedRowInaccessibleException",
		"System.Data.DuplicateNameException",
		"System.Data.EvaluateException",
		"System.Data.InRowChangingEventException",
		"System.Data.InvalidConstraintException",
		"System.Data.InvalidExpressionException",
		"System.Data.Linq.ChangeConflictException",
		"System.Data.Linq.DuplicateKeyException",
		"System.Data.Linq.ForeignKeyReferenceAlreadyHasValueException",
		"System.Data.MissingPrimaryKeyException",
		"System.Data.NoNullAllowedException",
		"System.Data.Odbc.OdbcException",
		"System.Data.OleDb.OleDbException",
		"System.Data.OperationAbortedException",
		"System.Data.OracleClient.OracleException",
		"System.Data.ReadOnlyException",
		"System.Data.RowNotInTableException",
		"System.Data.SqlClient.SqlException",
		"System.Data.SqlTypes.SqlException",
		"System.Data.SqlTypes.SqlNotFilledException",
		"System.Data.SqlTypes.SqlNullValueException",
		"System.Data.SqlTypes.SqlTruncateException",
		"System.Data.SqlTypes.SqlTypeException",
		"System.Data.StrongTypingException",
		"System.Data.SyntaxErrorException",
		"System.Data.TypedDataSetGeneratorException",
		"System.Data.VersionNotFoundException",
		"System.DataMisalignedException",
		"System.Deployment.Application.DependentPlatformMissingException",
		"System.Deployment.Application.DeploymentDownloadException",
		"System.Deployment.Application.DeploymentException",
		"System.Deployment.Application.InvalidDeploymentException",
		"System.Deployment.Application.TrustNotGrantedException",
		"System.Diagnostics.Eventing.Reader.EventLogException",
		"System.Diagnostics.Eventing.Reader.EventLogInvalidDataException",
		"System.Diagnostics.Eventing.Reader.EventLogNotFoundException",
		"System.Diagnostics.Eventing.Reader.EventLogProviderDisabledException",
		"System.Diagnostics.Eventing.Reader.EventLogReadingException",
		"System.DirectoryServices.AccountManagement.MultipleMatchesException",
		"System.DirectoryServices.AccountManagement.NoMatchingPrincipalException",
		"System.DirectoryServices.AccountManagement.PasswordException",
		"System.DirectoryServices.AccountManagement.PrincipalException",
		"System.DirectoryServices.AccountManagement.PrincipalExistsException",
		"System.DirectoryServices.AccountManagement.PrincipalOperationException",
		"System.DirectoryServices.AccountManagement.PrincipalServerDownException",
		"System.DirectoryServices.ActiveDirectory.ActiveDirectoryObjectExistsException",
		"System.DirectoryServices.ActiveDirectory.ActiveDirectoryObjectNotFoundException",
		"System.DirectoryServices.ActiveDirectory.ActiveDirectoryOperationException",
		"System.DirectoryServices.ActiveDirectory.ActiveDirectoryServerDownException",
		"System.DirectoryServices.ActiveDirectory.ForestTrustCollisionException",
		"System.DirectoryServices.ActiveDirectory.SyncFromAllServersOperationException",
		"System.DirectoryServices.DirectoryServicesCOMException",
		"System.DirectoryServices.Protocols.BerConversionException",
		"System.DirectoryServices.Protocols.DirectoryException",
		"System.DirectoryServices.Protocols.DirectoryOperationException",
		"System.DirectoryServices.Protocols.DsmlInvalidDocumentException",
		"System.DirectoryServices.Protocols.ErrorResponseException",
		"System.DirectoryServices.Protocols.LdapException",
		"System.DirectoryServices.Protocols.TlsOperationException",
		"System.DivideByZeroException",
		"System.DllNotFoundException",
		"System.Drawing.Printing.InvalidPrinterException",
		"System.DuplicateWaitObjectException",
		"System.EnterpriseServices.RegistrationException",
		"System.EnterpriseServices.ServicedComponentException",
		"System.EntryPointNotFoundException",
		"System.Exception",
		"System.ExecutionEngineException",
		"System.FieldAccessException",
		"System.FormatException",
		"System.IdentityModel.Selectors.CardSpaceException",
		"System.IdentityModel.Selectors.IdentityValidationException",
		"System.IdentityModel.Selectors.PolicyValidationException",
		"System.IdentityModel.Selectors.ServiceBusyException",
		"System.IdentityModel.Selectors.ServiceNotStartedException",
		"System.IdentityModel.Selectors.StsCommunicationException",
		"System.IdentityModel.Selectors.UnsupportedPolicyOptionsException",
		"System.IdentityModel.Selectors.UntrustedRecipientException",
		"System.IdentityModel.Selectors.UserCancellationException",
		"System.IdentityModel.Tokens.SecurityTokenException",
		"System.IdentityModel.Tokens.SecurityTokenValidationException",
		"System.IndexOutOfRangeException",
		"System.InsufficientMemoryException",
		"System.InvalidCastException",
		"System.InvalidOperationException",
		"System.InvalidProgramException",
		"System.InvalidTimeZoneException",
		"System.IO.DirectoryNotFoundException",
		"System.IO.DriveNotFoundException",
		"System.IO.EndOfStreamException",
		"System.IO.FileFormatException",
		"System.IO.FileLoadException",
		"System.IO.FileNotFoundException",
		"System.IO.InternalBufferOverflowException",
		"System.IO.InvalidDataException",
		"System.IO.IOException",
		"System.IO.IsolatedStorage.IsolatedStorageException",
		"System.IO.Log.ReservationNotFoundException",
		"System.IO.Log.SequenceFullException",
		"System.IO.PathTooLongException",
		"System.IO.PipeException",
		"System.Management.Automation.ActionPreferenceStopException",
		"System.Management.Automation.ApplicationFailedException",
		"System.Management.Automation.ArgumentTransformationMetadataException",
		"System.Management.Automation.CmdletInvocationException",
		"System.Management.Automation.CmdletProviderInvocationException",
		"System.Management.Automation.CommandNotFoundException",
		"System.Management.Automation.DriveNotFoundException",
		"System.Management.Automation.ExtendedTypeSystemException",
		"System.Management.Automation.GetValueException",
		"System.Management.Automation.GetValueInvocationException",
		"System.Management.Automation.HaltCommandException",
		"System.Management.Automation.Host.HostException",
		"System.Management.Automation.Host.PromptingException",
		"System.Management.Automation.IncompleteParseException",
		"System.Management.Automation.ItemNotFoundException",
		"System.Management.Automation.MetadataException",
		"System.Management.Automation.MethodException",
		"System.Management.Automation.MethodInvocationException",
		"System.Management.Automation.ParameterBindingException",
		"System.Management.Automation.ParentContainsErrorRecordException",
		"System.Management.Automation.ParseException",
		"System.Management.Automation.ParsingMetadataException",
		"System.Management.Automation.PipelineClosedException",
		"System.Management.Automation.PipelineStoppedException",
		"System.Management.Automation.ProviderInvocationException",
		"System.Management.Automation.ProviderNameAmbiguousException",
		"System.Management.Automation.ProviderNotFoundException",
		"System.Management.Automation.PSArgumentException",
		"System.Management.Automation.PSArgumentNullException",
		"System.Management.Automation.PSArgumentOutOfRangeException",
		"System.Management.Automation.PSInvalidCastException",
		"System.Management.Automation.PSInvalidOperationException",
		"System.Management.Automation.PSNotImplementedException",
		"System.Management.Automation.PSNotSupportedException",
		"System.Management.Automation.PSObjectDisposedException",
		"System.Management.Automation.PSSecurityException",
		"System.Management.Automation.RedirectedException",
		"System.Management.Automation.RemoteException",
		"System.Management.Automation.Runspaces.InvalidPipelineStateException",
		"System.Management.Automation.Runspaces.InvalidRunspaceStateException",
		"System.Management.Automation.Runspaces.PSConsoleLoadException",
		"System.Management.Automation.Runspaces.PSSnapInException",
		"System.Management.Automation.Runspaces.RunspaceConfigurationAttributeException",
		"System.Management.Automation.Runspaces.RunspaceConfigurationTypeException",
		"System.Management.Automation.RuntimeException",
		"System.Management.Automation.ScriptCallDepthException",
		"System.Management.Automation.ScriptRequiresException",
		"System.Management.Automation.SessionStateException",
		"System.Management.Automation.SessionStateOverflowException",
		"System.Management.Automation.SessionStateUnauthorizedAccessException",
		"System.Management.Automation.SetValueException",
		"System.Management.Automation.SetValueInvocationException",
		"System.Management.Automation.ValidationMetadataException",
		"System.Management.Automation.WildcardPatternException",
		"System.Management.InstanceNotFoundException",
		"System.Management.Instrumentation.WmiProviderInstallationException",
		"System.Management.InstrumentationBaseException",
		"System.Management.InstrumentationException",
		"System.Management.ManagementException",
		"System.MemberAccessException",
		"System.Messaging.MessageQueueException",
		"System.MethodAccessException",
		"System.MissingFieldException",
		"System.MissingMemberException",
		"System.MissingMethodException",
		"System.MulticastNotSupportedException",
		"System.Net.CookieException",
		"System.Net.HttpListenerException",
		"System.Net.Mail.SmtpException",
		"System.Net.Mail.SmtpFailedRecipientException",
		"System.Net.Mail.SmtpFailedRecipientsException",
		"System.Net.NetworkInformation.NetworkInformationException",
		"System.Net.NetworkInformation.PingException",
		"System.Net.PeerToPeer.PeerToPeerException",
		"System.Net.ProtocolViolationException",
		"System.Net.Sockets.SocketException",
		"System.Net.WebException",
		"System.NotCancelableException",
		"System.NotFiniteNumberException",
		"System.NotImplementedException",
		"System.NotSupportedException",
		"System.NullReferenceException",
		"System.ObjectDisposedException",
		"System.OperationCanceledException",
		"System.OutOfMemoryException",
		"System.OverflowException",
		"System.PlatformNotSupportedException",
		"System.Printing.PrintCommitAttributesException",
		"System.Printing.PrintingCanceledException",
		"System.Printing.PrintJobException",
		"System.Printing.PrintQueueException",
		"System.Printing.PrintServerException",
		"System.Printing.PrintSystemException",
		"System.RankException",
		"System.Reflection.AmbiguousMatchException",
		"System.Reflection.InvalidFilterCriteriaException",
		"System.Reflection.MissingMetadataException",
		"System.Reflection.MissingRuntimeArtifactException",
		"System.Reflection.ReflectionTypeLoadException",
		"System.Reflection.TargetException",
		"System.Reflection.TargetInvocationException",
		"System.Reflection.TargetParameterCountException",
		"System.Resources.MissingManifestResourceException",
		"System.Resources.MissingSatelliteAssemblyException",
		"System.Runtime.InteropServices.COMException",
		"System.Runtime.InteropServices.ComObjectInUseException",
		"System.Runtime.InteropServices.ExternalException",
		"System.Runtime.InteropServices.InvalidComObjectException",
		"System.Runtime.InteropServices.InvalidOleVariantTypeException",
		"System.Runtime.InteropServices.MarshalDirectiveException",
		"System.Runtime.InteropServices.SafeArrayRankMismatchException",
		"System.Runtime.InteropServices.SafeArrayTypeMismatchException",
		"System.Runtime.InteropServices.SEHException",
		"System.Runtime.Remoting.MetadataServices.SUDSGeneratorException",
		"System.Runtime.Remoting.MetadataServices.SUDSParserException",
		"System.Runtime.Remoting.RemotingException",
		"System.Runtime.Remoting.RemotingTimeoutException",
		"System.Runtime.Remoting.ServerException",
		"System.Runtime.Serialization.InvalidDataContractException",
		"System.Runtime.Serialization.SerializationException",
		"System.Security.AccessControl.PrivilegeNotHeldException",
		"System.Security.Authentication.AuthenticationException",
		"System.Security.Authentication.InvalidCredentialException",
		"System.Security.Cryptography.CryptographicException",
		"System.Security.Cryptography.CryptographicUnexpectedOperationException",
		"System.Security.HostProtectionException",
		"System.Security.Policy.PolicyException",
		"System.Security.Principal.IdentityNotMappedExceptionn",
		"System.Security.RightsManagement.RightsManagementException",
		"System.Security.SecurityException",
		"System.Security.VerificationException",
		"System.Security.XmlSyntaxException",
		"System.ServiceModel.ActionNotSupportedException",
		"System.ServiceModel.AddressAccessDeniedException",
		"System.ServiceModel.AddressAlreadyInUseException",
		"System.ServiceModel.Channels.InvalidChannelBindingException",
		"System.ServiceModel.Channels.PnrpPeerResolver+PnrpException",
		"System.ServiceModel.ChannelTerminatedException",
		"System.ServiceModel.CommunicationException",
		"System.ServiceModel.CommunicationObjectAbortedException",
		"System.ServiceModel.CommunicationObjectFaultedException",
		"System.ServiceModel.Dispatcher.FilterInvalidBodyAccessException",
		"System.ServiceModel.Dispatcher.InvalidBodyAccessException",
		"System.ServiceModel.Dispatcher.MessageFilterException",
		"System.ServiceModel.Dispatcher.MultipleFilterMatchesException",
		"System.ServiceModel.Dispatcher.NavigatorInvalidBodyAccessException",
		"System.ServiceModel.Dispatcher.XPathNavigatorException",
		"System.ServiceModel.EndpointNotFoundException",
		"System.ServiceModel.FaultException",
		"System.ServiceModel.FaultException`1",
		"System.ServiceModel.InvalidMessageContractException",
		"System.ServiceModel.MessageHeaderException",
		"System.ServiceModel.MsmqException",
		"System.ServiceModel.MsmqPoisonMessageException",
		"System.ServiceModel.PoisonMessageException",
		"System.ServiceModel.ProtocolException",
		"System.ServiceModel.QuotaExceededException",
		"System.ServiceModel.Security.ExpiredSecurityTokenException",
		"System.ServiceModel.Security.MessageSecurityException",
		"System.ServiceModel.Security.SecurityAccessDeniedException",
		"System.ServiceModel.Security.SecurityNegotiationException",
		"System.ServiceModel.ServerTooBusyException",
		"System.ServiceModel.ServiceActivationException",
		"System.ServiceProcess.TimeoutException",
		"System.StackOverflowException",
		"System.SystemException",
		"System.Text.DecoderFallbackException",
		"System.Text.EncoderFallbackException",
		"System.Threading.AbandonedMutexException",
		"System.Threading.LockRecursionException",
		"System.Threading.SemaphoreFullException",
		"System.Threading.SynchronizationLockException",
		"System.Threading.Tasks.TaskCanceledException",
		"System.Threading.ThreadAbortException",
		"System.Threading.ThreadInterruptedException",
		"System.Threading.ThreadStartException",
		"System.Threading.ThreadStateException",
		"System.Threading.WaitHandleCannotBeOpenedException",
		"System.TimeoutException",
		"System.TimeZoneNotFoundException",
		"System.Transactions.TransactionAbortedException",
		"System.Transactions.TransactionException",
		"System.Transactions.TransactionInDoubtException",
		"System.Transactions.TransactionManagerCommunicationException",
		"System.Transactions.TransactionPromotionException",
		"System.TypeAccessException",
		"System.TypeInitializationException",
		"System.TypeLoadException",
		"System.TypeUnloadedException",
		"System.UnauthorizedAccessException",
		"System.UriFormatException",
		"System.Web.Caching.DatabaseNotEnabledForNotificationException",
		"System.Web.Caching.TableNotEnabledForNotificationException",
		"System.Web.HttpCompileException",
		"System.Web.HttpException",
		"System.Web.HttpParseException",
		"System.Web.HttpRequestValidationException",
		"System.Web.HttpUnhandledException",
		"System.Web.Management.SqlExecutionException",
		"System.Web.Security.MembershipCreateUserException",
		"System.Web.Security.MembershipPasswordException",
		"System.Web.Services.Protocols.SoapException",
		"System.Web.Services.Protocols.SoapHeaderException",
		"System.Web.UI.ViewStateException",
		"System.Windows.Automation.ElementNotAvailableException",
		"System.Windows.Automation.ElementNotEnabledException",
		"System.Windows.Automation.NoClickablePointException",
		"System.Windows.Automation.ProxyAssemblyNotLoadedException",
		"System.Windows.Controls.PrintDialogException",
		"System.Windows.Forms.AxHost+InvalidActiveXStateException",
		"System.Windows.Markup.XamlParseException",
		"System.Windows.Media.Animation.AnimationException",
		"System.Windows.Media.InvalidWmpVersionException",
		"System.Windows.ResourceReferenceKeyNotFoundException",
		"System.Windows.Xps.XpsException",
		"System.Windows.Xps.XpsPackagingException",
		"System.Windows.Xps.XpsSerializationException",
		"System.Windows.Xps.XpsWriterException",
		"System.Workflow.Activities.EventDeliveryFailedException",
		"System.Workflow.Activities.Rules.RuleEvaluationException",
		"System.Workflow.Activities.Rules.RuleEvaluationIncompatibleTypesException",
		"System.Workflow.Activities.Rules.RuleException",
		"System.Workflow.Activities.Rules.RuleSetValidationException",
		"System.Workflow.Activities.WorkflowAuthorizationException",
		"System.Workflow.ComponentModel.Compiler.WorkflowValidationFailedException",
		"System.Workflow.ComponentModel.Serialization.WorkflowMarkupSerializationException",
		"System.Workflow.ComponentModel.WorkflowTerminatedException",
		"System.Workflow.Runtime.Hosting.PersistenceException",
		"System.Workflow.Runtime.Tracking.TrackingProfileDeserializationException",
		"System.Workflow.Runtime.WorkflowOwnershipException",
		"System.Xml.Schema.XmlSchemaException",
		"System.Xml.Schema.XmlSchemaInferenceException",
		"System.Xml.Schema.XmlSchemaValidationException",
		"System.Xml.XmlException",
		"System.Xml.XPath.XPathException",
		"System.Xml.Xsl.XsltCompileException",
		"System.Xml.Xsl.XsltException",
		"UnityEngine.AndroidJavaException",
		"UnityEngine.Assertions.AssertionException",
		"UnityEngine.ExitGUIException",
		"UnityEngine.MissingComponentException",
		"UnityEngine.MissingReferenceException",
		"UnityEngine.PlayerPrefsException",
		"UnityEngine.UnassignedReferenceException",
		"UnityEngine.UnityException",
	};
}

// -------------------------------------------------------------------------
// Exception settings categories / conditions / COM codes
// -------------------------------------------------------------------------

/// <summary>Baseline exception category definition (category name matches baseline DotNet.ex.xml).</summary>
public sealed record DebuggerExceptionCategoryDefinition(
	string Name,
	string DisplayName,
	string ShortDisplayName,
	bool AcceptsCode = false);

public static class DebuggerExceptionCategories
{
	/// <summary>Category name for the 385 default CLR exception type names (baseline DotNet category).</summary>
	public const string DotNet = "DotNet";
	public const string Custom = "Custom";
	public const string ComHResult = "ComHResult";

	public static IReadOnlyList<DebuggerExceptionCategoryDefinition> All { get; } = new[]
	{
		new DebuggerExceptionCategoryDefinition(DotNet, "Common Language Runtime Exceptions", ".NET"),
		new DebuggerExceptionCategoryDefinition(ComHResult, "COM / HRESULT Exceptions", "COM/HRESULT", AcceptsCode: true),
		new DebuggerExceptionCategoryDefinition(Custom, "Custom", "Custom"),
	};

	public static DebuggerExceptionCategoryDefinition? Find(string? name)
	{
		if (string.IsNullOrEmpty(name))
			return null;
		foreach (var definition in All)
		{
			if (string.Equals(definition.Name, name, StringComparison.Ordinal) ||
				string.Equals(definition.DisplayName, name, StringComparison.Ordinal) ||
				string.Equals(definition.ShortDisplayName, name, StringComparison.Ordinal))
				return definition;
		}
		return null;
	}
}

/// <summary>Exception condition kind from the baseline Edit Conditions dialog.</summary>
public enum DebuggerExceptionConditionKind
{
	ModuleNameEquals,
	ModuleNameNotEquals,
}

/// <summary>One per-exception condition (baseline <c>DbgExceptionConditionSettings</c>).</summary>
public sealed record DebuggerExceptionCondition(DebuggerExceptionConditionKind Kind, string ModuleName)
{
	public string KindDisplayName => Kind == DebuggerExceptionConditionKind.ModuleNameEquals
		? "Module name equals"
		: "Module name not equals";

	public override string ToString() => $"{KindDisplayName} '{ModuleName}'";
}

/// <summary>Common HRESULT / COM exception codes (adapted from standard Win32/COM HRESULT names).</summary>
public static class DebuggerComExceptionCodes
{
	private static readonly Dictionary<int, (string Name, string Description)> KnownCodes = new()
	{
		[unchecked((int)0x80004001)] = ("E_NOTIMPL", "Not implemented"),
		[unchecked((int)0x80004002)] = ("E_NOINTERFACE", "No such interface supported"),
		[unchecked((int)0x80004003)] = ("E_POINTER", "Invalid pointer"),
		[unchecked((int)0x80004004)] = ("E_ABORT", "Operation aborted"),
		[unchecked((int)0x80004005)] = ("E_FAIL", "Unspecified error"),
		[unchecked((int)0x80004006)] = ("E_UNEXPECTED", "Catastrophic failure"),
		[unchecked((int)0x8000FFFF)] = ("E_UNEXPECTED", "Catastrophic failure"),
		[unchecked((int)0x80070002)] = ("ERROR_FILE_NOT_FOUND", "The system cannot find the file specified"),
		[unchecked((int)0x80070003)] = ("ERROR_PATH_NOT_FOUND", "The system cannot find the path specified"),
		[unchecked((int)0x80070005)] = ("E_ACCESSDENIED", "Access is denied"),
		[unchecked((int)0x8007000E)] = ("E_OUTOFMEMORY", "Out of memory"),
		[unchecked((int)0x80070057)] = ("E_INVALIDARG", "The parameter is incorrect"),
		[unchecked((int)0x8007007E)] = ("ERROR_MOD_NOT_FOUND", "The specified module could not be found"),
		[unchecked((int)0x8007007F)] = ("ERROR_PROC_NOT_FOUND", "The specified procedure could not be found"),
		[unchecked((int)0x800700A1)] = ("ERROR_BAD_PATHNAME", "The specified path is invalid"),
		[unchecked((int)0x800700B7)] = ("ERROR_ALREADY_EXISTS", "Cannot create a file when that file already exists"),
		[unchecked((int)0x80070102)] = ("ERROR_TIMEOUT", "The wait operation timed out"),
		[unchecked((int)0x8007010B)] = ("ERROR_DIRECTORY", "The directory name is invalid"),
		[unchecked((int)0x8007045A)] = ("ERROR_DLL_INIT_FAILED", "A dynamic link library (DLL) initialization routine failed"),
		[unchecked((int)0x80070483)] = ("ERROR_NO_ASSOCIATION", "No application is associated with the specified file"),
		[unchecked((int)0x800706BA)] = ("RPC_S_SERVER_UNAVAILABLE", "The RPC server is unavailable"),
		[unchecked((int)0x800706BE)] = ("RPC_S_CALL_FAILED", "The remote procedure call failed"),
		[unchecked((int)0x800706BF)] = ("RPC_S_CALL_FAILED_DNE", "The remote procedure call failed and did not execute"),
		[unchecked((int)0x8004010F)] = ("CO_E_CLASS_NOT_FOUND", "The class is not registered"),
		[unchecked((int)0x80040111)] = ("CLASS_E_CLASSNOTAVAILABLE", "ClassFactory cannot supply requested class"),
		[unchecked((int)0x80040154)] = ("REGDB_E_CLASSNOTREG", "Class not registered"),
		[unchecked((int)0x800401F3)] = ("CO_E_CLASSSTRING", "Invalid class string"),
		[unchecked((int)0x800401FD)] = ("CO_E_OBJNOTCONNECTED", "Object is not connected to server"),
		[unchecked((int)0x80040201)] = ("EVENT_E_ALL_SUBSCRIBERS_FAILED", "An event was unable to invoke any of the subscribers"),
		[unchecked((int)0x80020003)] = ("DISP_E_MEMBERNOTFOUND", "Member not found"),
		[unchecked((int)0x80020005)] = ("DISP_E_TYPEMISMATCH", "Type mismatch"),
		[unchecked((int)0x80020006)] = ("DISP_E_UNKNOWNNAME", "Unknown name"),
		[unchecked((int)0x80020009)] = ("DISP_E_EXCEPTION", "Exception occurred"),
		[unchecked((int)0x8002000E)] = ("DISP_E_BADPARAMCOUNT", "The number of parameters is incorrect"),
		[unchecked((int)0x8002801D)] = ("TYPE_E_LIBNOTREGISTERED", "Library not registered"),
		[unchecked((int)0x80029C4A)] = ("TYPE_E_CANTLOADLIBRARY", "Error loading type library/DLL"),
		[unchecked((int)0x800A0006)] = ("VBA_OVERFLOW", "Overflow"),
		[unchecked((int)0x800A000B)] = ("VBA_DIVBYZERO", "Division by zero"),
		[unchecked((int)0x800A000D)] = ("VBA_TYPEMISMATCH", "Type mismatch"),
		[unchecked((int)0x800A0009)] = ("VBA_SUBSCRIPT_OUT_OF_RANGE", "Subscript out of range"),
		[unchecked((int)0x80131500)] = ("COR_E_EXCEPTION", "General exception"),
		[unchecked((int)0x80131501)] = ("COR_E_SYSTEM", "System exception"),
		[unchecked((int)0x80131502)] = ("COR_E_ARGUMENTOUTOFRANGE", "Argument out of range"),
		[unchecked((int)0x80131503)] = ("COR_E_OVERFLOW", "Arithmetic overflow"),
		[unchecked((int)0x80131509)] = ("COR_E_INVALIDOPERATION", "Invalid operation"),
		[unchecked((int)0x80131515)] = ("COR_E_NOTSUPPORTED", "Operation not supported"),
		[unchecked((int)0x80131522)] = ("COR_E_TYPELOAD", "Type load failed"),
		[unchecked((int)0x80131577)] = ("COR_E_TIMEOUT", "Operation timed out"),
		[unchecked((int)0x80131600)] = ("COR_E_IO", "I/O error"),
		[unchecked((int)0x80131620)] = ("COR_E_IO", "I/O error"),
		[unchecked((int)0x80131623)] = ("COR_E_OPERATIONCANCELED", "Operation canceled"),
	};

	public static bool TryParseCode(string? text, out int code, out string? error)
	{
		code = 0;
		error = null;
		string trimmed = (text ?? "").Trim();
		if (trimmed.Length == 0)
		{
			error = "Enter an exception code.";
			return false;
		}
		bool negative = trimmed.StartsWith("-", StringComparison.Ordinal);
		string body = negative ? trimmed[1..] : trimmed;
		if (body.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || body.StartsWith("&H", StringComparison.OrdinalIgnoreCase))
		{
			body = body[2..];
			if (uint.TryParse(body, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint unsignedHex))
			{
				code = unchecked((int)unsignedHex);
				if (negative)
					code = -code;
				return true;
			}
			error = $"Invalid hexadecimal exception code '{trimmed}'.";
			return false;
		}
		if (uint.TryParse(body, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint unsignedValue))
		{
			code = unchecked((int)unsignedValue);
			if (negative)
				code = -code;
			return true;
		}
		error = $"Invalid exception code '{trimmed}'. Use a decimal or 0x-prefixed hexadecimal value.";
		return false;
	}

	public static bool TryDescribe(int code, out string name, out string description)
	{
		if (KnownCodes.TryGetValue(code, out var known))
		{
			name = known.Name;
			description = known.Description;
			return true;
		}
		name = $"HRESULT 0x{unchecked((uint)code):X8}";
		description = "Unknown HRESULT";
		return false;
	}
}

// -------------------------------------------------------------------------
// Debug Program dialog engines / cached options
// -------------------------------------------------------------------------

/// <summary>One entry of the Debug Program dialog Debug engine combo.</summary>
public sealed record DebugProgramEngineDefinition(
	string Id,
	string DisplayName,
	bool IsAvailable,
	string? UnavailableReason = null)
{
	public string ComboLabel => IsAvailable ? DisplayName : DisplayName + " (unavailable)";
	public bool IsUnavailable => !IsAvailable;
}

public static class DebugProgramEngines
{
	public const string DotNet = ".NET";
	public const string DotNetFramework = ".NET Framework";
	public const string Unity = "Unity";
	public const string UnityConnect = "Unity Connect";

	/// <summary>
	/// All baseline debug engines. The engines are all backed by real debugger implementations:
	/// .NET uses netcoredbg (CoreCLR DAP), .NET Framework uses the CLR (CorDebug on Windows) or
	/// Mono's soft debugger for .NET Framework assemblies on Unix, Unity launches the player with
	/// the Mono debugger-agent environment variables, and Unity Connect connects to the Mono soft
	/// debugger port exposed by a Unity/Mono process.
	/// </summary>
	public static IReadOnlyList<DebugProgramEngineDefinition> All { get; } = new[]
	{
		new DebugProgramEngineDefinition(DotNetFramework, DotNetFramework, IsAvailable: true),
		new DebugProgramEngineDefinition(DotNet, DotNet, IsAvailable: true),
		new DebugProgramEngineDefinition(Unity, Unity, IsAvailable: true),
		new DebugProgramEngineDefinition(UnityConnect, UnityConnect, IsAvailable: true),
	};

	/// <summary>Returns true when <paramref name="id"/> is one of the built-in engines.</summary>
	public static bool IsKnown(string? id) => All.Any(e => string.Equals(e.Id, id, StringComparison.Ordinal));

	/// <summary>Returns true when the engine uses a Mono/Unity soft-debugger connection.</summary>
	public static bool IsMonoEngine(string? id) =>
		string.Equals(id, Unity, StringComparison.Ordinal) ||
		string.Equals(id, UnityConnect, StringComparison.Ordinal) ||
		(string.Equals(id, DotNetFramework, StringComparison.Ordinal) && !OperatingSystem.IsWindows());

	/// <summary>Returns true when the engine connects to an already listening debugger agent port.</summary>
	public static bool IsConnectEngine(string? id) => string.Equals(id, UnityConnect, StringComparison.Ordinal);

	public static DebugProgramEngineDefinition Find(string? id) =>
		All.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal)) ??
		All.First(e => string.Equals(e.Id, DotNet, StringComparison.Ordinal));

	/// <summary>Discovers installed .NET runtime versions via <c>dotnet --list-runtimes</c>.</summary>
	public static IReadOnlyList<string> DiscoverRuntimeVersions()
	{
		var versions = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
		try
		{
			var startInfo = new ProcessStartInfo("dotnet", "--list-runtimes")
			{
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			using var process = Process.Start(startInfo);
			if (process is not null)
			{
				string output = process.StandardOutput.ReadToEnd();
				process.WaitForExit(5000);
				foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
				{
					// Format: Microsoft.NETCore.App 11.0.1 [/usr/share/dotnet/shared/Microsoft.NETCore.App]
					string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
					if (parts.Length >= 2 && parts[0].StartsWith("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase) &&
						char.IsDigit(parts[1][0]))
					{
						versions.Add(parts[1]);
					}
				}
			}
		}
		catch
		{
			// Discovery is best effort; Autodetect remains available.
		}
		return versions.Reverse().ToList();
	}
}

/// <summary>Cached per-file Debug Program options and last engine selection.</summary>
public sealed record DebugProgramCachedOptions(
	string? Arguments,
	string? WorkingDirectory,
	IReadOnlyDictionary<string, string>? EnvironmentVariables,
	DapBreakAtKind BreakAt,
	string? RuntimeVersion,
	string EngineId,
	bool UseHost,
	string? HostPath,
	string? HostArguments,
	int ConnectionTimeoutSeconds)
{
	public string? ConnectionAddress { get; init; }
	public int? ConnectionPort { get; init; }
	public bool ProcessIsSuspended { get; init; }
	public string? MonoExecutablePath { get; init; }
}

/// <summary>Per-file options cache used by the Debug Program dialog (baseline DebugProgramMru/Roslyn options cache).</summary>
public sealed class DebugProgramOptionsCache
{
	private readonly object _gate = new();
	private readonly Dictionary<string, DebugProgramCachedOptions> _byFile = new(StringComparer.Ordinal);
	private string? _lastEngineId;

	public string? LastEngineId
	{
		get
		{
			lock (_gate)
				return _lastEngineId;
		}
		set
		{
			lock (_gate)
				_lastEngineId = value;
		}
	}

	public bool TryGet(string? programPath, out DebugProgramCachedOptions options)
	{
		options = null!;
		string key = NormalizeKey(programPath);
		if (key.Length == 0)
			return false;
		lock (_gate)
			return _byFile.TryGetValue(key, out options!);
	}

	public event Action<string, DebugProgramCachedOptions>? OptionsStored;

	public void Store(string? programPath, DebugProgramCachedOptions options)
	{
		if (options is null)
			return;
		string fullKey;
		lock (_gate)
		{
			_lastEngineId = options.EngineId;
			string key = NormalizeKey(programPath);
			if (key.Length > 0)
				_byFile[key] = options;
			fullKey = key;
		}
		if (fullKey.Length > 0)
			OptionsStored?.Invoke(fullKey, options);
	}

	public IReadOnlyDictionary<string, DebugProgramCachedOptions> Snapshot()
	{
		lock (_gate)
			return new Dictionary<string, DebugProgramCachedOptions>(_byFile, StringComparer.Ordinal);
	}

	public void Load(IEnumerable<KeyValuePair<string, DebugProgramCachedOptions>> entries)
	{
		if (entries is null)
			return;
		lock (_gate)
		{
			_byFile.Clear();
			_lastEngineId = null;
			foreach (var pair in entries)
			{
				string key = NormalizeKey(pair.Key);
				if (key.Length == 0 || pair.Value is null)
					continue;
				_byFile[key] = pair.Value;
				_lastEngineId = pair.Value.EngineId;
			}
		}
	}

	public void Clear()
	{
		lock (_gate)
		{
			_byFile.Clear();
			_lastEngineId = null;
		}
	}

	private static string NormalizeKey(string? programPath)
	{
		string path = (programPath ?? "").Trim();
		if (path.Length == 0)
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
}

// -------------------------------------------------------------------------
// Tracepoint message parsing (baseline TracepointMessageParser / Creator)
// -------------------------------------------------------------------------

public enum TracepointTokenKind
{
	Literal,
	Expression,
	Keyword,
}

public sealed record TracepointToken(TracepointTokenKind Kind, string Text);

/// <summary>
/// Parses baseline tracepoint/log messages: <c>{expr}</c> expression placeholders, escapes
/// (<c>\a \b \f \n \r \t \v \\ \$ \{ \}</c>) and <c>$KEYWORD</c> diagnostics. The parser is shared
/// by the DAP service (message formatting) and the Breakpoint Settings dialog (validation).
/// </summary>
public static class TracepointMessageParser
{
	private static readonly string[] KeywordBases =
	{
		"ADDRESS", "ADID", "BPADDR", "CALLERMODULE", "CALLEROFFSET", "CALLERTOKEN",
		"CALLSTACK", "CALLER", "FUNCTION", "MID", "PNAME", "PID", "TNAME", "TID",
	};

	private static string Escape(char c) => c switch
	{
		'a' => "\a",
		'b' => "\b",
		'f' => "\f",
		'n' => "\n",
		'r' => "\r",
		't' => "\t",
		'v' => "\v",
		'\\' => "\\",
		'$' => "$",
		'{' => "{",
		'}' => "}",
		_ => "",
	};

	/// <summary>Returns null when the tracepoint message is syntactically valid, otherwise an error message.</summary>
	public static string? Validate(string? template) => Parse(template, out string? error) is null ? error ?? "Invalid log message." : null;

	/// <summary>Parses a tracepoint message. Returns null and sets <paramref name="error"/> on invalid syntax.</summary>
	public static IReadOnlyList<TracepointToken>? Parse(string? template, out string? error)
	{
		error = null;
		string text = template ?? "";
		var tokens = new List<TracepointToken>();
		var literal = new StringBuilder();
		void FlushLiteral()
		{
			if (literal.Length > 0)
			{
				tokens.Add(new TracepointToken(TracepointTokenKind.Literal, literal.ToString()));
				literal.Clear();
			}
		}
		int i = 0;
		while (i < text.Length)
		{
			char c = text[i];
			if (c == '\\')
			{
				if (i + 1 >= text.Length)
				{
					error = "Trailing escape character '\\'.";
					return null;
				}
				string escaped = Escape(text[i + 1]);
				if (escaped.Length == 0)
				{
					error = $"Invalid escape sequence '\\{text[i + 1]}'. Use \\a \\b \\f \\n \\r \\t \\v \\\\ \\$ \\{{ \\}}.";
					return null;
				}
				literal.Append(escaped);
				i += 2;
				continue;
			}
			if (c == '{')
			{
				FlushLiteral();
				int close = text.IndexOf('}', i + 1);
				if (close < 0)
				{
					error = "Unterminated expression placeholder '{'.";
					return null;
				}
				string expression = text.Substring(i + 1, close - i - 1);
				if (expression.Contains('{', StringComparison.Ordinal))
				{
					error = "Nested '{' in expression placeholder.";
					return null;
				}
				if (string.IsNullOrWhiteSpace(expression))
				{
					error = "Empty expression placeholder '{}'.";
					return null;
				}
				tokens.Add(new TracepointToken(TracepointTokenKind.Expression, expression.Trim()));
				i = close + 1;
				continue;
			}
			if (c == '$')
			{
				int start = i + 1;
				int end = start;
				while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
					end++;
				if (end > start && TryNormalizeKeyword(text.Substring(start, end - start), out string keyword))
				{
					FlushLiteral();
					tokens.Add(new TracepointToken(TracepointTokenKind.Keyword, keyword));
					i = end;
					continue;
				}
			}
			literal.Append(c);
			i++;
		}
		FlushLiteral();
		if (tokens.Count == 0)
			tokens.Add(new TracepointToken(TracepointTokenKind.Literal, ""));
		return tokens;
	}

	private static bool TryNormalizeKeyword(string candidate, out string keyword)
	{
		keyword = "";
		string upper = candidate.ToUpperInvariant();
		foreach (string baseName in KeywordBases)
		{
			if (!upper.StartsWith(baseName, StringComparison.Ordinal))
				continue;
			string suffix = upper[baseName.Length..];
			if (suffix.Length == 0)
			{
				keyword = baseName;
				return true;
			}
			if (suffix.All(char.IsDigit))
			{
				keyword = baseName + suffix;
				return true;
			}
		}
		return false;
	}
}

// -------------------------------------------------------------------------
// Module breakpoints
// -------------------------------------------------------------------------

public enum DapModuleBreakpointKind
{
	/// <summary>Pause the process when the matching module loads; the debugger reports a "module load" stop.</summary>
	PauseOnLoad,
	/// <summary>Set a real DAP function breakpoint (for example a module .cctor or entry point method).</summary>
	FunctionBreakpoint,
}

/// <summary>One persisted module breakpoint: wildcard name/path, enabled state, order and action.</summary>
public sealed record DapModuleBreakpointSpec(
	string NamePattern,
	string? PathPattern = null,
	bool Enabled = true,
	int Order = 0,
	DapModuleBreakpointKind Kind = DapModuleBreakpointKind.PauseOnLoad,
	string? FunctionName = null,
	bool? IsDynamic = null,
	bool? IsInMemory = null,
	bool? IsLoaded = null,
	int? ModuleLoadOrder = null,
	string? AppDomainName = null,
	string? ProcessName = null)
{
	public string KindDisplay => Kind == DapModuleBreakpointKind.FunctionBreakpoint
		? $"Function: {FunctionName}"
		: "Pause when loaded";
}

public static class DapModuleBreakpointMatcher
{
	/// <summary>Case-insensitive wildcard match supporting '*' and '?'.</summary>
	public static bool IsMatch(string? pattern, string? value)
	{
		string p = (pattern ?? "").Trim();
		if (p.Length == 0)
			return true;
		string v = value ?? "";
		int pi = 0, vi = 0, star = -1, match = 0;
		while (vi < v.Length)
		{
			if (pi < p.Length && (p[pi] == '?' || char.ToUpperInvariant(p[pi]) == char.ToUpperInvariant(v[vi])))
			{
				pi++;
				vi++;
			}
			else if (pi < p.Length && p[pi] == '*')
			{
				star = pi++;
				match = vi;
			}
			else if (star >= 0)
			{
				pi = star + 1;
				vi = ++match;
			}
			else
			{
				return false;
			}
		}
		while (pi < p.Length && p[pi] == '*')
			pi++;
		return pi == p.Length;
	}

	public static bool Matches(DapModuleBreakpointSpec spec, string? moduleName, string? modulePath)
		=> Matches(spec, moduleName, modulePath, moduleInfo: null);

	/// <summary>Matches a module breakpoint including optional process/appdomain/flags/load-order filters.</summary>
	public static bool Matches(DapModuleBreakpointSpec spec, string? moduleName, string? modulePath, DebuggerModuleInfo? moduleInfo)
	{
		if (spec is null || !spec.Enabled)
			return false;
		bool hasName = !string.IsNullOrWhiteSpace(spec.NamePattern);
		bool hasPath = !string.IsNullOrWhiteSpace(spec.PathPattern);
		if (!hasName && !hasPath && spec.IsDynamic is null && spec.IsInMemory is null && spec.IsLoaded is null &&
			string.IsNullOrWhiteSpace(spec.AppDomainName) && string.IsNullOrWhiteSpace(spec.ProcessName) && spec.ModuleLoadOrder is null)
			return false;
		if (hasName && !IsMatch(spec.NamePattern, moduleName))
			return false;
		if (hasPath && !IsMatch(spec.PathPattern, modulePath))
			return false;
		if (moduleInfo is not null)
		{
			if (spec.IsDynamic is not null && spec.IsDynamic != moduleInfo.IsDynamic) return false;
			if (spec.IsInMemory is not null && spec.IsInMemory != moduleInfo.IsInMemory) return false;
			if (spec.IsLoaded is not null && moduleInfo.Address is null && spec.IsLoaded == true) return false;
			if (spec.IsLoaded is not null && moduleInfo.Address is not null && spec.IsLoaded == false) return false;
			if (spec.ModuleLoadOrder is not null && spec.ModuleLoadOrder != moduleInfo.LoadOrder) return false;
			if (!string.IsNullOrWhiteSpace(spec.AppDomainName) && !IsMatch(spec.AppDomainName, moduleInfo.AppDomainName)) return false;
			if (!string.IsNullOrWhiteSpace(spec.ProcessName) && !IsMatch(spec.ProcessName, moduleInfo.ProcessName)) return false;
		}
		return true;
	}
}

// -------------------------------------------------------------------------
// Persisted debugger models (stored in AppSettings / settings.json)
// -------------------------------------------------------------------------

/// <summary>Serializable source or function breakpoint persisted in the user profile.</summary>
public sealed class SavedDebugBreakpoint
{
	public string FilePath { get; set; } = "";
	public int Line { get; set; }
	public string? FunctionName { get; set; }
	public string? Condition { get; set; }
	public string? HitCondition { get; set; }
	public string? LogMessage { get; set; }
	public string? Labels { get; set; }
	public string? Filter { get; set; }
	public bool Enabled { get; set; } = true;
	public int ConditionKind { get; set; }
	public bool ContinueOnHit { get; set; } = true;

	public bool IsFunctionBreakpoint => !string.IsNullOrWhiteSpace(FunctionName);

	public DapBreakpointSpec ToSpec() => new(
		Line,
		Condition,
		HitCondition,
		LogMessage,
		Enabled,
		Filter,
		ConditionKind == 1 ? DapBreakpointConditionKind.WhenChanged : DapBreakpointConditionKind.IsTrue,
		ContinueOnHit,
		Labels);

	public static SavedDebugBreakpoint FromSpec(string filePath, int line, DapBreakpointSpec spec) => new()
	{
		FilePath = filePath,
		Line = line,
		Condition = spec.Condition,
		HitCondition = spec.HitCondition,
		LogMessage = spec.LogMessage,
		Labels = spec.Labels,
		Filter = spec.Filter,
		Enabled = spec.Enabled,
		ConditionKind = spec.ConditionKind == DapBreakpointConditionKind.WhenChanged ? 1 : 0,
		ContinueOnHit = spec.ContinueOnHit,
	};

	public static SavedDebugBreakpoint FromFunction(DapFunctionBreakpointSpec spec) => new()
	{
		FilePath = "",
		Line = 0,
		FunctionName = spec.Name,
		Condition = spec.Condition,
		HitCondition = spec.HitCondition,
		Labels = spec.Labels,
		Enabled = spec.Enabled,
		ConditionKind = 0,
		ContinueOnHit = true,
	};

	public DapFunctionBreakpointSpec ToFunctionSpec() => new(
		FunctionName ?? "",
		Enabled,
		Condition,
		HitCondition,
		Labels);
}

/// <summary>Serializable exception setting persisted in the user profile.</summary>
public sealed class SavedDebuggerExceptionSetting
{
	public string Name { get; set; } = "";
	public string Category { get; set; } = "";
	public bool IsDefault { get; set; }
	public bool BreakWhenThrown { get; set; }
	public string? Description { get; set; }
	public int? Code { get; set; }
	public string? DapCondition { get; set; }
	public List<DebuggerExceptionCondition> Conditions { get; set; } = new();
}

/// <summary>Serializable module breakpoint persisted in the user profile.</summary>
public sealed class SavedDebuggerModuleBreakpoint
{
	public string NamePattern { get; set; } = "";
	public string? PathPattern { get; set; }
	public bool Enabled { get; set; } = true;
	public int Order { get; set; }
	public int Kind { get; set; }
	public string? FunctionName { get; set; }
	public bool? IsDynamic { get; set; }
	public bool? IsInMemory { get; set; }
	public bool? IsLoaded { get; set; }
	public int? ModuleLoadOrder { get; set; }
	public string? AppDomainName { get; set; }
	public string? ProcessName { get; set; }

	public DapModuleBreakpointSpec ToSpec() => new(
		NamePattern,
		PathPattern,
		Enabled,
		Order,
		Kind == (int)DapModuleBreakpointKind.FunctionBreakpoint ? DapModuleBreakpointKind.FunctionBreakpoint : DapModuleBreakpointKind.PauseOnLoad,
		FunctionName,
		IsDynamic,
		IsInMemory,
		IsLoaded,
		ModuleLoadOrder,
		AppDomainName,
		ProcessName);

	public static SavedDebuggerModuleBreakpoint FromSpec(DapModuleBreakpointSpec spec) => new()
	{
		NamePattern = spec.NamePattern,
		PathPattern = spec.PathPattern,
		Enabled = spec.Enabled,
		Order = spec.Order,
		Kind = (int)spec.Kind,
		FunctionName = spec.FunctionName,
		IsDynamic = spec.IsDynamic,
		IsInMemory = spec.IsInMemory,
		IsLoaded = spec.IsLoaded,
		ModuleLoadOrder = spec.ModuleLoadOrder,
		AppDomainName = spec.AppDomainName,
		ProcessName = spec.ProcessName,
	};
}

/// <summary>Serializable Debug Program (launch) per-file options persisted in AppSettings.</summary>
public sealed class SavedDebugProgramOptions
{
	public string ProgramPath { get; set; } = "";
	public string? Arguments { get; set; }
	public string? WorkingDirectory { get; set; }
	public string? EnvironmentVariables { get; set; }
	public int BreakAt { get; set; }
	public string? RuntimeVersion { get; set; }
	public string? EngineId { get; set; }
	public bool UseHost { get; set; }
	public string? HostPath { get; set; }
	public string? HostArguments { get; set; }
	public int ConnectionTimeoutSeconds { get; set; }
	public string? ConnectionAddress { get; set; }
	public int? ConnectionPort { get; set; }
	public bool ProcessIsSuspended { get; set; }
	public string? MonoExecutablePath { get; set; }
}

// -------------------------------------------------------------------------
// Environment string parser (baseline EnvironmentStringParser, GPLv3)
// -------------------------------------------------------------------------

public sealed record EnvironmentParseResult(
	bool Success,
	IReadOnlyList<KeyValuePair<string, string>> Variables,
	string? Error);

/// <summary>
/// Parses the baseline environment text syntax: <c>KEY=value;KEY2="quoted;value";</c>. Entries are
/// separated by ';' or newlines, values may be double-quoted (with <c>\"</c>/<c>\\</c> escapes),
/// and malformed entries (missing '=', empty/whitespace key, unterminated quote) are reported.
/// </summary>
public static class EnvironmentStringParser
{
	public static bool TryParse(string? text, out IReadOnlyList<KeyValuePair<string, string>> variables, out string? error)
	{
		var result = Parse(text);
		variables = result.Variables;
		error = result.Error;
		return result.Success;
	}

	public static EnvironmentParseResult Parse(string? text)
	{
		var result = new List<KeyValuePair<string, string>>();
		string input = text ?? "";
		int i = 0;
		while (i < input.Length)
		{
			while (i < input.Length && (input[i] == ';' || input[i] == '\n' || input[i] == '\r' || char.IsWhiteSpace(input[i])))
				i++;
			if (i >= input.Length)
				break;
			int keyStart = i;
			while (i < input.Length && input[i] != '=' && input[i] != ';' && input[i] != '\n' && input[i] != '\r')
				i++;
			string key = input[keyStart..i].Trim();
			if (key.Length == 0)
				return new EnvironmentParseResult(false, result, "Environment variable names cannot be empty.");
			if (key.Any(char.IsWhiteSpace))
				return new EnvironmentParseResult(false, result, $"Environment variable name '{key}' cannot contain whitespace.");
			if (i >= input.Length || input[i] != '=')
				return new EnvironmentParseResult(false, result, $"Missing '=' after environment variable name '{key}'.");
			i++; // skip '='
			while (i < input.Length && (input[i] == ' ' || input[i] == '\t'))
				i++;
			string value;
			if (i < input.Length && input[i] == '"')
			{
				i++;
				var sb = new StringBuilder();
				bool closed = false;
				while (i < input.Length)
				{
					char c = input[i++];
					if (c == '\\' && i < input.Length)
					{
						sb.Append(input[i++]);
						continue;
					}
					if (c == '"')
					{
						closed = true;
						break;
					}
					sb.Append(c);
				}
				if (!closed)
					return new EnvironmentParseResult(false, result, $"Unterminated quote in value for '{key}'.");
				value = sb.ToString();
				while (i < input.Length && (input[i] == ' ' || input[i] == '\t'))
					i++;
				if (i < input.Length && input[i] != ';' && input[i] != '\n' && input[i] != '\r')
					return new EnvironmentParseResult(false, result, $"Unexpected text after quoted value for '{key}'.");
			}
			else
			{
				int valueStart = i;
				while (i < input.Length && input[i] != ';' && input[i] != '\n' && input[i] != '\r')
					i++;
				value = input[valueStart..i].Trim();
			}
			if (result.Any(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)))
				return new EnvironmentParseResult(false, result, $"Duplicate environment variable '{key}'.");
			result.Add(new KeyValuePair<string, string>(key, value));
		}
		return new EnvironmentParseResult(true, result, null);
	}
}

// -------------------------------------------------------------------------
// Process memory, native disassembly, Set Next Statement/goto and engine-level
// edit-and-continue/unwind contracts (dnSpy Next debugger parity), plus
// thread freeze/thaw contracts (debugger-core).
// -------------------------------------------------------------------------

/// <summary>Result of a custom DAP thread freeze/thaw request.</summary>
public sealed record DebugThreadFreezeResult(bool Success, bool Supported, string? Error = null)
{
	public static DebugThreadFreezeResult Unsupported(string error) => new(false, false, error);
	public static DebugThreadFreezeResult Failed(string error) => new(false, true, error);
	public static DebugThreadFreezeResult Ok() => new(true, true, null);
}

/// <summary>
/// DAP thread freeze/thaw extension. Request names chosen for adapter alignment:
/// <c>freezeThread</c> / <c>thawThread</c> with arguments <c>{"threadId": int}</c>;
/// capabilities <c>supportsFreezeThread</c> / <c>supportsThawThread</c>.
/// </summary>
public interface IDapThreadFreezeService
{
	Task<DebugThreadFreezeResult> FreezeThreadAsync(int threadId, CancellationToken cancellationToken = default);
	Task<DebugThreadFreezeResult> ThawThreadAsync(int threadId, CancellationToken cancellationToken = default);
}

/// <summary>Result of a DAP/ClrMD process memory read.</summary>
public sealed record DebugMemoryReadResult(
	bool Success,
	byte[] Bytes,
	ulong Address,
	string? Error = null,
	bool Unsupported = false,
	string? Source = null,
	string? AdapterError = null)
{
	public int Count => Bytes?.Length ?? 0;
}

/// <summary>One native disassembly instruction returned by DAP <c>disassemble</c> or Iced.Intel.</summary>
public sealed record DebugDisassemblyInstruction(
	ulong Address,
	string Instruction,
	byte[] Bytes,
	string? Symbol = null,
	string? Location = null);

/// <summary>Result of a native disassembly request.</summary>
public sealed record DebugDisassemblyResult(
	bool Success,
	IReadOnlyList<DebugDisassemblyInstruction> Instructions,
	string? Error = null,
	bool Unsupported = false,
	string? Source = null,
	string? AdapterError = null)
{
	public IReadOnlyList<DebugDisassemblyInstruction> Instructions { get; init; } =
		Instructions ?? Array.Empty<DebugDisassemblyInstruction>();
}

/// <summary>Result of resolving the native instruction pointer for a stopped stack frame.</summary>
public sealed record DebugInstructionPointerResult(
	bool Success,
	ulong Address = 0,
	string? Source = null,
	string? Error = null);

/// <summary>Base/size of a loaded process module discovered through ClrMD.</summary>
public sealed record DebugModuleRangeInfo(
	ulong BaseAddress,
	ulong Size,
	string FileName)
{
	public string Name => System.IO.Path.GetFileName(FileName);
	public ulong EndAddress => BaseAddress + Size;
}

/// <summary>Loaded module ranges for a debuggee process.</summary>
public sealed record DebugModuleRangesResult(
	bool Success,
	IReadOnlyList<DebugModuleRangeInfo> Modules,
	string? Error = null)
{
	public IReadOnlyList<DebugModuleRangeInfo> Modules { get; init; } =
		Modules ?? Array.Empty<DebugModuleRangeInfo>();
}

/// <summary>One DAP <c>gotoTargets</c> entry.</summary>
public sealed record DebugGotoTargetInfo(
	int Id,
	string? Label = null,
	string? FilePath = null,
	int Line = 0,
	int Column = 0,
	string? InstructionPointerReference = null);

/// <summary>Result of a DAP <c>gotoTargets</c> request.</summary>
public sealed record DebugGotoTargetsResult(
	bool Success,
	IReadOnlyList<DebugGotoTargetInfo> Targets,
	string? Error = null,
	bool Unsupported = false,
	string? AdapterError = null)
{
	public IReadOnlyList<DebugGotoTargetInfo> Targets { get; init; } =
		Targets ?? Array.Empty<DebugGotoTargetInfo>();
}

/// <summary>Result of DAP <c>gotoTargets</c> + <c>goto</c> (Set Next Statement).</summary>
public sealed record DebugSetNextStatementResult(
	bool Success,
	int? TargetId = null,
	string? Error = null,
	bool Unsupported = false,
	bool Moved = false,
	string? AdapterError = null);

/// <summary>Result of an engine-level debugger operation (edit-and-continue, unwind-to-frame).</summary>
public sealed record DebugEngineOperationResult(
	bool Success,
	bool Supported,
	string? Error = null);

/// <summary>One managed IL edit passed to an adapter that advertises edit-and-continue support.</summary>
/// <remarks>
/// When <see cref="MetadataDelta"/> and <see cref="IlDelta"/> are supplied, the edit is a real
/// Roslyn Edit-and-Continue delta (metadata/IL/PDB/line-update blobs) for <see cref="Module"/>.
/// Otherwise the legacy method-token/IL-bytes shape is sent for adapters that accept it.
/// </remarks>
public sealed record DebugManagedEdit(
	int MethodToken,
	byte[]? IlBytes = null,
	string? SourceText = null,
	string? Module = null,
	byte[]? MetadataDelta = null,
	byte[]? IlDelta = null,
	byte[]? PdbDelta = null,
	byte[]? LineUpdates = null);

/// <summary>Result of reading a loaded module's live image bytes from the debuggee.</summary>
public sealed record DebugModuleMemoryResult(
	bool Success,
	byte[] Bytes,
	string? ModulePath = null,
	string? Error = null,
	bool Unsupported = false,
	string? Source = null);

/// <summary>
/// Extended DAP debugger surface for real process memory, native disassembly and native
/// Set Next Statement/goto, plus capability-gated engine operations. Kept separate from
/// <see cref="IAdvancedDapDebuggerService"/> so existing debugger service implementations remain
/// source-compatible.
/// </summary>
public interface IDapExtendedDebuggerService : IAdvancedDapDebuggerService
{
	/// <summary>Reads live process memory using DAP <c>readMemory</c> when advertised, else read-only ClrMD attach.</summary>
	Task<DebugMemoryReadResult> ReadMemoryAsync(ulong address, int count, CancellationToken cancellationToken = default);

	/// <summary>Disassembles native instructions at <paramref name="address"/> using DAP <c>disassemble</c> when advertised, else ClrMD + Iced.Intel.</summary>
	Task<DebugDisassemblyResult> DisassembleAsync(ulong address, int instructionCount = 32, CancellationToken cancellationToken = default);

	/// <summary>Resolves the native instruction pointer for a DAP stack frame (frame field or ClrMD stack walk).</summary>
	Task<DebugInstructionPointerResult> ResolveInstructionPointerAsync(int threadId, int frameIndex, DebugStackFrameInfo frame, CancellationToken cancellationToken = default);

	/// <summary>Returns loaded module base addresses and sizes from a read-only ClrMD attach.</summary>
	Task<DebugModuleRangesResult> GetModuleRangesAsync(CancellationToken cancellationToken = default);

	/// <summary>Sends DAP <c>gotoTargets</c> for a source location and returns the adapter's real targets.</summary>
	Task<DebugGotoTargetsResult> GotoTargetsAsync(string filePath, int line, int? column = null, CancellationToken cancellationToken = default);

	/// <summary>Implements Set Next Statement via DAP <c>gotoTargets</c> + <c>goto</c>; never simulated with temporary breakpoints.</summary>
	Task<DebugSetNextStatementResult> SetNextStatementAsync(int threadId, string filePath, int line, int? column = null, CancellationToken cancellationToken = default);

	/// <summary>Capability-gated engine unwind-to-frame operation; reports an honest unsupported error when unavailable.</summary>
	Task<DebugEngineOperationResult> UnwindToFrameAsync(int threadId, int frameId, CancellationToken cancellationToken = default);

	/// <summary>Capability-gated engine edit-and-continue operation; reports an honest unsupported error when unavailable.</summary>
	Task<DebugEngineOperationResult> ApplyEditAndContinueAsync(IReadOnlyList<DebugManagedEdit> edits, CancellationToken cancellationToken = default);
}

/// <summary>Writes live process memory back to the debuggee (DAP writeMemory when advertised, otherwise OS process memory write).</summary>
public interface IDapMemoryWriteService
{
	Task<DebugMemoryWriteResult> WriteMemoryAsync(ulong address, byte[] bytes, CancellationToken cancellationToken = default);
}

/// <summary>Result of writing process memory.</summary>
public sealed record DebugMemoryWriteResult(
	bool Success,
	ulong Address,
	int Count,
	string? Error = null,
	bool Unsupported = false,
	string? Source = null);

/// <summary>Language-aware expression evaluation (C# and Visual Basic frontends over the DAP evaluator).</summary>
public interface IDapEvaluatorLanguageService
{
	/// <summary>Supported evaluator languages (display names).</summary>
	IReadOnlyList<string> EvaluatorLanguages { get; }
	Task<DebugEvaluateResult> EvaluateInLanguageAsync(int frameId, string expression, string language, CancellationToken cancellationToken = default);
}

// -------------------------------------------------------------------------
// Tracepoint caller frame resolution helpers (testable with fabricated frames)
// -------------------------------------------------------------------------

/// <summary>Minimal frame data needed to format caller tracepoint keywords.</summary>
public sealed record TracepointFrameInfo(
	string FunctionName,
	string? ModuleName = null,
	string? ModulePath = null,
	string? SourcePath = null,
	int Line = 0,
	int? MethodToken = null,
	int? ILOffset = null);

/// <summary>Resolved metadata for a caller frame used by $CALLERMODULE/$CALLEROFFSET/$CALLERTOKEN.</summary>
public sealed record TracepointCallerInfo(string? ModuleName, int? MethodToken, int? ILOffset);

/// <summary>
/// Formats the caller tracepoint keywords. Index rules match baseline dnSpy:
/// <c>$CALLERMODULE</c>/<c>$CALLERMODULE1</c> = caller frame 1 (immediate caller), N = frame N.
/// Formats: module name, <c>0x{ILOffset:X8}</c>, <c>0x{MethodToken:X8}</c>; empty when unavailable.
/// </summary>
public static class TracepointMessageFormatter
{
	public static int ResolveCallerIndex(string keyword)
	{
		string upper = (keyword ?? "").Trim().ToUpperInvariant();
		string prefix = upper.StartsWith("CALLERMODULE", StringComparison.Ordinal) ? "CALLERMODULE"
			: upper.StartsWith("CALLEROFFSET", StringComparison.Ordinal) ? "CALLEROFFSET"
			: upper.StartsWith("CALLERTOKEN", StringComparison.Ordinal) ? "CALLERTOKEN"
			: upper.StartsWith("CALLER", StringComparison.Ordinal) ? "CALLER"
			: "";
		if (prefix.Length == 0)
			return -1;
		string suffix = upper[prefix.Length..];
		if (suffix.Length == 0)
			return 1;
		return int.TryParse(suffix, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int index) && index > 0
			? index
			: 1;
	}

	public static string FormatModule(string? moduleName) => string.IsNullOrWhiteSpace(moduleName) ? "" : moduleName!;
	public static string FormatOffset(int? offset) => offset is int value ? "0x" + value.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) : "";
	public static string FormatToken(int? token) => token is int value ? "0x" + value.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) : "";

	public static string ResolveCallerKeyword(
		string keyword,
		IReadOnlyList<TracepointFrameInfo>? frames,
		Func<TracepointFrameInfo, TracepointCallerInfo>? resolver = null)
	{
		int index = ResolveCallerIndex(keyword);
		if (index < 0 || frames is null || index >= frames.Count)
			return "";
		var frame = frames[index];
		TracepointCallerInfo? info = null;
		try
		{
			info = resolver?.Invoke(frame);
		}
		catch
		{
			info = null;
		}
		string upper = (keyword ?? "").Trim().ToUpperInvariant();
		if (upper.StartsWith("CALLERMODULE", StringComparison.Ordinal))
		{
			string module = info?.ModuleName is { Length: > 0 } fromResolver ? fromResolver : frame.ModuleName ?? "";
			if (string.IsNullOrWhiteSpace(module) && !string.IsNullOrWhiteSpace(frame.ModulePath))
			{
				try { module = System.IO.Path.GetFileName(frame.ModulePath); } catch { }
			}
			return FormatModule(module);
		}
		if (upper.StartsWith("CALLEROFFSET", StringComparison.Ordinal))
			return FormatOffset(info?.ILOffset ?? frame.ILOffset);
		if (upper.StartsWith("CALLERTOKEN", StringComparison.Ordinal))
			return FormatToken(info?.MethodToken ?? frame.MethodToken);
		return "";
	}
}
