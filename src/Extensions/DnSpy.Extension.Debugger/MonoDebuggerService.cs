using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using DnSpy.Extensions;
using Mono.Debugger.Soft;
using MST = System.Threading;
using EventHandler = System.EventHandler;
using StackFrame = Mono.Debugger.Soft.StackFrame;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Real debugger engine for the baseline Unity, Unity Connect and Mono/.NET Framework engines,
/// implemented over Mono's soft debugger protocol (Mono.Debugger.Soft, MIT). Launches Mono
/// processes with --debug --debugger-agent, launches Unity players by injecting DNSPY_UNITY_DBG/
/// DNSPY_UNITY_DBG2, attaches to listening Mono/Unity agents, and supports breakpoints, function
/// breakpoints, stepping, threads, call stacks, scopes/variables, evaluation, exception stops,
/// modules, memory read/write and categorized output. On Windows .NET Framework launch is routed
/// to this engine only when Mono is available; the Windows CLR CorDebug engine is handled by the
/// dedicated CorDebug implementation.
/// </summary>
public sealed class MonoDebuggerService : IDapDebuggerService, IAdvancedDapDebuggerService, IDapExtendedDebuggerService,
	IDapFunctionBreakpointService, IDapModuleDebuggerService, IDapModuleLoadEventService, IDapThreadFreezeService,
	IDapMemoryWriteService, IDapEvaluatorLanguageService, IDapHitCountResetService, IDapAttachRequestService,
	IDapModuleBreakpointService, IDapReloadAllMethodBodiesService, IDebuggerConfigurationTarget, IDebuggerConfigurationHubAttacher
{
	private DebuggerConfigurationHub? _hub;
	private readonly List<DapModuleBreakpointSpec> _pendingModuleBreakpoints = new();
	private readonly Dictionary<BreakpointEventRequest, DapBreakpointSpec> _moduleFunctionRequests = new();
	private const string StateRunning = "Running";
	private const string StateStopped = "Stopped";
	private const string StateExited = "Exited";
	private const string StateLaunching = "Launching";

	private readonly object _gate = new();
	private readonly object _vmLock = new();
	private readonly CancellationTokenSource _lifetime = new();
	private readonly Dictionary<string, List<DapBreakpointSpec>> _pendingBreaks = new(StringComparer.Ordinal);
	private readonly Dictionary<string, List<DapFunctionBreakpointSpec>> _pendingFunctionBreaks = new(StringComparer.Ordinal);
	private readonly Dictionary<int, DapBreakpointSpec> _specsById = new();
	private readonly Dictionary<int, string> _breakFileById = new();
	private readonly Dictionary<int, DebugBreakpointInfo> _breakInfos = new();
	private readonly Dictionary<BreakpointEventRequest, int> _requestToId = new();
	private readonly Dictionary<BreakpointEventRequest, DapFunctionBreakpointSpec> _functionRequests = new();
	private readonly Dictionary<string, int> _hitCounts = new(StringComparer.Ordinal);
	private readonly Dictionary<string, string> _whenChanged = new(StringComparer.Ordinal);
	private readonly List<BreakpointEventRequest> _activeRequests = new();
	private readonly Dictionary<string, DebuggerModuleInfo> _modules = new(StringComparer.Ordinal);
	private readonly Dictionary<int, MonoFrameRef> _frames = new();
	private readonly Dictionary<int, object> _refs = new();
	private readonly Dictionary<int, string> _hitConditions = new();
	private readonly HashSet<int> _threadPoolThreadIds = new();
	private readonly List<AssemblyMirror> _pendingAssemblySymbolBinds = new();
	private readonly object _moduleGate = new();
	private VirtualMachine? _vm;
	private Process? _process;
	private Stream? _consoleStdout;
	private Stream? _consoleStderr;
	private DapLaunchRequest? _request;
	private DapExceptionSettings? _pendingExceptionSettings;
	private DebuggerAdapterCapabilities _capabilities = new();
	private EventRequest? _stepRequest;
	private ThreadMirror? _mainThread;
	private ThreadMirror? _stopThread;
	private ThreadMirror? _lastThread;
	private Task? _eventPump;
	private int _pid;
	private int _nextFrameId;
	private int _nextRefId;
	private int _nextBreakpointId = 1;
	private int _stopEpoch;
	private long _sessionVersion;
	private bool _isStopped;
	private bool _terminatedRaised;
	private bool _disposed;
	private bool _stopAtStart;
	private bool _stopRequested;
	private bool _sessionConfigured;
	private bool _ignoreBreakInstructions;
	private bool _allowPropertyEval = true;
	private bool _useStringConversion = true;
	private bool _predictedMainThread;
	private string _engineId = DebugProgramEngines.DotNetFramework;
	private string _sessionId = Guid.NewGuid().ToString("N");
	private DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
	private readonly TaskCompletionSource _startedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly ConcurrentDictionary<string, byte> _seenModuleIds = new(StringComparer.OrdinalIgnoreCase);

	public event EventHandler<DebugStopEvent>? Stopped;
	public event EventHandler? Continued;
	public event EventHandler<string>? OutputReceived;
	public event EventHandler<DebugOutputEvent>? OutputEntryReceived;
	public event EventHandler<DebugSessionInfo>? SessionChanged;
	public event EventHandler? Terminated;
	public event EventHandler? ModulesChanged;
	public event EventHandler<DebuggerModuleInfo>? ModuleLoaded;

	public IReadOnlyList<string> EvaluatorLanguages { get; } = new[] { "C#", "Visual Basic" };

	public DebugSessionInfo? CurrentSession
	{
		get { lock (_gate) return _currentSession; }
	}
	private DebugSessionInfo? _currentSession;

	public bool IsStopped
	{
		get { lock (_gate) return _isStopped; }
	}

	public DebuggerAdapterCapabilities AdapterCapabilities
	{
		get { lock (_gate) return _capabilities; }
	}

	public IReadOnlyList<DebuggerModuleInfo> Modules
	{
		get { lock (_moduleGate) return _modules.Values.OrderBy(m => m.LoadOrder ?? int.MaxValue).ToList(); }
	}

	public string? TargetPath { get; private set; }

	public string? FindNetCoreDbgPath() => null;

	// ---------------------------------------------------------------------
	// Launch / attach
	// ---------------------------------------------------------------------

	public Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default) =>
		LaunchAsync(new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry), cancellationToken);

	public async Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(request);
		string engineId = DebugProgramEngines.IsKnown(request.DebugEngine) ? request.DebugEngine! : DebugProgramEngines.DotNetFramework;
		bool isConnect = DebugProgramEngines.IsConnectEngine(engineId);
		string programPath = request.ProgramPath;
		string fullPath;
		if (isConnect && (string.IsNullOrWhiteSpace(programPath) || !File.Exists(programPath)))
		{
			// Unity Connect / Mono connect attaches to an already-running debugger agent and does not
			// require a program path; keep a synthetic target label for session reporting.
			fullPath = string.IsNullOrWhiteSpace(programPath) ? "process:connect" : programPath;
		}
		else
		{
			if (string.IsNullOrWhiteSpace(programPath))
				throw new ArgumentException("A program path is required.", nameof(request));
			try { fullPath = Path.GetFullPath(programPath); }
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
			{ throw new ArgumentException($"Invalid program path '{programPath}': {ex.Message}", nameof(request), ex); }
			if (Directory.Exists(fullPath))
				throw new FileNotFoundException($"The path '{programPath}' is a directory, not a program.", programPath);
			if (!File.Exists(fullPath))
				throw new FileNotFoundException($"Program not found: '{programPath}'.", programPath);
		}

		string? monoExe = ResolveMonoExecutable(request.MonoExecutablePath, engineId);
		string workingDir = ResolveWorkingDirectory(request, fullPath);
		int port = request.ConnectionPort.GetValueOrDefault();
		if (port <= 0 && !DebugProgramEngines.IsConnectEngine(engineId))
			port = FindFreeTcpPort();
		string address = string.IsNullOrWhiteSpace(request.ConnectionAddress) ? "127.0.0.1" : request.ConnectionAddress!;
		bool stopAtStart = request.EffectiveStopAtEntry || request.BreakAt == DapBreakAtKind.CreateProcess;
		Process? process = null;
		var env = BuildEnvironment(request);

		await EnsureNoActiveSessionAsync().ConfigureAwait(false);
		lock (_gate)
		{
			_sessionVersion++;
			_sessionId = Guid.NewGuid().ToString("N");
			_startedAt = DateTimeOffset.UtcNow;
			_engineId = engineId;
			_request = request;
			_stopAtStart = stopAtStart;
			_process = null;
			_pid = 0;
			_isStopped = false;
			_terminatedRaised = false;
			_sessionConfigured = false;
			_ignoreBreakInstructions = request.IgnoreBreakInstructions;
			_allowPropertyEval = request.PropertyEvalAndFunctionCalls;
			_useStringConversion = request.UseStringConversionFunction;
			_currentSession = new DebugSessionInfo(_sessionId, 0, fullPath, StateLaunching, _startedAt);
			_capabilities = BuildCapabilities();
			_seenModuleIds.Clear();
			_activeRequests.Clear();
			_requestToId.Clear();
			_functionRequests.Clear();
			_breakInfos.Clear();
			_specsById.Clear();
			_breakFileById.Clear();
			_hitCounts.Clear();
			_hitConditions.Clear();
			_frames.Clear();
			_refs.Clear();
			_modules.Clear();
			_mainThread = null;
			_stopThread = null;
			_lastThread = null;
			_pendingExceptionSettings = _pendingExceptionSettings;
			_ = _startedTcs;
		}
		ResetStartedTcs();

		try
		{
			if (engineId == DebugProgramEngines.Unity)
			{
				process = StartUnityProcess(fullPath, request, workingDir, env, address, port);
			}
			else if (engineId == DebugProgramEngines.DotNetFramework || engineId == DebugProgramEngines.UnityConnect ||
				engineId == DebugProgramEngines.Unity)
			{
				if (DebugProgramEngines.IsConnectEngine(engineId))
					process = null;
				else
					process = StartMonoProcess(monoExe ?? "mono", fullPath, request, workingDir, env, address, port);
			}
			else
			{
				throw new InvalidOperationException($"MonoDebuggerService does not handle engine '{engineId}'.");
			}

			if (process is not null)
			{
				lock (_gate)
				{
					_process = process;
					_pid = process.Id;
				}
				AttachProcessOutput(process);
			}

			if (!DebugProgramEngines.IsConnectEngine(engineId))
			{
				// Wait for debugger-agent listener / startup.
			}
			int timeoutSeconds = request.ConnectionTimeoutSeconds > 0 ? request.ConnectionTimeoutSeconds : 15;
			var vm = await ConnectWithRetryAsync(address, port, TimeSpan.FromSeconds(timeoutSeconds), cancellationToken).ConfigureAwait(false);
			lock (_gate)
			{
				_vm = vm;
				if (_pid <= 0)
					_pid = TryFindListenerPid(port) ?? TryGetProcessIdFromVm(vm) ?? 0;
				if (_currentSession is not null)
				{
					_currentSession = _currentSession with { ProcessId = _pid, FilePath = fullPath, State = StateRunning };
					TargetPath = fullPath;
				}
			}
			if (vm.Version.AtLeast(2, 3) && _pid > 0)
			{
				// Match the old engine's thread id = TID mapping.
			}
			InitializeVmEvents(vm);
			_eventPump = Task.Run(() => EventPumpLoopAsync(vm, _sessionVersion));
			try
			{
				await _startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
			}
			catch (TimeoutException)
			{
			}
			DebugSessionInfo info;
			lock (_gate)
			{
				_sessionConfigured = true;
				string state = _isStopped ? StateStopped : StateRunning;
				_currentSession = (_currentSession ?? new DebugSessionInfo(_sessionId, _pid, fullPath, state, _startedAt)) with { ProcessId = _pid, FilePath = fullPath, State = state };
				info = _currentSession;
			}
			RaiseSessionChanged(info);
			return info;
		}
		catch (Exception ex)
		{
			CleanupProcess(process);
			lock (_gate)
			{
				_vm = null;
				_process = null;
				_isStopped = false;
				_currentSession = _currentSession is null ? null : _currentSession with { State = StateExited };
			}
			throw new InvalidOperationException($"Could not start {engineId} debug session: {ex.Message}", ex);
		}
	}

	public Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (processId <= 0)
			throw new ArgumentOutOfRangeException(nameof(processId), "A positive process id is required.");
		ProcessDetailsFromProc(processId, out string? path, out string? address, out int port, out string? engineId);
		return AttachAsync(new DebuggerAttachRequest(processId, engineId ?? DebugProgramEngines.UnityConnect, address, port), cancellationToken);
	}

	public async Task<DebugSessionInfo> AttachAsync(DebuggerAttachRequest attachRequest, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(attachRequest);
		int processId = attachRequest.ProcessId;
		if (processId <= 0)
			throw new ArgumentOutOfRangeException(nameof(attachRequest), "A positive process id is required.");
		ProcessDetailsFromProc(processId, out string? path, out string? detectedAddress, out int detectedPort, out string? detectedEngine);
		int? requestedPort = attachRequest.ConnectionPort is > 0 ? attachRequest.ConnectionPort : detectedPort > 0 ? detectedPort : null;
		int? listeningPort = requestedPort is null ? TryFindListeningPortForPid(processId) : null;
		int port = requestedPort ?? listeningPort ?? 55555;
		string? address = !string.IsNullOrWhiteSpace(attachRequest.ConnectionAddress)
			? attachRequest.ConnectionAddress
			: detectedAddress ?? "127.0.0.1";
		string? engineId = DebugProgramEngines.IsKnown(attachRequest.EngineId) ? attachRequest.EngineId : detectedEngine;
		var request = new DapLaunchRequest(
			path ?? $"process:{processId}",
			DebugEngine: engineId ?? DebugProgramEngines.UnityConnect)
		{
			ConnectionAddress = address,
			ConnectionPort = port,
			ProcessIsSuspended = attachRequest.ProcessIsSuspended,
			MonoExecutablePath = attachRequest.MonoExecutablePath,
		};
		await EnsureNoActiveSessionAsync().ConfigureAwait(false);
		lock (_gate)
		{
			_sessionVersion++;
			_sessionId = Guid.NewGuid().ToString("N");
			_startedAt = DateTimeOffset.UtcNow;
			_engineId = engineId ?? DebugProgramEngines.UnityConnect;
			_request = request;
			_stopAtStart = false;
			_process = null;
			_pid = processId;
			_isStopped = false;
			_terminatedRaised = false;
			_sessionConfigured = false;
			_currentSession = new DebugSessionInfo(_sessionId, processId, request.ProgramPath, StateLaunching, _startedAt);
			_capabilities = BuildCapabilities();
			_seenModuleIds.Clear();
			_activeRequests.Clear();
			_requestToId.Clear();
			_functionRequests.Clear();
			_breakInfos.Clear();
			_specsById.Clear();
			_breakFileById.Clear();
			_hitCounts.Clear();
			_hitConditions.Clear();
			_frames.Clear();
			_refs.Clear();
			_modules.Clear();
			_mainThread = null;
			_stopThread = null;
			_lastThread = null;
		}
		ResetStartedTcs();
		int connectPort = request.ConnectionPort.GetValueOrDefault(55555);
		string connectAddress = request.ConnectionAddress ?? "127.0.0.1";
		try
		{
			var vm = await ConnectWithRetryAsync(connectAddress, connectPort, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
			lock (_gate) _vm = vm;
			InitializeVmEvents(vm);
			_eventPump = Task.Run(() => EventPumpLoopAsync(vm, _sessionVersion));
			try { await _startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false); } catch (TimeoutException) { }
			if (request.ProcessIsSuspended)
				await ContinueCoreAsync().ConfigureAwait(false);
			DebugSessionInfo info;
			lock (_gate)
			{
				_sessionConfigured = true;
				string state = _isStopped ? StateStopped : StateRunning;
				_currentSession = (_currentSession ?? new DebugSessionInfo(_sessionId, processId, request.ProgramPath, state, _startedAt)) with
				{
					ProcessId = _pid > 0 ? _pid : processId,
					FilePath = request.ProgramPath,
					State = state,
				};
				info = _currentSession;
			}
			RaiseSessionChanged(info);
			return info;
		}
		catch (Exception ex)
		{
			lock (_gate)
			{
				_vm = null;
				_isStopped = false;
			}
			throw new InvalidOperationException($"Could not attach to Mono/Unity process {processId} on {connectAddress}:{connectPort}: {ex.Message}", ex);
		}
	}

	internal DebuggerAdapterCapabilities BuildCapabilities() => DebuggerEngineCapabilities.Mono();

	private void ResetStartedTcs()
	{
		_startedReset = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
	}

	private TaskCompletionSource _startedReset = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private async Task EnsureNoActiveSessionAsync()
	{
		VirtualMachine? vm;
		Process? process;
		lock (_gate)
		{
			vm = _vm;
			process = _process;
		}
		if (vm is not null)
		{
			try
			{
				lock (_vmLock) vm.Detach();
			}
			catch
			{
			}
		}
		if (process is not null)
			CleanupProcess(process);
		lock (_gate)
		{
			_vm = null;
			_process = null;
		}
		await Task.CompletedTask.ConfigureAwait(false);
	}

	private static string ResolveWorkingDirectory(DapLaunchRequest request, string fullPath)
	{
		if (string.IsNullOrWhiteSpace(request.WorkingDirectory))
		{
			string? dir = null;
			try { dir = Path.GetDirectoryName(fullPath); } catch { }
			return string.IsNullOrWhiteSpace(dir) ? Environment.CurrentDirectory : dir!;
		}
		string full = Path.GetFullPath(request.WorkingDirectory!);
		if (!Directory.Exists(full))
			throw new DirectoryNotFoundException($"Working directory not found: '{full}'.");
		return full;
	}

	private static Dictionary<string, string> BuildEnvironment(DapLaunchRequest request)
	{
		var env = new Dictionary<string, string>(StringComparer.Ordinal);
		if (request.EnvironmentVariables is not null)
		{
			foreach (var pair in request.EnvironmentVariables)
			{
				if (string.IsNullOrWhiteSpace(pair.Key))
					throw new ArgumentException("Environment variable names cannot be empty.", nameof(request));
				if (pair.Key.Contains('='))
					throw new ArgumentException($"Environment variable name '{pair.Key}' cannot contain '='.", nameof(request));
				env[pair.Key] = pair.Value ?? "";
			}
		}
		return env;
	}

	private static string? ResolveMonoExecutable(string? configured, string engineId)
	{
		if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
			return Path.GetFullPath(configured);
		string? env = Environment.GetEnvironmentVariable("MONO_PATH_EXE");
		if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
			return Path.GetFullPath(env);
		string exeName = OperatingSystem.IsWindows() ? "mono.exe" : "mono";
		var candidates = new List<string>();
		string path = Environment.GetEnvironmentVariable("PATH") ?? "";
		foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			try
			{
				candidates.Add(Path.Combine(dir.Trim(), exeName));
				if (!OperatingSystem.IsWindows())
					candidates.Add(Path.Combine(dir.Trim(), "mono-sgen"));
			}
			catch
			{
			}
		}
		if (OperatingSystem.IsWindows())
		{
			candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Mono", "bin", "mono.exe"));
			candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Mono", "bin", "mono.exe"));
		}
		foreach (string candidate in candidates)
		{
			try
			{
				if (File.Exists(candidate))
					return Path.GetFullPath(candidate);
			}
			catch
			{
			}
		}
		return null;
	}

	internal static IReadOnlyList<string> BuildMonoLaunchArguments(string targetPath, string address, int port, string? programArguments)
	{
		// Mono grammar: mono [options] targetPath [program args]. User program arguments always
		// follow the target assembly, never before it.
		var args = new List<string>
		{
			"--debug",
			$"--debugger-agent=transport=dt_socket,server=y,address={address}:{port}",
			targetPath,
		};
		if (!string.IsNullOrWhiteSpace(programArguments))
			args.AddRange(CommandLineSplitter.Split(programArguments));
		return args;
	}

	private static Process StartMonoProcess(string monoExe, string targetPath, DapLaunchRequest request, string workingDir,
		Dictionary<string, string> env, string address, int port)
	{
		if (!File.Exists(monoExe))
			throw new FileNotFoundException($"Mono executable was not found ('{monoExe}'). Install Mono or set MONO_PATH_EXE / MonoExecutablePath.", monoExe);
		var args = BuildMonoLaunchArguments(targetPath, address, port, request.Arguments);
		return StartProcess(monoExe, args, workingDir, env);
	}

	private static Process StartUnityProcess(string targetPath, DapLaunchRequest request, string workingDir,
		Dictionary<string, string> env, string address, int port)
	{
		env["DNSPY_UNITY_DBG"] = $"--debugger-agent=transport=dt_socket,server=y,address={address}:{port},defer=y" +
			(request.PreventManagedDebuggerDetection ? "" : ",no-hide-debugger");
		env["DNSPY_UNITY_DBG2"] = $"--debugger-agent=transport=dt_socket,server=y,address={address}:{port},suspend=n" +
			(request.PreventManagedDebuggerDetection ? "" : ",no-hide-debugger");
		var args = string.IsNullOrWhiteSpace(request.Arguments) ? new List<string>() : CommandLineSplitter.Split(request.Arguments).ToList();
		return StartProcess(targetPath, args, workingDir, env);
	}

	private static Process StartProcess(string fileName, IReadOnlyList<string> args, string workingDir, Dictionary<string, string> env)
	{
		var psi = new ProcessStartInfo(fileName)
		{
			WorkingDirectory = workingDir,
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = false,
			CreateNoWindow = true,
		};
		foreach (string arg in args)
			psi.ArgumentList.Add(arg);
		foreach (var pair in env)
			psi.Environment[pair.Key] = pair.Value;
		return Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{fileName}'.");
	}

	private static async Task<VirtualMachine> ConnectWithRetryAsync(string address, int port, TimeSpan timeout, CancellationToken cancellationToken)
	{
		if (!IPAddress.TryParse(address, out var ip))
		{
			var resolved = Dns.GetHostAddresses(address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
			ip = resolved ?? IPAddress.Loopback;
		}
		var endPoint = new IPEndPoint(ip, port);
		var start = DateTime.UtcNow;
		Exception? last = null;
		while (DateTime.UtcNow - start < timeout)
		{
			cancellationToken.ThrowIfCancellationRequested();
			try
			{
				var remaining = timeout - (DateTime.UtcNow - start);
				using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				cts.CancelAfter(remaining < TimeSpan.FromSeconds(1) ? TimeSpan.FromMilliseconds(250) : TimeSpan.FromSeconds(2));
				var vmTask = VirtualMachineManager.ConnectAsync(endPoint, null, cts.Token);
				var completed = await Task.WhenAny(vmTask, Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken)).ConfigureAwait(false);
				if (completed == vmTask)
					return await vmTask.ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				last = ex;
			}
			await Task.Delay(50, cancellationToken).ConfigureAwait(false);
		}
		throw new InvalidOperationException($"Could not connect to the Mono/Unity debugger agent at {address}:{port} within {timeout.TotalSeconds:0.#}s" +
			(last is null ? "." : $": {last.Message}"), last);
	}

	private static int FindFreeTcpPort()
	{
		try
		{
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			int port = ((IPEndPoint)listener.LocalEndpoint).Port;
			listener.Stop();
			return port;
		}
		catch
		{
			return 55555;
		}
	}

	private void AttachProcessOutput(Process process)
	{
		_ = Task.Run(async () =>
		{
			try
			{
				var outTask = PumpStreamAsync(process.StandardOutput, DebugOutputCategory.ProgramStdout);
				var errTask = PumpStreamAsync(process.StandardError, DebugOutputCategory.ProgramStderr);
				await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
			}
			catch
			{
			}
		});
	}

	private async Task PumpStreamAsync(StreamReader reader, DebugOutputCategory category)
	{
		try
		{
			char[] buffer = new char[2048];
			int read;
			while ((read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
			{
				string text = new string(buffer, 0, read);
				EmitOutput(text, category, text);
			}
		}
		catch
		{
		}
	}

	private void InitializeVmEvents(VirtualMachine vm)
	{
		lock (_vmLock)
		{
			try
			{
				vm.EnableEvents(new[]
				{
					EventType.AssemblyLoad, EventType.AssemblyUnload, EventType.ThreadStart, EventType.ThreadDeath,
					EventType.AppDomainCreate, EventType.AppDomainUnload, EventType.UserLog,
				}, SuspendPolicy.All);
				if (!_ignoreBreakInstructions && vm.Version.AtLeast(2, 5))
					vm.EnableEvents(new[] { EventType.UserBreak }, SuspendPolicy.All);
				// Thread start/death events should not suspend the VM.
				vm.EnableEvents(new[] { EventType.ThreadStart, EventType.ThreadDeath }, SuspendPolicy.None);
			}
			catch (VMDisconnectedException)
			{
			}
			catch
			{
			}
			ApplyExceptionRequestsLocked(vm);
		}
	}

	/// <summary>
	/// Enables only the exception event requests required by the current
	/// <see cref="DapExceptionSettings"/>: uncaught exceptions are always requested unless
	/// IgnoreUnhandledExceptions is set; caught exceptions are requested when break-on-all or any
	/// per-type filter/condition is configured. Client-side filtering in HandleEventSetAsync
	/// applies type/module conditions and ignores non-matching events.
	/// </summary>
	private void ApplyExceptionRequestsLocked(VirtualMachine vm)
	{
		try
		{
			if (_uncaughtExceptionRequest is not null)
			{
				try { _uncaughtExceptionRequest.Disable(); } catch { }
				_uncaughtExceptionRequest = null;
			}
			if (_caughtExceptionRequest is not null)
			{
				try { _caughtExceptionRequest.Disable(); } catch { }
				_caughtExceptionRequest = null;
			}
			DapExceptionSettings? settings;
			lock (_gate) settings = _pendingExceptionSettings;
			DapExceptionSettings effective = settings ?? new DapExceptionSettings(Array.Empty<string>());
			bool needCaught = NeedsCaughtExceptionEvents(effective);
			bool needUncaught = !effective.IgnoreUnhandledExceptions;
			if (needUncaught)
			{
				var uncaught = vm.Version.AtLeast(2, 1)
					? vm.CreateExceptionRequest(null, false, true)
					: vm.CreateExceptionRequest(null, true, true);
				uncaught.Enable();
				_uncaughtExceptionRequest = uncaught;
			}
			if (needCaught && vm.Version.AtLeast(2, 1))
			{
				var caught = vm.CreateExceptionRequest(null, true, false);
				caught.Enable();
				_caughtExceptionRequest = caught;
			}
			_exceptionRequestsNeedResync = false;
		}
		catch (VMDisconnectedException)
		{
		}
		catch (Exception)
		{
			_exceptionRequestsNeedResync = true;
		}
	}

	internal static bool NeedsCaughtExceptionEvents(DapExceptionSettings settings)
	{
		if (settings.BreakOnAll)
			return true;
		if ((settings.Filters ?? Array.Empty<string>()).Any(f => !string.IsNullOrWhiteSpace(f) &&
			!string.Equals(f, "uncaught", StringComparison.OrdinalIgnoreCase) &&
			!string.Equals(f, "unhandled", StringComparison.OrdinalIgnoreCase)))
			return true;
		if (settings.FilterOptions is { Count: > 0 })
			return true;
		if (settings.Conditions is { Count: > 0 } && settings.Conditions.Any(c => c is not null && c.BreakWhenThrown))
			return true;
		return false;
	}

	private ExceptionEventRequest? _uncaughtExceptionRequest;
	private ExceptionEventRequest? _caughtExceptionRequest;
	private bool _exceptionRequestsNeedResync = true;

	private async Task EventPumpLoopAsync(VirtualMachine vm, long sessionVersion)
	{
		try
		{
			while (!_disposed && sessionVersion == _sessionVersion)
			{
				// GetNextEventSet only waits on the local event queue; do not hold _vmLock while
				// blocked or inspection calls (threads/stack/evaluate) deadlock on a stopped VM.
				EventSet eventSet = vm.GetNextEventSet();
				await HandleEventSetAsync(vm, eventSet, sessionVersion).ConfigureAwait(false);
				if (vm is null)
					break;
				lock (_gate)
				{
					if (sessionVersion != _sessionVersion)
						break;
				}
			}
		}
		catch (VMDisconnectedException)
		{
			HandleTerminated(-1);
		}
		catch (Exception)
		{
			lock (_gate)
			{
				if (sessionVersion == _sessionVersion && _vm is not null && !_terminatedRaised)
				{
					_terminatedRaised = true;
				}
			}
		}
	}

	private async Task HandleEventSetAsync(VirtualMachine vm, EventSet eventSet, long sessionVersion)
	{
		ExceptionEvent? stopException = null;
		BreakpointEvent? stopBreakpoint = null;
		ThreadMirror? stoppedThread = null;
		string stopReason = "";
		bool stop = false;
		bool terminate = false;
		string? stopModuleLoadText = null;
		int exitCode = -1;
		var moduleLoads = new List<DebuggerModuleInfo>();
		var moduleUnloads = new List<string>();
		var threadDeaths = new List<int>();
		var loadedAssemblies = new List<AssemblyMirror>();
		DapModuleBreakpointSpec? moduleLoadPauseSpec = null;
		DebuggerModuleInfo? moduleLoadPauseInfo = null;
		EventType? firstType = eventSet.Events.Length > 0 ? eventSet.Events[0].EventType : (EventType?)null;

		foreach (var evt in eventSet.Events)
		{
			switch (evt.EventType)
			{
				case EventType.VMStart:
				{
					stoppedThread = evt.Thread;
					if (stoppedThread is not null && _mainThread is null)
						_mainThread = stoppedThread;
					EnumerateLoadedAssemblies(vm);
					await BindPendingBreakpointsAsync(vm).ConfigureAwait(false);
					if (_stopAtStart)
					{
						stop = true;
						stopReason = (_request?.BreakAt == DapBreakAtKind.CreateProcess) ? "createProcess" : "entry";
					}
					_startedTcs.TrySetResult();
					_startedReset.TrySetResult();
					break;
				}
				case EventType.AssemblyLoad:
				{
					if (evt is AssemblyLoadEvent ale)
					{
						try
						{
							var asm = ale.Assembly;
							string loc = asm?.Location ?? "";
							string id = string.IsNullOrWhiteSpace(loc) ? asm?.GetName()?.Name ?? "assembly" : loc;
							var info = CreateModuleInfo(asm, id);
							lock (_moduleGate)
							{
								if (!_modules.ContainsKey(id))
								{
									_modules[id] = info;
									_seenModuleIds[id] = 0;
								}
								else
								{
									_modules[id] = info;
								}
							}
							moduleLoads.Add(info);
							if (asm is not null)
								loadedAssemblies.Add(asm);
							if (asm is not null)
							{
								var moduleSpecs = GetModuleBreakpointsSnapshot();
								foreach (var spec in moduleSpecs)
								{
									if (!DapModuleBreakpointMatcher.Matches(spec, info.Name, info.Path, info))
										continue;
									if (spec.Kind == DapModuleBreakpointKind.PauseOnLoad)
									{
										if (moduleLoadPauseSpec is null)
										{
											moduleLoadPauseSpec = spec;
											moduleLoadPauseInfo = info;
										}
									}
									else
									{
										BindModuleFunctionBreakpoints(vm, asm, info, spec);
									}
								}
							}
						}
						catch
						{
						}
					}
					break;
				}
				case EventType.AssemblyUnload:
				{
					if (evt is AssemblyUnloadEvent aue)
					{
						try
						{
							string? loc = aue.Assembly?.Location;
							string id = string.IsNullOrWhiteSpace(loc) ? "assembly" : loc;
							lock (_moduleGate)
							{
								if (_modules.Remove(id))
								{
									_seenModuleIds.TryRemove(id, out _);
									moduleUnloads.Add(id);
								}
							}
						}
						catch
						{
						}
					}
					break;
				}
				case EventType.ThreadStart:
					try
					{
						var ts = (ThreadStartEvent)evt;
						if (ts.Thread is not null)
						{
							lock (_gate)
							{
								if (_mainThread is null && !_predictedMainThread)
								{
									_mainThread = ts.Thread;
									_predictedMainThread = true;
								}
							}
						}
					}
					catch
					{
					}
					break;
				case EventType.ThreadDeath:
					try
					{
						if (evt is ThreadDeathEvent tde && tde.Thread is not null)
							threadDeaths.Add(GetThreadId(tde.Thread));
					}
					catch
					{
					}
					break;
				case EventType.UserBreak:
					stoppedThread = evt.Thread;
					stop = true;
					stopReason = "pause";
					break;
				case EventType.Breakpoint:
				{
					if (evt is BreakpointEvent be)
					{
						stoppedThread = be.Thread;
						if (ShouldStopAtBreakpoint(be))
						{
							stop = true;
							stopReason = "breakpoint";
							stopBreakpoint = be;
						}
					}
					break;
				}
				case EventType.Step:
					stoppedThread = evt.Thread;
					stop = true;
					stopReason = "step";
					break;
				case EventType.Exception:
				{
					if (evt is ExceptionEvent ex)
					{
						stoppedThread = ex.Thread;
						ExceptionEventRequest? exRequest = null;
						try { exRequest = ex.TryGetRequest() as ExceptionEventRequest; } catch { }
						bool isUncaught = exRequest is not null && ReferenceEquals(exRequest, _uncaughtExceptionRequest);
						if (ShouldStopOnMonoException(ex, isUncaught, out string? exType, out string? exModule))
						{
							stop = true;
							stopReason = "exception";
							stopException = ex;
							_ = exType;
							_ = exModule;
						}
						else if (isUncaught)
						{
							// Ignored unhandled exceptions still resume so the runtime can terminate
							// the process normally.
							stoppedThread ??= ex.Thread;
						}
					}
					break;
				}
				case EventType.UserLog:
				{
					try
					{
						if (evt is UserLogEvent ule)
							EmitOutput(ule.Message ?? "", DebugOutputCategory.Debugger, ule.Message ?? "");
					}
					catch
					{
					}
					break;
				}
				case EventType.VMDeath:
				{
					if (evt is VMDeathEvent vde)
					{
						try { exitCode = vde.ExitCode; } catch { }
					}
					terminate = true;
					break;
				}
				case EventType.VMDisconnect:
					terminate = true;
					break;
			}
		}

		foreach (var info in moduleLoads)
		{
			EmitOutput($"Module loaded: {info.Name}\n", DebugOutputCategory.ModuleLoad, $"Module loaded: {info.Name}\n");
			RaiseModuleLoaded(info);
		}
		if (moduleLoads.Count > 0 || moduleUnloads.Count > 0)
			RaiseModulesChanged();
		foreach (string id in moduleUnloads)
		{
			EmitOutput($"Module unloaded: {id}\n", DebugOutputCategory.ModuleUnload, $"Module unloaded: {id}\n");
		}
		foreach (int tid in threadDeaths)
		{
			EmitOutput($"Thread {tid} exited.\n", DebugOutputCategory.ThreadExit, $"Thread {tid} exited.\n");
		}

		if (terminate)
		{
			HandleTerminated(exitCode);
			return;
		}

		if (moduleLoadPauseSpec is not null && !stop)
		{
			stop = true;
			stopReason = "module load";
			stoppedThread ??= eventSet.Events.Select(e => e.Thread).FirstOrDefault(t => t is not null) ?? _lastThread;
			stopModuleLoadText = moduleLoadPauseInfo is null ? "Module loaded." : $"Module loaded: {moduleLoadPauseInfo.Name}";
		}

		if (stop)
		{
			if (loadedAssemblies.Count > 0)
			{
				lock (_gate)
					_pendingAssemblySymbolBinds.AddRange(loadedAssemblies);
			}
			ThreadMirror? thread = stoppedThread ?? eventSet.Events.Select(e => e.Thread).FirstOrDefault(t => t is not null);
			if (thread is null && _lastThread is not null)
				thread = _lastThread;
			ThreadMirror? resolvedThread = thread;
			lock (_gate)
			{
				_isStopped = true;
				_stopThread = resolvedThread;
				_lastThread = resolvedThread;
				_stopEpoch++;
				if (_currentSession is not null)
					_currentSession = _currentSession with { State = StateStopped };
			}
			int tid = resolvedThread is null ? 0 : GetThreadId(resolvedThread);
			DebugBreakpointInfo? hit = null;
			if (stopBreakpoint is not null)
			{
				try
				{
					hit = FindBreakpointHitInfo(stopBreakpoint);
				}
				catch
				{
				}
			}
			string? exceptionType = null;
			string? exceptionMessage = null;
			if (stopException is not null)
			{
				try
				{
					exceptionType = stopException.Exception?.Type?.FullName;
					if (stopException.Exception is StringMirror sm)
						exceptionMessage = sm.Value;
				}
				catch
				{
				}
			}
			string? text = stopReason switch
			{
				"breakpoint" => hit is not null ? $"Breakpoint hit at {hit.FilePath}:{hit.Line}" : "Breakpoint hit",
				"step" => "Step completed",
				"pause" => "Paused",
				"entry" => "Stopped at entry point",
				"createProcess" => "Stopped at process creation",
				"module load" => stopModuleLoadText ?? "Module loaded.",
				"exception" => exceptionType is null ? "Exception thrown" : $"Exception thrown: {exceptionType}",
				_ => stopReason
			};
			var sessionInfo = CurrentSession;
			if (sessionInfo is not null)
				RaiseSessionChanged(sessionInfo);
			var stopEvent = new DebugStopEvent(stopReason, tid, text,
				hit is null ? null : new[] { hit }, exceptionType, null, exceptionMessage);
			RaiseStopped(stopEvent);
			return;
		}

		// Non-stopping event set: resume the VM if the event set suspended it.
		if (eventSet.SuspendPolicy == SuspendPolicy.All)
		{
			try
			{
				lock (_vmLock) vm.Resume();
			}
			catch (VMNotSuspendedException)
			{
			}
			catch (VMDisconnectedException)
			{
			}
		}
		// Mono's symbol index for a newly loaded assembly is only populated after the
		// AssemblyLoad event set is resumed; bind its pending source breakpoints now.
		foreach (var asm in loadedAssemblies)
		{
			try { await BindBreakpointsForAssemblyAsync(vm, asm).ConfigureAwait(false); }
			catch { }
		}
		if (loadedAssemblies.Count > 0)
			await FlushPendingAssemblySymbolBindsAsync(vm).ConfigureAwait(false);
	}

	private async Task FlushPendingAssemblySymbolBindsAsync(VirtualMachine vm)
	{
		List<AssemblyMirror> pending;
		lock (_gate)
		{
			if (_pendingAssemblySymbolBinds.Count == 0)
				return;
			pending = _pendingAssemblySymbolBinds.ToList();
			_pendingAssemblySymbolBinds.Clear();
		}
		foreach (var asm in pending)
		{
			try { await BindBreakpointsForAssemblyAsync(vm, asm).ConfigureAwait(false); }
			catch { }
		}
	}

	private bool ShouldStopAtBreakpoint(BreakpointEvent be)
	{
		int requestId;
		BreakpointEventRequest? request = null;
		try { request = be.TryGetRequest() as BreakpointEventRequest; requestId = request?.GetId() ?? -1; } catch { requestId = -1; }
		DapBreakpointSpec? spec = null;
		string filePath = "";
		if (requestId >= 0)
		{
			lock (_gate)
			{
				if (_specsById.TryGetValue(requestId, out var s))
					spec = s;
				_breakFileById.TryGetValue(requestId, out filePath!);
				if (spec is null && request is not null && _functionRequests.TryGetValue(request, out var fspec))
				{
					spec = new DapBreakpointSpec(0, fspec.Condition, fspec.HitCondition, null, fspec.Enabled,
						Filter: null, ConditionKind: DapBreakpointConditionKind.IsTrue, ContinueOnHit: true, Labels: fspec.Labels);
				}
			}
		}
		if (spec is null)
			return true;
		if (!spec.Enabled)
			return false;
		// Baseline order: enabled -> filter -> condition -> hit count -> tracepoint.
		if (!string.IsNullOrWhiteSpace(spec.Filter))
		{
			string? threadName = null;
			try { threadName = be.Thread?.Name; } catch { }
			var ctx = new DapFilterContext(Environment.MachineName, _pid, GetProcessName(), (ulong)GetThreadId(be.Thread), threadName);
			var result = DapBreakpointFilter.Evaluate(spec.Filter, ctx);
			if (!result.Success)
				EmitOutput($"Breakpoint filter error: {result.Error}\n", DebugOutputCategory.Debugger, "Breakpoint filter error");
			else if (!result.Result)
				return false;
		}
		string key = GetBreakpointKey(filePath, spec, requestId);
		if (!string.IsNullOrWhiteSpace(spec.Condition) && be.Thread is not null)
		{
			var eval = EvaluateOnThread(be.Thread, spec.Condition!, requestId);
			if (!eval.Success)
			{
				EmitOutput($"Breakpoint condition error: {eval.Error}\n", DebugOutputCategory.Debugger, "Breakpoint condition error");
			}
			else
			{
				bool truthy = IsTruthy(eval.Result);
				if (spec.ConditionKind == DapBreakpointConditionKind.WhenChanged)
				{
					string value = eval.Result ?? "";
					lock (_gate)
					{
						_whenChanged.TryGetValue(key, out string? previous);
						_whenChanged[key] = value;
						// Baseline WhenChanged skips the first hit (no previous value to compare).
						if (previous is null || previous == value)
							return false;
					}
				}
				else if (!truthy)
				{
					return false;
				}
			}
		}
		int hit;
		lock (_gate)
		{
			_hitCounts.TryGetValue(key, out hit);
			hit++;
			_hitCounts[key] = hit;
		}
		if (!DapHitCount.IsSatisfied(spec.HitCondition, hit))
			return false;
		if (spec.IsTracepoint)
		{
			string message = ExpandTracepointMessage(be, spec.LogMessage!);
			EmitOutput(message + "\n", DebugOutputCategory.Debugger, message + "\n");
			if (spec.ContinueOnHit)
				return false;
		}
		return true;
	}

	private static string GetBreakpointKey(string filePath, DapBreakpointSpec spec, int requestId) =>
		$"{filePath}\0{spec.Line}|{spec.Condition}|{spec.HitCondition}|{spec.LogMessage}|{spec.Filter}|{requestId}";

	private void ClearHitCountsForKeyPrefixLocked(string filePath, int? line = null)
	{
		string prefix = filePath + "\0" + (line is int l ? l.ToString(CultureInfo.InvariantCulture) + "|" : "");
		foreach (string key in _hitCounts.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
			_hitCounts.Remove(key);
		foreach (string key in _whenChanged.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
			_whenChanged.Remove(key);
	}

	private static bool IsTruthy(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
			return false;
		string v = value!.Trim();
		if (bool.TryParse(v, out bool b))
			return b;
		if (v == "0" || v.Equals("null", StringComparison.OrdinalIgnoreCase))
			return false;
		if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
			return l != 0;
		return true;
	}

	private DebugBreakpointInfo? FindBreakpointHitInfo(BreakpointEvent be)
	{
		var request = be.TryGetRequest();
		if (request is BreakpointEventRequest ber)
		{
			lock (_gate)
			{
				if (_requestToId.TryGetValue(ber, out int id) && _breakInfos.TryGetValue(id, out var info))
					return info;
			}
		}
		return null;
	}

	private void EnumerateLoadedAssemblies(VirtualMachine vm)
	{
		try
		{
			foreach (var asm in vm.RootDomain.GetAssemblies())
				AddModule(asm);
		}
		catch
		{
		}
	}

	private void AddModule(AssemblyMirror? asm)
	{
		if (asm is null)
			return;
		try
		{
			string loc = asm.Location ?? "";
			string id = string.IsNullOrWhiteSpace(loc) ? asm.GetName()?.Name ?? "assembly" : loc;
			if (_seenModuleIds.ContainsKey(id))
				return;
			var info = CreateModuleInfo(asm, id);
			lock (_moduleGate)
			{
				if (_modules.ContainsKey(id))
					return;
				_modules[id] = info;
				_seenModuleIds[id] = 0;
			}
			EmitOutput($"Module loaded: {info.Name}\n", DebugOutputCategory.ModuleLoad, $"Module loaded: {info.Name}\n");
			RaiseModuleLoaded(info);
			RaiseModulesChanged();
		}
		catch
		{
		}
	}

	private DebuggerModuleInfo CreateModuleInfo(AssemblyMirror? asm, string id)
	{
		string loc = "";
		string name = id;
		string? symbolStatus = null;
		bool? isDynamic = null;
		string? version = null;
		try
		{
			loc = asm?.Location ?? "";
			name = string.IsNullOrWhiteSpace(loc) ? (asm?.GetName()?.Name ?? "assembly") : Path.GetFileName(loc);
			isDynamic = asm?.IsDynamic;
			try { symbolStatus = asm?.HasDebugInfo == true ? "Symbols loaded" : "Symbols not loaded"; } catch { }
			var an = asm?.GetName();
			if (an is not null)
				version = an.Version?.ToString();
		}
		catch
		{
		}
		int order;
		lock (_moduleGate)
			order = _modules.Count + 1;
		return new DebuggerModuleInfo(id, name, loc, symbolStatus, null, null, version, null, null, isDynamic, null, order, null, GetProcessName(), _pid > 0 ? _pid : 0);
	}

	// ---------------------------------------------------------------------
	// Breakpoints
	// ---------------------------------------------------------------------

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines, CancellationToken cancellationToken = default)
	{
		var specs = (lines ?? Array.Empty<int>()).Select(line => new DapBreakpointSpec(line)).ToList();
		return await SetBreakpointSpecsAsync(filePath, specs, cancellationToken).ConfigureAwait(false);
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		var result = await SetBreakpointSpecsLocalAsync(filePath, breakpoints, cancellationToken).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishCodeBreakpointsAsync(this, filePath, breakpoints ?? Array.Empty<DapBreakpointSpec>(), cancellationToken).ConfigureAwait(false);
		return result;
	}

	private async Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsLocalAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		string fullPath = SafeFullPath(filePath);
		lock (_gate)
		{
			_pendingBreaks[fullPath] = breakpoints?.ToList() ?? new List<DapBreakpointSpec>();
			ClearHitCountsForKeyPrefixLocked(fullPath);
		}
		VirtualMachine? vm;
		lock (_gate) vm = _vm;
		if (vm is null)
		{
			return (breakpoints ?? Array.Empty<DapBreakpointSpec>()).Select(bp => new DebugBreakpointInfo(0, fullPath, bp.Line, false, "Pending: binds when a matching module loads.")).ToList();
		}
		return await BindBreakpointsForFileAsync(vm, fullPath).ConfigureAwait(false);
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetFunctionBreakpointsAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		var result = await SetFunctionBreakpointsLocalAsync(breakpoints, cancellationToken).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishFunctionBreakpointsAsync(this, breakpoints ?? Array.Empty<DapFunctionBreakpointSpec>(), cancellationToken).ConfigureAwait(false);
		return result;
	}

	private async Task<IReadOnlyList<DebugBreakpointInfo>> SetFunctionBreakpointsLocalAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		lock (_gate)
		{
			_pendingFunctionBreaks[""] = breakpoints?.ToList() ?? new List<DapFunctionBreakpointSpec>();
			ClearHitCountsForKeyPrefixLocked("");
		}
		VirtualMachine? vm;
		lock (_gate) vm = _vm;
		if (vm is null)
			return (breakpoints ?? Array.Empty<DapFunctionBreakpointSpec>()).Select(bp => new DebugBreakpointInfo(0, "", 0, false, $"Pending: function '{bp.Name}' binds when a matching module loads.")).ToList();
		return await BindFunctionBreakpointsAsync(vm).ConfigureAwait(false);
	}

	private async Task BindPendingBreakpointsAsync(VirtualMachine vm)
	{
		List<string> files;
		lock (_gate)
			files = _pendingBreaks.Keys.ToList();
		foreach (string file in files)
			await BindBreakpointsForFileAsync(vm, file).ConfigureAwait(false);
		await BindFunctionBreakpointsAsync(vm).ConfigureAwait(false);
	}

	private List<DapModuleBreakpointSpec> GetModuleBreakpointsSnapshot()
	{
		lock (_gate)
			return _pendingModuleBreakpoints.ToList();
	}

	private void BindModuleFunctionBreakpoints(VirtualMachine vm, AssemblyMirror asm, DebuggerModuleInfo info, DapModuleBreakpointSpec spec)
	{
		try
		{
			IReadOnlyList<string> names = !string.IsNullOrWhiteSpace(spec.FunctionName)
				? new[] { spec.FunctionName!.Trim() }
				: ResolveMonoEntryFunctionNames(asm);
			foreach (string name in names)
			{
				MethodMirror? method = ResolveMonoMethodByName(asm, name);
				if (method is null)
					continue;
				BreakpointEventRequest req;
				lock (_vmLock)
				{
					req = vm.CreateBreakpointRequest(method, 0);
					req.Enable();
				}
				int bpId;
				string file = "";
				int line = 0;
				try
				{
					var loc = method.Locations.FirstOrDefault();
					if (loc is not null)
					{
						file = loc.SourceFile ?? "";
						line = loc.LineNumber;
					}
				}
				catch
				{
				}
				lock (_gate)
				{
					bpId = _nextBreakpointId++;
					_functionRequests[req] = new DapFunctionBreakpointSpec(name, Enabled: true);
					_requestToId[req] = bpId;
					_activeRequests.Add(req);
					_breakInfos[bpId] = new DebugBreakpointInfo(bpId, file, line, true, null);
				}
				EmitOutput($"Module breakpoint for {info.Name}: bound function breakpoint '{name}'.\n", DebugOutputCategory.Module, "Module breakpoint bound");
			}
		}
		catch (VMDisconnectedException)
		{
		}
		catch (Exception ex)
		{
			EmitOutput($"Module breakpoint for {info.Name} failed: {ex.Message}\n", DebugOutputCategory.Module, "Module breakpoint failed");
		}
	}

	private static IReadOnlyList<string> ResolveMonoEntryFunctionNames(AssemblyMirror asm)
	{
		var result = new List<string>();
		try
		{
			byte[]? metadata = null;
			try { metadata = asm.GetMetadataBlob(); } catch { }
			if (metadata is null || metadata.Length == 0)
			{
				string? loc = null;
				try { loc = asm.Location; } catch { }
				if (!string.IsNullOrWhiteSpace(loc))
					return DebuggerModuleEntryResolver.ResolveFunctionNames(loc);
				return result;
			}
			using var module = dnlib.DotNet.ModuleDefMD.Load(metadata, new dnlib.DotNet.ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			var globalType = module.Types.FirstOrDefault(t => t.Name == "<Module>");
			var cctor = globalType?.FindStaticConstructor();
			if (cctor is not null)
				result.Add("\u003cModule>\u003a\u003a.cctor");
			var entry = module.EntryPoint;
			if (entry is not null)
				result.Add(FormatMonoFunctionName(entry));
		}
		catch
		{
		}
		return result;
	}

	private static string FormatMonoFunctionName(dnlib.DotNet.MethodDef method)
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

	private static MethodMirror? ResolveMonoMethodByName(AssemblyMirror asm, string name)
	{
		try
		{
			byte[]? metadata = null;
			try { metadata = asm.GetMetadataBlob(); } catch { }
			if (metadata is null || metadata.Length == 0)
				return null;
			using var module = dnlib.DotNet.ModuleDefMD.Load(metadata, new dnlib.DotNet.ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			foreach (var type in module.GetTypes())
			{
				foreach (var method in type.Methods)
				{
					string full = type.FullName + "::" + method.Name;
					string withParams = full + "(" + string.Join(",", method.Parameters.Select(p => p.Type.FullName)) + ")";
					string simple = method.Name.String;
					if (string.Equals(simple, name, StringComparison.Ordinal) ||
						string.Equals(full, name, StringComparison.Ordinal) ||
						string.Equals(withParams, name, StringComparison.Ordinal) ||
						string.Equals(method.FullName, name, StringComparison.Ordinal) ||
						full.EndsWith("." + name, StringComparison.Ordinal) ||
						(name.EndsWith(".cctor", StringComparison.Ordinal) && simple == ".cctor") ||
						(name.EndsWith(".ctor", StringComparison.Ordinal) && simple == ".ctor"))
					{
						return asm.GetMethod(method.MDToken.Raw);
					}
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private async Task BindBreakpointsForAssemblyAsync(VirtualMachine vm, AssemblyMirror? asm)
	{
		if (asm is null)
			return;
		string? loc = null;
		try { loc = asm.Location; } catch { }
		if (string.IsNullOrWhiteSpace(loc))
			return;
		HashSet<string>? files;
		lock (_gate)
			files = _pendingBreaks.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (string file in files)
		{
			// The source file path is not the assembly path; probe the loaded assembly's debug
			// symbols for this source file and bind whenever types from the new assembly use it.
			bool hasTypes = false;
			lock (_vmLock)
			{
				try { hasTypes = vm.GetTypesForSourceFile(file, ignoreCase: true)?.Count > 0; }
				catch { hasTypes = false; }
			}
			if (hasTypes)
				await BindBreakpointsForFileAsync(vm, file).ConfigureAwait(false);
		}
		await BindFunctionBreakpointsAsync(vm).ConfigureAwait(false);
	}

	private async Task<IReadOnlyList<DebugBreakpointInfo>> BindBreakpointsForFileAsync(VirtualMachine vm, string filePath)
	{
		List<DapBreakpointSpec> specs;
		lock (_gate)
		{
			if (!_pendingBreaks.TryGetValue(filePath, out var list))
				return Array.Empty<DebugBreakpointInfo>();
			specs = list.ToList();
		}
		var results = new List<DebugBreakpointInfo>();
		// Remove old requests for this file.
		RemoveBreakpointRequestsForFile(filePath);
		IList<TypeMirror> types = Array.Empty<TypeMirror>();
		for (int attempt = 0; attempt < 40; attempt++)
		{
			lock (_vmLock)
			{
				try
				{
					types = vm.GetTypesForSourceFile(filePath, ignoreCase: true);
				}
				catch
				{
					types = Array.Empty<TypeMirror>();
				}
			}
			if (types.Count > 0)
				break;
			bool stopped;
			lock (_gate) stopped = _isStopped;
			if (stopped)
				break;
			// Attach runs against an already-loaded assembly; Mono publishes its source-file
			// index shortly after resume, so retry briefly while the VM is running.
			await Task.Delay(25).ConfigureAwait(false);
		}
		foreach (var spec in specs)
		{
			int bpId;
			lock (_gate) bpId = _nextBreakpointId++;
			var info = new DebugBreakpointInfo(bpId, filePath, spec.Line, false, spec.Enabled ? "Pending" : "Disabled");
			bool bound = false;
			if (spec.Enabled)
			{
				try
				{
					var location = FindLocationForLine(types, filePath, spec.Line);
					if (location is not null)
					{
						lock (_vmLock)
						{
							var req = vm.CreateBreakpointRequest(location);
							req.Enable();
							lock (_gate)
							{
								_requestToId[req] = bpId;
								_specsById[bpId] = spec;
								_breakFileById[bpId] = filePath;
								_activeRequests.Add(req);
							}
						}
						bound = true;
						info = new DebugBreakpointInfo(bpId, filePath, spec.Line, true, null);
					}
					else
					{
						info = new DebugBreakpointInfo(bpId, filePath, spec.Line, false, "The source line could not be bound in any loaded module.");
					}
				}
				catch (Exception ex)
				{
					info = new DebugBreakpointInfo(bpId, filePath, spec.Line, false, ex.Message);
				}
			}
			lock (_gate)
				_breakInfos[bpId] = info;
			results.Add(info);
		}
		await Task.CompletedTask.ConfigureAwait(false);
		return results;
	}

	private void RemoveBreakpointRequestsForFile(string filePath)
	{
		lock (_gate)
		{
			var remove = _activeRequests.Where(r => _requestToId.TryGetValue(r, out int id) &&
				_breakFileById.TryGetValue(id, out string? file) && string.Equals(file, filePath, StringComparison.OrdinalIgnoreCase)).ToList();
			foreach (var req in remove)
			{
				try { req.Disable(); } catch { }
				if (_requestToId.TryGetValue(req, out int id))
				{
					_requestToId.Remove(req);
					_specsById.Remove(id);
				}
				_activeRequests.Remove(req);
			}
		}
	}

	private Location? FindLocationForLine(IList<TypeMirror> types, string filePath, int line)
	{
		Location? nearest = null;
		int nearestDelta = int.MaxValue;
		foreach (var type in types)
		{
			foreach (var method in type.GetMethods())
			{
				IList<Location> locations;
				try { locations = method.Locations; }
				catch { continue; }
				if (locations is null)
					continue;
				foreach (var loc in locations)
				{
					if (loc.LineNumber == line)
						return loc;
					int delta = Math.Abs(loc.LineNumber - line);
					if (delta < nearestDelta)
					{
						nearestDelta = delta;
						nearest = loc;
					}
				}
			}
		}
		return nearestDelta <= 2 ? nearest : null;
	}

	private async Task<IReadOnlyList<DebugBreakpointInfo>> BindFunctionBreakpointsAsync(VirtualMachine vm)
	{
		List<DapFunctionBreakpointSpec> specs;
		lock (_gate)
		{
			_pendingFunctionBreaks.TryGetValue("", out var list);
			specs = list?.ToList() ?? new List<DapFunctionBreakpointSpec>();
		}
		var results = new List<DebugBreakpointInfo>();
		lock (_gate)
		{
			foreach (var req in _functionRequests.Keys.ToList())
			{
				try { req.Disable(); } catch { }
				_activeRequests.Remove(req);
			}
			_functionRequests.Clear();
		}
		foreach (var spec in specs)
		{
			int bpId;
			lock (_gate) bpId = _nextBreakpointId++;
			if (!spec.Enabled)
			{
				var disabled = new DebugBreakpointInfo(bpId, "", 0, false, "Disabled");
				lock (_gate) _breakInfos[bpId] = disabled;
				results.Add(disabled);
				continue;
			}
			try
			{
				Location? location = FindFunctionLocation(vm, spec.Name);
				if (location is null)
				{
					var pending = new DebugBreakpointInfo(bpId, "", 0, false, $"Pending: function '{spec.Name}' not found in loaded assemblies.");
					lock (_gate) _breakInfos[bpId] = pending;
					results.Add(pending);
					continue;
				}
				BreakpointEventRequest req;
				lock (_vmLock)
				{
					req = vm.CreateBreakpointRequest(location);
					req.Enable();
				}
				var info = new DebugBreakpointInfo(bpId, location.SourceFile ?? "", location.LineNumber, true, null);
				lock (_gate)
				{
					_functionRequests[req] = spec;
					_requestToId[req] = bpId;
					_activeRequests.Add(req);
					_breakInfos[bpId] = info;
				}
				results.Add(info);
			}
			catch (Exception ex)
			{
				var failed = new DebugBreakpointInfo(bpId, "", 0, false, ex.Message);
				lock (_gate) _breakInfos[bpId] = failed;
				results.Add(failed);
			}
		}
		await Task.CompletedTask.ConfigureAwait(false);
		return results;
	}

	private Location? FindFunctionLocation(VirtualMachine vm, string name)
	{
		if (string.IsNullOrWhiteSpace(name))
			return null;
		string normalized = name.Trim();
		foreach (var asm in vm.RootDomain.GetAssemblies())
		{
			try
			{
				byte[]? metadata = null;
				try { metadata = asm.GetMetadataBlob(); } catch { }
				if (metadata is not null && metadata.Length > 0)
				{
					using var module = dnlib.DotNet.ModuleDefMD.Load(metadata, new dnlib.DotNet.ModuleCreationOptions { TryToLoadPdbFromDisk = false });
					foreach (var type in module.GetTypes())
					{
						foreach (var method in type.Methods)
						{
							string full = type.FullName + "::" + method.Name;
							string withParams = full + "(" + string.Join(",", method.Parameters.Select(p => p.Type.FullName)) + ")";
							string simple = method.Name.String;
							if (string.Equals(simple, normalized, StringComparison.Ordinal) ||
								string.Equals(full, normalized, StringComparison.Ordinal) ||
								string.Equals(withParams, normalized, StringComparison.Ordinal) ||
								string.Equals(method.FullName, normalized, StringComparison.Ordinal) ||
								full.EndsWith("." + normalized, StringComparison.Ordinal) ||
								(normalized.EndsWith(".cctor", StringComparison.Ordinal) && simple == ".cctor") ||
								(normalized.EndsWith(".ctor", StringComparison.Ordinal) && simple == ".ctor"))
							{
								var mirrorMethod = asm.GetMethod(method.MDToken.Raw);
								if (mirrorMethod?.Locations is { Count: > 0 } locs)
									return locs[0];
							}
						}
					}
				}
			}
			catch
			{
			}
		}
		return null;
	}

	private string ExpandTracepointMessage(BreakpointEvent be, string template)
	{
		var tokens = TracepointMessageParser.Parse(template, out string? error);
		if (tokens is null)
			return $"<tracepoint syntax error: {error}>";
		MonoFrameRef? frameRef = null;
		try
		{
			var thread = be.Thread;
			if (thread is not null)
			{
				var frames = thread.GetFrames();
				if (frames.Length > 0)
					frameRef = new MonoFrameRef(thread, frames[0]);
			}
		}
		catch
		{
		}
		var sb = new StringBuilder();
		foreach (var token in tokens)
		{
			switch (token.Kind)
			{
				case TracepointTokenKind.Literal:
					sb.Append(token.Text);
					break;
				case TracepointTokenKind.Expression:
					if (frameRef is not null)
					{
						var eval = EvaluateOnFrame(frameRef, token.Text);
						sb.Append(eval.Success ? eval.Result ?? "" : "<error: " + eval.Error + ">");
					}
					break;
				case TracepointTokenKind.Keyword:
					sb.Append(ResolveTracepointKeyword(token.Text, be));
					break;
			}
		}
		return sb.ToString();
	}

	private string ResolveTracepointKeyword(string keyword, BreakpointEvent be)
	{
		string upper = (keyword ?? "").Trim().ToUpperInvariant();
		if (upper == "FUNCTION")
			return be.Method?.FullName ?? "";
		if (upper == "TID")
			return GetThreadId(be.Thread).ToString(CultureInfo.InvariantCulture);
		if (upper == "PID")
			return _pid.ToString(CultureInfo.InvariantCulture);
		if (upper == "TNAME")
		{
			try { return be.Thread?.Name ?? ""; } catch { return ""; }
		}
		if (upper == "PNAME")
			return GetProcessName();
		if (upper.StartsWith("CALLERMODULE", StringComparison.Ordinal))
		{
			try { return Path.GetFileName(be.Method?.DeclaringType?.Assembly?.Location ?? ""); } catch { return ""; }
		}
		if (upper.StartsWith("CALLERTOKEN", StringComparison.Ordinal))
			return be.Method?.MetadataToken is int tok && tok != 0 ? "0x" + tok.ToString("X8", CultureInfo.InvariantCulture) : "";
		if (upper.StartsWith("CALLEROFFSET", StringComparison.Ordinal))
		{
			try { return "0x" + GetFrameILOffset(be.Thread).ToString("X8", CultureInfo.InvariantCulture); } catch { return ""; }
		}
		return "";
	}

	private static int GetFrameILOffset(ThreadMirror? thread)
	{
		try
		{
			var frames = thread?.GetFrames();
			if (frames is { Length: > 0 })
			{
				try { return frames[0].ILOffset; } catch { }
			}
		}
		catch
		{
		}
		return 0;
	}

	// ---------------------------------------------------------------------
	// Execution control
	// ---------------------------------------------------------------------

	public Task ContinueAsync(CancellationToken cancellationToken = default) => ContinueCoreAsync(cancellationToken);

	private async Task ContinueCoreAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		VirtualMachine? vm;
		lock (_gate)
		{
			vm = _vm;
			if (vm is null)
				throw new InvalidOperationException("No active Mono/Unity debug session.");
			if (!_isStopped)
			{
				// Not stopped: just try resume if suspended (attach case).
			}
			_isStopped = false;
			_stopRequested = false;
			ClearStepRequest();
			_frames.Clear();
			_refs.Clear();
		}
		try
		{
			lock (_vmLock)
			{
				try { vm.Resume(); }
				catch (VMNotSuspendedException) { }
			}
			await FlushPendingAssemblySymbolBindsAsync(vm).ConfigureAwait(false);
		}
		catch (VMDisconnectedException)
		{
		}
		RaiseContinued();
		DebugSessionInfo? info;
		lock (_gate)
		{
			if (_currentSession is not null)
				_currentSession = _currentSession with { State = StateRunning };
			info = _currentSession;
		}
		if (info is not null)
			RaiseSessionChanged(info);
		await Task.CompletedTask.ConfigureAwait(false);
	}

	public async Task PauseAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		VirtualMachine? vm;
		lock (_gate)
		{
			vm = _vm;
			if (vm is null)
				throw new InvalidOperationException("No active Mono/Unity debug session.");
			if (_isStopped)
				return;
		}
		try
		{
			lock (_vmLock) vm.Suspend();
		}
		catch (VMDisconnectedException)
		{
			return;
		}
		ThreadMirror? thread = null;
		try
		{
			lock (_vmLock)
				thread = vm.GetThreads().FirstOrDefault(t => t.Id == _lastThread?.Id) ?? vm.GetThreads().FirstOrDefault();
		}
		catch
		{
		}
		lock (_gate)
		{
			_isStopped = true;
			_stopThread = thread;
			_lastThread = thread;
			_stopEpoch++;
			if (_currentSession is not null)
				_currentSession = _currentSession with { State = StateStopped };
		}
		RaiseStopped(new DebugStopEvent("pause", thread is null ? 0 : GetThreadId(thread), "Paused"));
		var info = CurrentSession;
		if (info is not null)
			RaiseSessionChanged(info);
		await Task.CompletedTask.ConfigureAwait(false);
	}

	public Task StepOverAsync(CancellationToken cancellationToken = default) => StepAsync(StepDepth.Over, cancellationToken);
	public Task StepIntoAsync(CancellationToken cancellationToken = default) => StepAsync(StepDepth.Into, cancellationToken);
	public Task StepOutAsync(CancellationToken cancellationToken = default) => StepAsync(StepDepth.Out, cancellationToken);

	private async Task StepAsync(StepDepth depth, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		VirtualMachine? vm;
		ThreadMirror? thread;
		lock (_gate)
		{
			vm = _vm;
			thread = _stopThread ?? _lastThread;
			if (vm is null)
				throw new InvalidOperationException("No active Mono/Unity debug session.");
			if (!_isStopped)
				throw new InvalidOperationException("The process is not paused.");
			ClearStepRequest();
			_isStopped = false;
			_frames.Clear();
			_refs.Clear();
		}
		try
		{
			lock (_vmLock)
			{
				if (thread is null)
					thread = vm.GetThreads().FirstOrDefault();
				if (thread is null)
					throw new InvalidOperationException("No thread is available to step.");
				var request = vm.CreateStepRequest(thread);
				request.Depth = depth;
				request.Size = StepSize.Line;
				request.Filter = StepFilter.None;
				request.Enable();
				_stepRequest = request;
				try { vm.Resume(); } catch (VMNotSuspendedException) { }
			}
		}
		catch (VMDisconnectedException)
		{
		}
		RaiseContinued();
		var info = CurrentSession;
		if (info is not null)
		{
			lock (_gate)
			{
				if (_currentSession is not null)
					_currentSession = _currentSession with { State = StateRunning };
				info = _currentSession;
			}
			RaiseSessionChanged(info!);
		}
		await Task.CompletedTask.ConfigureAwait(false);
	}

	private void ClearStepRequest()
	{
		try
		{
			_stepRequest?.Disable();
		}
		catch
		{
		}
		_stepRequest = null;
	}

	public async Task TerminateAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		VirtualMachine? vm;
		Process? process;
		lock (_gate)
		{
			vm = _vm;
			process = _process;
		}
		if (vm is not null)
		{
			try
			{
				lock (_vmLock) vm.Exit(0);
			}
			catch
			{
			}
		}
		if (process is not null)
			CleanupProcess(process);
		if (_pid > 0 && process is null)
			TryKillProcess(_pid);
		HandleTerminated(0);
		await Task.CompletedTask.ConfigureAwait(false);
	}

	public async Task DetachAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		VirtualMachine? vm;
		lock (_gate) vm = _vm;
		if (vm is not null)
		{
			try
			{
				lock (_vmLock) vm.Detach();
			}
			catch
			{
			}
		}
		lock (_gate)
		{
			_vm = null;
			_process = null;
			_isStopped = false;
			_sessionConfigured = false;
			if (_currentSession is not null)
				_currentSession = _currentSession with { State = StateExited };
		}
		var info = CurrentSession;
		if (info is not null)
			RaiseSessionChanged(info);
		RaiseTerminated();
		await Task.CompletedTask.ConfigureAwait(false);
	}

	private void HandleTerminated(int exitCode)
	{
		bool raise;
		DebugSessionInfo? info;
		VirtualMachine? vm;
		Process? process;
		lock (_gate)
		{
			vm = _vm;
			process = _process;
			_vm = null;
			_process = null;
			_isStopped = false;
			_sessionConfigured = false;
			if (_currentSession is not null)
			{
				_currentSession = _currentSession with { State = StateExited, ExitCode = exitCode >= 0 ? exitCode : _currentSession.ExitCode };
			}
			info = _currentSession;
			raise = !_terminatedRaised;
			if (raise)
			{
				_terminatedRaised = true;
				_terminatedRaised = true;
			}
		}
		try { vm?.Disconnect(); } catch { }
		if (raise && info is not null)
			RaiseSessionChanged(info);
		EmitOutput(exitCode >= 0 ? $"Process exited with code {exitCode}.\n" : "Process exited.\n", DebugOutputCategory.ProcessExit, "Process exited.\n");
		if (raise)
			RaiseTerminated();
	}

	private void RaiseStopped(DebugStopEvent stop)
	{
		if (_disposed)
			return;
		try { Stopped?.Invoke(this, stop); } catch { }
	}
	private void RaiseContinued() { if (!_disposed) try { Continued?.Invoke(this, EventArgs.Empty); } catch { } }
	private void RaiseTerminated() { if (!_disposed) try { Terminated?.Invoke(this, EventArgs.Empty); } catch { } }
	private void RaiseSessionChanged(DebugSessionInfo info) { if (!_disposed) try { SessionChanged?.Invoke(this, info); } catch { } }
	private void RaiseModulesChanged() { if (!_disposed) try { ModulesChanged?.Invoke(this, EventArgs.Empty); } catch { } }
	private void RaiseModuleLoaded(DebuggerModuleInfo module) { if (!_disposed) try { ModuleLoaded?.Invoke(this, module); } catch { } }
	private void RaiseOutput(string legacy) { if (!_disposed) try { OutputReceived?.Invoke(this, legacy); } catch { } }
	private void RaiseOutputEntry(DebugOutputEvent entry) { if (!_disposed) try { OutputEntryReceived?.Invoke(this, entry); } catch { } }
	private void EmitOutput(string text, DebugOutputCategory category, string legacy)
	{
		RaiseOutput(legacy);
		RaiseOutputEntry(new DebugOutputEvent(text, category));
	}

	// ---------------------------------------------------------------------
	// Threads / stack / scopes / variables / evaluation
	// ---------------------------------------------------------------------

	private static int GetThreadId(ThreadMirror? thread)
	{
		if (thread is null)
			return 0;
		try
		{
			if (thread.VirtualMachine.Version.AtLeast(2, 3))
				return (int)thread.TID;
		}
		catch
		{
		}
		return (int)thread.Id;
	}

	private ThreadMirror? FindThread(VirtualMachine vm, int threadId)
	{
		try
		{
			foreach (var t in vm.GetThreads())
			{
				if (GetThreadId(t) == threadId || (int)t.Id == threadId)
					return t;
			}
		}
		catch
		{
		}
		return null;
	}

	public async Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		VirtualMachine? vm;
		lock (_gate) vm = _vm;
		if (vm is null)
			return Array.Empty<DebugThreadInfo>();
		var result = new List<DebugThreadInfo>();
		IList<ThreadMirror> threads;
		lock (_vmLock)
		{
			try { threads = vm.GetThreads(); }
			catch { return result; }
		}
		string processName = GetProcessName();
		foreach (var thread in threads)
		{
			try
			{
				int id = GetThreadId(thread);
				string? name = null;
				try { name = thread.Name; } catch { }
				string kind = ClassifyThreadKind(thread, name);
				string category = kind switch
				{
					"Main" => "Main",
					"Finalizer" => "Finalizer",
					"GC" => "GC",
					"ThreadPool" => "ThreadPool",
					"Terminated" => "Terminated",
					"Worker" => "Worker",
					_ => "Unknown",
				};
				string? state = null;
				try { state = FormatThreadState(thread.ThreadState); } catch { }
				int? suspended = null;
				try { suspended = thread.ThreadState.HasFlag(MST.ThreadState.Suspended) ? 1 : 0; } catch { }
				int? managedId = null;
				try
				{
					long tid = thread.ThreadId;
					if (tid > 0 && tid <= int.MaxValue)
						managedId = (int)tid;
				}
				catch
				{
				}
				string? location = null;
				try
				{
					var frames = thread.GetFrames();
					if (frames.Length > 0)
					{
						var f = frames[0];
						string method = f.Method?.FullName ?? "";
						int line = 0;
						string? file = null;
						try { line = f.LineNumber; file = f.FileName; } catch { }
						location = !string.IsNullOrEmpty(file) ? $"{Path.GetFileName(file)}:{line} {method}" : method;
					}
				}
				catch
				{
				}
				string? appDomain = null;
				try { appDomain = thread.Domain?.FriendlyName; } catch { }
				result.Add(new DebugThreadInfo(id, name ?? "", managedId, category, state, location, processName, _pid > 0 ? _pid : null, appDomain, null, null, suspended, kind));
			}
			catch
			{
			}
		}
		await Task.CompletedTask.ConfigureAwait(false);
		return result;
	}

	private string ClassifyThreadKind(ThreadMirror? thread, string? name)
	{
		if (thread is not null && ReferenceEquals(thread, _mainThread))
			return "Main";
		if (string.Equals(name, "Finalizer", StringComparison.OrdinalIgnoreCase))
			return "Finalizer";
		if (!string.IsNullOrWhiteSpace(name) && (name!.Equals("GC", StringComparison.OrdinalIgnoreCase) || name.Contains("GC", StringComparison.OrdinalIgnoreCase) && name.Contains("Thread", StringComparison.OrdinalIgnoreCase)))
			return "GC";
		bool stopped = false;
		try { stopped = thread?.ThreadState.HasFlag(MST.ThreadState.Stopped) == true; } catch { }
		if (stopped)
			return "Terminated";
		bool tp = false;
		try { tp = thread?.IsThreadPoolThread == true; } catch { }
		if (tp)
			return "ThreadPool";
		if (!string.IsNullOrWhiteSpace(name) && name!.Contains("ThreadPool", StringComparison.OrdinalIgnoreCase))
			return "ThreadPool";
		if (!string.IsNullOrWhiteSpace(name) && name!.Contains("Worker", StringComparison.OrdinalIgnoreCase))
			return "Worker";
		if (_mainThread is null && !_predictedMainThread && thread is not null && !tp && string.IsNullOrWhiteSpace(name))
		{
			_mainThread = thread;
			_predictedMainThread = true;
			return "Main";
		}
		if (!string.IsNullOrWhiteSpace(name) && name!.Contains("Main Thread", StringComparison.OrdinalIgnoreCase))
			return "Main";
		return "Worker";
	}

	private static string FormatThreadState(MST.ThreadState state)
	{
		if (state == 0)
			return "";
		var parts = new List<string>();
		foreach (MST.ThreadState flag in Enum.GetValues(typeof(MST.ThreadState)))
		{
			if (flag == 0)
				continue;
			if (state.HasFlag(flag))
				parts.Add(flag.ToString());
		}
		return string.Join(", ", parts);
	}

	private string GetProcessName()
	{
		try
		{
			if (_pid > 0)
			{
				if (ProcFs.IsAvailable)
				{
					string? name = ProcFs.TryGetProcessName(_pid);
					if (!string.IsNullOrWhiteSpace(name))
						return name!;
				}
				using var p = Process.GetProcessById(_pid);
				return p.ProcessName;
			}
		}
		catch
		{
		}
		return string.IsNullOrWhiteSpace(TargetPath) ? "process" : Path.GetFileNameWithoutExtension(TargetPath);
	}

	public async Task<IReadOnlyList<DebugStackFrameInfo>> GetStackTraceAsync(int threadId, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		VirtualMachine? vm;
		lock (_gate) vm = _vm;
		if (vm is null)
			return Array.Empty<DebugStackFrameInfo>();
		ThreadMirror? thread = FindThread(vm, threadId);
		if (thread is null)
			return Array.Empty<DebugStackFrameInfo>();
		var result = new List<DebugStackFrameInfo>();
		StackFrame[] frames;
		lock (_vmLock)
		{
			try { frames = thread.GetFrames(); }
			catch { return result; }
		}
		lock (_gate)
		{
			foreach (var frame in frames)
			{
				int id = ++_nextFrameId;
				_frames[id] = new MonoFrameRef(thread, frame);
				string methodName = "";
				try { methodName = frame.Method?.FullName ?? ""; } catch { }
				string? source = null;
				int line = 0, column = 0;
				try { source = frame.FileName; } catch { }
				try { line = frame.LineNumber; } catch { }
				try { column = frame.ColumnNumber; } catch { }
				string moduleName = "";
				try { moduleName = Path.GetFileName(frame.Method?.DeclaringType?.Assembly?.Location ?? ""); } catch { }
				string? moduleId = null;
				try { moduleId = frame.Method?.DeclaringType?.Assembly?.Location; } catch { }
				int ilOffset = 0;
				try { ilOffset = frame.ILOffset; } catch { }
				result.Add(new DebugStackFrameInfo(id, methodName, source, line, column, moduleName, false, null, moduleId, ilOffset, null));
			}
		}
		await Task.CompletedTask.ConfigureAwait(false);
		return result;
	}

	public async Task<IReadOnlyList<DebugScopeInfo>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default)
	{
		MonoFrameRef? frameRef = null;
		lock (_gate) _frames.TryGetValue(frameId, out frameRef);
		if (frameRef is null)
			return Array.Empty<DebugScopeInfo>();
		int localsRef, argsRef;
		lock (_gate)
		{
			localsRef = ++_nextRefId;
			argsRef = ++_nextRefId;
			_refs[localsRef] = new MonoScopeRef(frameRef, IsLocals: true);
			_refs[argsRef] = new MonoScopeRef(frameRef, IsLocals: false);
		}
		await Task.CompletedTask.ConfigureAwait(false);
		return new[]
		{
			new DebugScopeInfo("Locals", localsRef, false),
			new DebugScopeInfo("Arguments", argsRef, false),
		};
	}

	public async Task<IReadOnlyList<DebugVariableInfo>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default)
	{
		object? target;
		lock (_gate) _refs.TryGetValue(variablesReference, out target);
		var result = new List<DebugVariableInfo>();
		if (target is MonoScopeRef scope)
		{
			BuildScopeVariables(scope, result);
		}
		else if (target is MonoObjectRef objRef)
		{
			BuildObjectChildren(objRef.Value, result);
		}
		await Task.CompletedTask.ConfigureAwait(false);
		return result;
	}

	private void BuildScopeVariables(MonoScopeRef scope, List<DebugVariableInfo> result)
	{
		var frame = scope.Frame.Frame;
		if (scope.IsLocals)
		{
			try
			{
				foreach (var local in frame.GetVisibleVariables())
				{
					Value? value = null;
					try { value = frame.GetValue(local); } catch { }
					result.Add(MakeVariableInfo(local.Name, value, local.Type?.Name));
				}
			}
			catch
			{
			}
		}
		else
		{
			try
			{
				var parameters = frame.Method?.GetParameters() ?? Array.Empty<ParameterInfoMirror>();
				for (int i = 0; i < parameters.Length; i++)
				{
					Value? value = null;
					try { value = frame.GetArgument(i); } catch { }
					result.Add(MakeVariableInfo(parameters[i].Name ?? $"arg{i}", value, parameters[i].ParameterType?.Name));
				}
			}
			catch
			{
			}
			try
			{
				if (frame.Method is { IsStatic: false })
				{
					Value? thisValue = null;
					try { thisValue = frame.GetThis(); } catch { }
					if (thisValue is not null)
						result.Add(MakeVariableInfo("this", thisValue, thisValue is ObjectMirror om ? om.Type?.Name : null));
				}
			}
			catch
			{
			}
		}
	}

	private DebugVariableInfo MakeVariableInfo(string name, Value? value, string? declaredType)
	{
		if (value is null)
			return new DebugVariableInfo(name, "null", declaredType ?? "object", 0, false, null);
		string text = FormatValue(value);
		string type = declaredType ?? GetValueTypeName(value);
		int childRef = 0;
		if (HasChildren(value))
		{
			lock (_gate)
			{
				childRef = ++_nextRefId;
				_refs[childRef] = new MonoObjectRef(value);
			}
		}
		string? memory = null;
		if (value is ObjectMirror om && om.Address != 0)
			memory = "0x" + om.Address.ToString("X", CultureInfo.InvariantCulture);
		return new DebugVariableInfo(name, text, type, childRef, childRef != 0, memory);
	}

	private static bool HasChildren(Value value) => value switch
	{
		StringMirror => false,
		PrimitiveValue => false,
		EnumMirror => false,
		PointerValue => false,
		ArrayMirror => true,
		StructMirror => true,
		ObjectMirror om => !om.IsCollected && om.Type is not null,
		_ => false,
	};

	private void BuildObjectChildren(Value value, List<DebugVariableInfo> result)
	{
		switch (value)
		{
			case ArrayMirror array:
				try
				{
					int rank = array.Rank;
					int length = Math.Min(array.Length, 10000);
					for (int i = 0; i < length; i++)
					{
						Value? item = null;
						try { item = array[i]; } catch { }
						string label = rank <= 1 ? $"[{array.GetLowerBound(0) + i}]" : FormatArrayCoordinates(array, i);
						result.Add(MakeVariableInfo(label, item, item is null ? null : GetValueTypeName(item)));
					}
				}
				catch
				{
				}
				break;
			case StructMirror sm:
				try
				{
					var fields = sm.Type?.GetFields() ?? Array.Empty<FieldInfoMirror>();
					for (int i = 0; i < fields.Length; i++)
					{
						if (fields[i].IsStatic)
							continue;
						Value? fieldValue = i < sm.Fields.Length ? sm.Fields[i] : null;
						result.Add(MakeVariableInfo(fields[i].Name, fieldValue, fields[i].FieldType?.Name));
					}
				}
				catch
				{
				}
				break;
			case ObjectMirror om:
				try
				{
					if (om.IsCollected || om.Type is null)
						break;
					foreach (var field in GetAllFields(om.Type))
					{
						if (field.IsStatic)
							continue;
						Value? fieldValue = null;
						try { fieldValue = om.GetValue(field); } catch { }
						result.Add(MakeVariableInfo(field.Name, fieldValue, field.FieldType?.Name));
					}
				}
				catch
				{
				}
				break;
		}
	}

	private static string FormatArrayCoordinates(ArrayMirror array, int linearIndex)
	{
		int rank = array.Rank;
		var lengths = new int[rank];
		var lowerBounds = new int[rank];
		for (int d = 0; d < rank; d++)
		{
			lengths[d] = array.GetLength(d);
			lowerBounds[d] = array.GetLowerBound(d);
		}
		var coords = DebuggerArrayIndexMath.ToCoordinates(lengths, lowerBounds, linearIndex);
		return "[" + string.Join(",", coords) + "]";
	}

	private static IEnumerable<FieldInfoMirror> GetAllFields(TypeMirror? type)
	{
		var list = new List<FieldInfoMirror>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		for (var t = type; t is not null; t = t.BaseType)
		{
			FieldInfoMirror[] fields;
			try { fields = t.GetFields(); } catch { break; }
			foreach (var f in fields)
			{
				if (seen.Add(f.Name ?? ""))
					list.Add(f);
			}
		}
		return list;
	}

	private static string GetValueTypeName(Value value) => value switch
	{
		PrimitiveValue pv => pv.Type.ToString(),
		StringMirror => "System.String",
		EnumMirror em => em.Type?.FullName ?? "enum",
		ArrayMirror am => (am.Type?.FullName ?? "array") + "[]",
		StructMirror sm => sm.Type?.FullName ?? "struct",
		ObjectMirror om => om.Type?.FullName ?? "object",
		PointerValue p => p.Type?.FullName ?? "pointer",
		_ => value.GetType().Name
	};

	private string FormatValue(Value value)
	{
		try
		{
			switch (value)
			{
				case PrimitiveValue pv:
				{
					if (pv.Value is null)
						return "null";
					if (pv.Value is bool b)
						return b ? "true" : "false";
					if (pv.Value is char c)
						return "'" + (c == '\'' ? "\\'" : c == '\\' ? "\\\\" : c.ToString()) + "'";
					return Convert.ToString(pv.Value, CultureInfo.InvariantCulture) ?? "null";
				}
				case StringMirror sm:
				{
					string s;
					try { s = sm.Value ?? ""; } catch (Exception ex) { return $"<string error: {ex.Message}>"; }
					if (!_useStringConversion)
						return "System.String";
					return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
				}
				case EnumMirror em:
				{
					try { return em.Type?.Name + "." + em.StringValue; }
					catch { return "enum"; }
				}
				case ArrayMirror am:
					try { return (am.Type?.FullName ?? "array") + "[" + am.Length + "]"; }
					catch { return "array"; }
				case StructMirror sm:
					return sm.Type?.Name ?? "struct";
				case ObjectMirror om:
				{
					if (om.IsCollected)
						return "<collected>";
					return (om.Type?.Name ?? "object") + " { }";
				}
				case PointerValue pv:
					return "0x" + pv.Address.ToString("X", CultureInfo.InvariantCulture);
				default:
					return value.ToString() ?? "";
			}
		}
		catch (Exception ex)
		{
			return "<error: " + ex.Message + ">";
		}
	}

	public async Task<DebugEvaluateResult> EvaluateAsync(int frameId, string expression, CancellationToken cancellationToken = default)
	{
		MonoFrameRef? frameRef = null;
		lock (_gate) _frames.TryGetValue(frameId, out frameRef);
		if (frameRef is null)
			return new DebugEvaluateResult(false, null, null, 0, "No paused stack frame is available to evaluate the expression.");
		var result = EvaluateOnFrame(frameRef, expression);
		await Task.CompletedTask.ConfigureAwait(false);
		return result;
	}

	public Task<DebugEvaluateResult> EvaluateInLanguageAsync(int frameId, string expression, string language, CancellationToken cancellationToken = default)
	{
		if (string.Equals(language, "Visual Basic", StringComparison.OrdinalIgnoreCase))
		{
			if (!VisualBasicExpressionTranslator.TryTranslate(expression, out string csharp, out string? error))
				return Task.FromResult(new DebugEvaluateResult(false, null, null, 0, error ?? "Invalid Visual Basic expression."));
			return EvaluateAsync(frameId, csharp, cancellationToken);
		}
		return EvaluateAsync(frameId, expression, cancellationToken);
	}

	private DebugEvaluateResult EvaluateOnThread(ThreadMirror thread, string expression, int requestId)
	{
		try
		{
			StackFrame[] frames;
			lock (_vmLock) frames = thread.GetFrames();
			if (frames.Length == 0)
				return new DebugEvaluateResult(false, null, null, 0, "No stack frame is available on the stopped thread.");
			var frameRef = new MonoFrameRef(thread, frames[0]);
			return EvaluateOnFrame(frameRef, expression);
		}
		catch (Exception ex)
		{
			return new DebugEvaluateResult(false, null, null, 0, ex.Message);
		}
	}

	private DebugEvaluateResult EvaluateOnFrame(MonoFrameRef frameRef, string expression)
	{
		try
		{
			var evaluator = new MonoExpressionEvaluator(frameRef.Thread.VirtualMachine, frameRef.Thread, _allowPropertyEval, _useStringConversion, FormatValue, GetValueTypeName, name => FindFrameVariable(frameRef, name));
			return evaluator.Evaluate(expression);
		}
		catch (Exception ex)
		{
			return new DebugEvaluateResult(false, null, null, 0, ex.Message);
		}
	}

	private Value? FindFrameVariable(MonoFrameRef frame, string name)
	{
		var sf = frame.Frame;
		try
		{
			if (name == "this")
				return sf.GetThis();
			var local = sf.GetVisibleVariableByName(name);
			if (local is not null)
				return sf.GetValue(local);
			var parameters = sf.Method?.GetParameters() ?? Array.Empty<ParameterInfoMirror>();
			for (int i = 0; i < parameters.Length; i++)
			{
				if (string.Equals(parameters[i].Name, name, StringComparison.Ordinal))
					return sf.GetArgument(i);
			}
		}
		catch
		{
		}
		return null;
	}

	public async Task<bool> SetVariableAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default)
	{
		var result = await SetVariableWithResultAsync(variablesReference, name, value, cancellationToken).ConfigureAwait(false);
		return result.Success;
	}

	public async Task<DebugSetVariableResult> SetVariableWithResultAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default)
	{
		object? target;
		lock (_gate) _refs.TryGetValue(variablesReference, out target);
		try
		{
			var parsed = new MonoExpressionEvaluator(_vm, null, _allowPropertyEval, _useStringConversion, FormatValue, GetValueTypeName, _ => null).ParseLiteral(value);
			if (parsed is null)
				return new DebugSetVariableResult(false, null, null, "Only primitive, string and null values can be edited.");
			if (target is MonoScopeRef scope && scope.IsLocals)
			{
				var local = scope.Frame.Frame.GetVisibleVariableByName(name);
				if (local is null)
					return new DebugSetVariableResult(false, null, null, $"Variable '{name}' was not found.");
				scope.Frame.Frame.SetValue(local, parsed);
				return new DebugSetVariableResult(true, FormatValue(parsed), GetValueTypeName(parsed));
			}
			if (target is MonoScopeRef argumentScope && !argumentScope.IsLocals)
			{
				var parameters = argumentScope.Frame.Frame.Method?.GetParameters() ?? Array.Empty<ParameterInfoMirror>();
				var parameter = parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
				if (parameter is null)
					return new DebugSetVariableResult(false, null, null, $"Argument '{name}' was not found.");
				argumentScope.Frame.Frame.SetValue(parameter, parsed);
				return new DebugSetVariableResult(true, FormatValue(parsed), GetValueTypeName(parsed));
			}
			if (target is MonoObjectRef obj)
			{
				if (obj.Value is ObjectMirror om)
				{
					var field = GetAllFields(om.Type).FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
					if (field is null)
						return new DebugSetVariableResult(false, null, null, $"Field '{name}' was not found.");
					om.SetValue(field, parsed);
					return new DebugSetVariableResult(true, FormatValue(parsed), GetValueTypeName(parsed));
				}
				if (obj.Value is ArrayMirror arr && name.StartsWith("[") && name.EndsWith("]"))
				{
					string inner = name[1..^1];
					var parts = inner.Split(',', StringSplitOptions.TrimEntries);
					if (parts.Length == arr.Rank)
					{
						var coords = new int[parts.Length];
						bool allParsed = true;
						for (int i = 0; i < parts.Length; i++)
						{
							if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out coords[i]))
							{
								allParsed = false;
								break;
							}
						}
						if (allParsed)
						{
							arr.SetValue(parsed, coords);
							return new DebugSetVariableResult(true, FormatValue(parsed), GetValueTypeName(parsed));
						}
					}
					if (parts.Length == 1 && int.TryParse(inner, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) &&
						index >= 0 && index < arr.Length)
					{
						arr[index] = parsed;
						return new DebugSetVariableResult(true, FormatValue(parsed), GetValueTypeName(parsed));
					}
				}
			}
			return new DebugSetVariableResult(false, null, null, "The selected value cannot be modified.");
		}
		catch (Exception ex)
		{
			return new DebugSetVariableResult(false, null, null, ex.Message);
		}
	}

	// ---------------------------------------------------------------------
	// Exception settings, module hooks, freeze/thaw, language, memory, hit counts
	// ---------------------------------------------------------------------

	public async Task SetExceptionBreakpointsAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default)
	{
		await SetExceptionBreakpointsLocalAsync(settings).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishExceptionSettingsAsync(this, settings, cancellationToken).ConfigureAwait(false);
	}

	private Task SetExceptionBreakpointsLocalAsync(DapExceptionSettings settings)
	{
		VirtualMachine? vm;
		lock (_gate)
		{
			_pendingExceptionSettings = settings;
			vm = _vm;
		}
		if (vm is not null)
		{
			lock (_vmLock)
				ApplyExceptionRequestsLocked(vm);
		}
		else
		{
			lock (_gate)
				_exceptionRequestsNeedResync = true;
		}
		return Task.CompletedTask;
	}

	public async Task SetModuleBreakpointsAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await SetModuleBreakpointsLocalAsync(breakpoints).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishModuleBreakpointsAsync(this, breakpoints ?? Array.Empty<DapModuleBreakpointSpec>(), cancellationToken).ConfigureAwait(false);
	}

	private Task SetModuleBreakpointsLocalAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints)
	{
		lock (_gate)
		{
			_pendingModuleBreakpoints.Clear();
			if (breakpoints is not null)
				_pendingModuleBreakpoints.AddRange(breakpoints.Where(b => b is not null));
		}
		return Task.CompletedTask;
	}

	public Task ApplyCodeBreakpointsFromHubAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default) =>
		SetBreakpointSpecsLocalAsync(filePath, breakpoints, cancellationToken);

	public Task ApplyFunctionBreakpointsFromHubAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default) =>
		SetFunctionBreakpointsLocalAsync(breakpoints, cancellationToken);

	public Task ApplyModuleBreakpointsFromHubAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default) =>
		SetModuleBreakpointsLocalAsync(breakpoints);

	public Task ApplyExceptionSettingsFromHubAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default) =>
		SetExceptionBreakpointsLocalAsync(settings);

	public void ImportConfigurationSnapshot(DebuggerConfigurationSnapshot snapshot)
	{
		ArgumentNullException.ThrowIfNull(snapshot);
		lock (_gate)
		{
			foreach (var set in snapshot.CodeBreakpoints)
				_pendingBreaks[SafeFullPath(set.FilePath)] = set.Breakpoints.ToList();
			_pendingFunctionBreaks[""] = snapshot.FunctionBreakpoints.ToList();
			_pendingModuleBreakpoints.Clear();
			_pendingModuleBreakpoints.AddRange(snapshot.ModuleBreakpoints);
			if (snapshot.ExceptionSettings is not null)
			{
				_pendingExceptionSettings = snapshot.ExceptionSettings;
				_exceptionRequestsNeedResync = true;
			}
		}
	}

	public void AttachConfigurationHub(DebuggerConfigurationHub hub)
	{
		ArgumentNullException.ThrowIfNull(hub);
		if (_hub is not null)
			_hub.Unregister(this);
		_hub = hub;
		hub.Register(this);
	}

	public Task<DebugEngineOperationResult> ReloadAllMethodBodiesAsync(string? modulePath = null, CancellationToken cancellationToken = default) =>
		Task.FromResult(new DebugEngineOperationResult(false, false,
			"Reload All Method Bodies is not supported by the Mono soft debugger engine (the Mono soft debugger protocol has no method-body reload or Edit and Continue operation)."));

	private bool ShouldStopOnMonoException(ExceptionEvent ex, bool isUncaught, out string? exceptionType, out string? exceptionModule)
	{
		exceptionType = null;
		exceptionModule = null;
		try { exceptionType = ex.Exception?.Type?.FullName; } catch { }
		try
		{
			string? loc = null;
			var frames = ex.Thread?.GetFrames();
			if (frames is { Length: > 0 })
				loc = frames[0].Method?.DeclaringType?.Assembly?.Location;
			if (!string.IsNullOrWhiteSpace(loc))
				exceptionModule = Path.GetFileName(loc);
		}
		catch
		{
		}
		DapExceptionSettings? settings;
		lock (_gate) settings = _pendingExceptionSettings;
		return DapExceptionSettingsMatcher.ShouldBreak(settings, exceptionType, isUncaught, exceptionModule);
	}

	public async Task<DebugThreadFreezeResult> FreezeThreadAsync(int threadId, CancellationToken cancellationToken = default)
	{
		await Task.CompletedTask.ConfigureAwait(false);
		return DebugThreadFreezeResult.Unsupported("Thread freeze is not supported by the Mono/Unity soft debugger protocol.");
	}

	public async Task<DebugThreadFreezeResult> ThawThreadAsync(int threadId, CancellationToken cancellationToken = default)
	{
		await Task.CompletedTask.ConfigureAwait(false);
		return DebugThreadFreezeResult.Unsupported("Thread thaw is not supported by the Mono/Unity soft debugger protocol.");
	}

	public void ResetHitCounts(string? filePath = null, int? line = null)
	{
		lock (_gate)
		{
			if (string.IsNullOrWhiteSpace(filePath))
			{
				_hitCounts.Clear();
				_whenChanged.Clear();
				return;
			}
			ClearHitCountsForKeyPrefixLocked(SafeFullPath(filePath), line);
		}
	}

	public async Task<DebugMemoryWriteResult> WriteMemoryAsync(ulong address, byte[] bytes, CancellationToken cancellationToken = default)
	{
		await Task.CompletedTask.ConfigureAwait(false);
		if (_pid <= 0)
			return new DebugMemoryWriteResult(false, address, 0, "No debuggee process id is available.", Source: "OS memory");
		return ProcessMemoryAccess.Write(_pid, address, bytes);
	}

	public Task<DebugThreadFreezeResult> FreezeThreadAsync(int threadId, bool freeze, CancellationToken cancellationToken) =>
		freeze ? FreezeThreadAsync(threadId, cancellationToken) : ThawThreadAsync(threadId, cancellationToken);

	// ---------------------------------------------------------------------
	// Cleanup and helpers
	// ---------------------------------------------------------------------

	private static void CleanupProcess(Process? process)
	{
		if (process is null)
			return;
		try
		{
			if (!process.HasExited)
			{
				process.Kill(entireProcessTree: true);
				process.WaitForExit(2000);
			}
		}
		catch
		{
		}
		try { process.Dispose(); } catch { }
	}

	private static void TryKillProcess(int pid)
	{
		if (pid <= 0 || pid == Environment.ProcessId)
			return;
		try
		{
			using var p = Process.GetProcessById(pid);
			if (!p.HasExited)
			{
				p.Kill(entireProcessTree: true);
				p.WaitForExit(2000);
			}
		}
		catch
		{
		}
	}

	private int? TryGetProcessIdFromVm(VirtualMachine vm)
	{
		try
		{
			if (_process is not null)
				return _process.Id;
			if (vm.TargetProcess is { } target)
				return target.Id;
		}
		catch
		{
		}
		return null;
	}

	private static int? TryFindListenerPid(int port)
	{
		if (OperatingSystem.IsLinux())
		{
			try
			{
				string? targetInode = null;
				foreach (string tcp in new[] { "/proc/net/tcp", "/proc/net/tcp6" })
				{
					if (!File.Exists(tcp))
						continue;
					foreach (string line in File.ReadLines(tcp).Skip(1))
					{
						var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
						if (parts.Length < 10)
							continue;
						string local = parts[1];
						int colon = local.IndexOf(':');
						if (colon < 0)
							continue;
						if (!int.TryParse(local[(colon + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int p) || p != port)
							continue;
						if (parts[3] != "0A") // LISTEN
							continue;
						targetInode = parts[9];
						break;
					}
					if (targetInode is not null)
						break;
				}
				if (targetInode is null)
					return null;
				string socketLink = "socket:[" + targetInode + "]";
				foreach (string procDir in Directory.EnumerateDirectories("/proc"))
				{
					string name = Path.GetFileName(procDir);
					if (!int.TryParse(name, out int pid))
						continue;
					try
					{
						foreach (string fd in Directory.EnumerateFileSystemEntries(Path.Combine(procDir, "fd")))
						{
							try
							{
								string? target = new FileInfo(fd).LinkTarget;
								if (target == socketLink)
									return pid;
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
			}
			catch
			{
			}
			return null;
		}
		if (OperatingSystem.IsWindows())
		{
			foreach (var (portCandidate, pid) in EnumerateWindowsTcpListeners())
			{
				if (portCandidate == port)
					return pid;
			}
		}
		return null;
	}

	internal static int? TryFindListeningPortForPid(int pid)
	{
		if (pid <= 0)
			return null;
		if (OperatingSystem.IsLinux())
		{
			try
			{
				var inodes = new HashSet<string>(StringComparer.Ordinal);
				string procDir = "/proc/" + pid.ToString(CultureInfo.InvariantCulture);
				if (!Directory.Exists(procDir))
					return null;
				foreach (string fd in Directory.EnumerateFileSystemEntries(Path.Combine(procDir, "fd")))
				{
					try
					{
						string? target = new FileInfo(fd).LinkTarget;
						if (target is not null && target.StartsWith("socket:[", StringComparison.Ordinal))
							inodes.Add(target);
					}
					catch
					{
					}
				}
				if (inodes.Count == 0)
					return null;
				var ports = new List<int>();
				foreach (string tcp in new[] { "/proc/net/tcp", "/proc/net/tcp6" })
				{
					if (!File.Exists(tcp))
						continue;
					foreach (string line in File.ReadLines(tcp).Skip(1))
					{
						var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
						if (parts.Length < 10 || parts[3] != "0A")
							continue;
						if (!inodes.Contains("socket:[" + parts[9] + "]"))
							continue;
						int colon = parts[1].IndexOf(':');
						if (colon < 0)
							continue;
						if (!int.TryParse(parts[1][(colon + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int p))
							continue;
						if (!ports.Contains(p))
							ports.Add(p);
					}
				}
				if (ports.Count == 0)
					return null;
				return ports.Contains(55555) ? 55555 : ports[0];
			}
			catch
			{
				return null;
			}
		}
		if (OperatingSystem.IsWindows())
		{
			int? fallback = null;
			foreach (var (port, owner) in EnumerateWindowsTcpListeners())
			{
				if (owner != pid)
					continue;
				if (port == 55555)
					return port;
				fallback ??= port;
			}
			return fallback;
		}
		return null;
	}

	private readonly record struct WinTcpListener(int Port, int OwningPid);

	private static IEnumerable<WinTcpListener> EnumerateWindowsTcpListeners()
	{
		const int AF_INET = 2;
		const int TCP_TABLE_OWNER_PID_LISTENER = 3;
		int size = 0;
		GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
		if (size <= 0)
			yield break;
		IntPtr buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
		try
		{
			uint result = GetExtendedTcpTable(buffer, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
			if (result != 0)
				yield break;
			int count = System.Runtime.InteropServices.Marshal.ReadInt32(buffer);
			IntPtr row = buffer + 4;
			int rowSize = System.Runtime.InteropServices.Marshal.SizeOf<MibTcpRowOwnerPid>();
			for (int i = 0; i < count; i++)
			{
				var item = System.Runtime.InteropServices.Marshal.PtrToStructure<MibTcpRowOwnerPid>(row + i * rowSize);
				int port = (int)(((item.LocalPort & 0xFF) << 8) | ((item.LocalPort >> 8) & 0xFF));
				yield return new WinTcpListener(port, unchecked((int)item.OwningPid));
			}
		}
		finally
		{
			System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
		}
	}

	[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
	private struct MibTcpRowOwnerPid
	{
		public uint State;
		public uint LocalAddress;
		public uint LocalPort;
		public uint RemoteAddress;
		public uint RemotePort;
		public uint OwningPid;
	}

	[System.Runtime.InteropServices.DllImport("iphlpapi.dll", SetLastError = true)]
	private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool bOrder, int ulAf, int tableClass, uint reserved);

	private static void ProcessDetailsFromProc(int pid, out string? path, out string? address, out int port, out string? engineId)
	{
		path = null;
		address = "127.0.0.1";
		port = 55555;
		engineId = DebugProgramEngines.UnityConnect;
		try
		{
			if (ProcFs.IsAvailable)
			{
				path = ProcFs.TryGetProcessName(pid);
				string cmdline = File.Exists($"/proc/{pid}/cmdline") ? File.ReadAllText($"/proc/{pid}/cmdline").Replace('\0', ' ') : "";
				var agent = DebuggerProcessClassifier.ParseDebuggerAgent(cmdline);
				if (!string.IsNullOrWhiteSpace(agent.Address) && agent.Address is not null)
					address = agent.Address!;
				if (agent.Port is int parsedPort)
					port = parsedPort;
				string? exe = null;
				try { exe = new FileInfo($"/proc/{pid}/exe").LinkTarget; } catch { }
				if (!string.IsNullOrWhiteSpace(exe))
					path = exe;
				// Prefer the owned listening port when the command line didn't reveal it.
				if (agent.Port is null && TryFindListeningPortForPid(pid) is int listening)
					port = listening;
				engineId = !string.IsNullOrWhiteSpace(cmdline) && cmdline.Contains("Unity", StringComparison.OrdinalIgnoreCase)
					? DebugProgramEngines.UnityConnect
					: DebugProgramEngines.DotNetFramework;
			}
			else
			{
				var details = DebuggerExtension.TryInspectProcess(pid);
				if (details is not null)
				{
					path = details.FileName;
					if (!string.IsNullOrWhiteSpace(details.DebuggerAgentAddress))
						address = details.DebuggerAgentAddress!;
					if (details.DebuggerAgentPort is int p && p > 0)
						port = p;
					engineId = details.DetectedEngineId ?? (details.IsUnity ? DebugProgramEngines.UnityConnect : DebugProgramEngines.DotNetFramework);
				}
				if (TryFindListeningPortForPid(pid) is int listeningPort)
					port = listeningPort;
			}
		}
		catch
		{
		}
	}

	private static string SafeFullPath(string? path)
	{
		if (string.IsNullOrWhiteSpace(path))
			return "";
		try { return Path.GetFullPath(path); } catch { return path!; }
	}

	public async Task<DebugMemoryReadResult> ReadMemoryAsync(ulong address, int count, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await Task.CompletedTask.ConfigureAwait(false);
		if (_pid <= 0)
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, "No debuggee process id is available.", Unsupported: true, Source: "OS memory");
		return ProcessMemoryAccess.Read(_pid, address, count);
	}

	public async Task<DebugDisassemblyResult> DisassembleAsync(ulong address, int instructionCount = 32, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		int count = Math.Clamp(instructionCount <= 0 ? 32 : instructionCount, 1, 512);
		var memory = ProcessMemoryAccess.Read(_pid, address, Math.Min(Math.Max(count * 16, 64), 4096));
		if (!memory.Success)
			return new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(), memory.Error, Source: "OS memory");
		bool is64 = Environment.Is64BitOperatingSystem;
		return NativeDisassembler.Disassemble(memory.Bytes, address, count, is64, "Iced.Intel (OS process memory)");
	}

	public Task<DebugInstructionPointerResult> ResolveInstructionPointerAsync(int threadId, int frameIndex, DebugStackFrameInfo frame, CancellationToken cancellationToken = default)
	{
		if (TryParseDapAddress(frame.InstructionPointerReference, out ulong ip) && ip != 0)
			return Task.FromResult(new DebugInstructionPointerResult(true, ip, "Mono stack frame instruction pointer", null));
		return Task.FromResult(new DebugInstructionPointerResult(false, 0, "Mono stack walk", "No native instruction pointer is available for this Mono stack frame."));
	}

	public async Task<DebugModuleRangesResult> GetModuleRangesAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await Task.CompletedTask.ConfigureAwait(false);
		if (_pid <= 0)
			return new DebugModuleRangesResult(false, Array.Empty<DebugModuleRangeInfo>(), "No debuggee process id is available.");
		var ranges = EnumerateOsModuleRanges(_pid);
		return ranges.Count > 0
			? new DebugModuleRangesResult(true, ranges, null)
			: new DebugModuleRangesResult(false, Array.Empty<DebugModuleRangeInfo>(), "Could not enumerate OS module mappings for process " + _pid + ".");
	}

	private static List<DebugModuleRangeInfo> EnumerateOsModuleRanges(int pid)
	{
		var result = new List<DebugModuleRangeInfo>();
		if (OperatingSystem.IsLinux())
		{
			try
			{
				var byPath = new Dictionary<string, (ulong Start, ulong End)>(StringComparer.Ordinal);
				foreach (string line in File.ReadLines($"/proc/{pid}/maps"))
				{
					var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
					if (parts.Length < 6)
						continue;
					string range = parts[0];
					int dash = range.IndexOf('-');
					if (dash <= 0)
						continue;
					if (!ulong.TryParse(range[..dash], System.Globalization.NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong start) ||
						!ulong.TryParse(range[(dash + 1)..], System.Globalization.NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong end))
						continue;
					string path = line[(line.LastIndexOf(' ') + 1)..].Trim();
					if (!path.StartsWith('/') || (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !path.Contains(".so", StringComparison.OrdinalIgnoreCase)))
						continue;
					if (path.Contains(" (deleted)", StringComparison.Ordinal))
						path = path.Replace(" (deleted)", "", StringComparison.Ordinal);
					if (byPath.TryGetValue(path, out var existing))
						byPath[path] = (Math.Min(existing.Start, start), Math.Max(existing.End, end));
					else
						byPath[path] = (start, end);
				}
				foreach (var pair in byPath)
				{
					ulong size = pair.Value.End > pair.Value.Start ? pair.Value.End - pair.Value.Start : 0;
					if (pair.Value.Start != 0 && size > 0)
						result.Add(new DebugModuleRangeInfo(pair.Value.Start, size, pair.Key));
				}
			}
			catch
			{
			}
		}
		else if (OperatingSystem.IsWindows())
		{
			try
			{
				using var process = Process.GetProcessById(pid);
				foreach (ProcessModule module in process.Modules)
				{
					if (module.BaseAddress == IntPtr.Zero || module.ModuleMemorySize <= 0)
						continue;
					result.Add(new DebugModuleRangeInfo((ulong)module.BaseAddress.ToInt64(), (ulong)module.ModuleMemorySize, module.FileName));
				}
			}
			catch
			{
			}
		}
		return result;
	}

	public Task<DebugGotoTargetsResult> GotoTargetsAsync(string filePath, int line, int? column = null, CancellationToken cancellationToken = default) =>
		Task.FromResult(new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), "Set Next Statement (gotoTargets) is not supported by the Mono soft debugger engine.", Unsupported: true));

	public Task<DebugSetNextStatementResult> SetNextStatementAsync(int threadId, string filePath, int line, int? column = null, CancellationToken cancellationToken = default) =>
		Task.FromResult(new DebugSetNextStatementResult(false, null, "Set Next Statement is not supported by the Mono soft debugger engine.", Unsupported: true));

	public Task<DebugEngineOperationResult> UnwindToFrameAsync(int threadId, int frameId, CancellationToken cancellationToken = default) =>
		Task.FromResult(new DebugEngineOperationResult(false, false, "Unwind to Frame is not supported by the Mono soft debugger engine."));

	public Task<DebugEngineOperationResult> ApplyEditAndContinueAsync(IReadOnlyList<DebugManagedEdit> edits, CancellationToken cancellationToken = default) =>
		Task.FromResult(new DebugEngineOperationResult(false, false, "Edit and Continue is not supported by the Mono soft debugger engine."));

	private static bool TryParseDapAddress(string? text, out ulong address)
	{
		address = 0;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		string value = text!.Trim();
		if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			value = value[2..];
		return ulong.TryParse(value, System.Globalization.NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address);
	}

	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;
		_hub?.Unregister(this);
		try { _lifetime.Cancel(); } catch { }
		var vm = _vm;
		var process = _process;
		lock (_gate)
		{
			_vm = null;
			_process = null;
			_isStopped = false;
		}
		if (vm is not null)
		{
			try { vm.Detach(); } catch { }
		}
		CleanupProcess(process);
	}

	private sealed record MonoFrameRef(ThreadMirror Thread, StackFrame Frame);
	private sealed record MonoScopeRef(MonoFrameRef Frame, bool IsLocals);
	private sealed record MonoObjectRef(Value Value);
}
