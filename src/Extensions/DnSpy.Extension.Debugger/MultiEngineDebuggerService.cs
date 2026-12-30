using System.Collections.Concurrent;
using DnSpy.Extensions;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Routes a debug session to the real engine that owns the requested target: netcoredbg DAP for
/// .NET/CoreCLR, the CLR CorDebug engine (Windows) or Mono soft debugger (Unix) for .NET Framework,
/// and MonoDebuggerService for Unity/Unity Connect/Mono targets. It buffers breakpoints and
/// exception settings configured before launch and replays them to the selected engine once the
/// session exists.
/// </summary>
public sealed class MultiEngineDebuggerService : IDapExtendedDebuggerService, IDapFunctionBreakpointService,
	IDapModuleDebuggerService, IDapModuleLoadEventService, IDapThreadFreezeService, IDapMemoryWriteService,
	IDapEvaluatorLanguageService, IDapHitCountResetService, IDapExpressionDebuggerService
{
	private readonly object _gate = new();
	private readonly Dictionary<string, List<DapBreakpointSpec>> _pendingCodeBreakpoints = new(StringComparer.Ordinal);
	private readonly List<DapFunctionBreakpointSpec> _pendingFunctionBreakpoints = new();
	private DapExceptionSettings? _pendingExceptionSettings;
	private IDapDebuggerService? _active;
	private bool _disposed;

	public string? ActiveEngineId { get; private set; }
	public IDapDebuggerService? ActiveService => _active;

	public MultiEngineDebuggerService()
	{
		_active = new DapDebuggerService();
		AttachActive(_active);
		ActiveEngineId = DebugProgramEngines.DotNet;
	}

	public event EventHandler<DebugStopEvent>? Stopped;
	public event EventHandler? Continued;
	public event EventHandler<string>? OutputReceived;
	public event EventHandler<DebugOutputEvent>? OutputEntryReceived;
	public event EventHandler<DebugSessionInfo>? SessionChanged;
	public event EventHandler? Terminated;
	public event EventHandler? ModulesChanged;
	public event EventHandler<DebuggerModuleInfo>? ModuleLoaded;

	private void AttachActive(IDapDebuggerService service)
	{
		service.Stopped += OnStopped;
		service.Continued += OnContinued;
		service.OutputReceived += OnOutput;
		service.SessionChanged += OnSessionChanged;
		service.Terminated += OnTerminated;
		if (service is IAdvancedDapDebuggerService advanced)
			advanced.OutputEntryReceived += OnOutputEntry;
		if (service is IDapModuleDebuggerService modules)
			modules.ModulesChanged += OnModulesChanged;
		if (service is IDapModuleLoadEventService load)
			load.ModuleLoaded += OnModuleLoaded;
	}

	private void DetachActive(IDapDebuggerService service)
	{
		service.Stopped -= OnStopped;
		service.Continued -= OnContinued;
		service.OutputReceived -= OnOutput;
		service.SessionChanged -= OnSessionChanged;
		service.Terminated -= OnTerminated;
		if (service is IAdvancedDapDebuggerService advanced)
			advanced.OutputEntryReceived -= OnOutputEntry;
		if (service is IDapModuleDebuggerService modules)
			modules.ModulesChanged -= OnModulesChanged;
		if (service is IDapModuleLoadEventService load)
			load.ModuleLoaded -= OnModuleLoaded;
	}

	private void OnStopped(object? sender, DebugStopEvent e) => Stopped?.Invoke(this, e);
	private void OnContinued(object? sender, EventArgs e) => Continued?.Invoke(this, e);
	private void OnOutput(object? sender, string e) => OutputReceived?.Invoke(this, e);
	private void OnOutputEntry(object? sender, DebugOutputEvent e) => OutputEntryReceived?.Invoke(this, e);
	private void OnSessionChanged(object? sender, DebugSessionInfo e) => SessionChanged?.Invoke(this, e);
	private void OnTerminated(object? sender, EventArgs e) => Terminated?.Invoke(this, e);
	private void OnModulesChanged(object? sender, EventArgs e) => ModulesChanged?.Invoke(this, e);
	private void OnModuleLoaded(object? sender, DebuggerModuleInfo e) => ModuleLoaded?.Invoke(this, e);

	public DebugSessionInfo? CurrentSession => _active?.CurrentSession;
	public bool IsStopped => _active?.IsStopped == true;

	public DebuggerAdapterCapabilities AdapterCapabilities
	{
		get
		{
			if (_active is IAdvancedDapDebuggerService advanced)
				return advanced.AdapterCapabilities;
			return new DebuggerAdapterCapabilities();
		}
	}

	public IReadOnlyList<DebuggerModuleInfo> Modules =>
		_active is IDapModuleDebuggerService m ? m.Modules : Array.Empty<DebuggerModuleInfo>();

	public IReadOnlyList<string> EvaluatorLanguages => new[] { "C#", "Visual Basic" };

	public string? FindNetCoreDbgPath() => (_active as DapDebuggerService)?.FindNetCoreDbgPath() ?? new DapDebuggerService().FindNetCoreDbgPath();

	private async Task SwitchActiveAsync(IDapDebuggerService next, string engineId, bool disposePrevious)
	{
		IDapDebuggerService? previous;
		lock (_gate)
		{
			previous = _active;
			_active = next;
			ActiveEngineId = engineId;
		}
		if (previous is not null && !ReferenceEquals(previous, next))
		{
			DetachActive(previous);
			if (disposePrevious)
			{
				try { previous.Dispose(); } catch { }
			}
		}
		AttachActive(next);
		// Replay buffered breakpoint/exception configurations.
		if (next is IDapFunctionBreakpointService fn && _pendingFunctionBreakpoints.Count > 0)
		{
			try { await fn.SetFunctionBreakpointsAsync(_pendingFunctionBreakpoints.ToList()).ConfigureAwait(false); } catch { }
		}
		if (next is IAdvancedDapDebuggerService adv)
		{
			foreach (var pair in _pendingCodeBreakpoints.ToList())
			{
				if (pair.Value.Count == 0)
					continue;
				try { await adv.SetBreakpointSpecsAsync(pair.Key, pair.Value.ToList()).ConfigureAwait(false); } catch { }
			}
			if (_pendingExceptionSettings is not null)
			{
				try { await adv.SetExceptionBreakpointsAsync(_pendingExceptionSettings).ConfigureAwait(false); } catch { }
			}
		}
	}

	public async Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default)
	{
		var request = new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry);
		var service = await SelectForLaunchAsync(request, cancellationToken).ConfigureAwait(false);
		if (service is IAdvancedDapDebuggerService advanced)
			return await advanced.LaunchAsync(request, cancellationToken).ConfigureAwait(false);
		return await service.LaunchAsync(programPath, arguments, workingDirectory, stopAtEntry, cancellationToken).ConfigureAwait(false);
	}

	public async Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(request);
		var service = await SelectForLaunchAsync(request, cancellationToken).ConfigureAwait(false);
		if (service is IAdvancedDapDebuggerService advanced)
			return await advanced.LaunchAsync(request, cancellationToken).ConfigureAwait(false);
		return await service.LaunchAsync(request.ProgramPath, request.Arguments, request.WorkingDirectory, request.StopAtEntry, cancellationToken).ConfigureAwait(false);
	}

	private async Task<IDapDebuggerService> SelectForLaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken)
	{
		string engineId = DebugProgramEngines.IsKnown(request.DebugEngine) ? request.DebugEngine! : DebugProgramEngines.DotNet;
		IDapDebuggerService next;
		if (engineId == DebugProgramEngines.DotNet)
			next = new DapDebuggerService();
		else if (engineId == DebugProgramEngines.DotNetFramework && OperatingSystem.IsWindows())
			next = WindowsEngineFactory.CreateFrameworkService();
		else
			next = new MonoDebuggerService();
		await SwitchActiveAsync(next, engineId, disposePrevious: true).ConfigureAwait(false);
		return next;
	}

	public async Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		string engineId = DetectAttachEngine(processId);
		IDapDebuggerService next;
		if (engineId is DebugProgramEngines.Unity or DebugProgramEngines.UnityConnect or DebugProgramEngines.DotNetFramework &&
			!(engineId == DebugProgramEngines.DotNetFramework && OperatingSystem.IsWindows()))
		{
			next = new MonoDebuggerService();
		}
		else if (engineId == DebugProgramEngines.DotNetFramework && OperatingSystem.IsWindows())
		{
			next = WindowsEngineFactory.CreateFrameworkService();
		}
		else
		{
			next = new DapDebuggerService();
		}
		await SwitchActiveAsync(next, engineId, disposePrevious: true).ConfigureAwait(false);
		return await next.AttachAsync(processId, cancellationToken).ConfigureAwait(false);
	}

	private static string DetectAttachEngine(int processId)
	{
		try
		{
			if (ProcFs.IsAvailable)
			{
				string? exe = null;
				try { exe = new FileInfo($"/proc/{processId}/exe").LinkTarget; } catch { }
				string cmdline = File.Exists($"/proc/{processId}/cmdline") ? File.ReadAllText($"/proc/{processId}/cmdline").Replace('\0', ' ') : "";
				string? name = ProcFs.TryGetProcessName(processId);
				string combined = (exe ?? "") + " " + (name ?? "") + " " + cmdline;
				if (combined.Contains("Unity", StringComparison.OrdinalIgnoreCase))
					return DebugProgramEngines.UnityConnect;
				if (combined.Contains("mono", StringComparison.OrdinalIgnoreCase))
					return DebugProgramEngines.DotNetFramework;
			}
		}
		catch
		{
		}
		return DebugProgramEngines.DotNet;
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines, CancellationToken cancellationToken = default)
	{
		var specs = (lines ?? Array.Empty<int>()).Select(l => new DapBreakpointSpec(l)).ToList();
		lock (_gate)
			_pendingCodeBreakpoints[filePath] = specs;
		var active = _active;
		if (active is null)
			return specs.Select(s => new DebugBreakpointInfo(0, filePath, s.Line, false, "Pending")).ToList();
		return await active.SetBreakpointsAsync(filePath, lines, cancellationToken).ConfigureAwait(false);
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		lock (_gate)
			_pendingCodeBreakpoints[filePath] = breakpoints?.ToList() ?? new List<DapBreakpointSpec>();
		var active = _active;
		if (active is IAdvancedDapDebuggerService advanced)
			return await advanced.SetBreakpointSpecsAsync(filePath, breakpoints, cancellationToken).ConfigureAwait(false);
		return (breakpoints ?? Array.Empty<DapBreakpointSpec>()).Select(b => new DebugBreakpointInfo(0, filePath, b.Line, false, "Pending")).ToList();
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetFunctionBreakpointsAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		lock (_gate)
		{
			_pendingFunctionBreakpoints.Clear();
			if (breakpoints is not null)
				_pendingFunctionBreakpoints.AddRange(breakpoints);
		}
		var active = _active;
		if (active is IDapFunctionBreakpointService fn)
			return await fn.SetFunctionBreakpointsAsync(breakpoints, cancellationToken).ConfigureAwait(false);
		return (breakpoints ?? Array.Empty<DapFunctionBreakpointSpec>()).Select(b => new DebugBreakpointInfo(0, "", 0, false, "Pending")).ToList();
	}

	public async Task SetExceptionBreakpointsAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default)
	{
		lock (_gate)
			_pendingExceptionSettings = settings;
		if (_active is IAdvancedDapDebuggerService advanced)
			await advanced.SetExceptionBreakpointsAsync(settings, cancellationToken).ConfigureAwait(false);
	}

	public async Task<DebugSetVariableResult> SetVariableWithResultAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default)
	{
		if (_active is IAdvancedDapDebuggerService advanced)
			return await advanced.SetVariableWithResultAsync(variablesReference, name, value, cancellationToken).ConfigureAwait(false);
		var ok = await _active!.SetVariableAsync(variablesReference, name, value, cancellationToken).ConfigureAwait(false);
		return new DebugSetVariableResult(ok, ok ? value : null, null, ok ? null : "Set variable failed.");
	}

	public async Task<DebugSetVariableResult> SetExpressionAsync(int frameId, string expression, string value, CancellationToken cancellationToken = default)
	{
		if (_active is IDapExpressionDebuggerService expr)
			return await expr.SetExpressionAsync(frameId, expression, value, cancellationToken).ConfigureAwait(false);
		return new DebugSetVariableResult(false, null, null, "Set expression is not supported by the active engine.");
	}

	public Task ContinueAsync(CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).ContinueAsync(cancellationToken);
	public Task PauseAsync(CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).PauseAsync(cancellationToken);
	public Task StepOverAsync(CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).StepOverAsync(cancellationToken);
	public Task StepIntoAsync(CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).StepIntoAsync(cancellationToken);
	public Task StepOutAsync(CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).StepOutAsync(cancellationToken);
	public Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).GetThreadsAsync(cancellationToken);
	public Task<IReadOnlyList<DebugStackFrameInfo>> GetStackTraceAsync(int threadId, CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).GetStackTraceAsync(threadId, cancellationToken);
	public Task<IReadOnlyList<DebugScopeInfo>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).GetScopesAsync(frameId, cancellationToken);
	public Task<IReadOnlyList<DebugVariableInfo>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).GetVariablesAsync(variablesReference, cancellationToken);
	public Task<DebugEvaluateResult> EvaluateAsync(int frameId, string expression, CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).EvaluateAsync(frameId, expression, cancellationToken);
	public Task<bool> SetVariableAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).SetVariableAsync(variablesReference, name, value, cancellationToken);
	public Task TerminateAsync(CancellationToken cancellationToken = default) => (_active ?? throw NoSession()).TerminateAsync(cancellationToken);

	public async Task DetachAsync(CancellationToken cancellationToken = default)
	{
		if (_active is IAdvancedDapDebuggerService advanced)
			await advanced.DetachAsync(cancellationToken).ConfigureAwait(false);
		else if (_active is MonoDebuggerService mono)
			await mono.DetachAsync(cancellationToken).ConfigureAwait(false);
	}

	public Task<DebugEvaluateResult> EvaluateInLanguageAsync(int frameId, string expression, string language, CancellationToken cancellationToken = default)
	{
		if (_active is IDapEvaluatorLanguageService lang)
			return lang.EvaluateInLanguageAsync(frameId, expression, language, cancellationToken);
		if (string.Equals(language, "Visual Basic", StringComparison.OrdinalIgnoreCase))
		{
			if (!VisualBasicExpressionTranslator.TryTranslate(expression, out string csharp, out string? error))
				return Task.FromResult(new DebugEvaluateResult(false, null, null, 0, error ?? "Invalid Visual Basic expression."));
			return EvaluateAsync(frameId, csharp, cancellationToken);
		}
		return EvaluateAsync(frameId, expression, cancellationToken);
	}

	public Task<DebugMemoryReadResult> ReadMemoryAsync(ulong address, int count, CancellationToken cancellationToken = default)
	{
		if (_active is IDapExtendedDebuggerService ext)
			return ext.ReadMemoryAsync(address, count, cancellationToken);
		return Task.FromResult(new DebugMemoryReadResult(false, Array.Empty<byte>(), address, "The active debug engine does not support memory reads.", Unsupported: true));
	}

	public Task<DebugMemoryWriteResult> WriteMemoryAsync(ulong address, byte[] bytes, CancellationToken cancellationToken = default)
	{
		if (_active is IDapMemoryWriteService writer)
			return writer.WriteMemoryAsync(address, bytes, cancellationToken);
		return Task.FromResult(new DebugMemoryWriteResult(false, address, 0, "The active debug engine does not support memory writes.", Unsupported: true));
	}

	public Task<DebugDisassemblyResult> DisassembleAsync(ulong address, int instructionCount = 32, CancellationToken cancellationToken = default)
	{
		if (_active is IDapExtendedDebuggerService ext)
			return ext.DisassembleAsync(address, instructionCount, cancellationToken);
		return Task.FromResult(new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(), "The active debug engine does not support disassembly.", Unsupported: true));
	}

	public Task<DebugInstructionPointerResult> ResolveInstructionPointerAsync(int threadId, int frameIndex, DebugStackFrameInfo frame, CancellationToken cancellationToken = default)
	{
		if (_active is IDapExtendedDebuggerService ext)
			return ext.ResolveInstructionPointerAsync(threadId, frameIndex, frame, cancellationToken);
		return Task.FromResult(new DebugInstructionPointerResult(false, 0, null, "The active debug engine does not support instruction pointer resolution."));
	}

	public Task<DebugModuleRangesResult> GetModuleRangesAsync(CancellationToken cancellationToken = default)
	{
		if (_active is IDapExtendedDebuggerService ext)
			return ext.GetModuleRangesAsync(cancellationToken);
		return Task.FromResult(new DebugModuleRangesResult(false, Array.Empty<DebugModuleRangeInfo>(), "The active debug engine does not expose module ranges."));
	}

	public Task<DebugGotoTargetsResult> GotoTargetsAsync(string filePath, int line, int? column = null, CancellationToken cancellationToken = default)
	{
		if (_active is IDapExtendedDebuggerService ext)
			return ext.GotoTargetsAsync(filePath, line, column, cancellationToken);
		return Task.FromResult(new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), "gotoTargets is not supported by the active engine.", Unsupported: true));
	}

	public Task<DebugSetNextStatementResult> SetNextStatementAsync(int threadId, string filePath, int line, int? column = null, CancellationToken cancellationToken = default)
	{
		if (_active is IDapExtendedDebuggerService ext)
			return ext.SetNextStatementAsync(threadId, filePath, line, column, cancellationToken);
		return Task.FromResult(new DebugSetNextStatementResult(false, null, "Set Next Statement is not supported by the active engine.", Unsupported: true));
	}

	public Task<DebugEngineOperationResult> UnwindToFrameAsync(int threadId, int frameId, CancellationToken cancellationToken = default)
	{
		if (_active is IDapExtendedDebuggerService ext)
			return ext.UnwindToFrameAsync(threadId, frameId, cancellationToken);
		return Task.FromResult(new DebugEngineOperationResult(false, false, "Unwind to Frame is not supported by the active engine."));
	}

	public Task<DebugEngineOperationResult> ApplyEditAndContinueAsync(IReadOnlyList<DebugManagedEdit> edits, CancellationToken cancellationToken = default)
	{
		if (_active is IDapExtendedDebuggerService ext)
			return ext.ApplyEditAndContinueAsync(edits, cancellationToken);
		return Task.FromResult(new DebugEngineOperationResult(false, false, "Edit and Continue is not supported by the active engine."));
	}

	public Task<DebugThreadFreezeResult> FreezeThreadAsync(int threadId, CancellationToken cancellationToken = default)
	{
		if (_active is IDapThreadFreezeService freeze)
			return freeze.FreezeThreadAsync(threadId, cancellationToken);
		return Task.FromResult(DebugThreadFreezeResult.Unsupported("Thread freeze is not supported by the active engine."));
	}

	public Task<DebugThreadFreezeResult> ThawThreadAsync(int threadId, CancellationToken cancellationToken = default)
	{
		if (_active is IDapThreadFreezeService freeze)
			return freeze.ThawThreadAsync(threadId, cancellationToken);
		return Task.FromResult(DebugThreadFreezeResult.Unsupported("Thread thaw is not supported by the active engine."));
	}

	public void ResetHitCounts(string? filePath = null, int? line = null)
	{
		if (_active is IDapHitCountResetService reset)
			reset.ResetHitCounts(filePath, line);
	}

	private static InvalidOperationException NoSession() => new("No debug session is active.");

	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;
		var active = _active;
		lock (_gate)
			_active = null;
		if (active is not null)
		{
			DetachActive(active);
			try { active.Dispose(); } catch { }
		}
	}
}
