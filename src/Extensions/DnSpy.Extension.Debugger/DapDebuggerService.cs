using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DnSpy.Extensions;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Interactive debugger backed by Samsung netcoredbg over the Debug Adapter Protocol (stdio,
/// Content-Length framed JSON). Supports launch/attach, breakpoints, stepping, threads, stack
/// frames, scopes, variables, expression evaluation and variable modification.
/// </summary>
public sealed class DapDebuggerService : IAdvancedDapDebuggerService, IDapExtendedDebuggerService, IDapModuleDebuggerService,
	IDapFunctionBreakpointService, IDapHitCountResetService, IDapExpressionDebuggerService, IDapModuleLoadEventService,
	IDapThreadFreezeService, IDapMemoryWriteService, IDapEvaluatorLanguageService, IDapAttachRequestService,
	IDapModuleBreakpointService, IDapReloadAllMethodBodiesService, IDebuggerConfigurationTarget, IDebuggerConfigurationHubAttacher
{
	private DebuggerConfigurationHub? _hub;
	private readonly List<DapModuleBreakpointSpec> _moduleBreakpoints = new();
	private readonly List<DapFunctionBreakpointSpec> _moduleFunctionBreakpoints = new();
	private readonly Dictionary<string, string> _pauseOnLoadFunctionNames = new(StringComparer.Ordinal);
	private string? _pendingModuleLoadPauseText;
	private static readonly Regex TraceExpressionRegex = new(@"\{([^{}]+)\}", RegexOptions.Compiled);
	private const string StateRunning = "Running";
	private const string StateStopped = "Stopped";
	private const string StateExited = "Exited";
	private const string StateLaunching = "Launching";

	private static readonly TimeSpan InitializeTimeout = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan ConfigurationDoneTimeout = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan ControlRequestTimeout = TimeSpan.FromSeconds(5);
	private static readonly TimeSpan TerminateRequestTimeout = TimeSpan.FromSeconds(2);

	private readonly object _gate = new();
	private readonly SemaphoreSlim _operationLock = new(1, 1);
	private readonly BlockingCollection<Action> _eventQueue = new();
	private readonly Task _eventPump;
	private readonly Dictionary<string, List<DapBreakpointSpec>> _pendingBreakpoints = new(StringComparer.Ordinal);
	private readonly Dictionary<int, DebugBreakpointInfo> _breakpointsById = new();
	private readonly Dictionary<int, DapBreakpointSpec> _breakpointSpecsById = new();
	private readonly Dictionary<string, int> _hitCounts = new(StringComparer.Ordinal);
	private readonly Dictionary<string, string> _whenChangedValues = new(StringComparer.Ordinal);
	private readonly Dictionary<string, string> _moduleNames = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, DebuggerModuleInfo> _modules = new(StringComparer.Ordinal);
	private readonly List<DapFunctionBreakpointSpec> _pendingFunctionBreakpoints = new();
	private readonly Dictionary<int, DapFunctionBreakpointSpec> _functionSpecsById = new();
	private readonly Dictionary<string, int> _functionHitCounts = new(StringComparer.Ordinal);
	private DapExceptionSettings? _pendingExceptionSettings;
	private DebuggerAdapterCapabilities _adapterCapabilities = new();

	// Real process memory / native disassembly fallback state (ClrMD attach is read-only and lazy).
	private ClrMdMemoryService? _clrMdMemory;
	private int _clrMdPid;
	private string? _clrMdAttachError;
	private bool _dapReadMemoryUnsupported;
	private string? _dapReadMemoryAdapterError;
	private bool _dapDisassembleUnsupported;
	private string? _dapDisassembleAdapterError;
	private bool _gotoTargetsUnsupported;
	private string? _gotoTargetsAdapterError;
	private bool _dapWriteMemoryUnsupported;
	private string? _dapWriteMemoryAdapterError;
	private readonly object _memoryGate = new();
	private int _moduleLoadOrder;
	private bool _propertyEvalAndFunctionCalls = true;
	private bool _useStringConversionFunction = true;
	private string _evaluatorLanguage = "C#";

	private DapClient? _client;
	private bool _sessionConfigured;
	private bool _sessionIsAttach;
	private DebugSessionInfo? _currentSession;
	private bool _isStopped;
	private int _lastStoppedThreadId;
	private int _lastKnownThreadId;
	private int _stopEpoch;
	private int _debuggeePid;
	private bool _terminatedRaised;
	private TaskCompletionSource _initializedEventTcs = NewSignal();
	private TaskCompletionSource<int> _processEventTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private Task _cleanupTask = Task.CompletedTask;
	private volatile bool _disposed;

	public DapDebuggerService()
	{
		_eventPump = Task.Run(EventPumpLoop);
	}

	public event EventHandler<DebugStopEvent>? Stopped;
	public event EventHandler? Continued;
	public event EventHandler<string>? OutputReceived;
	public event EventHandler<DebugOutputEvent>? OutputEntryReceived;
	public event EventHandler<DebugSessionInfo>? SessionChanged;
	public event EventHandler? Terminated;
	public event EventHandler? ModulesChanged;
	public event EventHandler<DebuggerModuleInfo>? ModuleLoaded;

	public IReadOnlyList<DebuggerModuleInfo> Modules
	{
		get
		{
			lock (_gate)
				return _modules.Values.ToList();
		}
	}

	public DebugSessionInfo? CurrentSession
	{
		get
		{
			lock (_gate)
				return _currentSession;
		}
	}

	public DebuggerAdapterCapabilities AdapterCapabilities
	{
		get
		{
			lock (_gate)
				return _adapterCapabilities;
		}
	}

	public bool IsStopped
	{
		get
		{
			lock (_gate)
				return _isStopped;
		}
	}

	// ---------------------------------------------------------------------
	// Path discovery
	// ---------------------------------------------------------------------

	private static string NetCoreDbgExecutableName => OperatingSystem.IsWindows() ? "netcoredbg.exe" : "netcoredbg";

	public string? FindNetCoreDbgPath()
	{
		string? fromEnvironment = Environment.GetEnvironmentVariable("NETCOREDBG_PATH");
		if (!string.IsNullOrWhiteSpace(fromEnvironment))
		{
			string? resolved = TryResolveExecutable(fromEnvironment, NetCoreDbgExecutableName);
			if (resolved is not null)
				return resolved;
		}

		const string primaryFolder = "netcoredbg";
		string? fallbackFolder = OperatingSystem.IsWindows() ? "netcoredbg-win64" : null;
		foreach (var baseDirectory in EnumerateSearchRoots())
		{
			string? resolved = TryResolveExecutable(Path.Combine(baseDirectory, "tools", primaryFolder, NetCoreDbgExecutableName), NetCoreDbgExecutableName);
			if (resolved is not null)
				return resolved;
			if (fallbackFolder is not null)
			{
				resolved = TryResolveExecutable(Path.Combine(baseDirectory, "tools", fallbackFolder, NetCoreDbgExecutableName), NetCoreDbgExecutableName);
				if (resolved is not null)
					return resolved;
			}
			resolved = TryResolveExecutable(Path.Combine(baseDirectory, "tools", primaryFolder), NetCoreDbgExecutableName);
			if (resolved is not null)
				return resolved;
		}

		return null;
	}

	private static IEnumerable<string> EnumerateSearchRoots()
	{
		var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
		var seen = new HashSet<string>(pathComparer);
		var startingDirectories = new List<string>();
		try
		{
			startingDirectories.Add(AppContext.BaseDirectory);
		}
		catch
		{
		}
		try
		{
			startingDirectories.Add(Environment.CurrentDirectory);
		}
		catch
		{
		}

		foreach (var start in startingDirectories)
		{
			if (string.IsNullOrWhiteSpace(start))
				continue;
			string? directory;
			try
			{
				directory = Path.GetFullPath(start);
			}
			catch
			{
				continue;
			}
			while (!string.IsNullOrEmpty(directory))
			{
				if (seen.Add(directory))
					yield return directory;
				string? parent = null;
				try
				{
					parent = Path.GetDirectoryName(directory);
				}
				catch
				{
				}
				if (string.IsNullOrEmpty(parent) || string.Equals(parent, directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
					break;
				directory = parent;
			}
		}
	}

	private static string? TryResolveExecutable(string? path, string executableName)
	{
		if (string.IsNullOrWhiteSpace(path))
			return null;
		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(path.Trim());
		}
		catch
		{
			return null;
		}

		try
		{
			if (Directory.Exists(fullPath))
				fullPath = Path.Combine(fullPath, executableName);
		}
		catch
		{
			return null;
		}

		if (!File.Exists(fullPath) && OperatingSystem.IsWindows() && string.IsNullOrEmpty(Path.GetExtension(fullPath)))
		{
			var withExe = fullPath + ".exe";
			if (File.Exists(withExe))
				fullPath = withExe;
		}

		if (!File.Exists(fullPath))
			return null;

		if (!OperatingSystem.IsWindows())
		{
			try
			{
				const UnixFileMode executeBits = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
				var mode = File.GetUnixFileMode(fullPath);
				if ((mode & executeBits) == 0)
				{
					File.SetUnixFileMode(fullPath, mode | executeBits);
					mode = File.GetUnixFileMode(fullPath);
				}
				if ((mode & executeBits) == 0)
					return null;
			}
			catch
			{
				// If the mode cannot be inspected or changed, still try running the file if it exists.
			}
		}

		return fullPath;
	}

	// ---------------------------------------------------------------------
	// Launch / attach
	// ---------------------------------------------------------------------

	public Task<DebugSessionInfo> LaunchAsync(
		string programPath,
		string? arguments = null,
		string? workingDirectory = null,
		bool stopAtEntry = false,
		CancellationToken cancellationToken = default) =>
		LaunchAsync(
			new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry),
			cancellationToken);

	public async Task<DebugSessionInfo> LaunchAsync(
		DapLaunchRequest request,
		CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(request);
		string programPath = request.ProgramPath;
		if (string.IsNullOrWhiteSpace(programPath))
			throw new ArgumentException("A program path is required to launch the debugger.", nameof(request));

		string fullProgramPath;
		try
		{
			fullProgramPath = Path.GetFullPath(programPath);
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			throw new ArgumentException($"Invalid program path '{programPath}': {ex.Message}", nameof(request), ex);
		}
		if (Directory.Exists(fullProgramPath))
			throw new FileNotFoundException($"The path '{programPath}' is a directory, not a program.", programPath);
		if (!File.Exists(fullProgramPath))
			throw new FileNotFoundException($"Program not found: '{programPath}'.", programPath);

		var launchEnvironment = new Dictionary<string, string>(StringComparer.Ordinal);
		if (request.EnvironmentVariables is not null)
		{
			foreach (var pair in request.EnvironmentVariables)
			{
				if (string.IsNullOrWhiteSpace(pair.Key))
					throw new ArgumentException("Environment variable names cannot be empty.", nameof(request));
				if (pair.Key.Contains('=', StringComparison.Ordinal))
					throw new ArgumentException($"Environment variable name '{pair.Key}' cannot contain '='.", nameof(request));
				launchEnvironment[pair.Key] = pair.Value ?? string.Empty;
			}
		}

		string? netCoreDbgPath = FindNetCoreDbgPath();
		if (netCoreDbgPath is null)
			throw new InvalidOperationException(
				"netcoredbg was not found. Set the NETCOREDBG_PATH environment variable or place the netcoredbg build under tools/netcoredbg/.");

		string? workingDirectory = request.WorkingDirectory;
		string resolvedWorkingDirectory;
		if (!string.IsNullOrWhiteSpace(workingDirectory))
		{
			try
			{
				resolvedWorkingDirectory = Path.GetFullPath(workingDirectory);
			}
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
			{
				throw new ArgumentException($"Invalid working directory '{workingDirectory}': {ex.Message}", nameof(request), ex);
			}
			if (!Directory.Exists(resolvedWorkingDirectory))
				throw new DirectoryNotFoundException($"Working directory not found: '{resolvedWorkingDirectory}'.");
		}
		else
		{
			resolvedWorkingDirectory = Path.GetDirectoryName(fullProgramPath) ?? Environment.CurrentDirectory;
		}

		string? arguments = request.Arguments;
		string[] argumentArray = string.IsNullOrWhiteSpace(arguments)
			? Array.Empty<string>()
			: CommandLineSplitter.Split(arguments).ToArray();

		// ConnectionTimeoutSeconds applies to adapter initialize/launch/configurationDone requests.
		TimeSpan initializeTimeout = request.ConnectionTimeoutSeconds > 0
			? TimeSpan.FromSeconds(request.ConnectionTimeoutSeconds)
			: InitializeTimeout;
		TimeSpan launchTimeout = request.ConnectionTimeoutSeconds > 0
			? TimeSpan.FromSeconds(request.ConnectionTimeoutSeconds)
			: LaunchTimeout;
		TimeSpan configurationTimeout = request.ConnectionTimeoutSeconds > 0
			? TimeSpan.FromSeconds(request.ConnectionTimeoutSeconds)
			: ConfigurationDoneTimeout;

		// Runtime selection: netcoredbg launches the debuggee through the dotnet host, which honours
		// DOTNET_ROLL_FORWARD. Prerelease runtimes also need DOTNET_ROLL_FORWARD_TO_PRERELEASE.
		if (!string.IsNullOrWhiteSpace(request.RuntimeVersion) &&
			!string.Equals(request.RuntimeVersion, "Autodetect", StringComparison.OrdinalIgnoreCase))
		{
			if (!launchEnvironment.ContainsKey("DOTNET_ROLL_FORWARD"))
				launchEnvironment["DOTNET_ROLL_FORWARD"] = "LatestMajor";
			if (request.RuntimeVersion!.Contains('-', StringComparison.Ordinal) &&
				!launchEnvironment.ContainsKey("DOTNET_ROLL_FORWARD_TO_PRERELEASE"))
				launchEnvironment["DOTNET_ROLL_FORWARD_TO_PRERELEASE"] = "1";
		}

		// Host executable: prepend the host directory to PATH for the adapter process so netcoredbg's
		// dotnet host lookup selects the requested host. netcoredbg's DAP launch schema only accepts
		// program/args/env/cwd/stopAtEntry/justMyCode; custom host arguments cannot be passed separately.
		var adapterEnvironment = new Dictionary<string, string>(StringComparer.Ordinal);
		if (request.UseHost && !string.IsNullOrWhiteSpace(request.HostPath))
		{
			string? hostDirectory = null;
			try
			{
				string hostFull = Path.GetFullPath(request.HostPath!);
				hostDirectory = Path.GetDirectoryName(hostFull);
				adapterEnvironment["DOTNET_HOST_PATH"] = hostFull;
			}
			catch
			{
			}
			if (!string.IsNullOrWhiteSpace(hostDirectory) && Directory.Exists(hostDirectory))
			{
				string existingPath = Environment.GetEnvironmentVariable("PATH") ?? "";
				adapterEnvironment["PATH"] = string.IsNullOrEmpty(existingPath)
					? hostDirectory!
					: hostDirectory + Path.PathSeparator + existingPath;
			}
		}

		// Host launch: netcoredbg does not expose a host/executable launch field. When the host is the
		// dotnet muxer (or a compatible host), launching through it with host args + program keeps the
		// requested host executable and arguments in the real launch command.
		string launchProgram = fullProgramPath;
		string[] launchArgs = argumentArray;
		if (request.UseHost && !string.IsNullOrWhiteSpace(request.HostPath))
		{
			string hostFull;
			try
			{
				hostFull = Path.GetFullPath(request.HostPath!);
			}
			catch
			{
				hostFull = "";
			}
			if (hostFull.Length > 0 && File.Exists(hostFull) &&
				!hostFull.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
			{
				var hostArgs = new List<string>();
				if (!string.IsNullOrWhiteSpace(request.HostArguments))
					hostArgs.AddRange(CommandLineSplitter.Split(request.HostArguments));
				hostArgs.Add(fullProgramPath);
				hostArgs.AddRange(argumentArray);
				launchProgram = hostFull;
				launchArgs = hostArgs.ToArray();
			}
		}

		_propertyEvalAndFunctionCalls = request.PropertyEvalAndFunctionCalls;
		_useStringConversionFunction = request.UseStringConversionFunction;
		_evaluatorLanguage = string.IsNullOrWhiteSpace(request.EvaluatorLanguage) ? "C#" : request.EvaluatorLanguage;
		// JIT optimization suppression / async flags are applied through the .NET runtime environment.
		if (launchEnvironment.Count > 0 || request.SuppressJitOptimizationProgramModules || request.SuppressJitOptimizationSystemModules)
		{
			// keep existing user variables; only add defaults when suppressing optimizations.
		}
		if (request.SuppressJitOptimizationProgramModules || request.SuppressJitOptimizationSystemModules)
		{
			if (!launchEnvironment.ContainsKey("DOTNET_TieredCompilation"))
				launchEnvironment["DOTNET_TieredCompilation"] = "0";
			if (!launchEnvironment.ContainsKey("COMPlus_TieredCompilation"))
				launchEnvironment["COMPlus_TieredCompilation"] = "0";
		}
		if (request.SuppressJitOptimizationProgramModules)
		{
			if (!launchEnvironment.ContainsKey("DOTNET_ReadyToRun"))
				launchEnvironment["DOTNET_ReadyToRun"] = "0";
			if (!launchEnvironment.ContainsKey("COMPlus_ReadyToRun"))
				launchEnvironment["COMPlus_ReadyToRun"] = "0";
		}
		if (request.BreakAt == DapBreakAtKind.CreateProcess && !launchEnvironment.ContainsKey("DOTNET_EnableDiagnostics"))
			launchEnvironment["DNSPY_BREAK_AT_CREATEPROCESS"] = "1";
		await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			await CleanupPreviousSessionAsync(terminateDebuggee: true).ConfigureAwait(false);

			var client = new DapClient(netCoreDbgPath, new[] { "--interpreter=vscode" }, null,
				adapterEnvironment.Count == 0 ? null : adapterEnvironment);
			var processTcs = ResetForNewSession(client, fullProgramPath, initialPid: 0, isAttach: false);
			PrepareModuleBreakpointsForLaunch(fullProgramPath);
			try
			{
				await InitializeClientAsync(client, initializeTimeout, cancellationToken).ConfigureAwait(false);
				await ApplyPendingBreakpointsAsync(client, cancellationToken).ConfigureAwait(false);
				await ApplyPendingExceptionBreakpointsAsync(client, cancellationToken).ConfigureAwait(false);

				var launchArguments = new Dictionary<string, object?>
				{
					["program"] = launchProgram,
					["args"] = launchArgs,
					["cwd"] = resolvedWorkingDirectory,
					["stopAtEntry"] = request.EffectiveStopAtEntry || request.BreakAt == DapBreakAtKind.CreateProcess,
					["justMyCode"] = request.JustMyCode,
					["enableStepFiltering"] = true,
					// Patched netcoredbg enables EnC/hot-reload and injects ncdbhook.dll into the
					// debuggee's DOTNET_STARTUP_HOOKS; unpatched adapters ignore this extra field.
					["hotReload"] = true,
					// netcoredbg requires the "env" key to be present on launch; omitting it crashes the adapter.
					// Non-empty user environment variables replace the default empty dictionary.
					["env"] = launchEnvironment,
				};
				var launchResponse = await client.SendRequestAsync("launch", launchArguments, launchTimeout, cancellationToken).ConfigureAwait(false);
				if (!launchResponse.Success)
					throw new InvalidOperationException($"netcoredbg failed to launch '{fullProgramPath}': {launchResponse.Message ?? "unknown error"}");

				var configurationResponse = await client.SendRequestAsync(
					"configurationDone",
					new Dictionary<string, object?>(),
					configurationTimeout,
					cancellationToken).ConfigureAwait(false);
				if (!configurationResponse.Success)
					throw new InvalidOperationException($"netcoredbg rejected 'configurationDone': {configurationResponse.Message ?? "unknown error"}");

				int processId = 0;
				try
				{
					processId = await processTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
				}
				catch (TimeoutException)
				{
					lock (_gate)
						processId = _debuggeePid;
				}

				DebugSessionInfo info;
				lock (_gate)
				{
					bool clientStillCurrent = ReferenceEquals(_client, client);
					if (!clientStillCurrent && _client is not null)
						throw new InvalidOperationException("The debug session was terminated while launching.");
					// The debuggee may have already run to completion (and the adapter been auto-cleaned)
					// before configurationDone returned; keep the Exited session state in that case.
					_sessionConfigured = clientStillCurrent;
					if (processId > 0)
						_debuggeePid = clientStillCurrent ? processId : 0;
					var session = _currentSession ?? new DebugSessionInfo(
						Guid.NewGuid().ToString("N"), processId, fullProgramPath, StateRunning, DateTimeOffset.UtcNow);
					string state = session.State == StateExited
						? StateExited
						: (_isStopped ? StateStopped : StateRunning);
					session = session with { ProcessId = processId, FilePath = fullProgramPath, State = state };
					_currentSession = session;
					info = session;
				}
				if (info.State != StateExited)
					RaiseSessionChanged(info);
				return info;
			}
			catch
			{
				await DiscardFailedLaunchAsync(client, netCoreDbgPath).ConfigureAwait(false);
				throw;
			}
		}
		finally
		{
			_operationLock.Release();
		}
	}

	public Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default) =>
		AttachAsync(new DebuggerAttachRequest(processId, DebugProgramEngines.DotNet), cancellationToken);

	public async Task<DebugSessionInfo> AttachAsync(DebuggerAttachRequest attachRequest, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(attachRequest);
		int processId = attachRequest.ProcessId;
		if (processId <= 0)
			throw new ArgumentOutOfRangeException(nameof(attachRequest), "A positive process id is required to attach.");

		string targetPath = $"process:{processId}";
		try
		{
			using var process = Process.GetProcessById(processId);
			string? mainModule = null;
			try
			{
				mainModule = process.MainModule?.FileName;
			}
			catch
			{
			}
			if (!string.IsNullOrWhiteSpace(mainModule))
				targetPath = mainModule;
		}
		catch (ArgumentException ex)
		{
			throw new InvalidOperationException($"Process {processId} was not found and cannot be attached.", ex);
		}

		string? netCoreDbgPath = FindNetCoreDbgPath();
		if (netCoreDbgPath is null)
			throw new InvalidOperationException(
				"netcoredbg was not found. Set the NETCOREDBG_PATH environment variable or place the netcoredbg build under tools/netcoredbg/.");

		await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			await CleanupPreviousSessionAsync(terminateDebuggee: true).ConfigureAwait(false);

			var client = new DapClient(netCoreDbgPath, new[] { "--interpreter=vscode" });
			ResetForNewSession(client, targetPath, initialPid: processId, isAttach: true);
			try
			{
				await InitializeClientAsync(client, cancellationToken).ConfigureAwait(false);
				await ApplyPendingBreakpointsAsync(client, cancellationToken).ConfigureAwait(false);
				await ApplyPendingExceptionBreakpointsAsync(client, cancellationToken).ConfigureAwait(false);

				var attachArguments = new Dictionary<string, object?>
				{
					["processId"] = processId,
					["justMyCode"] = false,
				};
				var attachResponse = await client.SendRequestAsync("attach", attachArguments, LaunchTimeout, cancellationToken).ConfigureAwait(false);
				if (!attachResponse.Success)
					throw new InvalidOperationException($"netcoredbg failed to attach to process {processId}: {attachResponse.Message ?? "unknown error"}");

				var configurationResponse = await client.SendRequestAsync(
					"configurationDone",
					new Dictionary<string, object?>(),
					ConfigurationDoneTimeout,
					cancellationToken).ConfigureAwait(false);
				if (!configurationResponse.Success)
					throw new InvalidOperationException($"netcoredbg rejected 'configurationDone' for attach: {configurationResponse.Message ?? "unknown error"}");

				DebugSessionInfo info;
				lock (_gate)
				{
					bool clientStillCurrent = ReferenceEquals(_client, client);
					if (!clientStillCurrent && _client is not null)
						throw new InvalidOperationException("The debug session was terminated while attaching.");
					_sessionConfigured = clientStillCurrent;
					_debuggeePid = clientStillCurrent ? processId : 0;
					var session = _currentSession ?? new DebugSessionInfo(
						Guid.NewGuid().ToString("N"), processId, targetPath, StateRunning, DateTimeOffset.UtcNow);
					string state = session.State == StateExited
						? StateExited
						: (_isStopped ? StateStopped : StateRunning);
					session = session with { ProcessId = processId, FilePath = targetPath, State = state };
					_currentSession = session;
					info = session;
				}
				if (info.State != StateExited)
					RaiseSessionChanged(info);
				return info;
			}
			catch
			{
				await DiscardFailedLaunchAsync(client, netCoreDbgPath).ConfigureAwait(false);
				throw;
			}
		}
		finally
		{
			_operationLock.Release();
		}
	}

	private TaskCompletionSource<int> ResetForNewSession(DapClient client, string targetPath, int initialPid, bool isAttach)
	{
		client.EventReceived += (name, body) => OnDapEvent(client, name, body);
		client.Exited += code => OnClientExited(client, code);
		var processTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
		lock (_gate)
		{
			_client = client;
			_sessionConfigured = false;
			_sessionIsAttach = isAttach;
			_currentSession = new DebugSessionInfo(
				Guid.NewGuid().ToString("N"),
				initialPid,
				targetPath,
				initialPid > 0 ? StateRunning : StateLaunching,
				DateTimeOffset.UtcNow);
			_isStopped = false;
			_lastStoppedThreadId = 0;
			_lastKnownThreadId = initialPid;
			_stopEpoch = 0;
			_debuggeePid = initialPid;
			_terminatedRaised = false;
			_initializedEventTcs = NewSignal();
			_processEventTcs = processTcs;
			_moduleNames.Clear();
			_modules.Clear();
			_breakpointsById.Clear();
			_breakpointSpecsById.Clear();
			_functionSpecsById.Clear();
			_hitCounts.Clear();
			_functionHitCounts.Clear();
			_whenChangedValues.Clear();
			_moduleFunctionBreakpoints.Clear();
			_pauseOnLoadFunctionNames.Clear();
			_adapterCapabilities = new DebuggerAdapterCapabilities();
			_moduleLoadOrder = 0;
			ResetMemoryServicesLocked();
		}
		RaiseModulesChanged();
		return processTcs;
	}

	/// <summary>Disposes the lazy ClrMD attach and clears DAP-probe caches. Caller holds <see cref="_gate"/>.</summary>
	private void ResetMemoryServicesLocked()
	{
		try { _clrMdMemory?.Dispose(); } catch { }
		_clrMdMemory = null;
		_clrMdPid = 0;
		_clrMdAttachError = null;
		_dapReadMemoryUnsupported = false;
		_dapReadMemoryAdapterError = null;
		_dapDisassembleUnsupported = false;
		_dapDisassembleAdapterError = null;
		_gotoTargetsUnsupported = false;
		_gotoTargetsAdapterError = null;
		_dapWriteMemoryUnsupported = false;
		_dapWriteMemoryAdapterError = null;
		_pendingModuleLoadPauseText = null;
	}

	private async Task InitializeClientAsync(DapClient client, CancellationToken cancellationToken) =>
		await InitializeClientAsync(client, InitializeTimeout, cancellationToken).ConfigureAwait(false);

	private async Task InitializeClientAsync(DapClient client, TimeSpan initializeTimeout, CancellationToken cancellationToken)
	{
		TaskCompletionSource initializedTcs;
		lock (_gate)
			initializedTcs = _initializedEventTcs;

		var initializeArguments = new Dictionary<string, object?>
		{
			["clientID"] = "dnspy-next",
			["clientName"] = "dnSpy Next",
			["adapterID"] = "coreclr",
			["locale"] = "en-US",
			["linesStartAt1"] = true,
			["columnsStartAt1"] = true,
			["pathFormat"] = "path",
			["supportsRunInTerminalRequest"] = false,
			["supportsVariableType"] = true,
			["supportsMemoryReferences"] = true,
			["supportsVariablePaging"] = false,
			["supportsProgressReporting"] = false,
			["supportsInvalidatedEvent"] = false,
		};
		var response = await client.SendRequestAsync("initialize", initializeArguments, initializeTimeout, cancellationToken).ConfigureAwait(false);
		if (!response.Success)
			throw new InvalidOperationException($"netcoredbg rejected 'initialize': {response.Message ?? "unknown error"}");
		UpdateCapabilities(response.Body);

		try
		{
			await initializedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
		}
		catch (TimeoutException)
		{
			// The adapter answered initialize; if it does not emit initialized, continue anyway.
		}
	}

	private async Task ApplyPendingBreakpointsAsync(DapClient client, CancellationToken cancellationToken)
	{
		List<(string FilePath, List<DapBreakpointSpec> Specs)> pending;
		lock (_gate)
		{
			pending = _pendingBreakpoints
				.Select(pair => (pair.Key, new List<DapBreakpointSpec>(pair.Value)))
				.ToList();
		}

		foreach (var entry in pending)
		{
			var enabled = entry.Specs.Where(s => s.Enabled).ToList();
			if (enabled.Count == 0)
				continue;
			try
			{
				var response = await client.SendRequestAsync(
					"setBreakpoints",
					BuildSetBreakpointsArguments(entry.FilePath, entry.Specs),
					DefaultRequestTimeout,
					cancellationToken).ConfigureAwait(false);
				if (!response.Success)
					continue;
				var parsed = ParseBreakpoints(response.Body, entry.FilePath, enabled.Select(s => s.Line).ToList());
				lock (_gate)
				{
					for (int i = 0; i < parsed.Count; i++)
					{
						var breakpoint = parsed[i];
						if (breakpoint.Id > 0)
						{
							_breakpointsById[breakpoint.Id] = breakpoint;
							if (i < enabled.Count)
								_breakpointSpecsById[breakpoint.Id] = enabled[i];
						}
					}
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch
			{
				// Breakpoint configuration is best-effort before launch; a bad line must not abort debugging.
			}
		}

		await ApplyPendingFunctionBreakpointsAsync(client, cancellationToken).ConfigureAwait(false);
	}

	private async Task ApplyPendingFunctionBreakpointsAsync(DapClient client, CancellationToken cancellationToken)
	{
		List<DapFunctionBreakpointSpec> pending;
		lock (_gate)
			pending = GetCombinedFunctionBreakpointsLocked();
		if (pending.Count == 0)
			return;
		var enabled = pending.Where(p => p.Enabled).ToList();
		if (enabled.Count == 0)
			return;
		try
		{
			var arguments = new Dictionary<string, object?>
			{
				["breakpoints"] = enabled.Select(p =>
				{
					var item = new Dictionary<string, object?> { ["name"] = NormalizeFunctionBreakpointName(p.Name) };
					if (!string.IsNullOrWhiteSpace(p.Condition))
						item["condition"] = p.Condition!;
					if (!string.IsNullOrWhiteSpace(p.HitCondition))
						item["hitCondition"] = p.HitCondition!;
					return item;
				}).ToList(),
			};
			var response = await client.SendRequestAsync("setFunctionBreakpoints", arguments, DefaultRequestTimeout, cancellationToken).ConfigureAwait(false);
			if (!response.Success)
				return;
			var parsed = ParseFunctionBreakpoints(response.Body, enabled);
			lock (_gate)
			{
				for (int i = 0; i < parsed.Count; i++)
				{
					var bp = parsed[i];
					if (bp.Id > 0)
					{
						_breakpointsById[bp.Id] = bp;
						if (i < enabled.Count)
							_functionSpecsById[bp.Id] = enabled[i];
					}
				}
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch
		{
			// Function breakpoints are best effort before launch.
		}
	}

	private async Task ApplyPendingExceptionBreakpointsAsync(DapClient client, CancellationToken cancellationToken)
	{
		DapExceptionSettings? settings;
		lock (_gate)
			settings = _pendingExceptionSettings;
		if (settings is null)
			return;
		try
		{
			var response = await client.SendRequestAsync(
				"setExceptionBreakpoints",
				BuildSetExceptionBreakpointsArguments(settings),
				DefaultRequestTimeout,
				cancellationToken).ConfigureAwait(false);
			if (!response.Success)
				EmitOutput($"Exception breakpoint configuration failed: {response.Message ?? "unknown error"}\n", DebugOutputCategory.Debugger);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch
		{
			// Exception breakpoint configuration is best-effort before launch.
		}
	}

	private static Dictionary<string, object?> BuildSetBreakpointsArguments(string fullPath, IReadOnlyList<DapBreakpointSpec> specs)
	{
		var breakpoints = new List<Dictionary<string, object?>>();
		foreach (var spec in specs)
		{
			if (!spec.Enabled)
				continue;
			var item = new Dictionary<string, object?> { ["line"] = spec.Line };
			// "When changed" conditions are evaluated client-side against the previous hit value
			// (netcoredbg only understands "Is true" boolean conditions).
			if (!string.IsNullOrWhiteSpace(spec.Condition) && spec.ConditionKind == DapBreakpointConditionKind.IsTrue)
				item["condition"] = spec.Condition!;
			if (!string.IsNullOrWhiteSpace(spec.HitCondition))
				item["hitCondition"] = spec.HitCondition!;
			// A "break + log" tracepoint (Continue execution unchecked) must stop, so it is formatted
			// client-side and not sent as a DAP logMessage (DAP logpoints always continue).
			if (!string.IsNullOrWhiteSpace(spec.LogMessage) && spec.ContinueOnHit)
				item["logMessage"] = spec.LogMessage!;
			breakpoints.Add(item);
		}
		return new Dictionary<string, object?>
		{
			["source"] = new Dictionary<string, object?>
			{
				["path"] = fullPath,
				["name"] = Path.GetFileName(fullPath),
			},
			["breakpoints"] = breakpoints,
			["sourceModified"] = false,
		};
	}

	private static Dictionary<string, object?> BuildSetExceptionBreakpointsArguments(DapExceptionSettings settings)
	{
		var args = new Dictionary<string, object?>
		{
			["filters"] = (settings.Filters ?? Array.Empty<string>())
				.Where(f => !string.IsNullOrWhiteSpace(f))
				.Distinct(StringComparer.Ordinal)
				.ToList(),
		};
		if (settings.FilterOptions is { Count: > 0 })
		{
			var options = new List<Dictionary<string, object?>>();
			foreach (var option in settings.FilterOptions)
			{
				if (option is null || string.IsNullOrWhiteSpace(option.FilterId))
					continue;
				var item = new Dictionary<string, object?> { ["filterId"] = option.FilterId };
				if (!string.IsNullOrWhiteSpace(option.Condition))
					item["condition"] = option.Condition!;
				options.Add(item);
			}
			if (options.Count > 0)
				args["filterOptions"] = options;
		}
		return args;
	}

	private async Task CleanupPreviousSessionAsync(bool terminateDebuggee)
	{
		DapClient? client;
		int debuggeePid;
		bool sessionActive;
		Task cleanupTask;
		lock (_gate)
		{
			client = _client;
			debuggeePid = _debuggeePid;
			sessionActive = _sessionConfigured && _currentSession is not null && _currentSession.State != StateExited;
			if (ReferenceEquals(_client, client))
			{
				_client = null;
				_sessionConfigured = false;
			}
			cleanupTask = _cleanupTask;
		}

		try
		{
			await cleanupTask.ConfigureAwait(false);
		}
		catch
		{
		}

		if (client is not null)
			await TerminateClientAsync(client, sessionActive).ConfigureAwait(false);
		if (terminateDebuggee)
			TryKillProcessTree(debuggeePid);

		lock (_gate)
		{
			_isStopped = false;
			_lastStoppedThreadId = 0;
			_debuggeePid = 0;
			ResetMemoryServicesLocked();
		}
	}

	private async Task DiscardFailedLaunchAsync(DapClient client, string netCoreDbgPath)
	{
		int debuggeePid = 0;
		lock (_gate)
		{
			if (ReferenceEquals(_client, client))
			{
				_client = null;
				_sessionConfigured = false;
				debuggeePid = _debuggeePid;
			}
		}
		try
		{
			client.Dispose();
		}
		catch
		{
		}
		if (debuggeePid > 0)
			TryKillProcessTree(debuggeePid);
		lock (_gate)
		{
			_currentSession = null;
			_isStopped = false;
			_lastStoppedThreadId = 0;
			_debuggeePid = 0;
			_moduleNames.Clear();
			_modules.Clear();
			_breakpointsById.Clear();
			_breakpointSpecsById.Clear();
			_whenChangedValues.Clear();
			ResetMemoryServicesLocked();
		}
		RaiseModulesChanged();
		await Task.CompletedTask.ConfigureAwait(false);
	}

	// ---------------------------------------------------------------------
	// Breakpoints
	// ---------------------------------------------------------------------

	public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(
		string filePath,
		IReadOnlyList<int> lines,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(lines);
		var specs = lines.Select(line => new DapBreakpointSpec(line)).ToList();
		return SetBreakpointSpecsAsync(filePath, specs, cancellationToken);
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsAsync(
		string filePath,
		IReadOnlyList<DapBreakpointSpec> breakpoints,
		CancellationToken cancellationToken = default)
	{
		var result = await SetBreakpointSpecsLocalAsync(filePath, breakpoints, cancellationToken).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishCodeBreakpointsAsync(this, filePath, breakpoints ?? Array.Empty<DapBreakpointSpec>(), cancellationToken).ConfigureAwait(false);
		return result;
	}

	private async Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsLocalAsync(
		string filePath,
		IReadOnlyList<DapBreakpointSpec> breakpoints,
		CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (string.IsNullOrWhiteSpace(filePath))
			throw new ArgumentException("A source file path is required to set breakpoints.", nameof(filePath));
		ArgumentNullException.ThrowIfNull(breakpoints);

		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(filePath);
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			throw new ArgumentException($"Invalid source file path '{filePath}': {ex.Message}", nameof(filePath), ex);
		}

		var normalized = new List<DapBreakpointSpec>(breakpoints.Count);
		var seenLines = new HashSet<int>();
		foreach (var spec in breakpoints)
		{
			if (spec is null)
				throw new ArgumentException("Breakpoint entries cannot be null.", nameof(breakpoints));
			if (spec.Line <= 0)
				throw new ArgumentException($"Invalid breakpoint line '{spec.Line}'. Line numbers must be positive.", nameof(breakpoints));
			if (!seenLines.Add(spec.Line))
				throw new ArgumentException($"Duplicate breakpoint line {spec.Line}.", nameof(breakpoints));
			normalized.Add(spec with
			{
				Condition = string.IsNullOrWhiteSpace(spec.Condition) ? null : spec.Condition,
				HitCondition = string.IsNullOrWhiteSpace(spec.HitCondition) ? null : spec.HitCondition.Trim(),
				LogMessage = string.IsNullOrWhiteSpace(spec.LogMessage) ? null : spec.LogMessage,
			});
		}

		lock (_gate)
		{
			_pendingBreakpoints[fullPath] = new List<DapBreakpointSpec>(normalized);
			ClearHitCountsForFileLocked(fullPath);
			ClearWhenChangedForFileLocked(fullPath);
		}

		await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			DapClient? client = null;
			bool liveSession;
			lock (_gate)
			{
				liveSession = _sessionConfigured &&
					_currentSession is not null &&
					_currentSession.State != StateExited &&
					_client is not null &&
					!_client.HasExited;
				if (liveSession)
					client = _client;
			}

			var enabled = normalized.Where(spec => spec.Enabled).ToList();
			if (!liveSession || client is null)
			{
				// No runtime yet: keep the breakpoints buffered; LaunchAsync/AttachAsync applies them
				// before starting the debuggee. Report plausible source lines as verified so the UI can
				// show them immediately; once the module loads the adapter's real verification replaces this.
				bool sourceExists = File.Exists(fullPath);
				int sourceLineCount = 0;
				if (sourceExists)
				{
					try
					{
						sourceLineCount = File.ReadLines(fullPath).Count();
					}
					catch
					{
						sourceLineCount = 0;
					}
				}
				var buffered = new List<DebugBreakpointInfo>(enabled.Count);
				foreach (var spec in enabled)
				{
					bool verified = sourceExists && spec.Line >= 1 && (sourceLineCount == 0 || spec.Line <= sourceLineCount);
					string? message = verified ? null : "The source file was not found or the line is invalid.";
					buffered.Add(new DebugBreakpointInfo(0, fullPath, spec.Line, verified, message));
				}
				return buffered;
			}

			var response = await client.SendRequestAsync(
				"setBreakpoints",
				BuildSetBreakpointsArguments(fullPath, normalized),
				DefaultRequestTimeout,
				cancellationToken).ConfigureAwait(false);
			if (!response.Success)
				throw new InvalidOperationException($"DAP 'setBreakpoints' failed: {response.Message ?? "unknown error"}");
			var parsed = ParseBreakpoints(response.Body, fullPath, enabled.Select(spec => spec.Line).ToList());
			lock (_gate)
			{
				for (int i = 0; i < parsed.Count; i++)
				{
					var breakpoint = parsed[i];
					if (breakpoint.Id > 0)
					{
						_breakpointsById[breakpoint.Id] = breakpoint;
						if (i < enabled.Count)
							_breakpointSpecsById[breakpoint.Id] = enabled[i];
					}
				}
			}
			return parsed;
		}
		finally
		{
			_operationLock.Release();
		}
	}

	public async Task SetExceptionBreakpointsAsync(
		DapExceptionSettings settings,
		CancellationToken cancellationToken = default)
	{
		await SetExceptionBreakpointsLocalAsync(settings, cancellationToken).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishExceptionSettingsAsync(this, settings, cancellationToken).ConfigureAwait(false);
	}

	private async Task SetExceptionBreakpointsLocalAsync(
		DapExceptionSettings settings,
		CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(settings);
		var normalized = new DapExceptionSettings(
			(settings.Filters ?? Array.Empty<string>())
				.Where(f => !string.IsNullOrWhiteSpace(f))
				.Distinct(StringComparer.Ordinal)
				.ToList(),
			(settings.FilterOptions ?? Array.Empty<DapExceptionFilterOption>())
				.Where(o => o is not null && !string.IsNullOrWhiteSpace(o.FilterId))
				.Select(o => o with { Condition = string.IsNullOrWhiteSpace(o.Condition) ? null : o.Condition })
				.ToList(),
			(settings.Conditions ?? Array.Empty<DapExceptionConditionSpec>())
				.Where(c => c is not null && !string.IsNullOrWhiteSpace(c.ExceptionType))
				.Select(c => c with
				{
					Conditions = (c.Conditions ?? Array.Empty<DebuggerExceptionCondition>())
						.Where(cond => cond is not null && !string.IsNullOrWhiteSpace(cond.ModuleName))
						.ToList(),
				})
				.ToList(),
			settings.IgnoreUnhandledExceptions);
		lock (_gate)
			_pendingExceptionSettings = normalized;

		await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			DapClient? client = null;
			bool liveSession;
			lock (_gate)
			{
				liveSession = _sessionConfigured &&
					_currentSession is not null &&
					_currentSession.State != StateExited &&
					_client is not null &&
					!_client.HasExited;
				if (liveSession)
					client = _client;
			}
			if (!liveSession || client is null)
				return;

			var response = await client.SendRequestAsync(
				"setExceptionBreakpoints",
				BuildSetExceptionBreakpointsArguments(normalized),
				DefaultRequestTimeout,
				cancellationToken).ConfigureAwait(false);
			if (!response.Success)
				throw new InvalidOperationException($"DAP 'setExceptionBreakpoints' failed: {response.Message ?? "unknown error"}");
		}
		finally
		{
			_operationLock.Release();
		}
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetFunctionBreakpointsAsync(
		IReadOnlyList<DapFunctionBreakpointSpec> breakpoints,
		CancellationToken cancellationToken = default)
	{
		var result = await SetFunctionBreakpointsLocalAsync(breakpoints, cancellationToken).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishFunctionBreakpointsAsync(this, breakpoints ?? Array.Empty<DapFunctionBreakpointSpec>(), cancellationToken).ConfigureAwait(false);
		return result;
	}

	private async Task<IReadOnlyList<DebugBreakpointInfo>> SetFunctionBreakpointsLocalAsync(
		IReadOnlyList<DapFunctionBreakpointSpec> breakpoints,
		CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(breakpoints);
		var normalized = new List<DapFunctionBreakpointSpec>(breakpoints.Count);
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var spec in breakpoints)
		{
			if (spec is null)
				continue;
			string name = (spec.Name ?? "").Trim();
			if (name.Length == 0 || !seen.Add(name))
				continue;
			normalized.Add(spec with
			{
				Name = name,
				Condition = string.IsNullOrWhiteSpace(spec.Condition) ? null : spec.Condition,
				HitCondition = string.IsNullOrWhiteSpace(spec.HitCondition) ? null : spec.HitCondition.Trim(),
			});
		}
		lock (_gate)
		{
			_pendingFunctionBreakpoints.Clear();
			_pendingFunctionBreakpoints.AddRange(normalized);
			_functionHitCounts.Clear();
			_whenChangedValues.Clear();
		}

		await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			DapClient? client = null;
			bool liveSession;
			lock (_gate)
			{
				liveSession = _sessionConfigured &&
					_currentSession is not null &&
					_currentSession.State != StateExited &&
					_client is not null &&
					!_client.HasExited;
				if (liveSession)
					client = _client;
			}
			var userEnabled = normalized.Where(spec => spec.Enabled).ToList();
			List<DapFunctionBreakpointSpec> combinedEnabled;
			lock (_gate)
				combinedEnabled = GetCombinedFunctionBreakpointsLocked().Where(spec => spec.Enabled).ToList();
			if (!liveSession || client is null)
			{
				return userEnabled
					.Select(spec => new DebugBreakpointInfo(0, string.Empty, 0, false, $"Pending: function '{spec.Name}' binds when a matching module loads."))
					.ToList();
			}
			var arguments = new Dictionary<string, object?>
			{
				["breakpoints"] = combinedEnabled.Select(p =>
				{
					var item = new Dictionary<string, object?> { ["name"] = NormalizeFunctionBreakpointName(p.Name) };
					if (!string.IsNullOrWhiteSpace(p.Condition))
						item["condition"] = p.Condition!;
					if (!string.IsNullOrWhiteSpace(p.HitCondition))
						item["hitCondition"] = p.HitCondition!;
					return item;
				}).ToList(),
			};
			var response = await client.SendRequestAsync("setFunctionBreakpoints", arguments, DefaultRequestTimeout, cancellationToken).ConfigureAwait(false);
			if (!response.Success)
				throw new InvalidOperationException($"DAP 'setFunctionBreakpoints' failed: {response.Message ?? "unknown error"}");
			var parsed = ParseFunctionBreakpoints(response.Body, combinedEnabled);
			lock (_gate)
			{
				_functionSpecsById.Clear();
				for (int i = 0; i < parsed.Count; i++)
				{
					var bp = parsed[i];
					if (bp.Id > 0)
					{
						_breakpointsById[bp.Id] = bp;
						if (i < combinedEnabled.Count)
							_functionSpecsById[bp.Id] = combinedEnabled[i];
					}
				}
			}
			return parsed.Take(userEnabled.Count).ToList();
		}
		finally
		{
			_operationLock.Release();
		}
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
			_moduleBreakpoints.Clear();
			if (breakpoints is not null)
				_moduleBreakpoints.AddRange(breakpoints.Where(b => b is not null));
			RecomputeModuleFunctionBreakpointsLocked();
		}
		_ = Task.Run(() => SendCombinedFunctionBreakpointsAsync(CancellationToken.None));
		return Task.CompletedTask;
	}

	private void PrepareModuleBreakpointsForLaunch(string fullProgramPath)
	{
		string fileName = Path.GetFileName(fullProgramPath);
		lock (_gate)
		{
			var seen = new HashSet<string>(_moduleFunctionBreakpoints.Select(p => NormalizeFunctionBreakpointName(p.Name)), StringComparer.Ordinal);
			foreach (var spec in _moduleBreakpoints)
			{
				if (!DapModuleBreakpointMatcher.Matches(spec, fileName, fullProgramPath))
					continue;
				string? explicitName = spec.Kind == DapModuleBreakpointKind.FunctionBreakpoint ? spec.FunctionName : null;
				foreach (string name in DebuggerModuleEntryResolver.ResolveFunctionNames(fullProgramPath, explicitName))
				{
					if (string.IsNullOrWhiteSpace(name))
						continue;
					string normalized = NormalizeFunctionBreakpointName(name);
					if (spec.Kind == DapModuleBreakpointKind.PauseOnLoad && explicitName is null)
						_pauseOnLoadFunctionNames[normalized] = fileName;
					if (seen.Add(normalized))
						_moduleFunctionBreakpoints.Add(new DapFunctionBreakpointSpec(name, Enabled: true));
				}
			}
		}
	}

	private void RecomputeModuleFunctionBreakpointsLocked()
	{
		_moduleFunctionBreakpoints.Clear();
		_pauseOnLoadFunctionNames.Clear();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var module in _modules.Values.ToList())
		{
			foreach (var spec in _moduleBreakpoints)
			{
				if (!DapModuleBreakpointMatcher.Matches(spec, module.Name, module.Path, module))
					continue;
				string? explicitName = spec.Kind == DapModuleBreakpointKind.FunctionBreakpoint ? spec.FunctionName : null;
				foreach (string name in DebuggerModuleEntryResolver.ResolveFunctionNames(module.Path, explicitName))
				{
					if (string.IsNullOrWhiteSpace(name))
						continue;
					string normalized = NormalizeFunctionBreakpointName(name);
					if (spec.Kind == DapModuleBreakpointKind.PauseOnLoad && explicitName is null)
						_pauseOnLoadFunctionNames[normalized] = module.Name;
					if (seen.Add(normalized))
						_moduleFunctionBreakpoints.Add(new DapFunctionBreakpointSpec(name, Enabled: true));
				}
			}
		}
	}

	private async Task SendCombinedFunctionBreakpointsAsync(CancellationToken cancellationToken)
	{
		DapClient? client;
		List<DapFunctionBreakpointSpec> combined;
		bool live;
		lock (_gate)
		{
			client = _client;
			live = _sessionConfigured && _currentSession is not null && _currentSession.State != StateExited &&
				client is not null && !client.HasExited;
			combined = GetCombinedFunctionBreakpointsLocked();
		}
		if (!live || client is null)
			return;
		var enabled = combined.Where(p => p.Enabled).ToList();
		if (enabled.Count == 0)
			return;
		try
		{
			var arguments = new Dictionary<string, object?>
			{
				["breakpoints"] = enabled.Select(p =>
				{
					var item = new Dictionary<string, object?> { ["name"] = NormalizeFunctionBreakpointName(p.Name) };
					if (!string.IsNullOrWhiteSpace(p.Condition))
						item["condition"] = p.Condition!;
					if (!string.IsNullOrWhiteSpace(p.HitCondition))
						item["hitCondition"] = p.HitCondition!;
					return item;
				}).ToList(),
			};
			var response = await client.SendRequestAsync("setFunctionBreakpoints", arguments, DefaultRequestTimeout, cancellationToken).ConfigureAwait(false);
			if (!response.Success)
				return;
			var parsed = ParseFunctionBreakpoints(response.Body, enabled);
			lock (_gate)
			{
				for (int i = 0; i < parsed.Count; i++)
				{
					var bp = parsed[i];
					if (bp.Id > 0)
					{
						_breakpointsById[bp.Id] = bp;
						if (i < enabled.Count)
							_functionSpecsById[bp.Id] = enabled[i];
					}
				}
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			EmitOutput($"Module function breakpoint refresh failed: {ex.Message}\n", DebugOutputCategory.Debugger);
		}
	}

	private void OnModuleLoadedForModuleBreakpoints(DapClient client, DebuggerModuleInfo module)
	{
		List<DapModuleBreakpointSpec> matched;
		lock (_gate)
		{
			matched = _moduleBreakpoints
				.Where(s => DapModuleBreakpointMatcher.Matches(s, module.Name, module.Path, module))
				.OrderBy(s => s.Order)
				.ToList();
			if (matched.Count == 0)
				return;
			RecomputeModuleFunctionBreakpointsLocked();
		}
		_ = Task.Run(async () =>
		{
			try
			{
				await SendCombinedFunctionBreakpointsAsync(CancellationToken.None).ConfigureAwait(false);
				if (!matched.Any(s => s.Kind == DapModuleBreakpointKind.PauseOnLoad))
					return;
				bool hasEntryFunctions = DebuggerModuleEntryResolver.ResolveFunctionNames(module.Path).Count > 0;
				if (hasEntryFunctions)
					return;
				bool stopped;
				lock (_gate)
					stopped = _isStopped;
				if (stopped)
					return;
				lock (_gate)
					_pendingModuleLoadPauseText = "Module loaded: " + module.Name;
				await client.SendRequestAsync("pause", new Dictionary<string, object?>(), ControlRequestTimeout, CancellationToken.None).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				EmitOutput($"Module pause request failed for {module.Name}: {ex.Message}\n", DebugOutputCategory.Debugger);
				lock (_gate)
					_pendingModuleLoadPauseText = null;
			}
		});
	}

	public async Task<DebugEngineOperationResult> ReloadAllMethodBodiesAsync(string? modulePath = null, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (!AdapterCapabilities.SupportsReloadAllMethodBodies)
			return new DebugEngineOperationResult(false, false, "Reload All Method Bodies is not supported by the active debug adapter.");
		DapClient? client;
		bool live;
		lock (_gate)
		{
			client = _client;
			live = _sessionConfigured && _currentSession is not null && _currentSession.State != StateExited &&
				client is not null && !client.HasExited;
		}
		if (!live || client is null)
			return new DebugEngineOperationResult(false, true, "No active debug session.");
		try
		{
			// Re-resolve every loaded module's symbols/method data by re-sending all line/function
			// breakpoints and exception breakpoints; netcoredbg rebuilds its module/IL breakpoint
			// bindings from the current runtime metadata, which is the adapter-level equivalent of
			// reloading all method bodies.
			await ApplyPendingBreakpointsAsync(client, cancellationToken).ConfigureAwait(false);
			await ApplyPendingExceptionBreakpointsAsync(client, cancellationToken).ConfigureAwait(false);
			return new DebugEngineOperationResult(true, true, null);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new DebugEngineOperationResult(false, true, ex.Message);
		}
	}

	private List<DapFunctionBreakpointSpec> GetCombinedFunctionBreakpointsLocked()
	{
		var result = new List<DapFunctionBreakpointSpec>(_pendingFunctionBreakpoints);
		var seen = new HashSet<string>(result.Select(p => NormalizeFunctionBreakpointName(p.Name)), StringComparer.Ordinal);
		foreach (var spec in _moduleFunctionBreakpoints)
		{
			string normalized = NormalizeFunctionBreakpointName(spec.Name);
			if (normalized.Length == 0 || !seen.Add(normalized))
				continue;
			result.Add(spec);
		}
		return result;
	}

	private static string NormalizeFunctionBreakpointName(string? name)
	{
		string value = (name ?? "").Trim();
		if (value.StartsWith("global::", StringComparison.Ordinal))
			value = value["global::".Length..];
		return value.Replace("::", ".", StringComparison.Ordinal);
	}

	private static List<DebugBreakpointInfo> ParseFunctionBreakpoints(JsonElement body, IReadOnlyList<DapFunctionBreakpointSpec> requested)
	{
		var result = new List<DebugBreakpointInfo>();
		if (TryGetProperty(body, "breakpoints", out var array) && array.ValueKind == JsonValueKind.Array)
		{
			int index = 0;
			foreach (var item in array.EnumerateArray())
			{
				int id = GetInt32(item, "id", 0);
				bool verified = TryGetProperty(item, "verified", out var verifiedElement) && verifiedElement.ValueKind == JsonValueKind.True;
				string? message = GetString(item, "message");
				string name = index < requested.Count ? requested[index].Name : "";
				result.Add(new DebugBreakpointInfo(id, name, 0, verified, message));
				index++;
			}
		}
		if (result.Count == 0)
		{
			foreach (var spec in requested)
				result.Add(new DebugBreakpointInfo(0, spec.Name, 0, false, null));
		}
		return result;
	}

	public Task ApplyCodeBreakpointsFromHubAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default) =>
		SetBreakpointSpecsLocalAsync(filePath, breakpoints, cancellationToken);

	public Task ApplyFunctionBreakpointsFromHubAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default) =>
		SetFunctionBreakpointsLocalAsync(breakpoints, cancellationToken);

	public Task ApplyModuleBreakpointsFromHubAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default) =>
		SetModuleBreakpointsLocalAsync(breakpoints);

	public Task ApplyExceptionSettingsFromHubAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default) =>
		SetExceptionBreakpointsLocalAsync(settings, cancellationToken);

	public void ImportConfigurationSnapshot(DebuggerConfigurationSnapshot snapshot)
	{
		ArgumentNullException.ThrowIfNull(snapshot);
		lock (_gate)
		{
			_pendingBreakpoints.Clear();
			foreach (var set in snapshot.CodeBreakpoints)
			{
				string fullPath = set.FilePath;
				try { fullPath = Path.GetFullPath(fullPath); } catch { }
				_pendingBreakpoints[fullPath] = set.Breakpoints.ToList();
			}
			_pendingFunctionBreakpoints.Clear();
			_pendingFunctionBreakpoints.AddRange(snapshot.FunctionBreakpoints);
			_moduleBreakpoints.Clear();
			_moduleBreakpoints.AddRange(snapshot.ModuleBreakpoints);
			if (snapshot.ExceptionSettings is not null)
				_pendingExceptionSettings = snapshot.ExceptionSettings;
			RecomputeModuleFunctionBreakpointsLocked();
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

	public void ResetHitCount(string? filePath = null, int? line = null) => ResetHitCounts(filePath, line);

	public void ResetHitCounts(string? filePath = null, int? line = null)
	{
		lock (_gate)
		{
			if (string.IsNullOrWhiteSpace(filePath))
			{
				_hitCounts.Clear();
				_functionHitCounts.Clear();
				_whenChangedValues.Clear();
				return;
			}
			string fullPath;
			try
			{
				fullPath = Path.GetFullPath(filePath);
			}
			catch
			{
				fullPath = filePath;
			}
			if (line is int wanted)
			{
				string key = MakeHitCountKey(fullPath, wanted);
				_hitCounts.Remove(key);
				_whenChangedValues.Remove(key);
				return;
			}
			ClearHitCountsForFileLocked(fullPath);
			ClearWhenChangedForFileLocked(fullPath);
		}
	}

	public async Task<DebugSetVariableResult> SetExpressionAsync(
		int frameId,
		string expression,
		string value,
		CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (string.IsNullOrWhiteSpace(expression))
			return new DebugSetVariableResult(false, null, null, "An expression is required.");
		DapClient? client;
		lock (_gate)
			client = _client;
		if (client is null || client.HasExited)
			return new DebugSetVariableResult(false, null, null, "No active debug session.");
		try
		{
			var response = await client.SendRequestAsync(
				"setExpression",
				new Dictionary<string, object?>
				{
					["frameId"] = frameId,
					["expression"] = expression,
					["value"] = value,
				},
				DefaultRequestTimeout,
				cancellationToken).ConfigureAwait(false);
			if (!response.Success)
				return new DebugSetVariableResult(false, null, null, ExtractErrorMessage(response, "The debugger rejected the new value."));
			return new DebugSetVariableResult(
				true,
				GetString(response.Body, "value") ?? value,
				GetString(response.Body, "type"),
				null);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new DebugSetVariableResult(false, null, null, string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
		}
	}

	private static List<DebugBreakpointInfo> ParseBreakpoints(JsonElement body, string filePath, IReadOnlyList<int> requestedLines)
	{
		var result = new List<DebugBreakpointInfo>();
		if (TryGetProperty(body, "breakpoints", out var array) && array.ValueKind == JsonValueKind.Array)
		{
			int index = 0;
			foreach (var item in array.EnumerateArray())
			{
				int id = GetInt32(item, "id", 0);
				int fallbackLine = index < requestedLines.Count ? requestedLines[index] : 0;
				int line = GetInt32(item, "line", fallbackLine);
				bool verified = TryGetProperty(item, "verified", out var verifiedElement) && verifiedElement.ValueKind == JsonValueKind.True;
				string? message = GetString(item, "message");
				string path = filePath;
				if (TryGetProperty(item, "source", out var source) && source.ValueKind == JsonValueKind.Object)
				{
					string? sourcePath = GetString(source, "path");
					if (!string.IsNullOrWhiteSpace(sourcePath))
						path = sourcePath;
				}
				result.Add(new DebugBreakpointInfo(id, path, line, verified, message));
				index++;
			}
		}

		if (result.Count == 0)
		{
			foreach (int line in requestedLines)
				result.Add(new DebugBreakpointInfo(0, filePath, line, false, null));
		}
		return result;
	}

	// ---------------------------------------------------------------------
	// Execution control
	// ---------------------------------------------------------------------

	public Task ContinueAsync(CancellationToken cancellationToken = default) =>
		SendResumeCommandAsync("continue", cancellationToken);

	public Task PauseAsync(CancellationToken cancellationToken = default) =>
		SendPauseCommandAsync(cancellationToken);

	public Task StepOverAsync(CancellationToken cancellationToken = default) =>
		SendResumeCommandAsync("next", cancellationToken);

	public Task StepIntoAsync(CancellationToken cancellationToken = default) =>
		SendResumeCommandAsync("stepIn", cancellationToken);

	public Task StepOutAsync(CancellationToken cancellationToken = default) =>
		SendResumeCommandAsync("stepOut", cancellationToken);

	private async Task SendResumeCommandAsync(string command, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var client = RequireClient();
			int stopEpoch;
			lock (_gate)
				stopEpoch = _stopEpoch;
			int threadId = await ResolveThreadIdAsync(client, cancellationToken).ConfigureAwait(false);

			bool? success = null;
			string? failureMessage = null;
			try
			{
				var response = await client.SendRequestAsync(
					command,
					new Dictionary<string, object?> { ["threadId"] = threadId },
					ControlRequestTimeout,
					cancellationToken).ConfigureAwait(false);
				success = response.Success;
				failureMessage = response.Message;
			}
			catch (TimeoutException)
			{
				// Some adapters defer the response until the next stop; the request was sent and the
				// reader loop continues processing events, so treat it as accepted.
			}

			if (success == false)
				throw new InvalidOperationException($"DAP '{command}' failed: {failureMessage ?? "unknown error"}");

			DebugSessionInfo? updated = null;
			lock (_gate)
			{
				if (_stopEpoch == stopEpoch)
				{
					_isStopped = false;
					if (_currentSession is not null && _currentSession.State == StateStopped)
					{
						_currentSession = _currentSession with { State = StateRunning };
						updated = _currentSession;
					}
				}
			}
			if (updated is not null)
				RaiseSessionChanged(updated);
		}
		finally
		{
			_operationLock.Release();
		}
	}

	private async Task SendPauseCommandAsync(CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var client = RequireClient();
			int threadId;
			lock (_gate)
				threadId = _lastStoppedThreadId > 0 ? _lastStoppedThreadId : _lastKnownThreadId;
			if (threadId <= 0)
			{
				var threads = await GetThreadsFromClientAsync(client, cancellationToken).ConfigureAwait(false);
				if (threads.Count > 0)
					threadId = threads[0].Id;
			}
			if (threadId <= 0)
				throw new InvalidOperationException("No thread is available to pause. Wait until the debuggee has started.");

			var response = await client.SendRequestAsync(
				"pause",
				new Dictionary<string, object?> { ["threadId"] = threadId },
				ControlRequestTimeout,
				cancellationToken).ConfigureAwait(false);
			if (!response.Success)
				throw new InvalidOperationException($"DAP 'pause' failed: {response.Message ?? "unknown error"}");
		}
		finally
		{
			_operationLock.Release();
		}
	}

	private async Task<int> ResolveThreadIdAsync(DapClient client, CancellationToken cancellationToken)
	{
		lock (_gate)
		{
			if (_lastStoppedThreadId > 0)
				return _lastStoppedThreadId;
		}

		var threads = await GetThreadsFromClientAsync(client, cancellationToken).ConfigureAwait(false);
		if (threads.Count > 0)
			return threads[0].Id;

		throw new InvalidOperationException("The debuggee is not stopped and no thread id is available. Wait for a stopped event before continuing or stepping.");
	}

	// ---------------------------------------------------------------------
	// Inspection
	// ---------------------------------------------------------------------

	public async Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		var client = RequireClient();
		return await GetThreadsFromClientAsync(client, cancellationToken).ConfigureAwait(false);
	}

	private async Task<IReadOnlyList<DebugThreadInfo>> GetThreadsFromClientAsync(DapClient client, CancellationToken cancellationToken)
	{
		var body = await SendCheckedAsync(client, "threads", null, DefaultRequestTimeout, cancellationToken).ConfigureAwait(false);
		var result = new List<DebugThreadInfo>();
		ClrMdMemoryService? clrMd = null;
		int pid = GetMemoryProcessId();
		if (pid > 0)
		{
			try { clrMd = GetOrAttachClrMdMemory(pid, out _); } catch { clrMd = null; }
		}
		var clrThreads = clrMd?.GetThreadInfos() ?? Array.Empty<ClrMdThreadInfo>();
		var byOsId = new Dictionary<int, ClrMdThreadInfo>();
		foreach (var ct in clrThreads)
			byOsId[ct.OsThreadId] = ct;
		if (TryGetProperty(body, "threads", out var threads) && threads.ValueKind == JsonValueKind.Array)
		{
			foreach (var thread in threads.EnumerateArray())
			{
				int id = GetInt32(thread, "id", 0);
				string name = GetString(thread, "name") ?? string.Empty;
				if (id == 0)
					continue;
				int? managedId = TryGetInt32(thread, "managedId") ?? TryGetInt32(thread, "managedThreadId");
				string? category = GetString(thread, "category");
				string? state = GetString(thread, "state");
				string? location = GetString(thread, "location");
				int? processId = TryGetInt32(thread, "processId");
				string? appDomain = GetString(thread, "appDomain");
				int? priority = TryGetInt32(thread, "priority");
				ulong? affinity = TryGetUInt64(thread, "affinityMask");
				int? suspended = TryGetInt32(thread, "suspendedCount");
				string? kind = GetString(thread, "kind");
				if (byOsId.TryGetValue(id, out var ct))
				{
					managedId ??= ct.ManagedThreadId;
					state ??= ct.State;
					location ??= ct.Location;
					kind ??= ct.Category;
				}
				category ??= kind;
				if (string.IsNullOrWhiteSpace(category))
				{
					if (id == _lastStoppedThreadId)
						kind = "Main";
					else if (name.Contains("TP", StringComparison.OrdinalIgnoreCase) || name.Contains("ThreadPool", StringComparison.OrdinalIgnoreCase))
						kind = "ThreadPool";
					else if (name.Contains("Main", StringComparison.OrdinalIgnoreCase))
						kind = "Main";
					else if (name.Contains("Finalizer", StringComparison.OrdinalIgnoreCase))
						kind = "Finalizer";
					else if (name.Contains("GC", StringComparison.OrdinalIgnoreCase))
						kind = "GC";
					else
						kind = "Worker";
					category = kind;
				}
				result.Add(new DebugThreadInfo(id, name, managedId, category, state, location, GetProcessName(pid, _currentSession?.FilePath), pid > 0 ? pid : null, appDomain, priority, affinity, suspended, kind));
			}
		}
		await Task.CompletedTask.ConfigureAwait(false);
		return result;
	}

	private static int? TryGetInt32(JsonElement element, string name)
	{
		if (!TryGetProperty(element, name, out var value))
			return null;
		if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
			return number;
		if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out int parsed))
			return parsed;
		return null;
	}

	public async Task<IReadOnlyList<DebugStackFrameInfo>> GetStackTraceAsync(int threadId, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		var client = RequireClient();
		return await GetStackTraceFromClientAsync(client, threadId, cancellationToken).ConfigureAwait(false);
	}

	private async Task<IReadOnlyList<DebugStackFrameInfo>> GetStackTraceFromClientAsync(DapClient client, int threadId, CancellationToken cancellationToken)
	{
		var body = await SendCheckedAsync(
			client,
			"stackTrace",
			new Dictionary<string, object?> { ["threadId"] = threadId },
			DefaultRequestTimeout,
			cancellationToken).ConfigureAwait(false);

		var result = new List<DebugStackFrameInfo>();
		if (!TryGetProperty(body, "stackFrames", out var frames) || frames.ValueKind != JsonValueKind.Array)
			return result;

		Dictionary<string, string> moduleSnapshot;
		lock (_gate)
			moduleSnapshot = new Dictionary<string, string>(_moduleNames, StringComparer.OrdinalIgnoreCase);

		foreach (var frame in frames.EnumerateArray())
		{
			int id = GetInt32(frame, "id", 0);
			string name = GetString(frame, "name") ?? string.Empty;
			string? sourcePath = null;
			if (TryGetProperty(frame, "source", out var source) && source.ValueKind == JsonValueKind.Object)
			{
				string? path = GetString(source, "path");
				if (!string.IsNullOrWhiteSpace(path))
					sourcePath = path;
			}
			int line = GetInt32(frame, "line", 0);
			int column = GetInt32(frame, "column", 0);
			string? moduleId = GetString(frame, "moduleId");
			string moduleName = string.Empty;
			if (!string.IsNullOrEmpty(moduleId))
			{
				if (!moduleSnapshot.TryGetValue(moduleId, out moduleName!))
					moduleName = moduleId;
			}
			bool optimized = TryGetProperty(frame, "optimized", out var optimizedElement) && optimizedElement.ValueKind == JsonValueKind.True;
			string? instructionPointerReference = null;
			ulong? instructionPointer = null;
			if (TryGetProperty(frame, "instructionPointerReference", out var ipElement))
			{
				instructionPointerReference = ipElement.ValueKind switch
				{
					JsonValueKind.String => ipElement.GetString(),
					JsonValueKind.Number => ipElement.ToString(),
					_ => null,
				};
				if (!string.IsNullOrWhiteSpace(instructionPointerReference))
				{
					string ipText = instructionPointerReference!.Trim();
					if (ipText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
						ipText = ipText[2..];
					if (ulong.TryParse(ipText, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out ulong ipValue))
						instructionPointer = ipValue;
				}
			}
			int? functionOffset = null;
			foreach (string offsetName in new[] { "offset", "functionOffset", "ilOffset" })
			{
				if (TryGetProperty(frame, offsetName, out var offsetElement) && offsetElement.ValueKind == JsonValueKind.Number && offsetElement.TryGetInt32(out int offsetValue))
				{
					functionOffset = offsetValue;
					break;
				}
				if (TryGetProperty(frame, offsetName, out offsetElement) && offsetElement.ValueKind == JsonValueKind.String &&
					int.TryParse(offsetElement.GetString(), out int parsedOffset))
				{
					functionOffset = parsedOffset;
					break;
				}
			}
			result.Add(new DebugStackFrameInfo(id, name, sourcePath, line, column, moduleName, optimized, instructionPointerReference, moduleId, functionOffset, instructionPointer));
		}
		return result;
	}

	public async Task<IReadOnlyList<DebugScopeInfo>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		var client = RequireClient();
		var body = await SendCheckedAsync(
			client,
			"scopes",
			new Dictionary<string, object?> { ["frameId"] = frameId },
			DefaultRequestTimeout,
			cancellationToken).ConfigureAwait(false);
		var result = new List<DebugScopeInfo>();
		if (TryGetProperty(body, "scopes", out var scopes) && scopes.ValueKind == JsonValueKind.Array)
		{
			foreach (var scope in scopes.EnumerateArray())
			{
				string name = GetString(scope, "name") ?? string.Empty;
				int reference = GetInt32(scope, "variablesReference", 0);
				bool expensive = TryGetProperty(scope, "expensive", out var expensiveElement) && expensiveElement.ValueKind == JsonValueKind.True;
				result.Add(new DebugScopeInfo(name, reference, expensive));
			}
		}
		return result;
	}

	public async Task<IReadOnlyList<DebugVariableInfo>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		var client = RequireClient();
		var body = await SendCheckedAsync(
			client,
			"variables",
			new Dictionary<string, object?> { ["variablesReference"] = variablesReference },
			DefaultRequestTimeout,
			cancellationToken).ConfigureAwait(false);
		var result = new List<DebugVariableInfo>();
		if (TryGetProperty(body, "variables", out var variables) && variables.ValueKind == JsonValueKind.Array)
		{
			foreach (var variable in variables.EnumerateArray())
			{
				string name = GetString(variable, "name") ?? string.Empty;
				string value = GetString(variable, "value") ?? string.Empty;
				string type = GetString(variable, "type") ?? string.Empty;
				int reference = GetInt32(variable, "variablesReference", 0);
				string? memoryReference = GetString(variable, "memoryReference");
				if (string.IsNullOrWhiteSpace(memoryReference) && TryGetProperty(variable, "memoryAddress", out var memoryAddressElement))
					memoryReference = memoryAddressElement.ValueKind == JsonValueKind.String ? memoryAddressElement.GetString() : memoryAddressElement.ToString();
				result.Add(new DebugVariableInfo(name, value, type, reference, reference > 0, string.IsNullOrWhiteSpace(memoryReference) ? null : memoryReference));
			}
		}
		return result;
	}

	public async Task<DebugEvaluateResult> EvaluateAsync(int frameId, string expression, CancellationToken cancellationToken = default)
	{
		string? policyError = DebuggerExpressionPolicy.Validate(expression, _propertyEvalAndFunctionCalls, _useStringConversionFunction);
		if (policyError is not null)
			return new DebugEvaluateResult(false, null, null, 0, policyError);
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (string.IsNullOrWhiteSpace(expression))
			return new DebugEvaluateResult(false, null, null, 0, "An expression is required.");

		DapClient? client;
		lock (_gate)
			client = _client;
		if (client is null || client.HasExited)
			return new DebugEvaluateResult(false, null, null, 0, "No active debug session.");

		try
		{
			var response = await client.SendRequestAsync(
				"evaluate",
				new Dictionary<string, object?>
				{
					["frameId"] = frameId,
					["expression"] = expression,
					["context"] = "repl",
				},
				DefaultRequestTimeout,
				cancellationToken).ConfigureAwait(false);

			if (!response.Success)
			{
				string error = ExtractErrorMessage(response, "Evaluation failed.");
				return new DebugEvaluateResult(false, null, null, 0, error);
			}

			string? resultText = GetString(response.Body, "result");
			string? type = GetString(response.Body, "type");
			int reference = GetInt32(response.Body, "variablesReference", 0);
			string? memoryReference = GetString(response.Body, "memoryReference");
			if (string.IsNullOrWhiteSpace(memoryReference) && TryGetProperty(response.Body, "memoryAddress", out var memoryAddressElement))
				memoryReference = memoryAddressElement.ValueKind == JsonValueKind.String ? memoryAddressElement.GetString() : memoryAddressElement.ToString();
			return new DebugEvaluateResult(true, resultText, type, reference, null, string.IsNullOrWhiteSpace(memoryReference) ? null : memoryReference);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new DebugEvaluateResult(false, null, null, 0, string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
		}
	}

	public async Task<bool> SetVariableAsync(
		int variablesReference,
		string name,
		string value,
		CancellationToken cancellationToken = default)
	{
		var result = await SetVariableWithResultAsync(variablesReference, name, value, cancellationToken).ConfigureAwait(false);
		return result.Success;
	}

	public async Task<DebugSetVariableResult> SetVariableWithResultAsync(
		int variablesReference,
		string name,
		string value,
		CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (string.IsNullOrEmpty(name))
			return new DebugSetVariableResult(false, null, null, "A variable name is required.");

		DapClient? client;
		lock (_gate)
			client = _client;
		if (client is null || client.HasExited)
			return new DebugSetVariableResult(false, null, null, "No active debug session.");

		try
		{
			var response = await client.SendRequestAsync(
				"setVariable",
				new Dictionary<string, object?>
				{
					["variablesReference"] = variablesReference,
					["name"] = name,
					["value"] = value,
				},
				DefaultRequestTimeout,
				cancellationToken).ConfigureAwait(false);
			if (!response.Success)
				return new DebugSetVariableResult(false, null, null, ExtractErrorMessage(response, "The debugger rejected the new value."));
			string? newValue = GetString(response.Body, "value");
			string? type = GetString(response.Body, "type");
			return new DebugSetVariableResult(true, newValue ?? value, type, null);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new DebugSetVariableResult(false, null, null, string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
		}
	}

	// ---------------------------------------------------------------------
	// Termination / dispose
	// ---------------------------------------------------------------------

	public async Task TerminateAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			await TerminateCoreAsync().ConfigureAwait(false);
		}
		finally
		{
			_operationLock.Release();
		}
	}

	public async Task DetachAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await _operationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			DapClient? client;
			Task cleanupTask;
			bool hadSession;
			lock (_gate)
			{
				client = _client;
				cleanupTask = _cleanupTask;
				hadSession = _currentSession is not null;
				if (ReferenceEquals(_client, client))
				{
					_client = null;
					_sessionConfigured = false;
				}
			}

			try
			{
				await cleanupTask.ConfigureAwait(false);
			}
			catch
			{
			}

			if (client is not null && !client.HasExited)
			{
				try
				{
					await client.SendRequestAsync(
						"disconnect",
						new Dictionary<string, object?> { ["terminateDebuggee"] = false },
						TerminateRequestTimeout,
						CancellationToken.None).ConfigureAwait(false);
				}
				catch
				{
				}
			}
			try
			{
				client?.Dispose();
			}
			catch
			{
			}

			DebugSessionInfo? updated = null;
			bool stateChanged = false;
			bool raiseTerminated = false;
			lock (_gate)
			{
				// Deliberately do not kill the debuggee: detach leaves it running.
				_isStopped = false;
				_lastStoppedThreadId = 0;
				_debuggeePid = 0;
				_breakpointsById.Clear();
				_breakpointSpecsById.Clear();
				ResetMemoryServicesLocked();
				if (_currentSession is not null && _currentSession.State != StateExited)
				{
					_currentSession = _currentSession with { State = StateExited };
					updated = _currentSession;
					stateChanged = true;
				}
				else
				{
					updated = _currentSession;
				}
				if (hadSession && !_terminatedRaised)
				{
					_terminatedRaised = true;
					raiseTerminated = true;
				}
			}
			if (stateChanged && updated is not null)
				RaiseSessionChanged(updated);
			if (raiseTerminated)
				RaiseTerminated();
		}
		finally
		{
			_operationLock.Release();
		}
	}

	private async Task TerminateCoreAsync()
	{
		DapClient? client;
		int debuggeePid;
		bool sessionActive;
		bool hadSession;
		Task cleanupTask;
		lock (_gate)
		{
			client = _client;
			debuggeePid = _debuggeePid;
			hadSession = _currentSession is not null;
			sessionActive = _sessionConfigured && _currentSession is not null && _currentSession.State != StateExited;
			cleanupTask = _cleanupTask;
			_client = null;
			_sessionConfigured = false;
		}

		try
		{
			await cleanupTask.ConfigureAwait(false);
		}
		catch
		{
		}

		if (client is not null)
			await TerminateClientAsync(client, sessionActive).ConfigureAwait(false);
		TryKillProcessTree(debuggeePid);

		DebugSessionInfo? updated = null;
		bool stateChanged = false;
		bool raiseTerminated = false;
		lock (_gate)
		{
			if (_currentSession is not null)
			{
				if (_currentSession.State != StateExited)
				{
					_currentSession = _currentSession with { State = StateExited };
					stateChanged = true;
				}
				updated = _currentSession;
				if (!_terminatedRaised)
				{
					_terminatedRaised = true;
					raiseTerminated = true;
				}
			}
			else if (!hadSession)
			{
				raiseTerminated = false;
			}
			_isStopped = false;
			_lastStoppedThreadId = 0;
			_debuggeePid = 0;
			_breakpointsById.Clear();
			_breakpointSpecsById.Clear();
			_modules.Clear();
			_moduleNames.Clear();
			_functionSpecsById.Clear();
			ResetMemoryServicesLocked();
		}

		if (stateChanged && updated is not null)
			RaiseSessionChanged(updated);
		RaiseModulesChanged();
		if (raiseTerminated)
			RaiseTerminated();
	}

	private async Task TerminateClientAsync(DapClient? client, bool sessionActive)
	{
		if (client is null)
			return;
		if (!client.HasExited)
		{
			if (sessionActive)
			{
				try
				{
					await client.SendRequestAsync(
						"terminate",
						new Dictionary<string, object?>(),
						TerminateRequestTimeout,
						CancellationToken.None).ConfigureAwait(false);
				}
				catch
				{
				}
			}
			try
			{
				await client.SendRequestAsync(
					"disconnect",
					new Dictionary<string, object?> { ["terminateDebuggee"] = true },
					TerminateRequestTimeout,
					CancellationToken.None).ConfigureAwait(false);
			}
			catch
			{
			}
		}
		try
		{
			client.Dispose();
		}
		catch
		{
		}
	}

	private static void TryKillProcessTree(int processId)
	{
		if (processId <= 0 || processId == Environment.ProcessId)
			return;
		try
		{
			using var process = Process.GetProcessById(processId);
			if (!process.HasExited)
			{
				process.Kill(entireProcessTree: true);
				process.WaitForExit(2000);
			}
		}
		catch
		{
		}
	}

	// ---------------------------------------------------------------------
	// Thread freeze/thaw DAP extensions
	// ---------------------------------------------------------------------

	public async Task<DebugThreadFreezeResult> FreezeThreadAsync(int threadId, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (threadId <= 0)
			return DebugThreadFreezeResult.Failed("A positive thread id is required.");
		if (!AdapterCapabilities.SupportsFreezeThread)
			return DebugThreadFreezeResult.Unsupported("Thread freeze is not supported by this debug adapter (missing supportsFreezeThread capability).");
		return await SendThreadFreezeRequestAsync("freezeThread", threadId, cancellationToken).ConfigureAwait(false);
	}

	public async Task<DebugThreadFreezeResult> ThawThreadAsync(int threadId, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (threadId <= 0)
			return DebugThreadFreezeResult.Failed("A positive thread id is required.");
		if (!AdapterCapabilities.SupportsThawThread)
			return DebugThreadFreezeResult.Unsupported("Thread thaw is not supported by this debug adapter (missing supportsThawThread capability).");
		return await SendThreadFreezeRequestAsync("thawThread", threadId, cancellationToken).ConfigureAwait(false);
	}

	private async Task<DebugThreadFreezeResult> SendThreadFreezeRequestAsync(string command, int threadId, CancellationToken cancellationToken)
	{
		DapClient? client;
		lock (_gate)
			client = _client;
		if (client is null || client.HasExited)
			return DebugThreadFreezeResult.Failed("No active debug session.");
		try
		{
			var response = await client.SendRequestAsync(
				command,
				new Dictionary<string, object?> { ["threadId"] = threadId },
				DefaultRequestTimeout,
				cancellationToken).ConfigureAwait(false);
			if (response.Success)
				return DebugThreadFreezeResult.Ok();
			string error = response.Message ?? "unknown error";
			if (IsNotImplementedOrUnsupported(error))
				return DebugThreadFreezeResult.Unsupported($"Adapter does not support '{command}': {error}");
			return DebugThreadFreezeResult.Failed(error);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			string error = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
			if (IsNotImplementedOrUnsupported(error))
				return DebugThreadFreezeResult.Unsupported($"Adapter does not support '{command}': {error}");
			return DebugThreadFreezeResult.Failed(error);
		}
	}

	private static bool IsNotImplementedOrUnsupported(string? message) =>
		!string.IsNullOrWhiteSpace(message) &&
		(message!.Contains("0x80004001", StringComparison.OrdinalIgnoreCase) ||
		 message.Contains("E_NOTIMPL", StringComparison.OrdinalIgnoreCase) ||
		 message.Contains("not implemented", StringComparison.OrdinalIgnoreCase) ||
		 message.Contains("not supported", StringComparison.OrdinalIgnoreCase) ||
		 message.Contains("unknown command", StringComparison.OrdinalIgnoreCase));

	private static bool TryParseDapAddress(string? text, out ulong address)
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

	public IReadOnlyList<string> EvaluatorLanguages { get; } = new[] { "C#", "Visual Basic" };

	public async Task<DebugEvaluateResult> EvaluateInLanguageAsync(int frameId, string expression, string language, CancellationToken cancellationToken = default)
	{
		if (string.Equals(language, "Visual Basic", StringComparison.OrdinalIgnoreCase))
		{
			if (!VisualBasicExpressionTranslator.TryTranslate(expression, out string csharp, out string? error))
				return new DebugEvaluateResult(false, null, null, 0, error ?? "Invalid Visual Basic expression.");
			return await EvaluateAsync(frameId, csharp, cancellationToken).ConfigureAwait(false);
		}
		return await EvaluateAsync(frameId, expression, cancellationToken).ConfigureAwait(false);
	}

	public async Task<DebugMemoryWriteResult> WriteMemoryAsync(ulong address, byte[] bytes, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (bytes is null)
			return new DebugMemoryWriteResult(false, address, 0, "No bytes to write.", Source: "DAP writeMemory");
		if (bytes.Length == 0)
			return new DebugMemoryWriteResult(true, address, 0, null, Source: "DAP writeMemory");
		DapClient? client;
		lock (_gate) client = _client;
		string? adapterError = null;
		bool skipDap;
		lock (_gate)
		{
			skipDap = _dapWriteMemoryUnsupported;
			if (skipDap)
				adapterError = _dapWriteMemoryAdapterError;
		}
		if (client is not null && !client.HasExited && !skipDap)
		{
			try
			{
				var response = await client.SendRequestAsync(
					"writeMemory",
					new Dictionary<string, object?>
					{
						["memoryReference"] = "0x" + address.ToString("X", System.Globalization.CultureInfo.InvariantCulture),
						["offset"] = 0,
						["data"] = Convert.ToBase64String(bytes),
					},
					DefaultRequestTimeout,
					cancellationToken).ConfigureAwait(false);
				if (response.Success)
				{
					int written = TryGetInt32(response.Body, "bytesWritten") ?? bytes.Length;
					return new DebugMemoryWriteResult(true, address, written, null, Source: "DAP writeMemory");
				}
				adapterError = ExtractErrorMessage(response, "writeMemory failed.");
				lock (_gate)
				{
					_dapWriteMemoryAdapterError = adapterError;
					if (IsNotImplementedMessage(adapterError) || !_adapterCapabilities.SupportsWriteMemoryRequest)
						_dapWriteMemoryUnsupported = true;
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				adapterError = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
			}
		}
		int pid = GetMemoryProcessId();
		var fallback = ProcessMemoryAccess.Write(pid, address, bytes);
		if (fallback.Success)
			return fallback;
		string error = adapterError is not null
			? $"DAP writeMemory failed ({adapterError}); OS memory write failed: {fallback.Error}"
			: fallback.Error ?? "Memory write failed.";
		return new DebugMemoryWriteResult(false, address, 0, error, Unsupported: true, Source: fallback.Source);
	}

	public void Dispose()
	{
		if (_disposed)
			return;
		_hub?.Unregister(this);
		try
		{
			_operationLock.Wait();
			try
			{
				TerminateCoreAsync().GetAwaiter().GetResult();
			}
			finally
			{
				_operationLock.Release();
			}
		}
		catch
		{
		}
		_disposed = true;
		lock (_gate)
			ResetMemoryServicesLocked();
		try
		{
			_eventQueue.CompleteAdding();
		}
		catch
		{
		}
		try
		{
			_eventPump.Wait(1000);
		}
		catch
		{
		}
		_operationLock.Dispose();
	}

	// ---------------------------------------------------------------------
	// DAP event handling
	// ---------------------------------------------------------------------

	private void OnDapEvent(DapClient client, string eventName, JsonElement body)
	{
		lock (_gate)
		{
			if (!ReferenceEquals(_client, client))
				return;
		}

		switch (eventName)
		{
			case "capabilities":
				UpdateCapabilities(body);
				break;
			case "initialized":
			{
				TaskCompletionSource signal;
				lock (_gate)
					signal = _initializedEventTcs;
				signal.TrySetResult();
				break;
			}
			case "process":
				HandleProcessEvent(client, body);
				break;
			case "module":
				HandleModuleEvent(client, body);
				break;
			case "breakpoint":
				HandleBreakpointEvent(body);
				break;
			case "thread":
				HandleThreadEvent(body);
				break;
			case "stopped":
				HandleStoppedEvent(client, body);
				break;
			case "continued":
				HandleContinuedEvent();
				break;
			case "output":
				HandleOutputEvent(body);
				break;
			case "exited":
				HandleExitedEvent(body);
				break;
			case "terminated":
				HandleTerminatedEvent(client);
				break;
		}
	}

	private void HandleProcessEvent(DapClient client, JsonElement body)
	{
		int processId = GetInt32(body, "systemProcessId", 0);
		if (processId <= 0)
			return;
		TaskCompletionSource<int>? processTcs = null;
		DebugSessionInfo? updated = null;
		lock (_gate)
		{
			if (!ReferenceEquals(_client, client))
				return;
			_debuggeePid = processId;
			if (_lastKnownThreadId <= 0)
				_lastKnownThreadId = processId;
			processTcs = _processEventTcs;
			if (_sessionConfigured &&
				_currentSession is not null &&
				_currentSession.State != StateExited &&
				_currentSession.ProcessId != processId)
			{
				_currentSession = _currentSession with { ProcessId = processId };
				updated = _currentSession;
			}
		}
		processTcs.TrySetResult(processId);
		if (updated is not null)
			RaiseSessionChanged(updated);
	}

	private void HandleModuleEvent(DapClient client, JsonElement body)
	{
		if (!TryGetProperty(body, "module", out var module) || module.ValueKind != JsonValueKind.Object)
			return;
		string? id = GetString(module, "id");
		if (string.IsNullOrEmpty(id))
			return;
		string? reason = GetString(body, "reason");
		string? name = GetString(module, "name");
		string? path = GetString(module, "path");
		string? symbolStatus = GetString(module, "symbolStatus");
		bool? isOptimized = GetBool(module, "isOptimized");
		bool? isUserCode = GetBool(module, "isUserCode");
		string? version = GetString(module, "version");
		ulong? address = TryGetUInt64(module, "address") ?? TryGetUInt64(module, "baseAddress");
		ulong? size = TryGetUInt64(module, "size") ?? TryGetUInt64(module, "imageSize");
		bool? isDynamic = GetBool(module, "isDynamic");
		string? appDomain = GetString(module, "appDomainName") ?? GetString(module, "appDomain");
		string? processName = GetString(module, "processName");
		string? displayName = name;
		bool modulesChanged = false;
		bool removed = string.Equals(reason, "remove", StringComparison.OrdinalIgnoreCase);
		DebuggerModuleInfo? loadedModule = null;
		bool isLoadEvent = reason is null || string.Equals(reason, "new", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(reason, "load", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(reason, "loaded", StringComparison.OrdinalIgnoreCase);
		lock (_gate)
		{
			if (removed)
			{
				if (string.IsNullOrEmpty(displayName))
					_moduleNames.TryGetValue(id, out displayName);
				_moduleNames.Remove(id);
				modulesChanged = _modules.Remove(id);
			}
			else
			{
				if (!string.IsNullOrWhiteSpace(name))
					_moduleNames[id] = name!;
				_modules.TryGetValue(id, out var existing);
				string finalName = !string.IsNullOrWhiteSpace(name) ? name! : existing?.Name ?? id;
				string finalPath = path ?? existing?.Path ?? string.Empty;
				int loadOrder = existing?.LoadOrder ?? ++_moduleLoadOrder;
				var updated = new DebuggerModuleInfo(
					id,
					finalName,
					finalPath,
					symbolStatus ?? existing?.SymbolStatus,
					isOptimized ?? existing?.IsOptimized,
					isUserCode ?? existing?.IsUserCode,
					version ?? existing?.Version,
					address ?? existing?.Address,
					size ?? existing?.Size,
					isDynamic ?? existing?.IsDynamic,
					null,
					loadOrder,
					appDomain ?? existing?.AppDomainName,
					processName ?? existing?.ProcessName,
					GetMemoryProcessId());
				if (existing is null || !string.Equals(existing.Name, updated.Name, StringComparison.Ordinal) ||
					!string.Equals(existing.Path, updated.Path, StringComparison.Ordinal) ||
					!string.Equals(existing.SymbolStatus, updated.SymbolStatus, StringComparison.Ordinal) ||
					existing.IsOptimized != updated.IsOptimized || existing.IsUserCode != updated.IsUserCode ||
					!string.Equals(existing.Version, updated.Version, StringComparison.Ordinal) ||
					existing.Address != updated.Address || existing.Size != updated.Size)
				{
					_modules[id] = updated;
					modulesChanged = true;
				}
				if (isLoadEvent)
					loadedModule = updated;
			}
		}
		if (removed)
			EmitOutput($"Module unloaded: {displayName ?? id}\n", DebugOutputCategory.ModuleUnload);
		else if (!string.IsNullOrWhiteSpace(name) && isLoadEvent)
			EmitOutput($"Module loaded: {name}\n", DebugOutputCategory.ModuleLoad);
		if (modulesChanged)
			RaiseModulesChanged();
		if (loadedModule is not null)
		{
			OnModuleLoadedForModuleBreakpoints(client, loadedModule);
			var handlers = ModuleLoaded;
			if (handlers is not null && !_disposed)
			{
				foreach (EventHandler<DebuggerModuleInfo> handler in handlers.GetInvocationList())
				{
					try
					{
						handler(this, loadedModule);
					}
					catch
					{
						// A faulty subscriber must not break the protocol reader.
					}
				}
			}
		}
	}

	private void RaiseModulesChanged()
	{
		var handlers = ModulesChanged;
		if (handlers is null || _disposed)
			return;
		foreach (EventHandler handler in handlers.GetInvocationList())
		{
			try
			{
				handler(this, EventArgs.Empty);
			}
			catch
			{
				// A faulty subscriber must not break the protocol reader.
			}
		}
	}

	private void HandleBreakpointEvent(JsonElement body)
	{
		if (!TryGetProperty(body, "breakpoint", out var breakpoint) || breakpoint.ValueKind != JsonValueKind.Object)
			return;
		int id = GetInt32(breakpoint, "id", 0);
		if (id <= 0)
			return;
		int line = GetInt32(breakpoint, "line", 0);
		bool verified = TryGetProperty(breakpoint, "verified", out var verifiedElement) && verifiedElement.ValueKind == JsonValueKind.True;
		string? message = GetString(breakpoint, "message");
		string? path = null;
		if (TryGetProperty(breakpoint, "source", out var source) && source.ValueKind == JsonValueKind.Object)
			path = GetString(source, "path");
		lock (_gate)
		{
			if (_breakpointsById.TryGetValue(id, out var existing))
			{
				_breakpointsById[id] = new DebugBreakpointInfo(
					id,
					string.IsNullOrWhiteSpace(path) ? existing.FilePath : path,
					line > 0 ? line : existing.Line,
					verified,
					message);
			}
			else
			{
				_breakpointsById[id] = new DebugBreakpointInfo(id, path ?? string.Empty, line, verified, message);
			}
		}
	}

	private void HandleThreadEvent(JsonElement body)
	{
		int threadId = GetInt32(body, "threadId", 0);
		string? reason = GetString(body, "reason");
		if (threadId <= 0)
			return;
		if (string.Equals(reason, "exited", StringComparison.OrdinalIgnoreCase))
		{
			EmitOutput($"Thread {threadId} exited.\n", DebugOutputCategory.ThreadExit);
			return;
		}
		lock (_gate)
		{
			if (_lastStoppedThreadId <= 0)
				_lastKnownThreadId = threadId;
		}
	}

	private void HandleStoppedEvent(DapClient client, JsonElement body)
	{
		string reason = GetString(body, "reason") ?? string.Empty;
		int threadId = GetInt32(body, "threadId", 0);
		string? text = GetString(body, "text") ?? GetString(body, "description");
		if (string.Equals(reason, "pause", StringComparison.OrdinalIgnoreCase))
		{
			string? modulePauseText;
			lock (_gate)
			{
				modulePauseText = _pendingModuleLoadPauseText;
				_pendingModuleLoadPauseText = null;
			}
			if (!string.IsNullOrWhiteSpace(modulePauseText))
			{
				reason = "module load";
				text = modulePauseText;
			}
		}
		else
		{
			lock (_gate)
				_pendingModuleLoadPauseText = null;
		}
		var hitIds = new List<int>();
		if (TryGetProperty(body, "hitBreakpointIds", out var idsElement) && idsElement.ValueKind == JsonValueKind.Array)
		{
			foreach (var item in idsElement.EnumerateArray())
			{
				if (item.TryGetInt32(out int id))
					hitIds.Add(id);
			}
		}

		DebugSessionInfo? updatedSession = null;
		List<DebugBreakpointInfo> hitBreakpoints = new();
		List<DebugBreakpointInfo> cachedVerified = new();
		lock (_gate)
		{
			if (!ReferenceEquals(_client, client))
				return;
			_isStopped = true;
			_stopEpoch++;
			if (threadId > 0)
			{
				_lastStoppedThreadId = threadId;
				_lastKnownThreadId = threadId;
			}
			if (_currentSession is not null && _currentSession.State != StateExited && _currentSession.State != StateStopped)
			{
				_currentSession = _currentSession with { State = StateStopped };
				updatedSession = _currentSession;
			}
			foreach (int id in hitIds)
			{
				if (_breakpointsById.TryGetValue(id, out var breakpoint))
					hitBreakpoints.Add(breakpoint);
				else
					hitBreakpoints.Add(new DebugBreakpointInfo(id, string.Empty, 0, true, null));
			}
			foreach (var breakpoint in _breakpointsById.Values)
			{
				if (breakpoint.Verified)
					cachedVerified.Add(breakpoint);
			}
		}

		if (string.Equals(reason, "exception", StringComparison.OrdinalIgnoreCase))
		{
			string exceptionText = string.IsNullOrWhiteSpace(text) ? "Exception thrown." : text!.TrimEnd();
			EmitOutput(exceptionText + "\n", DebugOutputCategory.Exception);
		}

		if (updatedSession is not null)
			RaiseSessionChanged(updatedSession);

		if (string.Equals(reason, "breakpoint", StringComparison.OrdinalIgnoreCase) && hitBreakpoints.Count > 0)
		{
			string? pauseModule = null;
			lock (_gate)
			{
				foreach (var bp in hitBreakpoints)
				{
					if (_pauseOnLoadFunctionNames.TryGetValue(NormalizeFunctionBreakpointName(bp.FilePath), out string? moduleName))
					{
						pauseModule = moduleName;
						break;
					}
				}
			}
			if (pauseModule is not null)
			{
				reason = "module load";
				text = "Module loaded: " + pauseModule;
			}
		}

		var stopEvent = new DebugStopEvent(reason, threadId, text, hitBreakpoints.Count > 0 ? hitBreakpoints : null);
		if (hitBreakpoints.Count == 0 &&
			string.Equals(reason, "breakpoint", StringComparison.OrdinalIgnoreCase) &&
			cachedVerified.Count > 0 &&
			threadId > 0)
		{
			// netcoredbg does not include hitBreakpointIds in its stopped event. Resolve the hit
			// breakpoint from the top stack frame off the protocol reader thread. This is also where
			// client-side hitCondition and tracepoint (logMessage) fallbacks run, because netcoredbg
			// ignores those DAP fields and stops at every match.
			_ = Task.Run(async () =>
			{
				IReadOnlyList<DebugStackFrameInfo> frames;
				try
				{
					frames = await GetStackTraceFromClientAsync(client, threadId, CancellationToken.None).ConfigureAwait(false);
				}
				catch
				{
					frames = Array.Empty<DebugStackFrameInfo>();
				}

				DebugStopEvent finalEvent = stopEvent;
				bool suppressStop = false;
				if (frames.Count > 0)
				{
					var top = frames[0];
					List<DebugBreakpointInfo> matches = new();
					if (!string.IsNullOrWhiteSpace(top.SourcePath))
					{
						matches.AddRange(cachedVerified
							.Where(bp => bp.Line > 0 && bp.Line == top.Line && PathsEqual(bp.FilePath, top.SourcePath!)));
					}
					// Function breakpoints store their function name in FilePath and Line=0.
					matches.AddRange(cachedVerified
						.Where(bp => bp.Line == 0 && FunctionNameMatches(top.FunctionName, bp.FilePath)));
					if (matches.Count > 0)
					{
						// Lazily resolve the thread name only when a matched breakpoint filter
						// references ThreadName.
						string? threadName = null;
						bool threadNameResolved = false;
						int debuggeePid;
						string processFilePath;
						lock (_gate)
						{
							debuggeePid = _debuggeePid;
							processFilePath = _currentSession?.FilePath ?? "";
						}
						string processName = GetProcessName(debuggeePid, processFilePath);

						var normalMatches = new List<DebugBreakpointInfo>();
						bool anyTraceLogged = false;
						foreach (var match in matches)
						{
							var spec = FindBreakpointSpec(match);

							// 1. Filter expression (baseline order: filter -> condition -> hit count -> trace).
							if (spec is not null && !string.IsNullOrWhiteSpace(spec.Filter))
							{
								if (!threadNameResolved && spec.Filter!.Contains("ThreadName", StringComparison.Ordinal))
								{
									threadNameResolved = true;
									try
									{
										var threads = await GetThreadsFromClientAsync(client, CancellationToken.None).ConfigureAwait(false);
										threadName = threads.FirstOrDefault(t => t.Id == threadId)?.Name;
									}
									catch
									{
										threadName = null;
									}
								}
								var context = new DapFilterContext(
									Environment.MachineName,
									debuggeePid,
									processName,
									threadId > 0 ? (ulong)threadId : ulong.MaxValue,
									threadName);
								var filterResult = DapBreakpointFilter.Evaluate(spec.Filter, context);
								if (!filterResult.Success)
								{
									EmitOutput($"Breakpoint filter error: {filterResult.Error}\n", DebugOutputCategory.Debugger);
									// Baseline reports the error and still stops.
								}
								else if (!filterResult.Result)
								{
									continue;
								}
							}

							// 2. Conditional expression.
							if (spec is not null && spec.ConditionKind == DapBreakpointConditionKind.WhenChanged &&
								!string.IsNullOrWhiteSpace(spec.Condition))
							{
								string conditionExpression = spec.Condition!;
								if (string.Equals(_evaluatorLanguage, "Visual Basic", StringComparison.OrdinalIgnoreCase) &&
									VisualBasicExpressionTranslator.TryTranslate(conditionExpression, out string conditionCSharp, out _))
									conditionExpression = conditionCSharp;
								var evaluation = await EvaluateExpressionRawAsync(client, top.Id, conditionExpression).ConfigureAwait(false);
								if (!evaluation.Success)
								{
									EmitOutput($"Breakpoint condition error: {evaluation.Error}\n", DebugOutputCategory.Debugger);
									// Baseline reports the error and still stops.
								}
								else if (!UpdateWhenChangedValue(match.FilePath, match.Line, evaluation.Value ?? "null"))
								{
									continue;
								}
							}

							// 3. Hit count (netcoredbg ignores DAP hitCondition).
							if (spec is not null && !string.IsNullOrWhiteSpace(spec.HitCondition))
							{
								int hitCount = IncrementHitCount(match.FilePath, match.Line);
								if (!DapHitCount.IsSatisfied(spec.HitCondition, hitCount))
									continue;
							}

							// 4. Tracepoint (netcoredbg ignores DAP logMessage). ContinueOnHit=false logs
							// and then stops like the baseline "Break and print message" action.
							if (spec is not null && !string.IsNullOrWhiteSpace(spec.LogMessage))
							{
								string message = await FormatLogMessageAsync(client, top.Id, threadId, debuggeePid, processFilePath, spec.LogMessage!).ConfigureAwait(false);
								if (!message.EndsWith('\n'))
									message += "\n";
								EmitOutput(message, DebugOutputCategory.Debugger);
								anyTraceLogged = true;
								if (spec.ContinueOnHit)
									continue;
							}
							normalMatches.Add(match);
						}

						if (normalMatches.Count > 0)
						{
							string? pauseOnLoadModule = null;
							lock (_gate)
							{
								foreach (var match in normalMatches)
								{
									string normalized = NormalizeFunctionBreakpointName(match.FilePath);
									if (_pauseOnLoadFunctionNames.TryGetValue(normalized, out string? moduleName))
									{
										pauseOnLoadModule = moduleName;
										break;
									}
								}
							}
							finalEvent = pauseOnLoadModule is not null
								? stopEvent with
								{
									Reason = "module load",
									Text = "Module loaded: " + pauseOnLoadModule,
									HitBreakpoints = normalMatches,
								}
								: stopEvent with { HitBreakpoints = normalMatches };
						}
						else
						{
							// All matching breakpoints were filtered out, awaited a later hit or
							// continued after logging a tracepoint. anyTraceLogged is kept for clarity.
							_ = anyTraceLogged;
							suppressStop = true;
						}
					}
				}

				if (suppressStop)
				{
					await AutoContinueAfterSuppressedStopAsync(client, threadId).ConfigureAwait(false);
					return;
				}
				RaiseStopped(finalEvent);
			});
		}
		else if (string.Equals(reason, "exception", StringComparison.OrdinalIgnoreCase))
		{
			_ = Task.Run(() => HandleExceptionStopAsync(client, threadId, text, stopEvent));
		}
		else
		{
			RaiseStopped(stopEvent);
		}
	}

	private static bool FunctionNameMatches(string? frameFunctionName, string? breakpointFunctionName)
	{
		if (string.IsNullOrWhiteSpace(frameFunctionName) || string.IsNullOrWhiteSpace(breakpointFunctionName))
			return false;
		static string Normalize(string text)
		{
			string s = text.Trim();
			int paren = s.IndexOf('(');
			if (paren >= 0)
				s = s[..paren];
			s = s.Replace("::", ".", StringComparison.Ordinal);
			return s.Trim();
		}
		string frame = Normalize(frameFunctionName!);
		string bp = Normalize(breakpointFunctionName!);
		if (string.Equals(frame, bp, StringComparison.Ordinal))
			return true;
		// Frame names often include the return type or generic arity; match on the trailing member.
		return frame.EndsWith("." + bp, StringComparison.Ordinal) || bp.EndsWith("." + frame, StringComparison.Ordinal);
	}

	private string GetProcessName(int debuggeePid, string? programFilePath)
	{
		string? comm = ProcFs.TryGetProcessName(debuggeePid);
		if (!string.IsNullOrWhiteSpace(comm))
			return comm!;
		try
		{
			string file = _currentSession?.FilePath ?? programFilePath ?? "";
			if (!string.IsNullOrWhiteSpace(file) && !file.StartsWith("process:", StringComparison.Ordinal))
			{
				string name = Path.GetFileNameWithoutExtension(file);
				if (!string.IsNullOrWhiteSpace(name))
					return name;
			}
		}
		catch
		{
		}
		return Path.GetFileName(programFilePath ?? "");
	}

	private async Task HandleExceptionStopAsync(DapClient client, int threadId, string? stopText, DebugStopEvent stopEvent)
	{
		DapExceptionSettings? settings;
		string? programFilePath;
		int debuggeePid;
		lock (_gate)
		{
			settings = _pendingExceptionSettings;
			programFilePath = _currentSession?.FilePath;
			debuggeePid = _debuggeePid;
		}
		IReadOnlyList<DebugStackFrameInfo> frames;
		try
		{
			frames = threadId > 0
				? await GetStackTraceFromClientAsync(client, threadId, CancellationToken.None).ConfigureAwait(false)
				: Array.Empty<DebugStackFrameInfo>();
		}
		catch
		{
			frames = Array.Empty<DebugStackFrameInfo>();
		}
		var top = frames.Count > 0 ? frames[0] : null;
		string? exceptionType = null;
		string? exceptionMessage = null;
		string? exceptionModule = null;
		string? exceptionText = null;

		string? parsedType = null;
		string? parsedModule = null;
		string? parsedMessage = null;
		if (!string.IsNullOrWhiteSpace(stopText))
		{
			string rawStop = stopText!;
			var typeMatch = System.Text.RegularExpressions.Regex.Match(rawStop, "'([^']+)'");
			if (typeMatch.Success)
				parsedType = typeMatch.Groups[1].Value.Trim();
			var moduleMatch = System.Text.RegularExpressions.Regex.Match(rawStop, @"\bin\s+([^\s]+\.(?:dll|exe))", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			if (moduleMatch.Success)
				parsedModule = moduleMatch.Groups[1].Value.Trim();
			ParseExceptionText(rawStop.Trim(), out parsedType, out parsedMessage);
			if (typeMatch.Success)
				parsedType = typeMatch.Groups[1].Value.Trim();
		}

		if (top is not null)
		{
			var eval = await EvaluateExpressionRawAsync(client, top.Id, "$exception").ConfigureAwait(false);
			if (eval.Success && !string.IsNullOrWhiteSpace(eval.Value))
			{
				exceptionText = eval.Value!.Trim();
				ParseExceptionText(exceptionText, out exceptionType, out exceptionMessage);
			}
			if (string.IsNullOrWhiteSpace(exceptionType))
			{
				var typeEval = await EvaluateExpressionRawAsync(client, top.Id, "$exception.GetType().FullName").ConfigureAwait(false);
				if (typeEval.Success)
					exceptionType = TrimQuotes(typeEval.Value);
			}
			if (string.IsNullOrWhiteSpace(exceptionType) && !string.IsNullOrWhiteSpace(parsedType))
				exceptionType = parsedType;
			if (string.IsNullOrWhiteSpace(exceptionMessage))
			{
				var messageEval = await EvaluateExpressionRawAsync(client, top.Id, "$exception.Message").ConfigureAwait(false);
				if (messageEval.Success)
					exceptionMessage = TrimQuotes(messageEval.Value);
			}
			var moduleEval = await EvaluateExpressionRawAsync(client, top.Id, "$exception.GetType().Assembly.GetName().Name").ConfigureAwait(false);
			if (moduleEval.Success)
				exceptionModule = TrimQuotes(moduleEval.Value);
		}
		if (string.IsNullOrWhiteSpace(exceptionType) && !string.IsNullOrWhiteSpace(stopText))
			ParseExceptionText(stopText!.Trim(), out exceptionType, out exceptionMessage);
		if (string.IsNullOrWhiteSpace(exceptionType))
			exceptionType = parsedType;
		if (string.IsNullOrWhiteSpace(exceptionMessage))
			exceptionMessage = parsedMessage;
		if (!string.IsNullOrWhiteSpace(parsedModule))
			exceptionModule = parsedModule;

		bool suppress = false;
		if (settings is not null)
		{
			bool unhandled = (stopText ?? "").Contains("unhandled", StringComparison.OrdinalIgnoreCase) ||
				(string.Equals(stopEvent.Reason, "exception", StringComparison.OrdinalIgnoreCase) &&
				 stopText is not null && stopText.Contains("Unhandled", StringComparison.OrdinalIgnoreCase));
			bool shouldBreak = DapExceptionSettingsMatcher.ShouldBreak(settings, exceptionType, unhandled, exceptionModule);
			if (!shouldBreak && !unhandled)
			{
				if (!string.IsNullOrWhiteSpace(exceptionType))
					EmitOutput($"Exception {exceptionType} ignored by its filter/module condition(s).\n", DebugOutputCategory.Exception);
				suppress = true;
			}
			else if (!shouldBreak && unhandled)
			{
				suppress = true;
			}
		}
		if (suppress)
		{
			await AutoContinueAfterSuppressedStopAsync(client, threadId).ConfigureAwait(false);
			return;
		}

		string? enriched = BuildExceptionDisplay(exceptionType, exceptionMessage, exceptionText, stopEvent.Text);
		if (!string.IsNullOrWhiteSpace(exceptionText) || !string.IsNullOrWhiteSpace(exceptionType))
		{
			if (!string.IsNullOrWhiteSpace(enriched) && !string.Equals(enriched, stopEvent.Text, StringComparison.Ordinal))
				EmitOutput($"Exception: {enriched}\n", DebugOutputCategory.Exception);
		}
		RaiseStopped(stopEvent with
		{
			Text = string.IsNullOrWhiteSpace(enriched) ? stopEvent.Text : enriched,
			ExceptionType = exceptionType,
			ExceptionModule = exceptionModule,
			ExceptionMessage = exceptionMessage,
		});
	}

	private static string? TrimQuotes(string? value)
	{
		string? s = value?.Trim();
		if (string.IsNullOrEmpty(s))
			return null;
		if (s!.StartsWith('"') && s.EndsWith('"') && s.Length >= 2)
			s = s[1..^1];
		return string.IsNullOrWhiteSpace(s) ? null : s;
	}

	private static void ParseExceptionText(string? text, out string? type, out string? message)
	{
		type = null;
		message = null;
		string s = (text ?? "").Trim();
		if (s.Length == 0)
			return;
		while (s.Length >= 2 && s[0] == '{' && s[^1] == '}')
			s = s[1..^1].Trim();
		if (s.Length == 0)
			return;
		int colon = s.IndexOf(':');
		if (colon > 0)
		{
			string before = s[..colon].Trim();
			if (before.Length > 0 && !before.Any(char.IsWhiteSpace) && before.Contains('.', StringComparison.Ordinal))
			{
				type = before;
				string rest = s[(colon + 1)..].Trim();
				message = rest.Length > 0 ? rest : null;
				return;
			}
		}
		int space = s.IndexOfAny(new[] { ' ', '\n', '\r' });
		string first = space < 0 ? s : s[..space];
		if (first.Contains('.', StringComparison.Ordinal) && !first.Contains('(', StringComparison.Ordinal))
		{
			type = first;
			string rest = space < 0 ? "" : s[space..].Trim();
			message = rest.Length > 0 ? rest : null;
		}
	}

	private static string? BuildExceptionDisplay(string? type, string? message, string? rawText, string? stopText)
	{
		if (!string.IsNullOrWhiteSpace(type))
		{
			string prefix = type!;
			if (!string.IsNullOrWhiteSpace(message))
				return prefix + ": " + message;
			return string.IsNullOrWhiteSpace(rawText) ? prefix : rawText;
		}
		if (!string.IsNullOrWhiteSpace(rawText))
			return rawText;
		return stopText;
	}

	private static bool EvaluateExceptionConditions(IReadOnlyList<DebuggerExceptionCondition> conditions, string? moduleName, string? exceptionType)
	{
		if (conditions.Count == 0)
			return true;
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
		string module = NormalizeModule(moduleName!);
		foreach (var condition in conditions)
		{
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
		return true;
	}

	private void HandleContinuedEvent()
	{
		DebugSessionInfo? updated = null;
		lock (_gate)
		{
			_isStopped = false;
			if (_currentSession is not null && _currentSession.State == StateStopped)
			{
				_currentSession = _currentSession with { State = StateRunning };
				updated = _currentSession;
			}
		}
		if (updated is not null)
			RaiseSessionChanged(updated);
		RaiseContinued();
	}

	private void HandleOutputEvent(JsonElement body)
	{
		string? output = GetString(body, "output");
		if (string.IsNullOrEmpty(output))
			return;
		string? category = GetString(body, "category");
		string lower = (category ?? string.Empty).ToLowerInvariant();
		DebugOutputCategory outputCategory;
		string text;
		string legacyText;
		switch (lower)
		{
			case "stdout":
				outputCategory = DebugOutputCategory.ProgramStdout;
				text = output;
				legacyText = output;
				break;
			case "stderr":
				outputCategory = DebugOutputCategory.ProgramStderr;
				text = "[stderr] " + output;
				legacyText = text;
				break;
			case "exception":
				outputCategory = DebugOutputCategory.Exception;
				text = output;
				legacyText = output;
				break;
			default:
				outputCategory = DebugOutputCategory.Debugger;
				text = output;
				legacyText = output;
				break;
		}
		EmitOutput(text, outputCategory, legacyText);
	}

	private void HandleExitedEvent(JsonElement body)
	{
		int? exitCode = null;
		if (TryGetProperty(body, "exitCode", out var exitElement) && exitElement.ValueKind == JsonValueKind.Number && exitElement.TryGetInt32(out int code))
			exitCode = code;

		DebugSessionInfo? updated = null;
		bool stateChanged = false;
		lock (_gate)
		{
			_isStopped = false;
			_lastStoppedThreadId = 0;
			_lastKnownThreadId = 0;
			if (_currentSession is not null && _currentSession.State != StateExited)
			{
				_currentSession = _currentSession with
				{
					State = StateExited,
					ExitCode = exitCode ?? _currentSession.ExitCode,
				};
				updated = _currentSession;
				stateChanged = true;
			}
			else if (_currentSession is not null && exitCode is not null && _currentSession.ExitCode != exitCode)
			{
				_currentSession = _currentSession with { ExitCode = exitCode };
				updated = _currentSession;
				stateChanged = true;
			}
		}
		string exitText = exitCode is { } exitValue
			? $"Process exited with code {exitValue}.\n"
			: "Process exited.\n";
		EmitOutput(exitText, DebugOutputCategory.ProcessExit);
		if (stateChanged && updated is not null)
			RaiseSessionChanged(updated);
		MaybeRaiseTerminated();
	}

	private void HandleTerminatedEvent(DapClient client)
	{
		DebugSessionInfo? updated = null;
		bool stateChanged = false;
		lock (_gate)
		{
			_isStopped = false;
			_lastStoppedThreadId = 0;
			if (_currentSession is not null && _currentSession.State != StateExited)
			{
				_currentSession = _currentSession with { State = StateExited };
				updated = _currentSession;
				stateChanged = true;
			}
		}
		if (stateChanged && updated is not null)
			RaiseSessionChanged(updated);
		MaybeRaiseTerminated();
		ScheduleAutoCleanup(client);
	}

	private void MaybeRaiseTerminated()
	{
		bool raise = false;
		lock (_gate)
		{
			if (!_terminatedRaised && _currentSession is not null)
			{
				_terminatedRaised = true;
				raise = true;
			}
		}
		if (raise)
			RaiseTerminated();
	}

	private void ScheduleAutoCleanup(DapClient client)
	{
		lock (_gate)
		{
			if (!ReferenceEquals(_client, client))
				return;
			var toClean = _client!;
			_client = null;
			_sessionConfigured = false;
			_cleanupTask = Task.Run(() => TerminateClientAsync(toClean, sessionActive: false));
		}
	}

	private void OnClientExited(DapClient client, int? exitCode)
	{
		int debuggeePid = 0;
		bool killDebuggee = false;
		DebugSessionInfo? updated = null;
		bool stateChanged = false;
		lock (_gate)
		{
			if (!ReferenceEquals(_client, client))
				return;
			_client = null;
			_sessionConfigured = false;
			debuggeePid = _debuggeePid;
			killDebuggee = !_sessionIsAttach && debuggeePid > 0 && (_currentSession is null || _currentSession.State != StateExited);
			_isStopped = false;
			_lastStoppedThreadId = 0;
			ResetMemoryServicesLocked();
			if (_currentSession is not null && _currentSession.State != StateExited)
			{
				_currentSession = _currentSession with { State = StateExited, ExitCode = _currentSession.ExitCode };
				updated = _currentSession;
				stateChanged = true;
			}
		}
		if (stateChanged && updated is not null)
			RaiseSessionChanged(updated);
		MaybeRaiseTerminated();
		if (killDebuggee)
			_ = Task.Run(() => TryKillProcessTree(debuggeePid));
	}

	// ---------------------------------------------------------------------
	// Helpers
	// ---------------------------------------------------------------------

	private void EmitOutput(string text, DebugOutputCategory category, string? legacyText = null)
	{
		if (string.IsNullOrEmpty(text))
			return;
		var entry = new DebugOutputEvent(text, category);
		string legacy = legacyText ?? text;
		EnqueueEvent(() =>
		{
			InvokeHandlers(OutputReceived, this, legacy);
			InvokeHandlers(OutputEntryReceived, this, entry);
		});
	}

	private void UpdateCapabilities(JsonElement element)
	{
		if (element.ValueKind != JsonValueKind.Object)
			return;
		if (TryGetProperty(element, "capabilities", out var nested) && nested.ValueKind == JsonValueKind.Object)
			element = nested;
		var filters = new List<DebuggerExceptionFilter>();
		if (TryGetProperty(element, "exceptionBreakpointFilters", out var filtersElement) &&
			filtersElement.ValueKind == JsonValueKind.Array)
		{
			foreach (var item in filtersElement.EnumerateArray())
			{
				string? filter = GetString(item, "filter");
				if (string.IsNullOrWhiteSpace(filter))
					continue;
				string label = GetString(item, "label") ?? filter!;
				filters.Add(new DebuggerExceptionFilter(filter!, label));
			}
		}
		bool GetFlag(string name) =>
			TryGetProperty(element, name, out var value) && value.ValueKind == JsonValueKind.True;
		var capabilities = new DebuggerAdapterCapabilities(
			SupportsConditionalBreakpoints: GetFlag("supportsConditionalBreakpoints"),
			SupportsExceptionFilterOptions: GetFlag("supportsExceptionFilterOptions"),
			SupportsLogPoints: GetFlag("supportsLogPoints"),
			SupportsFunctionBreakpoints: GetFlag("supportsFunctionBreakpoints"),
			SupportsSetVariable: GetFlag("supportsSetVariable"),
			ExceptionFilters: filters)
		{
			SupportsSetExpression = GetFlag("supportsSetExpression"),
			SupportsTerminateRequest = GetFlag("supportsTerminateRequest"),
			SupportsStepBack = GetFlag("supportsStepBack"),
			SupportsExceptionInfoRequest = GetFlag("supportsExceptionInfoRequest"),
			SupportsModulesRequest = GetFlag("supportsModulesRequest"),
			SupportsReadMemoryRequest = GetFlag("supportsReadMemoryRequest"),
			SupportsWriteMemoryRequest = GetFlag("supportsWriteMemoryRequest"),
			SupportsDisassembleRequest = GetFlag("supportsDisassembleRequest"),
			SupportsGotoTargetsRequest = GetFlag("supportsGotoTargetsRequest"),
			SupportsRestartFrame = GetFlag("supportsRestartFrame"),
			SupportsEditAndContinue = GetFlag("supportsEditAndContinue"),
			SupportsUnwindToFrame = GetFlag("supportsUnwindToFrame"),
			SupportsFreezeThread = GetFlag("supportsFreezeThread") || GetFlag("supportsFreezeThreads") || GetFlag("supportsThreadFreeze"),
			SupportsThawThread = GetFlag("supportsThawThread") || GetFlag("supportsThawThreads") || GetFlag("supportsThreadThaw"),
		};
		capabilities = capabilities with
		{
			SupportsReloadAllMethodBodies = capabilities.SupportsEditAndContinue || capabilities.SupportsGotoTargetsRequest,
		};
		lock (_gate)
			_adapterCapabilities = capabilities;
	}

	private DapBreakpointSpec? FindBreakpointSpec(DebugBreakpointInfo breakpoint)
	{
		lock (_gate)
		{
			if (breakpoint.Id > 0 && _breakpointSpecsById.TryGetValue(breakpoint.Id, out var byId))
				return byId;
			if (breakpoint.Id > 0 && _functionSpecsById.TryGetValue(breakpoint.Id, out var functionSpec))
			{
				return new DapBreakpointSpec(
					0,
					functionSpec.Condition,
					functionSpec.HitCondition,
					null,
					functionSpec.Enabled,
					null,
					DapBreakpointConditionKind.IsTrue,
					true,
					functionSpec.Labels);
			}
			if (breakpoint.Line == 0)
			{
				var pendingFunction = _pendingFunctionBreakpoints.FirstOrDefault(f =>
					string.Equals(f.Name, breakpoint.FilePath, StringComparison.Ordinal));
				if (pendingFunction is not null)
				{
					return new DapBreakpointSpec(
						0,
						pendingFunction.Condition,
						pendingFunction.HitCondition,
						null,
						pendingFunction.Enabled,
						null,
						DapBreakpointConditionKind.IsTrue,
						true,
						pendingFunction.Labels);
				}
				return null;
			}
			foreach (var pair in _pendingBreakpoints)
			{
				if (!PathsEqual(pair.Key, breakpoint.FilePath))
					continue;
				return pair.Value.FirstOrDefault(spec => spec.Line == breakpoint.Line);
			}
			return null;
		}
	}

	private int IncrementHitCount(string filePath, int line)
	{
		string key = MakeHitCountKey(filePath, line);
		lock (_gate)
		{
			_hitCounts.TryGetValue(key, out int count);
			count++;
			_hitCounts[key] = count;
			return count;
		}
	}

	private static string MakeHitCountKey(string filePath, int line)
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
		return fullPath + "\0" + line.ToString(System.Globalization.CultureInfo.InvariantCulture);
	}

	private void ClearHitCountsForFileLocked(string fullPath)
	{
		string prefix = fullPath + "\0";
		var keys = _hitCounts.Keys.Where(key => key.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).ToList();
		foreach (var key in keys)
			_hitCounts.Remove(key);
	}

	private void ClearWhenChangedForFileLocked(string fullPath)
	{
		string prefix = fullPath + "\0";
		var keys = _whenChangedValues.Keys.Where(key => key.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).ToList();
		foreach (var key in keys)
			_whenChangedValues.Remove(key);
	}

	/// <summary>
	/// Tracks the previous evaluated value for a "When changed" condition. Returns false on the first
	/// hit (baseline stores the value without breaking) and true when the value differs from the
	/// previous hit.
	/// </summary>
	private bool UpdateWhenChangedValue(string filePath, int line, string value)
	{
		string key = MakeHitCountKey(filePath, line);
		lock (_gate)
		{
			if (!_whenChangedValues.TryGetValue(key, out string? previous))
			{
				_whenChangedValues[key] = value;
				return false;
			}
			if (string.Equals(previous, value, StringComparison.Ordinal))
				return false;
			_whenChangedValues[key] = value;
			return true;
		}
	}

	private static async Task<(bool Success, string? Value, string? Error)> EvaluateExpressionRawAsync(
		DapClient client,
		int frameId,
		string expression)
	{
		try
		{
			var response = await client.SendRequestAsync(
				"evaluate",
				new Dictionary<string, object?>
				{
					["frameId"] = frameId,
					["expression"] = expression,
					["context"] = "repl",
				},
				DefaultRequestTimeout,
				CancellationToken.None).ConfigureAwait(false);
			if (response.Success)
				return (true, GetString(response.Body, "result") ?? "null", null);
			return (false, null, ExtractErrorMessage(response, "evaluation failed"));
		}
		catch (Exception ex)
		{
			return (false, null, string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
		}
	}

	private async Task<string> FormatLogMessageAsync(DapClient client, int frameId, int threadId, int debuggeePid, string? programFilePath, string template)
	{
		if (string.IsNullOrEmpty(template))
			return template;
		var tokens = TracepointMessageParser.Parse(template, out string? parseError);
		if (tokens is null)
			return parseError is null ? template : $"<tracepoint syntax error: {parseError}>";

		IReadOnlyList<DebugStackFrameInfo>? frames = null;
		string? threadName = null;
		bool threadNameResolved = false;
		string? processName = null;
		StringBuilder? builder = null;

		async Task<IReadOnlyList<DebugStackFrameInfo>> GetFramesAsync()
		{
			if (frames is not null)
				return frames;
			try
			{
				frames = await GetStackTraceFromClientAsync(client, threadId, CancellationToken.None).ConfigureAwait(false);
			}
			catch
			{
				frames = Array.Empty<DebugStackFrameInfo>();
			}
			return frames;
		}

		async Task<string?> GetThreadNameAsync()
		{
			if (threadNameResolved)
				return threadName;
			threadNameResolved = true;
			try
			{
				var threads = await GetThreadsFromClientAsync(client, CancellationToken.None).ConfigureAwait(false);
				threadName = threads.FirstOrDefault(t => t.Id == threadId)?.Name;
			}
			catch
			{
				threadName = null;
			}
			return threadName;
		}

		string ResolveProcessName()
		{
			if (processName is not null)
				return processName;
			processName = GetProcessName(debuggeePid, programFilePath);
			return processName;
		}

		static string FrameName(IReadOnlyList<DebugStackFrameInfo> list, int index) =>
			index >= 0 && index < list.Count ? (list[index].FunctionName ?? "") : "";

		static string FormatFrameWithModule(DebugStackFrameInfo frame)
		{
			string function = string.IsNullOrWhiteSpace(frame.FunctionName) ? "?" : frame.FunctionName;
			if (string.IsNullOrWhiteSpace(frame.ModuleName))
				return function;
			return function + " [" + frame.ModuleName + "]";
		}

		Dictionary<string, string> modulePaths;
		lock (_gate)
		{
			modulePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var module in _modules.Values)
			{
				if (string.IsNullOrWhiteSpace(module.Path) || string.IsNullOrWhiteSpace(module.Name))
					continue;
				modulePaths[module.Name] = module.Path;
				string fileName = Path.GetFileName(module.Path);
				if (!string.IsNullOrWhiteSpace(fileName))
					modulePaths[fileName] = module.Path;
			}
		}

		TracepointFrameInfo ToTraceFrame(DebugStackFrameInfo frame) =>
			new(
				frame.FunctionName ?? "",
				frame.ModuleName,
				!string.IsNullOrWhiteSpace(frame.ModuleName) && modulePaths.TryGetValue(frame.ModuleName, out string? path) ? path : null,
				frame.SourcePath,
				frame.Line);

		TracepointCallerInfo ResolveCallerMetadata(TracepointFrameInfo frame)
		{
			string? modulePath = frame.ModulePath;
			if (string.IsNullOrWhiteSpace(modulePath) && !string.IsNullOrWhiteSpace(frame.ModuleName))
				modulePaths.TryGetValue(frame.ModuleName!, out modulePath);
			if (!string.IsNullOrWhiteSpace(modulePath) &&
				TracepointSymbolResolver.TryResolveFromSource(modulePath, frame.SourcePath, frame.Line, out int token, out int offset))
				return new TracepointCallerInfo(frame.ModuleName, token, offset);
			return new TracepointCallerInfo(frame.ModuleName, frame.MethodToken, frame.ILOffset);
		}

		builder = new StringBuilder(template.Length + 32);
		foreach (var token in tokens)
		{
			switch (token.Kind)
			{
				case TracepointTokenKind.Literal:
					builder.Append(token.Text);
					break;
				case TracepointTokenKind.Expression:
					try
					{
						var response = await client.SendRequestAsync(
							"evaluate",
							new Dictionary<string, object?>
							{
								["frameId"] = frameId,
								["expression"] = token.Text,
								["context"] = "repl",
							},
							DefaultRequestTimeout,
							CancellationToken.None).ConfigureAwait(false);
						builder.Append(response.Success
							? (GetString(response.Body, "result") ?? string.Empty)
							: ExtractErrorMessage(response, "<error>"));
					}
					catch (Exception ex)
					{
						builder.Append(string.IsNullOrWhiteSpace(ex.Message) ? "<error>" : ex.Message);
					}
					break;
				case TracepointTokenKind.Keyword:
				{
					string keyword = token.Text;
					string value;
					if (keyword.StartsWith("ADDRESS", StringComparison.Ordinal) ||
						keyword is "ADID" or "BPADDR" or "MID")
					{
						// Address/module-id keywords have no DAP equivalent and emit empty consistently.
						value = "";
					}
					else if (keyword == "PID")
					{
						value = debuggeePid > 0 ? debuggeePid.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
					}
					else if (keyword == "PNAME")
					{
						value = ResolveProcessName();
					}
					else if (keyword == "TID")
					{
						value = threadId > 0 ? threadId.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
					}
					else if (keyword == "TNAME")
					{
						value = (await GetThreadNameAsync().ConfigureAwait(false)) ?? "";
					}
					else if (keyword == "FUNCTION")
					{
						var list = await GetFramesAsync().ConfigureAwait(false);
						value = FrameName(list, 0);
					}
					else if (keyword.StartsWith("FUNCTION", StringComparison.Ordinal))
					{
						var list = await GetFramesAsync().ConfigureAwait(false);
						int index = int.TryParse(keyword["FUNCTION".Length..], out int fnIndex) ? fnIndex : 0;
						value = FrameName(list, index);
					}
					else if (keyword == "CALLER")
					{
						var list = await GetFramesAsync().ConfigureAwait(false);
						value = FrameName(list, 1);
					}
					else if (keyword.StartsWith("CALLERMODULE", StringComparison.Ordinal) ||
						keyword.StartsWith("CALLEROFFSET", StringComparison.Ordinal) ||
						keyword.StartsWith("CALLERTOKEN", StringComparison.Ordinal))
					{
						var list = await GetFramesAsync().ConfigureAwait(false);
						var traceFrames = new List<TracepointFrameInfo>(list.Count);
						foreach (var frame in list)
						{
							traceFrames.Add(ToTraceFrame(frame));
						}
						value = TracepointMessageFormatter.ResolveCallerKeyword(keyword, traceFrames, ResolveCallerMetadata);
					}
					else if (keyword.StartsWith("CALLER", StringComparison.Ordinal))
					{
						string suffix = keyword["CALLER".Length..];
						var list = await GetFramesAsync().ConfigureAwait(false);
						int index = int.TryParse(suffix, out int callerIndex) ? callerIndex : 1;
						value = FrameName(list, index);
					}
					else if (keyword.StartsWith("CALLSTACK", StringComparison.Ordinal))
					{
						var list = await GetFramesAsync().ConfigureAwait(false);
						int limit = list.Count;
						string suffix = keyword["CALLSTACK".Length..];
						if (int.TryParse(suffix, out int parsedLimit) && parsedLimit > 0)
							limit = Math.Min(limit, parsedLimit);
						var lines = new List<string>(limit);
						for (int i = 0; i < limit; i++)
							lines.Add(FormatFrameWithModule(list[i]));
						value = string.Join(Environment.NewLine, lines);
					}
					else
					{
						value = "";
					}
					builder.Append(value);
					break;
				}
			}
		}
		return builder.ToString();
	}

	private async Task AutoContinueAfterSuppressedStopAsync(DapClient client, int threadId)
	{
		try
		{
			if (threadId <= 0)
				return;
			try
			{
				await client.SendRequestAsync(
					"continue",
					new Dictionary<string, object?> { ["threadId"] = threadId },
					ControlRequestTimeout,
					CancellationToken.None).ConfigureAwait(false);
			}
			catch (TimeoutException)
			{
				// Some adapters defer the response until the next stop; treat it as accepted.
			}
			DebugSessionInfo? updated = null;
			lock (_gate)
			{
				if (ReferenceEquals(_client, client))
				{
					_isStopped = false;
					if (_currentSession is not null && _currentSession.State == StateStopped)
					{
						_currentSession = _currentSession with { State = StateRunning };
						updated = _currentSession;
					}
				}
			}
			if (updated is not null)
				RaiseSessionChanged(updated);
		}
		catch
		{
			// A suppressed stop must never crash the protocol worker; the adapter will report errors
			// as output/terminated events if the continue failed.
		}
	}

	// ---------------------------------------------------------------------
	// Real process memory, native disassembly and Set Next Statement/goto
	// ---------------------------------------------------------------------

	public const string GotoTargetsUnsupportedMessage =
		"Set Next Statement is not supported by the netcoredbg adapter (gotoTargets E_NOTIMPL)";
	public const string EditAndContinueUnsupportedMessage =
		"Edit and Continue is not supported by the debug adapter (it does not advertise supportsEditAndContinue / applyDeltas)";
	public const string UnwindToFrameUnsupportedMessage =
		"Unwind to Frame is not supported by the netcoredbg adapter (DAP has no unwind-to-frame request)";

	private ClrMdMemoryService? GetOrAttachClrMdMemory(int processId, out string? error)
	{
		error = null;
		if (processId <= 0)
		{
			error = "No debuggee process id is available.";
			return null;
		}
		lock (_memoryGate)
		{
			ClrMdMemoryService? existing;
			lock (_gate)
				existing = _clrMdPid == processId ? _clrMdMemory : null;
			if (existing is not null)
				return existing;
			try
			{
				var created = new ClrMdMemoryService(processId);
				ClrMdMemoryService? old;
				lock (_gate)
				{
					old = _clrMdMemory;
					_clrMdMemory = created;
					_clrMdPid = processId;
					_clrMdAttachError = null;
				}
				try { old?.Dispose(); } catch { }
				return created;
			}
			catch (Exception ex)
			{
				error = ex.Message;
				lock (_gate)
					_clrMdAttachError = ex.Message;
				return null;
			}
		}
	}

	private int GetMemoryProcessId()
	{
		lock (_gate)
		{
			if (_debuggeePid > 0)
				return _debuggeePid;
			return _currentSession?.ProcessId ?? 0;
		}
	}

	private static bool IsNotImplementedMessage(string? message) =>
		!string.IsNullOrWhiteSpace(message) &&
		(message!.Contains("0x80004001", StringComparison.OrdinalIgnoreCase) ||
		 message.Contains("E_NOTIMPL", StringComparison.OrdinalIgnoreCase) ||
		 message.Contains("not implemented", StringComparison.OrdinalIgnoreCase));

	private static bool TryParseAddress(string? text, out ulong address)
	{
		address = 0;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		string value = text!.Trim();
		if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return ulong.TryParse(value[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out address);
		if (value.Any(c => Uri.IsHexDigit(c) && !char.IsDigit(c)))
			return ulong.TryParse(value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out address);
		return ulong.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out address) ||
			ulong.TryParse(value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out address);
	}

	/// <summary>Parses a DAP memoryReference/address string (hex with optional 0x prefix).</summary>
	public static bool TryParseMemoryReference(string? text, out ulong address)
	{
		address = 0;
		if (string.IsNullOrWhiteSpace(text))
			return false;
		string value = text!.Trim();
		if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return ulong.TryParse(value[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out address);
		return ulong.TryParse(value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out address);
	}

	public async Task<DebugMemoryReadResult> ReadMemoryAsync(ulong address, int count, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (count <= 0)
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, "The memory read size must be greater than zero.", Source: "DAP/ClrMD");
		int capped = Math.Min(count, 16 * 1024 * 1024);
		DapClient? client;
		lock (_gate)
			client = _client;

		string? adapterError = null;
		bool skipDap;
		lock (_gate)
		{
			skipDap = _dapReadMemoryUnsupported;
			if (skipDap)
				adapterError = _dapReadMemoryAdapterError;
		}
		if (client is not null && !client.HasExited && !skipDap)
		{
			try
			{
				var response = await client.SendRequestAsync(
					"readMemory",
					new Dictionary<string, object?>
					{
						["memoryReference"] = "0x" + address.ToString("X", System.Globalization.CultureInfo.InvariantCulture),
						["count"] = capped,
						["offset"] = 0,
					},
					DefaultRequestTimeout,
					cancellationToken).ConfigureAwait(false);
				if (response.Success)
				{
					byte[] bytes = Array.Empty<byte>();
					string? base64 = GetString(response.Body, "data");
					string? base64Error = null;
					if (!string.IsNullOrWhiteSpace(base64))
					{
						try { bytes = Convert.FromBase64String(base64!); }
						catch (FormatException ex) { bytes = Array.Empty<byte>(); base64Error = "Invalid base64 memory data: " + ex.Message; }
					}
					if (bytes.Length > 0)
					{
						ulong returnedAddress = address;
						string? addressText = GetString(response.Body, "address");
						if (!string.IsNullOrWhiteSpace(addressText) &&
							TryParseDapAddress(addressText, out ulong parsedAddress))
							returnedAddress = parsedAddress;
						return new DebugMemoryReadResult(true, bytes, returnedAddress, Source: "DAP readMemory");
					}
					adapterError = base64Error ?? "DAP readMemory returned no bytes.";
				}
				else
				{
					adapterError = ExtractErrorMessage(response, "readMemory failed.");
				}
				lock (_gate)
				{
					_dapReadMemoryAdapterError = adapterError;
					if (IsNotImplementedOrUnsupported(adapterError) || !_adapterCapabilities.SupportsReadMemoryRequest)
						_dapReadMemoryUnsupported = true;
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				adapterError = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
			}
		}

		// Fallback: read-only ClrMD attach to the debuggee PID (real process memory, no DAP support needed).
		int pid = GetMemoryProcessId();
		var service = GetOrAttachClrMdMemory(pid, out string? attachError);
		if (service is null)
		{
			string error = adapterError is not null
				? $"DAP readMemory failed ({adapterError}); ClrMD fallback failed: {attachError}"
				: attachError ?? "No active debug session.";
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, error, Unsupported: true, Source: "ClrMD", AdapterError: adapterError);
		}
		var result = service.ReadMemory(address, capped);
		if (result.Success)
			return result with { AdapterError = adapterError };
		string combined = adapterError is not null
			? $"DAP readMemory failed ({adapterError}); {result.Error}"
			: result.Error ?? "Memory read failed.";
		return result with { Error = combined, Unsupported = true, AdapterError = adapterError };
	}

	public async Task<DebugDisassemblyResult> DisassembleAsync(ulong address, int instructionCount = 32, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (instructionCount <= 0)
			instructionCount = 32;
		instructionCount = Math.Min(instructionCount, 512);
		DapClient? client;
		lock (_gate)
			client = _client;

		string? adapterError = null;
		bool skipDap;
		lock (_gate)
		{
			skipDap = _dapDisassembleUnsupported;
			if (skipDap)
				adapterError = _dapDisassembleAdapterError;
		}
		if (client is not null && !client.HasExited && !skipDap)
		{
			try
			{
				var response = await client.SendRequestAsync(
					"disassemble",
					new Dictionary<string, object?>
					{
						["memoryReference"] = "0x" + address.ToString("X", System.Globalization.CultureInfo.InvariantCulture),
						["instructionCount"] = instructionCount,
						["resolveSymbols"] = true,
					},
					DefaultRequestTimeout,
					cancellationToken).ConfigureAwait(false);
				if (response.Success)
				{
					var instructions = new List<DebugDisassemblyInstruction>();
					if (TryGetProperty(response.Body, "instructions", out var array) && array.ValueKind == JsonValueKind.Array)
					{
						foreach (var item in array.EnumerateArray())
						{
							ulong insAddress = address;
							if (TryGetProperty(item, "address", out var addrElement))
							{
								string? addrText = addrElement.ValueKind == JsonValueKind.String ? addrElement.GetString() : addrElement.ToString();
								TryParseAddress(addrText, out insAddress);
							}
							string instructionText = GetString(item, "instruction") ?? string.Empty;
							byte[] bytes = ParseDapInstructionBytes(GetString(item, "instructionBytes"));
							string? symbol = GetString(item, "symbol");
							string? locationText = null;
							if (TryGetProperty(item, "location", out var loc) && loc.ValueKind == JsonValueKind.Object)
							{
								string? path = GetString(loc, "path");
								int line = GetInt32(loc, "line", 0);
								if (!string.IsNullOrWhiteSpace(path))
									locationText = line > 0 ? $"{path}:{line}" : path;
							}
							instructions.Add(new DebugDisassemblyInstruction(insAddress, instructionText, bytes, symbol, locationText));
						}
					}
					if (instructions.Count > 0)
						return new DebugDisassemblyResult(true, instructions, Source: "DAP disassemble");
					adapterError = "DAP disassemble returned no instructions.";
				}
				else
				{
					adapterError = ExtractErrorMessage(response, "disassemble failed.");
				}
				lock (_gate)
				{
					_dapDisassembleAdapterError = adapterError;
					if (IsNotImplementedMessage(adapterError) || !_adapterCapabilities.SupportsDisassembleRequest)
						_dapDisassembleUnsupported = true;
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				adapterError = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
			}
		}

		// Fallback: ClrMD reads real process memory bytes at the address and Iced.Intel disassembles them.
		int pid = GetMemoryProcessId();
		var service = GetOrAttachClrMdMemory(pid, out string? attachError);
		if (service is null)
		{
			string error = adapterError is not null
				? $"DAP disassemble failed ({adapterError}); ClrMD fallback failed: {attachError}"
				: attachError ?? "No active debug session.";
			return new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(), error,
				Unsupported: true, Source: "Iced.Intel", AdapterError: adapterError);
		}
		if (!NativeDisassembler.SupportsArchitecture(service.Architecture))
		{
			string error = $"Native disassembly is only available for x86/x64 processes (target architecture: {service.Architecture}).";
			return new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(), error,
				Unsupported: true, Source: "Iced.Intel", AdapterError: adapterError);
		}
		int byteCount = Math.Min(Math.Max(instructionCount * 16, 64), 4096);
		var memory = service.ReadMemory(address, byteCount);
		if (!memory.Success)
		{
			string error = adapterError is not null
				? $"DAP disassemble failed ({adapterError}); {memory.Error}"
				: memory.Error ?? "Could not read process memory for disassembly.";
			return new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(), error,
				Unsupported: true, Source: "Iced.Intel", AdapterError: adapterError);
		}
		bool is64Bit = !string.Equals(service.Architecture, "X86", StringComparison.OrdinalIgnoreCase) &&
			!string.Equals(service.Architecture, "I386", StringComparison.OrdinalIgnoreCase);
		string source = $"Iced.Intel (ClrMD process memory)";
		return NativeDisassembler.Disassemble(memory.Bytes, address, instructionCount, is64Bit, source, adapterError);
	}

	private static byte[] ParseDapInstructionBytes(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
			return Array.Empty<byte>();
		string hex = text!.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).Trim();
		if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			hex = hex[2..];
		if (hex.Length % 2 != 0)
			return Array.Empty<byte>();
		try
		{
			byte[] bytes = new byte[hex.Length / 2];
			for (int i = 0; i < bytes.Length; i++)
				bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
			return bytes;
		}
		catch
		{
			return Array.Empty<byte>();
		}
	}

	public Task<DebugInstructionPointerResult> ResolveInstructionPointerAsync(
		int threadId,
		int frameIndex,
		DebugStackFrameInfo frame,
		CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (TryParseAddress(frame.InstructionPointerReference, out ulong dapAddress) && dapAddress != 0)
			return Task.FromResult(new DebugInstructionPointerResult(true, dapAddress, "DAP stackFrame.instructionPointerReference", null));
		int pid = GetMemoryProcessId();
		var service = GetOrAttachClrMdMemory(pid, out string? attachError);
		if (service is null)
			return Task.FromResult(new DebugInstructionPointerResult(false, 0, "ClrMD", attachError ?? "No active debug session."));
		var result = service.ResolveInstructionPointer(threadId, frameIndex, frame.FunctionName, frame.ModuleName);
		return Task.FromResult(result);
	}

	public Task<DebugModuleRangesResult> GetModuleRangesAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		int pid = GetMemoryProcessId();
		var service = GetOrAttachClrMdMemory(pid, out string? attachError);
		if (service is null)
			return Task.FromResult(new DebugModuleRangesResult(false, Array.Empty<DebugModuleRangeInfo>(), attachError ?? "No active debug session."));
		try
		{
			return Task.FromResult(new DebugModuleRangesResult(true, service.Modules.ToList(), null));
		}
		catch (Exception ex)
		{
			return Task.FromResult(new DebugModuleRangesResult(false, Array.Empty<DebugModuleRangeInfo>(), ex.Message));
		}
	}

	public async Task<DebugGotoTargetsResult> GotoTargetsAsync(string filePath, int line, int? column = null, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (string.IsNullOrWhiteSpace(filePath) || line <= 0)
			return new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), "A valid source file and line are required.");
		DapClient? client;
		bool cachedUnsupported;
		string? cachedError;
		lock (_gate)
		{
			client = _client;
			cachedUnsupported = _gotoTargetsUnsupported;
			cachedError = _gotoTargetsAdapterError;
		}
		if (cachedUnsupported)
			return new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), GotoTargetsUnsupportedMessage, Unsupported: true, AdapterError: cachedError);
		if (client is null || client.HasExited)
			return new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), "No active debug session.");
		try
		{
			var args = new Dictionary<string, object?>
			{
				["source"] = new Dictionary<string, object?>
				{
					["path"] = filePath,
					["name"] = Path.GetFileName(filePath),
				},
				["line"] = line,
			};
			if (column is > 0)
				args["column"] = column.Value;
			var response = await client.SendRequestAsync("gotoTargets", args, DefaultRequestTimeout, cancellationToken).ConfigureAwait(false);
			if (!response.Success)
			{
				string message = ExtractErrorMessage(response, "gotoTargets failed.");
				bool unsupported = IsNotImplementedMessage(message) || !AdapterCapabilities.SupportsGotoTargetsRequest;
				lock (_gate)
				{
					_gotoTargetsAdapterError = message;
					if (unsupported)
						_gotoTargetsUnsupported = true;
				}
				if (unsupported)
					return new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), GotoTargetsUnsupportedMessage, Unsupported: true, AdapterError: message);
				return new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), message, Unsupported: false, AdapterError: message);
			}
			var targets = new List<DebugGotoTargetInfo>();
			if (TryGetProperty(response.Body, "targets", out var targetArray) && targetArray.ValueKind == JsonValueKind.Array)
			{
				foreach (var item in targetArray.EnumerateArray())
				{
					int id = GetInt32(item, "id", 0);
					if (id == 0)
						continue;
					string? label = GetString(item, "label");
					string? path = null;
					if (TryGetProperty(item, "source", out var source) && source.ValueKind == JsonValueKind.Object)
						path = GetString(source, "path");
					int targetLine = GetInt32(item, "line", 0);
					int targetColumn = GetInt32(item, "column", 0);
					string? ipRef = GetString(item, "instructionPointerReference");
					targets.Add(new DebugGotoTargetInfo(id, label, path, targetLine, targetColumn, ipRef));
				}
			}
			return new DebugGotoTargetsResult(true, targets);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			string message = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
			return new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), message);
		}
	}

	public async Task<DebugSetNextStatementResult> SetNextStatementAsync(int threadId, string filePath, int line, int? column = null, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		var targetsResult = await GotoTargetsAsync(filePath, line, column, cancellationToken).ConfigureAwait(false);
		if (!targetsResult.Success)
			return new DebugSetNextStatementResult(false, null, targetsResult.Error, targetsResult.Unsupported, false, targetsResult.AdapterError);
		if (targetsResult.Targets.Count == 0)
			return new DebugSetNextStatementResult(false, null, $"The debug adapter returned no goto targets for {Path.GetFileName(filePath)}:{line}.", false, false, null);
		var target = targetsResult.Targets.FirstOrDefault(t => t.Line == line && (!column.HasValue || t.Column == 0 || t.Column == column.Value))
			?? targetsResult.Targets.FirstOrDefault(t => t.Line == line)
			?? targetsResult.Targets.FirstOrDefault(t => t.Line == 0);
		if (target is null)
			return new DebugSetNextStatementResult(false, null, $"The debug adapter returned no goto target at {Path.GetFileName(filePath)}:{line}.", false, false, null);
		DapClient? client;
		lock (_gate)
			client = _client;
		if (client is null || client.HasExited)
			return new DebugSetNextStatementResult(false, target.Id, "No active debug session.");
		try
		{
			var response = await client.SendRequestAsync(
				"goto",
				new Dictionary<string, object?>
				{
					["threadId"] = threadId,
					["targetId"] = target.Id,
				},
				DefaultRequestTimeout,
				cancellationToken).ConfigureAwait(false);
			if (!response.Success)
			{
				string message = ExtractErrorMessage(response, "goto failed.");
				bool unsupported = IsNotImplementedMessage(message) || !AdapterCapabilities.SupportsGotoTargetsRequest;
				return new DebugSetNextStatementResult(false, target.Id,
					unsupported ? GotoTargetsUnsupportedMessage : message,
					Unsupported: unsupported, Moved: false, AdapterError: message);
			}
			return new DebugSetNextStatementResult(true, target.Id, null, false, true, null);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new DebugSetNextStatementResult(false, target.Id, string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
		}
	}

	public async Task<DebugEngineOperationResult> UnwindToFrameAsync(int threadId, int frameId, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (!AdapterCapabilities.SupportsUnwindToFrame)
			return new DebugEngineOperationResult(false, false, UnwindToFrameUnsupportedMessage);
		DapClient? client;
		lock (_gate)
			client = _client;
		if (client is null || client.HasExited)
			return new DebugEngineOperationResult(false, false, "No active debug session.");
		try
		{
			var response = await client.SendRequestAsync(
				"unwindToFrame",
				new Dictionary<string, object?> { ["threadId"] = threadId, ["frameId"] = frameId },
				DefaultRequestTimeout,
				cancellationToken).ConfigureAwait(false);
			return response.Success
				? new DebugEngineOperationResult(true, true, null)
				: new DebugEngineOperationResult(false, true, ExtractErrorMessage(response, "unwindToFrame failed."));
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new DebugEngineOperationResult(false, true, string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
		}
	}

	public async Task<DebugEngineOperationResult> ApplyEditAndContinueAsync(IReadOnlyList<DebugManagedEdit> edits, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (!AdapterCapabilities.SupportsEditAndContinue)
			return new DebugEngineOperationResult(false, false, EditAndContinueUnsupportedMessage);
		DapClient? client;
		lock (_gate)
			client = _client;
		if (client is null || client.HasExited)
			return new DebugEngineOperationResult(false, false, "No active debug session.");
		var editList = edits ?? Array.Empty<DebugManagedEdit>();
		var deltaEdit = editList.FirstOrDefault(e =>
			e.MetadataDelta is { Length: > 0 } && e.IlDelta is { Length: > 0 });
		string? tempDirectory = null;
		try
		{
			if (deltaEdit is not null)
			{
				// PR #262 netcoredbg DAP shape: applyDeltas takes module file name plus real
				// Roslyn metadata/IL/PDB delta files and the line-updates binary blob.
				tempDirectory = Path.Combine(Path.GetTempPath(), "dnspy-enc-" + Guid.NewGuid().ToString("N"));
				Directory.CreateDirectory(tempDirectory);
				string metadataPath = Path.Combine(tempDirectory, "metadata.delta");
				string ilPath = Path.Combine(tempDirectory, "il.delta");
				string pdbPath = Path.Combine(tempDirectory, "pdb.delta");
				string lineUpdatesPath = Path.Combine(tempDirectory, "lineupdates.bin");
				await File.WriteAllBytesAsync(metadataPath, deltaEdit.MetadataDelta!, cancellationToken).ConfigureAwait(false);
				await File.WriteAllBytesAsync(ilPath, deltaEdit.IlDelta!, cancellationToken).ConfigureAwait(false);
				await File.WriteAllBytesAsync(pdbPath, deltaEdit.PdbDelta ?? Array.Empty<byte>(), cancellationToken).ConfigureAwait(false);
				byte[] lineUpdates = deltaEdit.LineUpdates ?? new byte[4]; // uint32 source count = 0
				await File.WriteAllBytesAsync(lineUpdatesPath, lineUpdates, cancellationToken).ConfigureAwait(false);
				string moduleName = deltaEdit.Module ?? string.Empty;
				if (string.IsNullOrWhiteSpace(moduleName))
				{
					string? sessionPath = CurrentSession?.FilePath;
					if (!string.IsNullOrWhiteSpace(sessionPath))
						moduleName = Path.GetFileName(sessionPath!);
				}
				if (string.IsNullOrWhiteSpace(moduleName))
					return new DebugEngineOperationResult(false, true, "Edit and Continue requires the target module file name.");
				var response = await client.SendRequestAsync(
					"applyDeltas",
					new Dictionary<string, object?>
					{
						["module"] = Path.GetFileName(moduleName),
						["metadataDelta"] = metadataPath,
						["ilDelta"] = ilPath,
						["pdbDelta"] = pdbPath,
						["lineUpdates"] = lineUpdatesPath,
					},
					DefaultRequestTimeout,
					cancellationToken).ConfigureAwait(false);
				return response.Success
					? new DebugEngineOperationResult(true, true, null)
					: new DebugEngineOperationResult(false, true, ExtractErrorMessage(response, "applyDeltas failed."));
			}

			if (!AdapterCapabilities.SupportsEditAndContinue)
				return new DebugEngineOperationResult(false, false, EditAndContinueUnsupportedMessage);
			if (editList.Count == 0)
				return new DebugEngineOperationResult(false, true, "Edit and Continue requires at least one managed edit or Roslyn EnC delta.");

			var payload = new List<Dictionary<string, object?>>();
			foreach (var edit in editList)
			{
				var item = new Dictionary<string, object?> { ["methodToken"] = edit.MethodToken };
				if (edit.IlBytes is not null)
					item["ilBytes"] = Convert.ToBase64String(edit.IlBytes);
				if (edit.SourceText is not null)
					item["sourceText"] = edit.SourceText;
				payload.Add(item);
			}
			var legacyResponse = await client.SendRequestAsync(
				"applyEditAndContinue",
				new Dictionary<string, object?> { ["edits"] = payload },
				DefaultRequestTimeout,
				cancellationToken).ConfigureAwait(false);
			return legacyResponse.Success
				? new DebugEngineOperationResult(true, true, null)
				: new DebugEngineOperationResult(false, true, ExtractErrorMessage(legacyResponse, "applyEditAndContinue failed."));
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new DebugEngineOperationResult(false, true, string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
		}
		finally
		{
			if (tempDirectory is not null)
			{
				try { Directory.Delete(tempDirectory, recursive: true); } catch { }
			}
		}
	}

	private DapClient RequireClient()
	{
		lock (_gate)
		{
			if (_client is null || _client.HasExited)
				throw new InvalidOperationException("No active debug session.");
			return _client;
		}
	}

	private static async Task<JsonElement> SendCheckedAsync(
		DapClient client,
		string command,
		object? arguments,
		TimeSpan timeout,
		CancellationToken cancellationToken)
	{
		var response = await client.SendRequestAsync(command, arguments, timeout, cancellationToken).ConfigureAwait(false);
		if (!response.Success)
			throw new InvalidOperationException($"DAP '{command}' failed: {response.Message ?? "unknown error"}");
		return response.Body;
	}

	private static string ExtractErrorMessage(DapResponse response, string fallback)
	{
		if (!string.IsNullOrWhiteSpace(response.Message))
			return response.Message!;
		if (response.Body.ValueKind == JsonValueKind.Object)
		{
			string? error = GetString(response.Body, "error");
			if (!string.IsNullOrWhiteSpace(error))
				return error!;
			string? message = GetString(response.Body, "message");
			if (!string.IsNullOrWhiteSpace(message))
				return message!;
		}
		return fallback;
	}

	private static bool PathsEqual(string? left, string? right)
	{
		if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
			return false;
		try
		{
			return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
		}
		catch
		{
			return string.Equals(left, right, StringComparison.Ordinal);
		}
	}

	private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
	{
		if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value))
			return true;
		value = default;
		return false;
	}

		private static ulong? TryGetUInt64(JsonElement element, string name)
	{
		if (!TryGetProperty(element, name, out var value))
			return null;
		if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt64(out ulong number))
			return number;
		if (value.ValueKind == JsonValueKind.String)
		{
			string? text = value.GetString();
			if (!string.IsNullOrWhiteSpace(text))
			{
				string t = text!.Trim();
				if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
					t = t[2..];
				if (ulong.TryParse(t, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out ulong hex))
					return hex;
			}
		}
		return null;
	}

