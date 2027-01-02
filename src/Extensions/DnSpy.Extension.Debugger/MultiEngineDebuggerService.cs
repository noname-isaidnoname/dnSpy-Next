using System.Collections.Concurrent;
using DnSpy.Extensions;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Routes a debug session to the real engine that owns the requested target: netcoredbg DAP for
/// .NET/CoreCLR, the CLR CorDebug engine (Windows) or Mono soft debugger (Unix) for .NET Framework,
/// and MonoDebuggerService for Unity/Unity Connect/Mono targets. Configuration (breakpoints,
/// function/module breakpoints, exception settings) lives in a shared
/// <see cref="DebuggerConfigurationHub"/> and is replayed to every new engine/session and
/// propagated to other live processes.
/// </summary>
public sealed class MultiEngineDebuggerService : IDapExtendedDebuggerService, IDapFunctionBreakpointService,
	IDapModuleDebuggerService, IDapModuleLoadEventService, IDapThreadFreezeService, IDapMemoryWriteService,
	IDapEvaluatorLanguageService, IDapHitCountResetService, IDapExpressionDebuggerService,
	IDapAttachRequestService, IDapModuleBreakpointService, IDapReloadAllMethodBodiesService, IDebuggerConfigurationTarget, IDebuggerConfigurationHubAttacher
{
	private readonly object _gate = new();
	private readonly DebuggerConfigurationHub _hub;
	private IDapDebuggerService? _active;
	private bool _disposed;

	public string? ActiveEngineId { get; private set; }
	public IDapDebuggerService? ActiveService => _active;

	public MultiEngineDebuggerService()
		: this(new DebuggerConfigurationHub())
	{
	}

	public MultiEngineDebuggerService(DebuggerConfigurationHub configurationHub)
	{
		_hub = configurationHub ?? throw new ArgumentNullException(nameof(configurationHub));
		_active = new DapDebuggerService();
		AttachActive(_active);
		ActiveEngineId = DebugProgramEngines.DotNet;
		_hub.Register(this);
	}

	public void AttachConfigurationHub(DebuggerConfigurationHub hub)
	{
		ArgumentNullException.ThrowIfNull(hub);
		_hub.Unregister(this);
		// Hub is readonly; the DebuggerExtension creates each session with the shared hub.
		if (!ReferenceEquals(hub, _hub))
			throw new InvalidOperationException("A MultiEngineDebuggerService is created with its configuration hub.");
		_hub.Register(this);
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

	private void EmitEngineError(string text)
	{
		if (_disposed || string.IsNullOrWhiteSpace(text))
			return;
		try { OutputReceived?.Invoke(this, text); } catch { }
		try { OutputEntryReceived?.Invoke(this, new DebugOutputEvent(text, DebugOutputCategory.Debugger)); } catch { }
	}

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

	private static IDapDebuggerService CreateEngine(string engineId)
	{
		if (string.Equals(engineId, DebugProgramEngines.DotNet, StringComparison.Ordinal))
			return new DapDebuggerService();
		if (string.Equals(engineId, DebugProgramEngines.Unity, StringComparison.Ordinal) ||
			string.Equals(engineId, DebugProgramEngines.UnityConnect, StringComparison.Ordinal))
			return new MonoDebuggerService();
		if (string.Equals(engineId, DebugProgramEngines.DotNetFramework, StringComparison.Ordinal))
			return WindowsEngineFactory.CreateFrameworkService();
		return new DapDebuggerService();
	}

	private async Task SwitchActiveAsync(IDapDebuggerService next, string engineId, bool disposePrevious, CancellationToken cancellationToken)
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
				try { previous.Dispose(); }
				catch (Exception ex) { EmitEngineError("Disposing previous debug engine failed: " + ex.Message + "\n"); }
			}
		}
		AttachActive(next);
		if (next is IDebuggerConfigurationTarget target)
			await _hub.ApplySnapshotAsync(target, cancellationToken).ConfigureAwait(false);
	}

	public async Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default)
	{
		var request = new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry);
		return await LaunchAsync(request, cancellationToken).ConfigureAwait(false);
	}

	public async Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(request);
		string engineId = DebugProgramEngines.IsKnown(request.DebugEngine) ? request.DebugEngine! : DebugProgramEngines.DotNet;
		var service = CreateEngine(engineId);
		await SwitchActiveAsync(service, engineId, disposePrevious: true, cancellationToken).ConfigureAwait(false);
		if (service is IAdvancedDapDebuggerService advanced)
			return await advanced.LaunchAsync(request, cancellationToken).ConfigureAwait(false);
		return await service.LaunchAsync(request.ProgramPath, request.Arguments, request.WorkingDirectory, request.StopAtEntry, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Resolves the full attach request (engine, Mono/Unity agent address/port) for a PID.</summary>
	internal DebuggerAttachRequest ResolveAttachRequest(int processId, DebuggerAttachRequest? explicitRequest = null)
	{
		string? detectedEngine = null;
		string? address = null;
		int? port = null;
		try
		{
			if (ProcFs.IsAvailable)
			{
				var details = ProcFs.EnumerateProcessDetails().FirstOrDefault(d => d.Summary.Id == processId);
				if (details is not null)
				{
					detectedEngine = details.DetectedEngineId;
					address = details.DebuggerAgentAddress;
					port = details.DebuggerAgentPort;
				}
				if (detectedEngine is null)
				{
					string? exe = null;
					try { exe = new FileInfo($"/proc/{processId}/exe").LinkTarget; } catch { }
					string cmdline = File.Exists($"/proc/{processId}/cmdline") ? File.ReadAllText($"/proc/{processId}/cmdline").Replace('\0', ' ') : "";
					string? name = ProcFs.TryGetProcessName(processId);
					var cls = DebuggerProcessClassifier.Classify(name, cmdline, Enumerable.Empty<string>(), exe);
					detectedEngine = cls.EngineId;
					var agent = DebuggerProcessClassifier.ParseDebuggerAgent(cmdline);
					address = agent.Address;
					port = agent.Port;
					if (cls.IsUnity)
					{
						address ??= "127.0.0.1";
						port ??= 55555;
					}
				}
			}
			else
			{
				var details = DebuggerExtension.TryInspectProcess(processId);
				if (details is not null)
				{
					detectedEngine = details.DetectedEngineId;
					address = details.DebuggerAgentAddress;
					port = details.DebuggerAgentPort;
				}
			}
		}
		catch
		{
			// Process inspection is best effort; the engine still receives the PID.
		}
		string? explicitEngine = explicitRequest?.EngineId;
		string engineId = DebugProgramEngines.IsKnown(explicitEngine) ? explicitEngine! : detectedEngine ?? DebugProgramEngines.DotNet;
		if (explicitRequest?.ConnectionPort is null &&
			(port is null || (port == 55555 && (DebugProgramEngines.IsMonoEngine(engineId) || DebugProgramEngines.IsConnectEngine(engineId)))))
		{
			int? listeningPort = MonoDebuggerService.TryFindListeningPortForPid(processId);
			if (listeningPort is > 0)
				port = listeningPort;
		}
		if (port is null && (DebugProgramEngines.IsConnectEngine(engineId) || engineId == DebugProgramEngines.Unity))
		{
			address ??= "127.0.0.1";
			port = 55555;
		}
		return new DebuggerAttachRequest(
			processId,
			engineId,
			!string.IsNullOrWhiteSpace(explicitRequest?.ConnectionAddress) ? explicitRequest!.ConnectionAddress : address,
			explicitRequest?.ConnectionPort is > 0 ? explicitRequest.ConnectionPort : port,
			explicitRequest?.ProcessIsSuspended ?? false,
			explicitRequest?.MonoExecutablePath);
	}

	public async Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		var request = ResolveAttachRequest(processId);
		return await AttachAsync(request, cancellationToken).ConfigureAwait(false);
	}

	public async Task<DebugSessionInfo> AttachAsync(DebuggerAttachRequest request, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(request);
		if (request.ProcessId <= 0)
			throw new ArgumentOutOfRangeException(nameof(request), "A positive process id is required.");
		var resolved = ResolveAttachRequest(request.ProcessId, request);
		string engineId = resolved.EngineId ?? DebugProgramEngines.DotNet;
		var service = CreateEngine(engineId);
		await SwitchActiveAsync(service, engineId, disposePrevious: true, cancellationToken).ConfigureAwait(false);
		if (service is IDapAttachRequestService attachService)
			return await attachService.AttachAsync(resolved, cancellationToken).ConfigureAwait(false);
		return await service.AttachAsync(resolved.ProcessId, cancellationToken).ConfigureAwait(false);
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines, CancellationToken cancellationToken = default)
	{
		var specs = (lines ?? Array.Empty<int>()).Select(l => new DapBreakpointSpec(l)).ToList();
		return await SetBreakpointSpecsAsync(filePath, specs, cancellationToken).ConfigureAwait(false);
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		var active = _active;
		IReadOnlyList<DebugBreakpointInfo> result;
		if (active is IAdvancedDapDebuggerService advanced)
			result = await advanced.SetBreakpointSpecsAsync(filePath, breakpoints, cancellationToken).ConfigureAwait(false);
		else if (active is not null)
			result = await active.SetBreakpointsAsync(filePath, (breakpoints ?? Array.Empty<DapBreakpointSpec>()).Where(b => b.Enabled).Select(b => b.Line).ToList(), cancellationToken).ConfigureAwait(false);
		else
			result = Array.Empty<DebugBreakpointInfo>();
		await _hub.PublishCodeBreakpointsAsync(this, filePath, breakpoints, cancellationToken).ConfigureAwait(false);
		return result;
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetFunctionBreakpointsAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		var active = _active;
		IReadOnlyList<DebugBreakpointInfo> result;
		if (active is IDapFunctionBreakpointService fn)
			result = await fn.SetFunctionBreakpointsAsync(breakpoints, cancellationToken).ConfigureAwait(false);
		else
			result = (breakpoints ?? Array.Empty<DapFunctionBreakpointSpec>()).Select(b => new DebugBreakpointInfo(0, "", 0, false, "Unsupported by active engine.")).ToList();
		await _hub.PublishFunctionBreakpointsAsync(this, breakpoints, cancellationToken).ConfigureAwait(false);
		return result;
	}

	public async Task SetExceptionBreakpointsAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (_active is IAdvancedDapDebuggerService advanced)
			await advanced.SetExceptionBreakpointsAsync(settings, cancellationToken).ConfigureAwait(false);
		await _hub.PublishExceptionSettingsAsync(this, settings, cancellationToken).ConfigureAwait(false);
	}

	public async Task SetModuleBreakpointsAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (_active is IDapModuleBreakpointService moduleService)
			await moduleService.SetModuleBreakpointsAsync(breakpoints, cancellationToken).ConfigureAwait(false);
		await _hub.PublishModuleBreakpointsAsync(this, breakpoints, cancellationToken).ConfigureAwait(false);
	}

	public async Task ApplyCodeBreakpointsFromHubAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		try
		{
			if (_active is IAdvancedDapDebuggerService advanced)
				await advanced.SetBreakpointSpecsAsync(filePath, breakpoints, cancellationToken).ConfigureAwait(false);
			else if (_active is not null)
				await _active.SetBreakpointsAsync(filePath, breakpoints.Where(b => b.Enabled).Select(b => b.Line).ToList(), cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			EmitEngineError($"Breakpoint sync to another debug process failed: {ex.Message}\n");
		}
	}

	public async Task ApplyFunctionBreakpointsFromHubAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		try
		{
			if (_active is IDapFunctionBreakpointService fn)
				await fn.SetFunctionBreakpointsAsync(breakpoints, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			EmitEngineError($"Function breakpoint sync to another debug process failed: {ex.Message}\n");
		}
	}

	public async Task ApplyModuleBreakpointsFromHubAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		try
		{
			if (_active is IDapModuleBreakpointService moduleService)
				await moduleService.SetModuleBreakpointsAsync(breakpoints, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			EmitEngineError($"Module breakpoint sync to another debug process failed: {ex.Message}\n");
		}
	}

	public async Task ApplyExceptionSettingsFromHubAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default)
	{
		try
		{
			if (_active is IAdvancedDapDebuggerService advanced)
				await advanced.SetExceptionBreakpointsAsync(settings, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			EmitEngineError($"Exception settings sync to another debug process failed: {ex.Message}\n");
		}
	}

	public void ImportConfigurationSnapshot(DebuggerConfigurationSnapshot snapshot)
	{
		ArgumentNullException.ThrowIfNull(snapshot);
		// Hub is the source of truth; every Launch/Attach applies the latest snapshot in SwitchActiveAsync.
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

	public Task<DebugEngineOperationResult> ReloadAllMethodBodiesAsync(string? modulePath = null, CancellationToken cancellationToken = default)
	{
		if (_active is IDapReloadAllMethodBodiesService reload)
			return reload.ReloadAllMethodBodiesAsync(modulePath, cancellationToken);
		return Task.FromResult(new DebugEngineOperationResult(false, false, "Reload All Method Bodies is not supported by the active debug engine."));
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
		_hub.Unregister(this);
		IDapDebuggerService? active;
		lock (_gate)
		{
			active = _active;
			_active = null;
		}
		if (active is not null)
		{
			DetachActive(active);
			try { active.Dispose(); }
			catch (Exception ex) { EmitEngineError("Disposing debug engine failed: " + ex.Message + "\n"); }
		}
	}
}
