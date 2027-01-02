using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DnSpy.Extensions;
using Microsoft.Diagnostics.NETCore.Client;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Process explorer, process launcher with console output capture, .NET runtime diagnostics
/// snapshots and a full DAP debugger (Samsung netcoredbg) with breakpoints, stepping, threads,
/// call stacks, scopes, variables and expression evaluation.
/// </summary>
public sealed class DebuggerExtension : IExtendedDebuggerExtension, IDebuggerProcessDetailsProvider, IMultiProcessDebuggerExtension
{
	private const string RunningState = "Running";
	private const string ExitedState = "Exited";
	private const int OutputDrainGraceMilliseconds = 750;
	private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);
	private static readonly TimeSpan DiagnosticsTimeout = TimeSpan.FromSeconds(10);

	private readonly ConcurrentDictionary<string, SessionState> _sessions = new(StringComparer.Ordinal);
	private readonly DebuggerConfigurationHub _configurationHub = new();

	public string Id => "DnSpy.Debugger";
	public string Name => "Debugger & Diagnostics";
	public string Version => "0.1.0";
	public string Category => "Debugging";

	public IDapDebuggerService Debugging { get; }

	/// <summary>Creates an independent multi-engine debugger session (netcoredbg, CorDebug or Mono soft debugger per debuggee).</summary>
	public IDapDebuggerService CreateDebugSession() => new MultiEngineDebuggerService(_configurationHub);

	/// <summary>Creates a debug session dedicated to one engine id.</summary>
	public IDapDebuggerService CreateDebugSession(string engineId)
	{
		IDapDebuggerService service;
		if (string.Equals(engineId, DebugProgramEngines.DotNet, StringComparison.Ordinal))
			service = new DapDebuggerService();
		else if (string.Equals(engineId, DebugProgramEngines.Unity, StringComparison.Ordinal) ||
			string.Equals(engineId, DebugProgramEngines.UnityConnect, StringComparison.Ordinal))
			service = new MonoDebuggerService();
		else if (string.Equals(engineId, DebugProgramEngines.DotNetFramework, StringComparison.Ordinal))
			service = WindowsEngineFactory.CreateFrameworkService();
		else
			return new MultiEngineDebuggerService(_configurationHub);
		AttachConfigurationHub(service);
		return service;
	}

	private void AttachConfigurationHub(IDapDebuggerService service)
	{
		if (service is IDebuggerConfigurationHubAttacher attacher)
			attacher.AttachConfigurationHub(_configurationHub);
	}

	public DebuggerExtension()
	{
		Debugging = new MultiEngineDebuggerService(_configurationHub);
	}

	public string Description =>
		"Launch .NET and native processes with captured stdout/stderr, explore running processes and .NET detection, " +
		"capture runtime diagnostics snapshots (runtime version, architecture, OS, loaded managed assemblies), and debug .NET " +
		"programs interactively through netcoredbg and the Debug Adapter Protocol (breakpoints, stepping, call stacks, " +
		"locals and expression evaluation).";

	public event EventHandler<string>? SessionOutputReceived;
	public event EventHandler<DebugProcessOutputEvent>? ProcessOutputReceived;
	public event EventHandler<DebugSessionInfo>? SessionChanged;

	public void Initialize(IExtensionHost host)
	{
		ArgumentNullException.ThrowIfNull(host);

		host.RegisterFeature(new ExtensionFeature(
			"debug-processes",
			"Process explorer",
			"List running processes with their command lines and highlight .NET processes (detected through CoreCLR mappings on Linux, with a name/cmdline heuristic elsewhere).",
			"Debugging"));

		host.RegisterFeature(new ExtensionFeature(
			"debug-launch",
			"Launch & capture console output",
			"Start an executable or a managed .dll through the dotnet host, stream stdout/stderr into a per-session buffer, track exit codes and stop the whole process tree.",
			"Debugging"));

		host.RegisterFeature(new ExtensionFeature(
			"debug-diagnostics",
			"Runtime diagnostics snapshot",
			"Query a live .NET process over diagnostics IPC and report its runtime version, process architecture, OS description and loaded managed assemblies.",
			"Debugging"));

		host.RegisterFeature(new ExtensionFeature(
			"debug-dap",
			"Breakpoints, stepping & evaluation",
			"Interactive debugging via netcoredbg and the Debug Adapter Protocol: breakpoints, stepping, threads, call stack, scopes, variables and expression evaluation.",
			"Debugging"));

		host.Log(
			"Debugger & Diagnostics extension ready: process explorer, launch/output capture, runtime diagnostics snapshots " +
			"and interactive DAP debugging through netcoredbg.",
			ExtensionLogLevel.Info);
	}

	// ---------------------------------------------------------------------
	// Process enumeration
	// ---------------------------------------------------------------------

	public IReadOnlyList<ProcessSummary> GetProcesses()
	{
		if (ProcFs.IsAvailable)
			return ProcFs.EnumerateProcesses();
		return EnumerateProcessesPortable();
	}

	public IReadOnlyList<DebuggerProcessDetails> GetProcessDetails()
	{
		if (ProcFs.IsAvailable)
			return ProcFs.EnumerateProcessDetails();
		var details = new List<DebuggerProcessDetails>();
		string architecture = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
		foreach (var summary in EnumerateProcessesPortable())
			details.Add(CreatePortableProcessDetails(summary, architecture));
		return details;
	}

	/// <summary>Inspects a single process portably (Windows module-based managed detection).</summary>
	internal static DebuggerProcessDetails? TryInspectProcess(int processId)
	{
		if (processId <= 0)
			return null;
		if (ProcFs.IsAvailable)
			return ProcFs.EnumerateProcessDetails().FirstOrDefault(d => d.Summary.Id == processId);
		try
		{
			using var process = Process.GetProcessById(processId);
			string? fileName = null;
			try { fileName = process.MainModule?.FileName; } catch { }
			string name = process.ProcessName;
			string? commandLine = fileName;
			var moduleNames = TryGetModuleFileNames(process);
			var classification = DebuggerProcessClassifier.Classify(name, commandLine, moduleNames, fileName);
			var summary = new ProcessSummary(processId, name, commandLine, classification.IsDotNet);
			return CreatePortableProcessDetails(summary, RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(), moduleNames, fileName);
		}
		catch
		{
			return null;
		}
	}

	private static DebuggerProcessDetails CreatePortableProcessDetails(ProcessSummary summary, string architecture,
		IReadOnlyList<string>? moduleNames = null, string? knownFileName = null)
	{
		string? fileName = knownFileName;
		if (string.IsNullOrWhiteSpace(fileName) && !string.IsNullOrWhiteSpace(summary.CommandLine))
		{
			int space = summary.CommandLine!.IndexOf(' ');
			fileName = space < 0 ? summary.CommandLine : summary.CommandLine[..space];
		}
		IReadOnlyList<string> modules = moduleNames ?? Array.Empty<string>();
		if (moduleNames is null && !OperatingSystem.IsWindows())
			modules = Array.Empty<string>();
		if (moduleNames is null)
		{
			try
			{
				using var process = summary.Id == Environment.ProcessId ? Process.GetCurrentProcess() : Process.GetProcessById(summary.Id);
				modules = TryGetModuleFileNames(process);
			}
			catch
			{
				modules = Array.Empty<string>();
			}
		}
		var classification = DebuggerProcessClassifier.Classify(summary.Name, summary.CommandLine, modules, fileName);
		if (classification.IsDotNet && !summary.IsDotNet)
			summary = summary with { IsDotNet = true };
		var (agentAddress, agentPort) = DebuggerProcessClassifier.ParseDebuggerAgent(summary.CommandLine);
		if (classification.IsUnity && agentPort is null)
		{
			agentAddress ??= "127.0.0.1";
			agentPort = 55555;
		}
		return new DebuggerProcessDetails(summary, Title: summary.Name, Architecture: architecture, FileName: fileName)
		{
			IsMono = classification.IsMono,
			IsUnity = classification.IsUnity,
			DetectedEngineId = classification.EngineId,
			DebuggerAgentAddress = agentAddress,
			DebuggerAgentPort = agentPort,
		};
	}

	private static IReadOnlyList<string> TryGetModuleFileNames(Process process)
	{
		try
		{
			var names = new List<string>();
			foreach (ProcessModule module in process.Modules)
			{
				string? file = module.FileName;
				if (string.IsNullOrWhiteSpace(file))
					continue;
				try { names.Add(Path.GetFileName(file)); } catch { }
			}
			return names;
		}
		catch
		{
			return Array.Empty<string>();
		}
	}

	private static List<ProcessSummary> EnumerateProcessesPortable()
	{
		var result = new List<ProcessSummary>();
		Process[] processes;
		try
		{
			processes = Process.GetProcesses();
		}
		catch
		{
			return result;
		}

		foreach (var process in processes)
		{
			try
			{
				string name = process.ProcessName;
				string? commandLine = null;
				string? fileName = null;
				try
				{
					fileName = process.MainModule?.FileName;
					if (!string.IsNullOrEmpty(fileName))
						commandLine = fileName;
				}
				catch
				{
					// MainModule can throw for processes owned by other users or protected processes.
				}
				var modules = TryGetModuleFileNames(process);
				var classification = DebuggerProcessClassifier.Classify(name, commandLine, modules, fileName);
				bool isDotNet = classification.IsDotNet;
				if (string.IsNullOrEmpty(name))
					name = $"pid {process.Id}";
				result.Add(new ProcessSummary(process.Id, name, commandLine, isDotNet));
			}
			catch
			{
				// Process exited or cannot be queried; skip it.
			}
			finally
			{
				process.Dispose();
			}
		}

		return result
			.OrderByDescending(p => p.IsDotNet)
			.ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
			.ThenBy(p => p.Id)
			.ToList();
	}

	// ---------------------------------------------------------------------
	// Sessions
	// ---------------------------------------------------------------------

	public IReadOnlyList<DebugSessionInfo> Sessions
	{
		get
		{
			var result = new List<DebugSessionInfo>(_sessions.Count);
			foreach (var session in _sessions.Values)
			{
				lock (session.Gate)
					result.Add(session.Info);
			}
			result.Sort((a, b) =>
			{
				int compare = a.StartedAt.CompareTo(b.StartedAt);
				return compare != 0 ? compare : StringComparer.Ordinal.Compare(a.Id, b.Id);
			});
			return result;
		}
	}

	public Task<DebugSessionInfo> LaunchAsync(DebugLaunchOptions options, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);
		return LaunchProcessAsync(
			new DebugProcessLaunchRequest(options.FilePath, options.Arguments, options.WorkingDirectory, null),
			cancellationToken);
	}

	public async Task<DebugSessionInfo> LaunchProcessAsync(DebugProcessLaunchRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		if (string.IsNullOrWhiteSpace(request.FilePath))
			throw new ArgumentException("A file path is required to launch a process.", nameof(request));

		var environment = new Dictionary<string, string>(StringComparer.Ordinal);
		if (request.EnvironmentVariables is not null)
		{
			foreach (var pair in request.EnvironmentVariables)
			{
				if (string.IsNullOrWhiteSpace(pair.Key))
					throw new ArgumentException("Environment variable names cannot be empty.", nameof(request));
				if (pair.Key.Contains('=', StringComparison.Ordinal))
					throw new ArgumentException($"Environment variable name '{pair.Key}' cannot contain '='.", nameof(request));
				environment[pair.Key] = pair.Value ?? string.Empty;
			}
		}

		string targetPath = ResolveTargetPath(request.FilePath);
		bool isDll = targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

		string launcher;
		var arguments = new List<string>();
		if (isDll)
		{
			launcher = ResolveDotNetHost();
			arguments.Add(targetPath);
			arguments.AddRange(CommandLineSplitter.Split(request.Arguments));
		}
		else
		{
			launcher = targetPath;
			arguments.AddRange(CommandLineSplitter.Split(request.Arguments));
		}

		string workingDirectory;
		try
		{
			workingDirectory = !string.IsNullOrWhiteSpace(request.WorkingDirectory)
				? Path.GetFullPath(request.WorkingDirectory)
				: Path.GetDirectoryName(targetPath) ?? Environment.CurrentDirectory;
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			throw new ArgumentException($"Invalid working directory '{request.WorkingDirectory}': {ex.Message}", nameof(request), ex);
		}
		if (!Directory.Exists(workingDirectory))
			throw new DirectoryNotFoundException($"Working directory not found: '{workingDirectory}'.");

		var startInfo = new ProcessStartInfo
		{
			FileName = launcher,
			WorkingDirectory = workingDirectory,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = false,
			UseShellExecute = false,
			CreateNoWindow = true,
		};
		foreach (var argument in arguments)
			startInfo.ArgumentList.Add(argument);
		foreach (var pair in environment)
			startInfo.Environment[pair.Key] = pair.Value;

		var process = new Process { StartInfo = startInfo };
		bool started;
		try
		{
			started = process.Start();
		}
		catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
		{
			process.Dispose();
			throw new InvalidOperationException($"Failed to start '{request.FilePath}' (using '{launcher}'): {ex.Message}", ex);
		}
		if (!started)
		{
			process.Dispose();
			throw new InvalidOperationException($"Failed to start '{request.FilePath}' (using '{launcher}'): the process did not start.");
		}

		var session = new SessionState(
			new DebugSessionInfo(Guid.NewGuid().ToString("N"), process.Id, targetPath, RunningState, DateTimeOffset.UtcNow),
			process);
		_sessions[session.Info.Id] = session;

		// Handlers are attached after Start() so they can capture the process id; data written before
		// BeginOutputReadLine waits in the pipe buffer, so nothing is lost.
		process.OutputDataReceived += (_, e) =>
		{
			if (e.Data is null)
				session.StdoutClosed.TrySetResult();
			else
				AppendOutput(session, e.Data + Environment.NewLine, DebugOutputCategory.ProgramStdout);
		};
		process.ErrorDataReceived += (_, e) =>
		{
			if (e.Data is null)
				session.StderrClosed.TrySetResult();
			else
				AppendOutput(session, $"[stderr] {e.Data}{Environment.NewLine}", DebugOutputCategory.ProgramStderr);
		};

		RaiseSessionChanged(GetInfo(session));

		process.EnableRaisingEvents = true;
		process.Exited += (_, _) => BeginExitFinalization(session);

		try
		{
			process.BeginOutputReadLine();
		}
		catch (Exception ex) when (ex is InvalidOperationException)
		{
			session.StdoutClosed.TrySetResult();
			lock (session.Gate)
				session.LastError = $"Failed to start stdout reader: {ex.Message}";
		}
		try
		{
			process.BeginErrorReadLine();
		}
		catch (InvalidOperationException ex)
		{
			session.StderrClosed.TrySetResult();
			lock (session.Gate)
				session.LastError = $"Failed to start stderr reader: {ex.Message}";
		}

		bool hasExited;
		try
		{
			hasExited = process.HasExited;
		}
		catch
		{
			hasExited = true;
		}
		if (hasExited)
			BeginExitFinalization(session);

		await Task.CompletedTask.ConfigureAwait(false);
		return GetInfo(session);
	}

	public async Task StopAsync(string sessionId, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrEmpty(sessionId) || !_sessions.TryGetValue(sessionId, out var session))
			throw new KeyNotFoundException($"Debug session '{sessionId}' was not found.");
		cancellationToken.ThrowIfCancellationRequested();

		DebugSessionInfo info;
		Process? process;
		lock (session.Gate)
		{
			info = session.Info;
			process = session.Process;
		}
		if (info.State != RunningState || process is null)
			return;

		try
		{
			process.Kill(entireProcessTree: true);
		}
		catch (InvalidOperationException)
		{
			// The process already exited between the state check and the kill request, or was disposed.
		}
		catch (Exception ex) when (ex is Win32Exception or NotSupportedException)
		{
			lock (session.Gate)
				session.LastError = $"Failed to terminate process tree: {ex.Message}";
		}

		BeginExitFinalization(session);
		Task? finalization;
		lock (session.Gate)
			finalization = session.ExitFinalization;
		if (finalization is null)
			return;

		try
		{
			await finalization.WaitAsync(StopTimeout, cancellationToken).ConfigureAwait(false);
		}
		catch (TimeoutException)
		{
			lock (session.Gate)
				session.LastError ??= "Process did not exit within 3 seconds after termination was requested.";
		}
	}

	public Task<string?> GetOutputAsync(string sessionId, bool clear = false)
	{
		if (string.IsNullOrEmpty(sessionId) || !_sessions.TryGetValue(sessionId, out var session))
			return Task.FromResult<string?>(null);
		lock (session.Gate)
		{
			string output = session.Output.ToString();
			if (clear)
				session.Output.Clear();
			return Task.FromResult<string?>(output);
		}
	}

	public string? GetLastError(string sessionId)
	{
		if (string.IsNullOrEmpty(sessionId) || !_sessions.TryGetValue(sessionId, out var session))
			return null;
		lock (session.Gate)
			return session.LastError;
	}

	private void BeginExitFinalization(SessionState session)
	{
		if (Interlocked.Exchange(ref session.ExitFinalizationStarted, 1) != 0)
			return;

		var process = session.Process;
		if (process is null)
			return;

		var task = Task.Run(async () =>
		{
			try
			{
				// WaitForExitAsync completes when the process exits; the stream readers are drained
				// separately (with a short grace period) so that background children inheriting the
				// pipes cannot keep the session in the Running state forever.
				await process.WaitForExitAsync().ConfigureAwait(false);
			}
			catch
			{
			}

			try
			{
				await Task.WhenAll(session.StdoutClosed.Task, session.StderrClosed.Task)
					.WaitAsync(TimeSpan.FromMilliseconds(OutputDrainGraceMilliseconds))
					.ConfigureAwait(false);
			}
			catch
			{
				// Timed out (or cancelled): finalize with whatever output has already been captured.
			}

			int? exitCode = null;
			try
			{
				if (process.HasExited)
					exitCode = process.ExitCode;
			}
			catch
			{
			}

			DebugSessionInfo updated;
			Process? toDispose = null;
			lock (session.Gate)
			{
				session.Info = session.Info with
				{
					State = ExitedState,
					ExitCode = exitCode ?? session.Info.ExitCode,
				};
				updated = session.Info;
				if (ReferenceEquals(session.Process, process))
				{
					toDispose = session.Process;
					session.Process = null;
				}
			}
			toDispose?.Dispose();
			RaiseSessionChanged(updated);
		});
		lock (session.Gate)
			session.ExitFinalization = task;
	}

	private void AppendOutput(SessionState session, string chunk, DebugOutputCategory category)
	{
		lock (session.Gate)
			session.Output.Append(chunk);
		RaiseOutput(chunk);
		RaiseProcessOutput(new DebugProcessOutputEvent(chunk, category));
	}

	private static DebugSessionInfo GetInfo(SessionState session)
	{
		lock (session.Gate)
			return session.Info;
	}

	private void RaiseOutput(string text)
	{
		var handlers = SessionOutputReceived;
		if (handlers is null)
			return;
		foreach (EventHandler<string> handler in handlers.GetInvocationList())
		{
			try
			{
				handler(this, text);
			}
			catch
			{
				// A faulty subscriber must not break output capture or crash a thread-pool thread.
			}
		}
	}

	private void RaiseProcessOutput(DebugProcessOutputEvent entry)
	{
		var handlers = ProcessOutputReceived;
		if (handlers is null)
			return;
		foreach (EventHandler<DebugProcessOutputEvent> handler in handlers.GetInvocationList())
		{
			try
			{
				handler(this, entry);
			}
			catch
			{
				// A faulty subscriber must not break output capture.
			}
		}
	}

	private void RaiseSessionChanged(DebugSessionInfo info)
	{
		var handlers = SessionChanged;
		if (handlers is null)
			return;
		foreach (EventHandler<DebugSessionInfo> handler in handlers.GetInvocationList())
		{
			try
			{
				handler(this, info);
			}
			catch
			{
				// A faulty subscriber must not break process tracking or crash a thread-pool thread.
			}
		}
	}

	// ---------------------------------------------------------------------
	// Runtime diagnostics snapshot
	// ---------------------------------------------------------------------

	public async Task<DiagnosticsSnapshot> CaptureSnapshotAsync(int processId, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (processId <= 0)
		{
			return new DiagnosticsSnapshot(
				processId,
				Success: false,
				RuntimeVersion: null,
				ProcessArchitecture: null,
				OsDescription: null,
				LoadedAssemblies: Array.Empty<string>(),
				Error: $"Invalid process id: {processId}.");
		}

		try
		{
			var client = new DiagnosticsClient(processId);

			// Microsoft.Diagnostics.NETCore.Client 0.2.750501 exposes GetProcessEnvironment publicly
			// while its newer GetProcessInfo/GetProcessInfoAsync commands are internal. Calling
			// GetProcessEnvironment proves the target responds over diagnostics IPC; runtime version,
			// architecture and managed assemblies are then derived from OS process data below.
			await Task.Run(client.GetProcessEnvironment)
				.WaitAsync(DiagnosticsTimeout, cancellationToken)
				.ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();

			string? runtimeVersion;
			string? architecture;
			string osDescription = RuntimeInformation.OSDescription;
			IReadOnlyList<string> assemblies;

			if (ProcFs.IsAvailable)
			{
				var maps = ProcFs.InspectMaps(processId);
				runtimeVersion = maps.RuntimeVersion;
				architecture = ProcFs.TryGetProcessArchitecture(processId)
					?? RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
				assemblies = ProcFs.GetLoadedManagedAssemblies(processId);
			}
			else
			{
				var modules = ProcFs.GetLoadedManagedAssembliesFromModules(processId);
				runtimeVersion = modules.RuntimeVersion;
				architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
				assemblies = modules.Assemblies;
			}

			return new DiagnosticsSnapshot(
				processId,
				Success: true,
				RuntimeVersion: runtimeVersion,
				ProcessArchitecture: architecture,
				OsDescription: osDescription,
				LoadedAssemblies: assemblies,
				Error: null);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new DiagnosticsSnapshot(
				processId,
				Success: false,
				RuntimeVersion: null,
				ProcessArchitecture: null,
				OsDescription: null,
				LoadedAssemblies: Array.Empty<string>(),
				Error: string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
		}
	}

	// ---------------------------------------------------------------------
	// Path resolution
	// ---------------------------------------------------------------------

	private static string ResolveTargetPath(string requestedPath)
	{
		if (File.Exists(requestedPath))
			return Path.GetFullPath(requestedPath);
		if (Directory.Exists(requestedPath))
			throw new FileNotFoundException($"The path '{requestedPath}' is a directory, not an executable or managed assembly.", requestedPath);

		if (requestedPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
			throw new FileNotFoundException($"Managed assembly not found: '{requestedPath}'.", requestedPath);

		bool hasDirectory = Path.IsPathRooted(requestedPath) ||
			requestedPath.Contains(Path.DirectorySeparatorChar) ||
			requestedPath.Contains(Path.AltDirectorySeparatorChar);
		if (!hasDirectory)
		{
			var onPath = FindOnPath(requestedPath);
			if (onPath is not null)
				return onPath;
			throw new FileNotFoundException($"Executable '{requestedPath}' was not found on PATH.", requestedPath);
		}

		throw new FileNotFoundException($"Executable not found: '{requestedPath}'.", requestedPath);
	}

	private static string ResolveDotNetHost()
	{
		var hostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
		if (!string.IsNullOrWhiteSpace(hostPath) && File.Exists(hostPath))
			return Path.GetFullPath(hostPath);

		return FindOnPath("dotnet")
			?? throw new FileNotFoundException("The .NET host ('dotnet') was not found. Set DOTNET_HOST_PATH or ensure dotnet is on PATH.");
	}

	private static string? FindOnPath(string fileName)
	{
		var pathVariable = Environment.GetEnvironmentVariable("PATH");
		if (string.IsNullOrEmpty(pathVariable))
			return null;

		foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			string cleanDirectory;
			try
			{
				cleanDirectory = directory.Trim('"');
				if (cleanDirectory.Length == 0)
					continue;
			}
			catch
			{
				continue;
			}

			string candidate;
			try
			{
				candidate = Path.Combine(cleanDirectory, fileName);
			}
			catch
			{
				continue;
			}

			if (File.Exists(candidate))
				return Path.GetFullPath(candidate);

			if (OperatingSystem.IsWindows())
			{
				foreach (var extension in new[] { ".exe", ".cmd", ".bat" })
				{
					var withExtension = candidate + extension;
					if (File.Exists(withExtension))
						return Path.GetFullPath(withExtension);
				}
			}
		}
		return null;
	}

	private sealed class SessionState
	{
		public SessionState(DebugSessionInfo info, Process process)
		{
			Info = info;
			Process = process;
		}

		public readonly object Gate = new();
		public DebugSessionInfo Info;
		public Process? Process;
		public readonly StringBuilder Output = new();
		public readonly TaskCompletionSource StdoutClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public readonly TaskCompletionSource StderrClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public string? LastError;
		public int ExitFinalizationStarted;
		public Task? ExitFinalization;
	}
}