private static bool? GetBool(JsonElement element, string name)
	{
		if (!TryGetProperty(element, name, out var value))
			return null;
		return value.ValueKind switch
		{
			JsonValueKind.True => true,
			JsonValueKind.False => false,
			_ => null,
		};
	}

	private static string? GetString(JsonElement element, string name)
	{
		if (!TryGetProperty(element, name, out var value))
			return null;
		return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : value.ToString();
	}

	private static int GetInt32(JsonElement element, string name, int fallback)
	{
		if (!TryGetProperty(element, name, out var value))
			return fallback;
		if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
			return number;
		if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out int parsed))
			return parsed;
		return fallback;
	}

	private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

	private void EventPumpLoop()
	{
		try
		{
			foreach (var action in _eventQueue.GetConsumingEnumerable())
			{
				try
				{
					action();
				}
				catch
				{
					// Event subscribers must never break debugging.
				}
			}
		}
		catch
		{
		}
	}

	private void EnqueueEvent(Action action)
	{
		if (_disposed)
			return;
		try
		{
			_eventQueue.Add(action);
		}
		catch (InvalidOperationException)
		{
		}
	}

	private void RaiseStopped(DebugStopEvent stopEvent) =>
		EnqueueEvent(() => InvokeHandlers(Stopped, this, stopEvent));

	private void RaiseContinued() =>
		EnqueueEvent(() => InvokeHandlers(Continued, this, EventArgs.Empty));

	private void RaiseTerminated() =>
		EnqueueEvent(() => InvokeHandlers(Terminated, this, EventArgs.Empty));

	private void RaiseSessionChanged(DebugSessionInfo session) =>
		EnqueueEvent(() => InvokeHandlers(SessionChanged, this, session));

	private static void InvokeHandlers<T>(EventHandler<T>? handlers, object sender, T argument)
	{
		if (handlers is null)
			return;
		foreach (EventHandler<T> handler in handlers.GetInvocationList())
		{
			try
			{
				handler(sender, argument);
			}
			catch
			{
			}
		}
	}

	private static void InvokeHandlers(EventHandler? handlers, object sender, EventArgs argument)
	{
		if (handlers is null)
			return;
		foreach (EventHandler handler in handlers.GetInvocationList())
		{
			try
			{
				handler(sender, argument);
			}
			catch
			{
			}
		}
	}
}
