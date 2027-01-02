#if WINDOWS
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ClrDebug;
using DnSpy.Extensions;
using Microsoft.Win32.SafeHandles;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Windows .NET Framework debugger engine backed by the CLR's ICorDebug API through ClrDebug (MIT).
/// Every launch, attach, breakpoint, step, inspection, evaluation, memory, module and edit-and-continue
/// operation maps to a real ICorDebug call; no process is emulated in managed code.
/// </summary>
public sealed partial class CorDebugDebuggerService : IAdvancedDapDebuggerService, IDapExtendedDebuggerService, IDapMemoryWriteService,
	IDapEvaluatorLanguageService, IDapModuleDebuggerService, IDapFunctionBreakpointService, IDapModuleLoadEventService,
	IDapThreadFreezeService, IDapHitCountResetService, IDapExpressionDebuggerService, IDapAttachRequestService,
	IDapModuleBreakpointService, IDapReloadAllMethodBodiesService, IDebuggerConfigurationTarget, IDebuggerConfigurationHubAttacher
{
	private DebuggerConfigurationHub? _hub;
	private readonly List<DapModuleBreakpointSpec> _pendingModuleBreakpoints = new();
	private CorDebugFunctionBreakpoint? _breakAtEntryBreakpoint;
	private int _breakAtEntryThreadId;
	private bool _breakAtEntryPending;
	private string? _breakAtEntryReason;
	private const string StateRunning = "Running";
	private const string StateStopped = "Stopped";
	private const string StateExited = "Exited";
	private const string CorDebugSource = "ICorDebug";

	private readonly object _gate = new();
	private readonly EngineDispatcher _dispatcher;
	private readonly AutoResetEvent _continueSignal = new(false);
	private readonly ManualResetEventSlim _pumpStop = new(false);
	private Thread? _pumpThread;
	private int _continuePending;
	private CorDebug? _corDebug;
	private CorDebugManagedCallback? _callback;
	private CorDebugProcess? _process;
	private CorDebugAppDomain? _appDomain;
	private nint _processHandle;
	private bool _processExited;
	private bool _disposed;
	private bool _stopped;
	private bool _stopAtEntry;
	private bool _breakAtCreateProcess;
	private DapBreakAtKind _breakAt;
	private string _evaluatorLanguage = "C#";
	private bool _propertyEvalAndFunctionCalls = true;
	private bool _useStringConversionFunction = true;
	private bool _justMyCode;
	private DapExceptionSettings _exceptionSettings = new(Array.Empty<string>());
	private readonly List<DapExceptionConditionSpec> _exceptionConditions = new();
	private DebugSessionInfo? _currentSession;
	private int _nextBreakpointId = 1;
	private int _nextFrameId = 1;
	private int _nextVariablesReference = 0x1000;
	private int _nextModuleLoadOrder;
	private readonly List<SourceBreakpointState> _sourceBreakpoints = new();
	private readonly List<FunctionBreakpointState> _functionBreakpoints = new();
	private readonly Dictionary<string, BreakpointBinding> _breakpointBindings = new(StringComparer.OrdinalIgnoreCase);
	private readonly List<CorDebugFunctionBreakpoint> _activeBreakpoints = new();
	private readonly Dictionary<int, FrameHandle> _frames = new();
	private readonly Dictionary<int, Func<IReadOnlyList<DebugVariableInfo>>> _variableReferences = new();
	private readonly Dictionary<int, object> _variableTargets = new();
	private readonly Dictionary<string, CorDebugModule> _modulesByPath = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, CorDebugModuleSymbols> _symbolsByModule = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, MetaDataImport> _metaDataByModule = new(StringComparer.OrdinalIgnoreCase);
	private readonly List<DebuggerModuleInfo> _moduleInfos = new();
	private readonly Dictionary<int, string> _threadNames = new();
	private readonly List<CorDebugStepper> _activeSteppers = new();
	private int _stoppedThreadId;
	private string? _currentStopReason;
	private string? _currentStopText;
	private IReadOnlyList<DebugBreakpointInfo>? _currentHitBreakpoints;
	private string? _currentExceptionType;
	private string? _currentExceptionMessage;
	private string? _programModulePath;
	private Stream? _stdoutStream;
	private Stream? _stderrStream;
	private Task? _stdoutPump;
	private Task? _stderrPump;
	public CorDebugDebuggerService()
	{
		_dispatcher = new EngineDispatcher(InitializeEngine);
		_pumpThread = new Thread(PumpLoop)
		{
			IsBackground = true,
			Name = "CorDebug Continue Pump",
		};
		if (OperatingSystem.IsWindows())
			_pumpThread.SetApartmentState(ApartmentState.MTA);
		_pumpThread.Start();
	}

	private void PumpLoop()
	{
		var handles = new WaitHandle[] { _continueSignal, _pumpStop.WaitHandle };
		while (true)
		{
			int signaled = WaitHandle.WaitAny(handles);
			if (signaled == 1 || _pumpStop.IsSet)
				break;
			Interlocked.Exchange(ref _continuePending, 0);
			CorDebugProcess? process;
			lock (_gate) process = _process;
			if (process is null || _processExited)
				continue;
			try
			{
				// ICorDebug Continue blocks while the debuggee runs and callbacks are dispatched
				// on this pump thread; callbacks post their work to the engine dispatcher and this
				// thread waits for the next explicit continue signal.
				process.Continue(false);
			}
			catch (Exception ex)
			{
				EmitOutput("Resume failed: " + ex.Message + "\n", DebugOutputCategory.Debugger);
			}
		}
	}

	private void RequestContinue()
	{
		if (_pumpStop.IsSet)
			return;
		if (Interlocked.Exchange(ref _continuePending, 1) == 0)
			_continueSignal.Set();
	}

	// -----------------------------------------------------------------
	// Public events / state
	// -----------------------------------------------------------------
	public event EventHandler<DebugStopEvent>? Stopped;
	public event EventHandler? Continued;
	public event EventHandler<string>? OutputReceived;
	public event EventHandler<DebugOutputEvent>? OutputEntryReceived;
	public event EventHandler<DebugSessionInfo>? SessionChanged;
	public event EventHandler? Terminated;
	public event EventHandler? ModulesChanged;
	public event EventHandler<DebuggerModuleInfo>? ModuleLoaded;

	public DebuggerAdapterCapabilities AdapterCapabilities { get; } = DebuggerEngineCapabilities.CorDebug();

	public DebugSessionInfo? CurrentSession
	{
		get { lock (_gate) return _currentSession; }
	}

	public bool IsStopped
	{
		get { lock (_gate) return _stopped; }
	}

	public IReadOnlyList<string> EvaluatorLanguages { get; } = new[] { "C#", "Visual Basic" };

	public IReadOnlyList<DebuggerModuleInfo> Modules
	{
		get { lock (_gate) return _moduleInfos.ToArray(); }
	}

	public string? FindNetCoreDbgPath() => null;

	// -----------------------------------------------------------------
	// Engine dispatcher
	// -----------------------------------------------------------------
	private sealed class EngineDispatcher : IDisposable
	{
		private readonly BlockingCollection<Action> _queue = new();
		private readonly Thread _thread;
		private Exception? _initError;

		public EngineDispatcher(Action init)
		{
			_thread = new Thread(() =>
			{
				try
				{
					init();
				}
				catch (Exception ex)
				{
					_initError = ex;
				}
				foreach (var action in _queue.GetConsumingEnumerable())
				{
					try
					{
						action();
					}
					catch
					{
						// Actions report failures through their own TaskCompletionSource / events.
					}
				}
			})
			{
				IsBackground = true,
				Name = "CorDebug Engine",
			};
			if (OperatingSystem.IsWindows())
				_thread.SetApartmentState(ApartmentState.MTA);
			_thread.Start();
		}

		public Exception? InitError => _initError;

		public void Post(Action action)
		{
			if (!_queue.IsAddingCompleted)
				_queue.Add(action);
		}

		public Task<T> InvokeAsync<T>(Func<T> func)
		{
			var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
			Post(() =>
			{
				try
				{
					tcs.TrySetResult(func());
				}
				catch (Exception ex)
				{
					tcs.TrySetException(ex);
				}
			});
			return tcs.Task;
		}

		public Task InvokeAsync(Action action) => InvokeAsync<object?>(() => { action(); return null; });

		public void Dispose()
		{
			try { _queue.CompleteAdding(); } catch { }
			try { _thread.Join(TimeSpan.FromSeconds(2)); } catch { }
		}
	}

	private void InitializeEngine()
	{
		// ClrDebug's parameterless CorDebug constructor asks for RuntimeEnvironment.GetSystemVersion(),
		// which on this .NET host can be a CoreCLR version string instead of the installed desktop CLR
		// version. Resolve the desktop CLR explicitly (v4.0.30319, then installed runtimes).
		CorDebug? corDebug = null;
		Exception? lastError = null;
		try
		{
			var metaHost = new CLRMetaHost();
			corDebug = CreateLegacyCorDebug(metaHost, "v4.0.30319");
			if (corDebug is null)
			{
				foreach (var item in metaHost.EnumerateInstalledRuntimes())
				{
					if (corDebug is not null)
						break;
					object? runtimeObject = item is CLRRuntimeInfo alreadyWrapped ? alreadyWrapped.Raw : item;
					if (runtimeObject is ICLRRuntimeInfo runtimeInfo)
					{
						var info = new CLRRuntimeInfo(runtimeInfo);
						try
						{
							if (info.TryGetVersionString(out string version) == HRESULT.S_OK &&
								version.StartsWith("v4.", StringComparison.OrdinalIgnoreCase))
								corDebug = CreateLegacyCorDebug(metaHost, version);
						}
						catch (Exception ex)
						{
							lastError = ex;
						}
					}
				}
			}
		}
		catch (Exception ex)
		{
			lastError = ex;
		}
		if (corDebug is null)
			throw new InvalidOperationException("Could not create the desktop CLR ICorDebug interface (install .NET Framework 4.x).", lastError);
		_corDebug = corDebug;
		_corDebug.Initialize();
		_callback = new CorDebugManagedCallback();
		HookCallbacks(_callback);
		_corDebug.SetManagedHandler(_callback);
	}

	private static CorDebug? CreateLegacyCorDebug(CLRMetaHost metaHost, string version)
	{
		try
		{
			var runtimeObject = metaHost.GetRuntime(version, typeof(ICLRRuntimeInfo).GUID);
			var runtimeInfo = new CLRRuntimeInfo((ICLRRuntimeInfo)runtimeObject);
			var legacyClsid = new Guid("DF8395B5-A4BA-450B-A77C-A9A47762C520");
			var raw = runtimeInfo.GetInterface(legacyClsid, typeof(ICorDebug).GUID);
			return raw is ICorDebug corDebug ? new CorDebug(corDebug) : null;
		}
		catch
		{
			return null;
		}
	}

	private Task<T> EngineAsync<T>(Func<T> func)
	{
		if (_disposed)
			throw new ObjectDisposedException(nameof(CorDebugDebuggerService));
		if (_dispatcher.InitError is { } initError)
			throw new InvalidOperationException("ICorDebug initialization failed: " + initError.Message, initError);
		return _dispatcher.InvokeAsync(func);
	}

	private Task EngineAsync(Action action)
	{
		if (_disposed)
			throw new ObjectDisposedException(nameof(CorDebugDebuggerService));
		if (_dispatcher.InitError is { } initError)
			throw new InvalidOperationException("ICorDebug initialization failed: " + initError.Message, initError);
		return _dispatcher.InvokeAsync(action);
	}

	// -----------------------------------------------------------------
	// Launch / attach / shutdown
	// -----------------------------------------------------------------
	public Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default) =>
		LaunchAsync(new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry), cancellationToken);

	public async Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (string.IsNullOrWhiteSpace(request.ProgramPath))
			throw new ArgumentException("Program path is required.", nameof(request));
		string fullProgramPath = Path.GetFullPath(request.ProgramPath);
		if (!File.Exists(fullProgramPath))
			throw new FileNotFoundException("Debuggee executable was not found.", fullProgramPath);

		_stopAtEntry = request.EffectiveStopAtEntry;
		_breakAt = request.BreakAt;
		_breakAtCreateProcess = request.BreakAt == DapBreakAtKind.CreateProcess;
		_breakAtEntryPending = _stopAtEntry && !_breakAtCreateProcess;
		_programModulePath = fullProgramPath;
		_evaluatorLanguage = string.IsNullOrWhiteSpace(request.EvaluatorLanguage) ? "C#" : request.EvaluatorLanguage!;
		_propertyEvalAndFunctionCalls = request.PropertyEvalAndFunctionCalls;
		_useStringConversionFunction = request.UseStringConversionFunction;
		_justMyCode = request.JustMyCode;

		return await EngineAsync(() => LaunchCore(fullProgramPath, request, cancellationToken)).ConfigureAwait(false);
	}

	private DebugSessionInfo LaunchCore(string fullProgramPath, DapLaunchRequest request, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (_corDebug is null)
			throw new InvalidOperationException("ICorDebug is not initialized.");
		TerminateProcessIfAlive();
		ResetSessionState();

		string workingDirectory = string.IsNullOrWhiteSpace(request.WorkingDirectory)
			? Path.GetDirectoryName(fullProgramPath) ?? Environment.CurrentDirectory
			: Path.GetFullPath(request.WorkingDirectory!);
		string arguments = request.Arguments ?? "";
		string commandLine = QuoteArgument(fullProgramPath) + (string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments);

		var startupInfo = new STARTUPINFOW
		{
			cb = Marshal.SizeOf<STARTUPINFOW>(),
		};
		var security = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>() };
		var processInfo = new PROCESS_INFORMATION();
		nint envBlock = 0;
		bool redirectPipes = TryCreateRedirectedPipes(ref startupInfo, out nint stdoutRead, out nint stderrRead, out nint stdinRead, out nint stdinWrite, out IntPtr stdoutWrite, out IntPtr stderrWrite);
		CreateProcessFlags flags = CreateProcessFlags.CREATE_NEW_PROCESS_GROUP;
		try
		{
			if (request.EnvironmentVariables is { Count: > 0 })
			{
				string environmentBlock = BuildEnvironmentBlock(request.EnvironmentVariables);
				envBlock = Marshal.StringToHGlobalUni(environmentBlock);
				flags |= CreateProcessFlags.CREATE_UNICODE_ENVIRONMENT;
			}
			else
			{
				// Inherit the current environment explicitly so redirected pipe handles are the only overrides.
				envBlock = 0;
			}

			_process = _corDebug.CreateProcess(
				fullProgramPath,
				commandLine,
				security,
				security,
				redirectPipes,
				flags,
				envBlock,
				workingDirectory,
				startupInfo,
				ref processInfo,
				CorDebugCreateProcessExtraFlags());
			_processHandle = processInfo.hProcess;
			if (processInfo.hThread != 0)
				CloseHandle(processInfo.hThread);
			_cancellationToken = cancellationToken;
		}
		catch
		{
			CloseHandle(processInfo.hProcess);
			CloseHandle(stdoutRead);
			CloseHandle(stderrRead);
			CloseHandle(stdinRead);
			CloseHandle(stdinWrite);
			CloseHandle(stdoutWrite);
			CloseHandle(stderrWrite);
			throw;
		}
		finally
		{
			if (envBlock != 0)
				Marshal.FreeHGlobal(envBlock);
		}

		if (redirectPipes)
		{
			CloseHandle(stdoutWrite);
			CloseHandle(stderrWrite);
			CloseHandle(stdinRead);
			CloseHandle(stdinWrite);
			_stdoutStream = new FileStream(new SafeFileHandle(stdoutRead, ownsHandle: true), FileAccess.Read, 4096, isAsync: false);
			_stderrStream = new FileStream(new SafeFileHandle(stderrRead, ownsHandle: true), FileAccess.Read, 4096, isAsync: false);
			_stdoutPump = StartOutputPump(_stdoutStream, DebugOutputCategory.ProgramStdout);
			_stderrPump = StartOutputPump(_stderrStream, DebugOutputCategory.ProgramStderr);
		}

		int pid = processInfo.dwProcessId;
		var session = new DebugSessionInfo("cordebug-" + Guid.NewGuid().ToString("N")[..12], pid, fullProgramPath, "Running", DateTimeOffset.UtcNow);
		lock (_gate)
		{
			_currentSession = session;
			_stopped = false;
		}
		return session;
	}

	private static CorDebugCreateProcessFlags CorDebugCreateProcessExtraFlags() => CorDebugCreateProcessFlags.DEBUG_NO_SPECIAL_OPTIONS;

	public Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default) =>
		AttachAsync(new DebuggerAttachRequest(processId, DebugProgramEngines.DotNetFramework), cancellationToken);

	public async Task<DebugSessionInfo> AttachAsync(DebuggerAttachRequest attachRequest, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(attachRequest);
		int processId = attachRequest.ProcessId;
		if (processId <= 0)
			throw new ArgumentOutOfRangeException(nameof(attachRequest), "A positive process id is required.");
		return await EngineAsync(() =>
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (_corDebug is null)
				throw new InvalidOperationException("ICorDebug is not initialized.");
			TerminateProcessIfAlive();
			ResetSessionState();
			_process = _corDebug.DebugActiveProcess(processId, false);
			_processHandle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, processId);
			_appDomain = _process.AppDomains.FirstOrDefault();
			var session = new DebugSessionInfo("cordebug-attach-" + Guid.NewGuid().ToString("N")[..12], processId, "process:" + processId, "Running", DateTimeOffset.UtcNow);
			lock (_gate)
			{
				_currentSession = session;
				_stopped = false;
			}
			RequestContinue();
			return session;
		}).ConfigureAwait(false);
	}

	public Task ContinueAsync(CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (_process is null || _processExited)
				return;
			ClearInspectionCaches();
			lock (_gate)
			{
				_stopped = false;
				_currentStopReason = null;
				_currentStopText = null;
				_currentHitBreakpoints = null;
				_currentExceptionType = null;
				_currentExceptionMessage = null;
			}
			UpdateSessionState("Running", null);
			RequestContinue();
			RaiseContinued();
		});

	public Task DetachAsync(CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (_process is null)
				return;
			try
			{
				_process.Detach();
			}
			catch (Exception ex)
			{
				EmitOutput("Detach failed: " + ex.Message + "\n", DebugOutputCategory.Debugger);
			}
			_processExited = true;
			ClearInspectionCaches();
			UpdateSessionState("Exited", null);
		});

	public Task TerminateAsync(CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (_process is null)
			{
				UpdateSessionState("Exited", null);
				return;
			}
			try
			{
				_process.Terminate(0);
			}
			catch
			{
				// Fall back to Win32 termination if ICorDebug already released the process.
				TerminateProcessIfAlive();
			}
			_processExited = true;
			ClearInspectionCaches();
			CloseProcessHandle();
			UpdateSessionState("Exited", 0);
		});

	public Task PauseAsync(CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (_process is null || _processExited)
				return;
			try
			{
				_process.Stop(0);
			}
			catch (Exception ex)
			{
				EmitOutput("Break failed: " + ex.Message + "\n", DebugOutputCategory.Debugger);
			}
		});

	private CancellationToken _cancellationToken;

	private void ResetSessionState()
	{
		ClearInspectionCaches();
		foreach (var bp in _activeBreakpoints)
		{
			try { bp.Activate(false); } catch { }
		}
		_activeBreakpoints.Clear();
		_breakpointBindings.Clear();
		foreach (var state in _sourceBreakpoints)
		{
			state.Bound.Clear();
			state.Verified = false;
			state.Message = null;
			state.HitCount = 0;
			state.LastConditionResult = null;
		}
		foreach (var state in _functionBreakpoints)
		{
			state.Bound.Clear();
			state.Verified = false;
			state.Message = null;
			state.HitCount = 0;
			state.LastConditionResult = null;
		}
		_modulesByPath.Clear();
		_symbolsByModule.Clear();
		_metaDataByPath.Clear();
		lock (_gate)
		{
			_moduleInfos.Clear();
			_threadNames.Clear();
			_currentStopReason = null;
			_currentStopText = null;
			_currentHitBreakpoints = null;
			_currentExceptionType = null;
			_currentExceptionMessage = null;
		}
		_nextModuleLoadOrder = 0;
		_nextFrameId = 1;
		_nextVariablesReference = 0x1000;
		_breakAtEntryBreakpoint = null;
		_breakAtEntryPending = false;
		_programModulePath = null;
		closeOutputPumps();
		CloseProcessHandle();
		_process = null;
		_appDomain = null;
		_processExited = false;
		_stopped = false;
	}

	private readonly Dictionary<string, MetaDataImport> _metaDataByPath = new(StringComparer.OrdinalIgnoreCase);

	private void closeOutputPumps()
	{
		try { _stdoutStream?.Dispose(); } catch { }
		try { _stderrStream?.Dispose(); } catch { }
		_stdoutStream = null;
		_stderrStream = null;
		_stdoutPump = null;
		_stderrPump = null;
	}

	private void CloseProcessHandle()
	{
		if (_processHandle != 0)
		{
			CloseHandle(_processHandle);
			_processHandle = 0;
		}
	}

	private void TerminateProcessIfAlive()
	{
		try
		{
			if (_process is not null && !_processExited)
				_process.Terminate(0);
		}
		catch
		{
		}
		if (_processHandle != 0)
		{
			try { TerminateProcess(_processHandle, 0); } catch { }
			CloseProcessHandle();
		}
		_process = null;
		_processExited = true;
	}

	private void ClearInspectionCaches()
	{
		_frames.Clear();
		_variableReferences.Clear();
		_variableTargets.Clear();
		_activeSteppers.Clear();
	}

	// -----------------------------------------------------------------
	// Callback wiring and event handlers
	// -----------------------------------------------------------------
	private void HookCallbacks(CorDebugManagedCallback callback)
	{
		callback.OnCreateProcess += (_, e) => _dispatcher.Post(() => HandleCreateProcess(e.Process));
		callback.OnExitProcess += (_, e) => _dispatcher.Post(() => HandleExitProcess(e.Process));
		callback.OnCreateThread += (_, e) => _dispatcher.Post(() => HandleCreateThread(e.Thread));
		callback.OnExitThread += (_, e) => _dispatcher.Post(() => HandleExitThread(e.Thread));
		callback.OnLoadModule += (_, e) => _dispatcher.Post(() => HandleLoadModule(e.Module, e.AppDomain));
		callback.OnUnloadModule += (_, e) => _dispatcher.Post(() => HandleUnloadModule(e.Module));
		callback.OnBreakpoint += (_, e) => _dispatcher.Post(() => HandleBreakpoint(e.Breakpoint, e.Thread));
		callback.OnStepComplete += (_, e) => _dispatcher.Post(() => HandleStepComplete(e.Thread, e.Stepper, e.Reason));
		callback.OnBreak += (_, e) => _dispatcher.Post(() => HandleBreak(e.Thread));
		callback.OnException += (_, e) => _dispatcher.Post(() => HandleException1(e.Thread, e.Unhandled != 0));
		callback.OnException2 += (_, e) => _dispatcher.Post(() => HandleException2(e.Thread, e.Frame, e.Offset, e.EventType, e.Flags));
		callback.OnMDANotification += (_, e) => _dispatcher.Post(() => HandleMda(e.MDA));
		callback.OnDebuggerError += (_, e) => _dispatcher.Post(() => { EmitOutput("Debugger error: " + e.ErrorHR + "\n", DebugOutputCategory.Debugger); ContinueAfterCallback(); });
		callback.OnLogMessage += (_, e) => _dispatcher.Post(() => { EmitOutput(e.Message + "\n", DebugOutputCategory.Debugger); ContinueAfterCallback(); });
		callback.OnEvalComplete += (_, e) => CompletePendingFuncEval(null);
		callback.OnEvalException += (_, e) => CompletePendingFuncEval("Evaluation threw an exception.");
		callback.OnFunctionRemapOpportunity += (_, e) => _dispatcher.Post(() => HandleFunctionRemapOpportunity(e.Thread, e.OldILOffset));
		callback.OnFunctionRemapComplete += (_, e) => _dispatcher.Post(() => ContinueAfterCallback());
		// ICorDebug stops the process at every managed callback until Continue is called.
		// Specific handlers above decide when to hold and when to resume; every other callback
		// kind is transparent to the session and must be resumed immediately.
		var handledKinds = new HashSet<CorDebugManagedCallbackKind>
		{
			CorDebugManagedCallbackKind.CreateProcess,
			CorDebugManagedCallbackKind.ExitProcess,
			CorDebugManagedCallbackKind.CreateThread,
			CorDebugManagedCallbackKind.ExitThread,
			CorDebugManagedCallbackKind.LoadModule,
			CorDebugManagedCallbackKind.UnloadModule,
			CorDebugManagedCallbackKind.Breakpoint,
			CorDebugManagedCallbackKind.StepComplete,
			CorDebugManagedCallbackKind.Break,
			CorDebugManagedCallbackKind.Exception,
			CorDebugManagedCallbackKind.Exception2,
			CorDebugManagedCallbackKind.MDANotification,
			CorDebugManagedCallbackKind.DebuggerError,
			CorDebugManagedCallbackKind.LogMessage,
			CorDebugManagedCallbackKind.EvalComplete,
			CorDebugManagedCallbackKind.EvalException,
			CorDebugManagedCallbackKind.FunctionRemapOpportunity,
			CorDebugManagedCallbackKind.FunctionRemapComplete,
		};
		callback.OnAnyEvent += (_, e) =>
		{
			if (handledKinds.Contains(e.Kind))
				return;
			try
			{
				e.Controller.Continue(false);
			}
			catch
			{
			}
		};
	}

	private void HandleCreateProcess(CorDebugProcess process)
	{
		_process = process;
		_appDomain = TryFirstAppDomain(process);
		int pid = TryGetProcessId(process);
		if (_currentSession is not null && _currentSession.ProcessId != pid)
			UpdateSession(CurrentSession with { ProcessId = pid }, raiseEvent: true);
		if (_breakAtCreateProcess)
		{
			StopExecution("entry", 0, "Stopped at process creation.", null);
		}
		else
		{
			ResumeProcess();
		}
	}

	private void HandleExitProcess(CorDebugProcess process)
	{
		_processExited = true;
		int exitCode = 0;
		try
		{
			if (_processHandle != 0 && GetExitCodeProcess(_processHandle, out uint code))
				exitCode = unchecked((int)code);
		}
		catch
		{
		}
		ClearInspectionCaches();
		lock (_gate)
		{
			_stopped = false;
		}
		UpdateSessionState("Exited", exitCode);
		EmitOutput($"Process exited with code {exitCode}.\n", DebugOutputCategory.ProcessExit);
		CloseProcessHandle();
		RaiseTerminated();
	}

	private void HandleCreateThread(CorDebugThread? thread)
	{
		if (thread is null)
			return;
		try
		{
			int id = thread.Id;
			string name = ResolveThreadName(thread);
			_threadNames[id] = name;
		}
		catch
		{
		}
		ContinueAfterCallback();
	}

	private void HandleExitThread(CorDebugThread? thread)
	{
		int id = 0;
		try { id = thread?.Id ?? 0; } catch { }
		if (id != 0)
		{
			_threadNames.Remove(id);
			EmitOutput($"Thread {id} exited.\n", DebugOutputCategory.ThreadExit);
		}
		ContinueAfterCallback();
	}

	private void HandleLoadModule(CorDebugModule module, CorDebugAppDomain? appDomain)
	{
		bool pauseOnModuleLoad = false;
		try
		{
			_appDomain ??= appDomain;
			var info = RegisterModule(module, appDomain);
			BindBreakpointsForModule(module);
			if (_breakAtEntryPending && info is not null && IsProgramModule(info.Path))
				BindBreakAtEntryBreakpoint(module);
			if (info is not null)
				pauseOnModuleLoad = BindModuleBreakpointsOnLoad(module, info);
		}
		catch (Exception ex)
		{
			EmitOutput("Module load handling failed: " + ex.Message + "\n", DebugOutputCategory.Debugger);
		}
		if (pauseOnModuleLoad)
		{
			int threadId = 0;
			try { threadId = _process?.Threads.FirstOrDefault()?.Id ?? _stoppedThreadId; } catch { }
			StopExecution("module load", threadId, "Module loaded.", null);
			return;
		}
		ContinueAfterCallback();
	}

	private bool IsProgramModule(string? modulePath)
	{
		if (string.IsNullOrWhiteSpace(modulePath) || string.IsNullOrWhiteSpace(_programModulePath))
			return false;
		return stringsEqual(NormalizePath(modulePath!), NormalizePath(_programModulePath!));
	}

	private void BindBreakAtEntryBreakpoint(CorDebugModule module)
	{
		string modulePath = "";
		try { modulePath = module.Name; } catch { }
		var entries = DebuggerModuleEntryResolver.Resolve(modulePath);
		ModuleEntryMethod? chosen = null;
		if (_breakAt == DapBreakAtKind.ModuleCctorOrEntryPoint)
			chosen = entries.FirstOrDefault(e => e.IsModuleCctor);
		chosen ??= entries.FirstOrDefault(e => !e.IsModuleCctor);
		if (chosen is null || chosen.Value.Token == 0)
		{
			_breakAtEntryPending = false;
			return;
		}
		try
		{
			var function = module.GetFunctionFromToken(chosen.Value.Token);
			var code = function.ILCode;
			if (code is null)
				return;
			var bp = code.CreateBreakpoint(0);
			bp.Activate(true);
			_activeBreakpoints.Add(bp);
			_breakAtEntryBreakpoint = bp;
			_breakAtEntryPending = false;
			_breakAtEntryReason = chosen.Value.IsModuleCctor && _breakAt == DapBreakAtKind.ModuleCctorOrEntryPoint
				? "Stopped at module .cctor or entry point."
				: "Stopped at entry point.";
		}
		catch (Exception ex)
		{
			EmitOutput("Break at entry failed: " + ex.Message + "\n", DebugOutputCategory.Debugger);
		}
	}

	private bool BindModuleBreakpointsOnLoad(CorDebugModule module, DebuggerModuleInfo info)
	{
		List<DapModuleBreakpointSpec> specs;
		lock (_gate)
			specs = _pendingModuleBreakpoints.ToList();
		bool pause = false;
		foreach (var spec in specs.OrderBy(s => s.Order))
		{
			if (!DapModuleBreakpointMatcher.Matches(spec, info.Name, info.Path, info))
				continue;
			if (spec.Kind == DapModuleBreakpointKind.PauseOnLoad)
			{
				pause = true;
				continue;
			}
			IReadOnlyList<string> names = !string.IsNullOrWhiteSpace(spec.FunctionName)
				? new[] { spec.FunctionName!.Trim() }
				: DebuggerModuleEntryResolver.ResolveFunctionNames(info.Path);
			foreach (string name in names)
			{
				var state = new FunctionBreakpointState
				{
					Id = _nextBreakpointId++,
					FunctionName = name,
					Spec = new DapBreakpointSpec(0, Enabled: true),
				};
				_functionBreakpoints.Add(state);
				var symbols = _symbolsByModule.TryGetValue(NormalizePath(info.Path), out var sym) ? sym : CorDebugModuleSymbols.Load(module);
				BindFunction(state, module, symbols);
				if (state.Verified)
					EmitOutput($"Module breakpoint for {info.Name}: bound function breakpoint '{name}'.\n", DebugOutputCategory.Module);
			}
		}
		return pause;
	}

	private void HandleUnloadModule(CorDebugModule module)
	{
		string name = "";
		try { name = module.Name; } catch { }
		string normalized = NormalizePath(name);
		DebuggerModuleInfo? removed = null;
		lock (_gate)
		{
			removed = _moduleInfos.FirstOrDefault(m => string.Equals(NormalizePath(m.Path), normalized, StringComparison.OrdinalIgnoreCase));
			if (removed is not null)
				_moduleInfos.Remove(removed);
		}
		if (!string.IsNullOrEmpty(normalized))
		{
			_modulesByPath.Remove(normalized);
			_symbolsByModule.Remove(normalized);
			_metaDataByPath.Remove(normalized);
		}
		if (removed is not null || !string.IsNullOrEmpty(name))
			EmitOutput($"Module unloaded: {Path.GetFileName(name)}\n", DebugOutputCategory.ModuleUnload);
		RaiseModulesChanged();
		ContinueAfterCallback();
	}

	private void HandleBreakpoint(CorDebugBreakpoint breakpoint, CorDebugThread? thread)
	{
		if (_stopped)
			return;
		int threadId = 0;
		try { threadId = thread?.Id ?? 0; } catch { }
		if (ReferenceEquals(breakpoint, _breakAtEntryBreakpoint))
		{
			try { _breakAtEntryBreakpoint.Activate(false); } catch { }
			_activeBreakpoints.Remove(_breakAtEntryBreakpoint);
			_breakAtEntryBreakpoint = null;
			StopExecution("entry", threadId, _breakAtEntryReason ?? "Stopped at entry point.", null);
			return;
		}
		BreakpointBinding? binding = null;
		if (breakpoint is CorDebugFunctionBreakpoint functionBreakpoint)
		{
			try
			{
				string moduleName = functionBreakpoint.Function.Module.Name;
				int token = functionBreakpoint.Function.Token;
				int offset = functionBreakpoint.Offset;
				string key = BreakpointKey(moduleName, token, offset);
				_breakpointBindings.TryGetValue(key, out binding);
			}
			catch
			{
			}
		}
		if (binding is null)
		{
			EmitOutput("Breakpoint hit (unmapped).\n", DebugOutputCategory.Debugger);
			StopExecution("breakpoint", threadId, "Breakpoint hit.", null);
			return;
		}
		var state = binding.State;
		var spec = state.Spec;
		if (!spec.Enabled)
		{
			ContinueAfterCallback();
			return;
		}
		// Baseline order: enabled -> filter -> condition -> hit count -> tracepoint.
		if (!string.IsNullOrWhiteSpace(spec.Filter))
		{
			string processName = TryGetProcessName();
			string? threadName = null;
			try { threadName = thread is null ? null : ResolveThreadName(thread); } catch { }
			var context = new DapFilterContext(Environment.MachineName, TryGetProcessId(_process), processName,
				threadId > 0 ? (ulong)threadId : ulong.MaxValue, threadName);
			var filterResult = DapBreakpointFilter.Evaluate(spec.Filter, context);
			if (!filterResult.Success)
			{
				EmitOutput("Breakpoint filter error: " + (filterResult.Error ?? "unknown error") + "\n", DebugOutputCategory.Debugger);
			}
			else if (!filterResult.Result)
			{
				ContinueAfterCallback();
				return;
			}
		}
		FrameHandle? frameHandle = null;
		CorDebugFrame? rawFrame = null;
		void EnsureFrame()
		{
			if (frameHandle is not null || rawFrame is not null)
				return;
			rawFrame = TryGetTopFrame(thread);
			if (rawFrame is null)
				return;
			var built = BuildFrameInfo(rawFrame, out var createdHandle);
			if (built is not null)
			{
				createdHandle.Thread = thread;
				createdHandle.ThreadId = threadId;
				frameHandle = createdHandle;
			}
		}
		if (!string.IsNullOrWhiteSpace(spec.Condition))
		{
			EnsureFrame();
			var eval = EvaluateForFrame(frameHandle, spec.Condition!, _evaluatorLanguage);
			if (!eval.Success)
			{
				EmitOutput("Breakpoint condition error: " + (eval.Error ?? "unknown error") + "\n", DebugOutputCategory.Debugger);
				StopExecution("breakpoint", threadId, "Breakpoint condition error.", new[] { state.ToInfo() });
				return;
			}
			bool stop;
			if (spec.ConditionKind == DapBreakpointConditionKind.WhenChanged)
			{
				// Baseline WhenChanged skips the first hit (no previous value to compare).
				stop = state.LastConditionResult is not null &&
					!string.Equals(state.LastConditionResult, eval.Result, StringComparison.Ordinal);
				state.LastConditionResult = eval.Result;
			}
			else
			{
				stop = IsTruthy(eval);
			}
			if (!stop)
			{
				ContinueAfterCallback();
				return;
			}
		}
		state.HitCount++;
		if (!DapHitCount.IsSatisfied(spec.HitCondition, state.HitCount))
		{
			ContinueAfterCallback();
			return;
		}
		if (!string.IsNullOrWhiteSpace(spec.LogMessage))
		{
			string message = FormatTracepointMessage(spec.LogMessage!, thread);
			EmitOutput(message.EndsWith("\n", StringComparison.Ordinal) ? message : message + "\n", DebugOutputCategory.Debugger);
			if (spec.ContinueOnHit)
			{
				if (spec.IsTemporary && !binding.FromFunction)
					RemoveBreakpointBinding(binding);
				ContinueAfterCallback();
				return;
			}
		}
		if (spec.IsTemporary && !binding.FromFunction)
			RemoveBreakpointBinding(binding);
		StopExecution("breakpoint", threadId, "Breakpoint hit: " + state.DisplayName, new[] { state.ToInfo() });
	}

	private void HandleStepComplete(CorDebugThread? thread, CorDebugStepper? stepper, CorDebugStepReason reason)
	{
		int threadId = 0;
		try { threadId = thread?.Id ?? 0; } catch { }
		ClearInspectionCaches();
		StopExecution("step", threadId, "Step completed (" + reason + ").", null);
	}

	private void HandleBreak(CorDebugThread? thread)
	{
		int threadId = 0;
		try { threadId = thread?.Id ?? 0; } catch { }
		HandleExceptionStop(threadId, "pause", "Break instruction / pause.", null, null, null);
	}

	private void HandleException1(CorDebugThread? thread, bool unhandled)
	{
		if (_stopped)
			return;
		int threadId = 0;
		try { threadId = thread?.Id ?? 0; } catch { }
		string? type = null;
		string? message = null;
		string? module = null;
		TryDescribeCurrentException(thread, out type, out message);
		try { module = TryGetModuleName(thread, null); } catch { }
		if (ShouldStopOnException(type, unhandled, module, isUserUnhandled: false))
			StopExecution("exception", threadId, $"Exception thrown: {type ?? "unknown"}", null, type, message);
		else
			ContinueAfterCallback();
	}

	private void HandleException2(CorDebugThread? thread, CorDebugFrame? frame, int offset, CorDebugExceptionCallbackType eventType, CorDebugExceptionFlags flags)
	{
		if (_stopped)
			return;
		int threadId = 0;
		try { threadId = thread?.Id ?? 0; } catch { }
		if (eventType == CorDebugExceptionCallbackType.DEBUG_EXCEPTION_FIRST_CHANCE ||
			eventType == CorDebugExceptionCallbackType.DEBUG_EXCEPTION_USER_FIRST_CHANCE ||
			eventType == CorDebugExceptionCallbackType.DEBUG_EXCEPTION_UNHANDLED)
		{
			string? type = null;
			string? message = null;
			string? module = null;
			TryDescribeCurrentException(thread, out type, out message);
			try { module = TryGetModuleName(thread, frame); } catch { }
			bool isUnhandled = eventType == CorDebugExceptionCallbackType.DEBUG_EXCEPTION_UNHANDLED;
			bool isUserUnhandled = eventType == CorDebugExceptionCallbackType.DEBUG_EXCEPTION_USER_FIRST_CHANCE;
			if (ShouldStopOnException(type, isUnhandled, module, isUserUnhandled))
			{
				StopExecution("exception", threadId, $"Exception thrown: {type ?? "unknown"}", null, type, message);
				return;
			}
		}
		ContinueAfterCallback();
	}

	private string? TryGetModuleName(CorDebugThread? thread, CorDebugFrame? frame)
	{
		try
		{
			if (frame is not null)
			{
				string modulePath = frame.Function.Module.Name;
				if (!string.IsNullOrWhiteSpace(modulePath))
					return Path.GetFileName(modulePath);
			}
		}
		catch
		{
		}
		try
		{
			var active = thread?.ActiveFrame;
			if (active is not null)
			{
				string modulePath = active.Function.Module.Name;
				if (!string.IsNullOrWhiteSpace(modulePath))
					return Path.GetFileName(modulePath);
			}
		}
		catch
		{
		}
		return null;
	}

	private void HandleExceptionStop(int threadId, string reason, string text, IReadOnlyList<DebugBreakpointInfo>? breakpoints, string? exceptionType = null, string? exceptionMessage = null)
	{
		StopExecution(reason, threadId, text, breakpoints, exceptionType, exceptionMessage);
	}

	private void HandleMda(CorDebugMDA? mda)
	{
		string text = "MDA";
		try
		{
			if (mda is not null)
				text = "MDA: " + mda.Name + (string.IsNullOrWhiteSpace(mda.Description) ? "" : " - " + mda.Description);
		}
		catch
		{
		}
		EmitOutput(text + "\n", DebugOutputCategory.MDA);
		ContinueAfterCallback();
	}

	private void HandleFunctionRemapOpportunity(CorDebugThread? thread, int oldILOffset)
	{
		if (_stopped)
			return;
		try
		{
			var frame = thread?.ActiveFrame;
			if (frame is CorDebugILFrame ilFrame)
			{
				ilFrame.RemapFunction(oldILOffset);
				ClearInspectionCaches();
			}
		}
		catch (Exception ex)
		{
			EmitOutput("Function remap failed: " + ex.Message + "\n", DebugOutputCategory.Debugger);
		}
		ContinueAfterCallback();
	}

	private void ContinueAfterCallback()
	{
		if (_stopped || _process is null || _processExited)
			return;
		RequestContinue();
	}

	private void ResumeProcess()
	{
		lock (_gate)
		{
			_stopped = false;
		}
		ContinueAfterCallback();
	}

	private void StopExecution(string reason, int threadId, string? text, IReadOnlyList<DebugBreakpointInfo>? hitBreakpoints,
		string? exceptionType = null, string? exceptionMessage = null)
	{
		ClearInspectionCaches();
		lock (_gate)
		{
			_stopped = true;
			_stoppedThreadId = threadId;
			_currentStopReason = reason;
			_currentStopText = text;
			_currentHitBreakpoints = hitBreakpoints;
			_currentExceptionType = exceptionType;
			_currentExceptionMessage = exceptionMessage;
		}
		UpdateSessionState("Stopped", null);
		var stopEvent = new DebugStopEvent(reason, threadId, text, hitBreakpoints, exceptionType, ExceptionMessage: exceptionMessage);
		_ = Task.Run(() =>
		{
			try { Stopped?.Invoke(this, stopEvent); } catch { }
		});
	}

	private void UpdateSessionState(string state, int? exitCode)
	{
		var session = CurrentSession;
		if (session is null)
			return;
		var updated = session with { State = state, ExitCode = exitCode ?? session.ExitCode };
		UpdateSession(updated, raiseEvent: true);
	}

	private void UpdateSession(DebugSessionInfo session, bool raiseEvent)
	{
		lock (_gate)
			_currentSession = session;
		if (raiseEvent)
		{
			_ = Task.Run(() =>
			{
				try { SessionChanged?.Invoke(this, session); } catch { }
			});
		}
	}

	private void RaiseContinued()
	{
		_ = Task.Run(() =>
		{
			try { Continued?.Invoke(this, EventArgs.Empty); } catch { }
		});
	}

	private void RaiseTerminated()
	{
		_ = Task.Run(() =>
		{
			try { Terminated?.Invoke(this, EventArgs.Empty); } catch { }
		});
	}

	private void RaiseModulesChanged()
	{
		_ = Task.Run(() =>
		{
			try { ModulesChanged?.Invoke(this, EventArgs.Empty); } catch { }
		});
	}

	private void EmitOutput(string text, DebugOutputCategory category)
	{
		if (string.IsNullOrEmpty(text))
			return;
		_ = Task.Run(() =>
		{
			try { OutputReceived?.Invoke(this, text); } catch { }
			try { OutputEntryReceived?.Invoke(this, new DebugOutputEvent(text, category)); } catch { }
		});
	}

	// -----------------------------------------------------------------
	// Modules and breakpoints
	// -----------------------------------------------------------------
	private DebuggerModuleInfo? RegisterModule(CorDebugModule module, CorDebugAppDomain? appDomain)
	{
		string path;
		try { path = module.Name ?? ""; } catch { path = ""; }
		string normalized = NormalizePath(path);
		if (!string.IsNullOrEmpty(normalized))
			_modulesByPath[normalized] = module;
		var symbols = CorDebugModuleSymbols.Load(module);
		if (!string.IsNullOrEmpty(normalized))
			_symbolsByModule[normalized] = symbols;
		try
		{
			if (!string.IsNullOrEmpty(normalized))
				_metaDataByPath[normalized] = module.GetMetaDataInterface().MetaDataImport;
		}
		catch (Exception ex)
		{
			EmitOutput("Module metadata unavailable for " + Path.GetFileName(path) + ": " + ex.Message + "\n", DebugOutputCategory.Debugger);
		}

		ulong? address = null;
		ulong? size = null;
		try { address = module.BaseAddress; } catch { }
		try { size = (ulong)module.Size; } catch { }
		bool? isDynamic = null;
		bool? isInMemory = null;
		try { isDynamic = module.IsDynamic; } catch { }
		try { isInMemory = module.IsInMemory; } catch { }
		int loadOrder;
		lock (_gate)
		{
			loadOrder = ++_nextModuleLoadOrder;
			var existing = _moduleInfos.FirstOrDefault(m => string.Equals(NormalizePath(m.Path), normalized, StringComparison.OrdinalIgnoreCase));
			if (existing is not null)
				return existing;
		}
		string id = "cordebug:" + (string.IsNullOrEmpty(normalized) ? loadOrder.ToString(CultureInfo.InvariantCulture) : normalized);
		var info = new DebuggerModuleInfo(
			id,
			Path.GetFileName(path),
			path,
			symbols.HasSymbols ? "Symbols loaded" : (symbols.Error is null ? "Symbols not loaded" : "Symbols unavailable: " + symbols.Error),
			null,
			null,
			null,
			address,
			size,
			isDynamic,
			isInMemory,
			loadOrder,
			TryGetAppDomainName(appDomain),
			TryGetProcessName(),
			TryGetProcessId(_process));
		lock (_gate)
			_moduleInfos.Add(info);
		EmitOutput($"Module loaded: {Path.GetFileName(path)}\n", DebugOutputCategory.ModuleLoad);
		if (!stringsEqual(info.Name, "ncdbhook.dll"))
		{
			try { ModuleLoaded?.Invoke(this, info); } catch { }
		}
		RaiseModulesChanged();
		return info;
	}

	private static bool stringsEqual(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

	private static bool stringsEqual(string? a, string? b, StringComparison comparison) => string.Equals(a, b, comparison);

	private void BindBreakpointsForModule(CorDebugModule module)
	{
		string modulePath = "";
		try { modulePath = module.Name; } catch { }
		string normalized = NormalizePath(modulePath);
		if (!_symbolsByModule.TryGetValue(normalized, out var symbols) || !symbols.HasSymbols)
			return;

		foreach (var state in _sourceBreakpoints)
		{
			if (state.Bound.Count > 0 || !state.Spec.Enabled)
				continue;
			var offsets = symbols.FindLineOffsets(state.FilePath, state.Line);
			if (offsets.Count == 0)
				continue;
			BindOffsets(module, symbols, offsets, state);
		}
		foreach (var state in _functionBreakpoints)
		{
			if (state.Bound.Count > 0 || !state.Spec.Enabled)
				continue;
			BindFunction(state, module, symbols);
		}
	}

	private void BindOffsets(CorDebugModule module, CorDebugModuleSymbols symbols, IReadOnlyList<(int MethodToken, int Offset)> offsets, BreakpointState state)
	{
		string modulePath = NormalizePath(module.Name);
		bool any = false;
		foreach (var (methodToken, offset) in offsets)
		{
			try
			{
				var function = module.GetFunctionFromToken(methodToken);
				var code = function.ILCode;
				if (code is null)
					continue;
				var breakpoint = code.CreateBreakpoint(offset);
				breakpoint.Activate(true);
				_activeBreakpoints.Add(breakpoint);
				state.Bound.Add(breakpoint);
				string key = BreakpointKey(modulePath, methodToken, offset);
				_breakpointBindings[key] = new BreakpointBinding(state, modulePath, methodToken, offset, FromFunction: false);
				any = true;
			}
			catch
			{
			}
		}
		if (any)
		{
			state.Verified = true;
			state.Message = null;
		}
		else if (state.Message is null)
		{
			state.Message = "Breakpoint could not be bound to IL in " + Path.GetFileName(modulePath) + ".";
		}
	}

	private void BindFunction(FunctionBreakpointState state, CorDebugModule module, CorDebugModuleSymbols symbols)
	{
		if (!state.Spec.Enabled)
		{
			state.Message = "Disabled";
			return;
		}
		string modulePath = NormalizePath(module.Name);
		var metaData = GetMetaDataForModule(modulePath);
		if (metaData is null || string.IsNullOrWhiteSpace(state.FunctionName))
			return;
		var matches = FindMethodsByFunctionName(metaData, state.FunctionName!);
		foreach (int token in matches)
		{
			try
			{
				var function = module.GetFunctionFromToken(token);
				var code = function.ILCode;
				if (code is null)
					continue;
				var breakpoint = code.CreateBreakpoint(0);
				breakpoint.Activate(true);
				_activeBreakpoints.Add(breakpoint);
				state.Bound.Add(breakpoint);
				string key = BreakpointKey(modulePath, token, 0);
				_breakpointBindings[key] = new BreakpointBinding(state, modulePath, token, 0, FromFunction: true);
				state.Verified = true;
				state.Message = null;
			}
			catch
			{
			}
		}
		if (state.Bound.Count == 0 && state.Message is null)
			state.Message = "Function breakpoint not found in loaded modules yet.";
	}

	private static string BreakpointKey(string modulePath, int token, int offset) =>
		NormalizePath(modulePath) + "|" + token.ToString("X8", CultureInfo.InvariantCulture) + "|" + offset.ToString(CultureInfo.InvariantCulture);

	public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines, CancellationToken cancellationToken = default) =>
		SetBreakpointSpecsAsync(filePath, lines.Select(line => new DapBreakpointSpec(line)).ToList(), cancellationToken);

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		var result = await SetBreakpointSpecsLocalAsync(filePath, breakpoints, cancellationToken).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishCodeBreakpointsAsync(this, filePath, breakpoints ?? Array.Empty<DapBreakpointSpec>(), cancellationToken).ConfigureAwait(false);
		return result;
	}

	private Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsLocalAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default) =>
		EngineAsync<IReadOnlyList<DebugBreakpointInfo>>(() =>
		{
			cancellationToken.ThrowIfCancellationRequested();
			string normalized = NormalizePath(filePath);
			// Remove previous source breakpoints for this file.
			var existing = _sourceBreakpoints.Where(s => string.Equals(NormalizePath(s.FilePath), normalized, StringComparison.OrdinalIgnoreCase)).ToList();
			foreach (var state in existing)
			{
				RemoveSourceBreakpointState(state);
				_sourceBreakpoints.Remove(state);
			}
			var results = new List<DebugBreakpointInfo>();
			foreach (var spec in breakpoints)
			{
				var state = new SourceBreakpointState
				{
					Id = _nextBreakpointId++,
					FilePath = normalized,
					Line = spec.Line,
					Spec = spec,
				};
				if (!spec.Enabled)
				{
					state.Message = "Disabled";
					_sourceBreakpoints.Add(state);
					results.Add(state.ToInfo());
					continue;
				}
				_sourceBreakpoints.Add(state);
				// Bind against all already loaded modules.
				foreach (var kv in _symbolsByModule)
				{
					if (!_modulesByPath.TryGetValue(kv.Key, out var module) || !kv.Value.HasSymbols)
						continue;
					var offsets = kv.Value.FindLineOffsets(state.FilePath, state.Line);
					if (offsets.Count > 0)
					{
						BindOffsets(module, kv.Value, offsets, state);
						if (state.Bound.Count > 0)
							break;
					}
				}
				results.Add(state.ToInfo());
			}
			return results;
		});

	private void RemoveSourceBreakpointState(SourceBreakpointState state)
	{
		foreach (var bp in state.Bound)
		{
			try { bp.Activate(false); } catch { }
			_activeBreakpoints.Remove(bp);
		}
		foreach (var binding in _breakpointBindings.Where(kv => ReferenceEquals(kv.Value.State, state)).Select(kv => kv.Key).ToList())
			_breakpointBindings.Remove(binding);
		state.Bound.Clear();
		state.Verified = false;
	}

	private void RemoveBreakpointBinding(BreakpointBinding binding)
	{
		foreach (var kv in _breakpointBindings.ToList())
		{
			if (!ReferenceEquals(kv.Value, binding))
				continue;
			_breakpointBindings.Remove(kv.Key);
		}
		foreach (var bp in binding.State.Bound.ToList())
		{
			try { bp.Activate(false); } catch { }
			_activeBreakpoints.Remove(bp);
			binding.State.Bound.Remove(bp);
		}
		binding.State.Verified = false;
	}

	public async Task<IReadOnlyList<DebugBreakpointInfo>> SetFunctionBreakpointsAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		var result = await SetFunctionBreakpointsLocalAsync(breakpoints, cancellationToken).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishFunctionBreakpointsAsync(this, breakpoints ?? Array.Empty<DapFunctionBreakpointSpec>(), cancellationToken).ConfigureAwait(false);
		return result;
	}

	private Task<IReadOnlyList<DebugBreakpointInfo>> SetFunctionBreakpointsLocalAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default) =>
		EngineAsync<IReadOnlyList<DebugBreakpointInfo>>(() =>
		{
			cancellationToken.ThrowIfCancellationRequested();
			foreach (var state in _functionBreakpoints)
			{
				foreach (var bp in state.Bound)
				{
					try { bp.Activate(false); } catch { }
					_activeBreakpoints.Remove(bp);
				}
				foreach (var kv in _breakpointBindings.Where(kv => ReferenceEquals(kv.Value.State, state)).ToList())
					_breakpointBindings.Remove(kv.Key);
			}
			_functionBreakpoints.Clear();
			var results = new List<DebugBreakpointInfo>();
			foreach (var spec in breakpoints)
			{
				var state = new FunctionBreakpointState
				{
					Id = _nextBreakpointId++,
					FunctionName = spec.Name,
					Spec = new DapBreakpointSpec(0, spec.Condition, spec.HitCondition, null, spec.Enabled, Labels: spec.Labels),
				};
				_functionBreakpoints.Add(state);
				if (!spec.Enabled)
				{
					state.Message = "Disabled";
					results.Add(state.ToInfo());
					continue;
				}
				foreach (var kv in _symbolsByModule)
				{
					if (!_modulesByPath.TryGetValue(kv.Key, out var module))
						continue;
					BindFunction(state, module, kv.Value);
					if (state.Bound.Count > 0)
						break;
				}
				results.Add(state.ToInfo());
			}
			return results;
		});

	public async Task SetExceptionBreakpointsAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default)
	{
		await SetExceptionBreakpointsLocalAsync(settings, cancellationToken).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishExceptionSettingsAsync(this, settings, cancellationToken).ConfigureAwait(false);
	}

	private Task SetExceptionBreakpointsLocalAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			_exceptionSettings = settings ?? new DapExceptionSettings(Array.Empty<string>());
			_exceptionConditions.Clear();
			if (_exceptionSettings.Conditions is not null)
				_exceptionConditions.AddRange(_exceptionSettings.Conditions.Where(c => c is not null));
		});

	private bool ShouldStopOnException(string? typeName, bool unhandled, string? thrownModule, bool isUserUnhandled)
	{
		return DapExceptionSettingsMatcher.ShouldBreak(_exceptionSettings, typeName, unhandled, thrownModule, exceptionDefiningModule: null, isUserUnhandled: isUserUnhandled);
	}

	public async Task SetModuleBreakpointsAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		await SetModuleBreakpointsLocalAsync(breakpoints).ConfigureAwait(false);
		if (_hub is not null)
			await _hub.PublishModuleBreakpointsAsync(this, breakpoints ?? Array.Empty<DapModuleBreakpointSpec>(), cancellationToken).ConfigureAwait(false);
	}

	private Task SetModuleBreakpointsLocalAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints) =>
		EngineAsync(() =>
		{
			lock (_gate)
			{
				_pendingModuleBreakpoints.Clear();
				if (breakpoints is not null)
					_pendingModuleBreakpoints.AddRange(breakpoints.Where(b => b is not null));
			}
			foreach (var kv in _modulesByPath)
			{
				var info = CurrentModuleInfo(kv.Key);
				if (info is not null)
					BindModuleFunctionBreakpoints(kv.Value, info);
			}
		});

	private DebuggerModuleInfo? CurrentModuleInfo(string normalizedPath)
	{
		lock (_gate)
			return _moduleInfos.FirstOrDefault(m => string.Equals(NormalizePath(m.Path), normalizedPath, StringComparison.OrdinalIgnoreCase));
	}

	private void BindModuleFunctionBreakpoints(CorDebugModule module, DebuggerModuleInfo info)
	{
		List<DapModuleBreakpointSpec> specs;
		lock (_gate)
			specs = _pendingModuleBreakpoints.ToList();
		foreach (var spec in specs.OrderBy(s => s.Order))
		{
			if (spec.Kind != DapModuleBreakpointKind.FunctionBreakpoint ||
				!DapModuleBreakpointMatcher.Matches(spec, info.Name, info.Path, info))
				continue;
			IReadOnlyList<string> names = !string.IsNullOrWhiteSpace(spec.FunctionName)
				? new[] { spec.FunctionName!.Trim() }
				: DebuggerModuleEntryResolver.ResolveFunctionNames(info.Path);
			foreach (string name in names)
			{
				if (_functionBreakpoints.Any(f => string.Equals(f.FunctionName, name, StringComparison.Ordinal) && f.Spec.Enabled && f.Verified))
					continue;
				var state = new FunctionBreakpointState
				{
					Id = _nextBreakpointId++,
					FunctionName = name,
					Spec = new DapBreakpointSpec(0, Enabled: true),
				};
				_functionBreakpoints.Add(state);
				var symbols = _symbolsByModule.TryGetValue(NormalizePath(info.Path), out var sym) ? sym : CorDebugModuleSymbols.Load(module);
				BindFunction(state, module, symbols);
				if (state.Verified)
					EmitOutput($"Module breakpoint for {info.Name}: bound function breakpoint '{name}'.\n", DebugOutputCategory.Module);
			}
		}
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
		_dispatcher.Post(() =>
		{
			foreach (var set in snapshot.CodeBreakpoints)
			{
				string normalized = NormalizePath(set.FilePath);
				var existing = _sourceBreakpoints.Where(s => string.Equals(NormalizePath(s.FilePath), normalized, StringComparison.OrdinalIgnoreCase)).ToList();
				foreach (var state in existing)
				{
					RemoveSourceBreakpointState(state);
					_sourceBreakpoints.Remove(state);
				}
				foreach (var spec in set.Breakpoints)
				{
					var state = new SourceBreakpointState
					{
						Id = _nextBreakpointId++,
						FilePath = normalized,
						Line = spec.Line,
						Spec = spec,
					};
					if (!spec.Enabled)
						state.Message = "Disabled";
					_sourceBreakpoints.Add(state);
				}
			}
			foreach (var spec in snapshot.FunctionBreakpoints)
			{
				var state = new FunctionBreakpointState
				{
					Id = _nextBreakpointId++,
					FunctionName = spec.Name,
					Spec = new DapBreakpointSpec(0, spec.Condition, spec.HitCondition, null, spec.Enabled, Labels: spec.Labels),
				};
				if (!spec.Enabled)
					state.Message = "Disabled";
				_functionBreakpoints.Add(state);
			}
			_pendingModuleBreakpoints.Clear();
			_pendingModuleBreakpoints.AddRange(snapshot.ModuleBreakpoints);
			if (snapshot.ExceptionSettings is not null)
				_exceptionSettings = snapshot.ExceptionSettings;
		});
	}

	public void AttachConfigurationHub(DebuggerConfigurationHub hub)
	{
		ArgumentNullException.ThrowIfNull(hub);
		if (_hub is not null)
			_hub.Unregister(this);
		_hub = hub;
		hub.Register(this);
	}

	public void ResetHitCounts(string? filePath = null, int? line = null)
	{
		_dispatcher.Post(() =>
		{
			foreach (var state in _sourceBreakpoints)
			{
				if (filePath is not null && !string.Equals(NormalizePath(state.FilePath), NormalizePath(filePath), StringComparison.OrdinalIgnoreCase))
					continue;
				if (line is not null && state.Line != line.Value)
					continue;
				state.HitCount = 0;
				state.LastConditionResult = null;
			}
			foreach (var state in _functionBreakpoints)
			{
				if (filePath is not null)
					continue;
				state.HitCount = 0;
				state.LastConditionResult = null;
			}
		});
	}

	// -----------------------------------------------------------------
	// Execution control
	// -----------------------------------------------------------------
	public Task StepOverAsync(CancellationToken cancellationToken = default) => StepCore(StepKind.Over, cancellationToken);
	public Task StepIntoAsync(CancellationToken cancellationToken = default) => StepCore(StepKind.Into, cancellationToken);
	public Task StepOutAsync(CancellationToken cancellationToken = default) => StepCore(StepKind.Out, cancellationToken);

	private enum StepKind { Into, Over, Out }

	private Task StepCore(StepKind kind, CancellationToken cancellationToken) =>
		EngineAsync(() =>
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (_process is null || _processExited)
				return;
			CorDebugThread? thread = GetThreadById(_stoppedThreadId) ?? _process.Threads.FirstOrDefault();
			if (thread is null)
				return;
			var stepper = thread.CreateStepper();
			try
			{
				stepper.SetJMC(_justMyCode);
				stepper.SetInterceptMask(CorDebugIntercept.INTERCEPT_NONE);
				stepper.SetUnmappedStopMask(CorDebugUnmappedStop.STOP_NONE);
				stepper.SetRangeIL(true);
				switch (kind)
				{
					case StepKind.Into: stepper.Step(true); break;
					case StepKind.Over: stepper.Step(false); break;
					case StepKind.Out: stepper.StepOut(); break;
				}
			}
			catch
			{
			}
			_activeSteppers.Add(stepper);
			ClearInspectionCaches();
			lock (_gate)
			{
				_stopped = false;
				_currentStopReason = null;
			}
			UpdateSessionState("Running", null);
			RequestContinue();
			RaiseContinued();
		});

	// -----------------------------------------------------------------
	// Threads / stack / frames
	// -----------------------------------------------------------------
	public Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default) =>
		EngineAsync<IReadOnlyList<DebugThreadInfo>>(() =>
		{
			var result = new List<DebugThreadInfo>();
			if (_process is null)
				return result;
			int pid = TryGetProcessId(_process);
			string processName = TryGetProcessName();
			string? appDomainName = TryGetAppDomainName(_appDomain);
			foreach (var thread in EnumerateThreadsSafe())
			{
				int id = 0;
				try { id = thread.Id; } catch { continue; }
				string name = ResolveThreadName(thread);
				int? managedId = TryGetManagedThreadId(thread);
				string category = ResolveThreadCategory(thread, name, id);
				string state = ResolveThreadState(thread);
				string? location = null;
				try
				{
					var activeFrame = thread.ActiveFrame;
					location = DescribeFrameLocation(activeFrame);
				}
				catch
				{
				}
				int? priority = null;
				ulong? affinity = null;
				int? suspended = null;
				try
				{
					var userState = thread.UserState;
					if (userState.HasFlag(CorDebugUserState.USER_SUSPENDED))
						suspended = 1;
				}
				catch
				{
				}
				result.Add(new DebugThreadInfo(id, name, managedId, category, state, location, processName, pid > 0 ? pid : null,
					appDomainName, priority, affinity, suspended, category));
			}
			return result;
		});

	public Task<IReadOnlyList<DebugStackFrameInfo>> GetStackTraceAsync(int threadId, CancellationToken cancellationToken = default) =>
		EngineAsync<IReadOnlyList<DebugStackFrameInfo>>(() =>
		{
			var frames = new List<DebugStackFrameInfo>();
			var thread = GetThreadById(threadId) ?? _process?.Threads.FirstOrDefault();
			if (thread is null)
				return frames;
			int fallbackThreadId = threadId;
			foreach (var chain in thread.Chains)
			{
				if (!chain.IsManaged)
					continue;
				foreach (var frame in chain.Frames)
				{
					if (frame is null)
						continue;
					var info = BuildFrameInfo(frame, out var handle);
					if (info is null)
						continue;
					handle.Thread = thread;
					handle.ThreadId = fallbackThreadId;
					_frames[info.Id] = handle;
					frames.Add(info);
				}
			}
			// Native frames can be interleaved in unmanaged chains for mixed-mode debugging; include them
			// after managed frames when present.
			if (frames.Count == 0)
			{
				foreach (var chain in thread.Chains)
				{
					foreach (var frame in chain.Frames)
					{
						var info = BuildFrameInfo(frame, out var handle);
						if (info is null)
							continue;
						handle.Thread = thread;
						handle.ThreadId = fallbackThreadId;
						_frames[info.Id] = handle;
						frames.Add(info);
					}
				}
			}
			return frames;
		});

	public Task<IReadOnlyList<DebugScopeInfo>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default) =>
		EngineAsync<IReadOnlyList<DebugScopeInfo>>(() =>
		{
			if (!_frames.TryGetValue(frameId, out var handle))
				return Array.Empty<DebugScopeInfo>();
			int localsReference = _nextVariablesReference++;
			_variableReferences[localsReference] = () => BuildLocalsList(handle);
			_variableTargets[localsReference] = handle;
			int argumentsReference = _nextVariablesReference++;
			_variableReferences[argumentsReference] = () => BuildArgumentsList(handle);
			_variableTargets[argumentsReference] = handle;
			return new[]
			{
				new DebugScopeInfo("Locals", localsReference, false),
				new DebugScopeInfo("Arguments", argumentsReference, false),
			};
		});

	public Task<IReadOnlyList<DebugVariableInfo>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default) =>
		EngineAsync<IReadOnlyList<DebugVariableInfo>>(() =>
		{
			if (_variableReferences.TryGetValue(variablesReference, out var factory))
				return factory();
			return Array.Empty<DebugVariableInfo>();
		});

	public Task<DebugEvaluateResult> EvaluateAsync(int frameId, string expression, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (!_frames.TryGetValue(frameId, out var handle))
				return new DebugEvaluateResult(false, null, null, 0, "Stack frame is no longer available.");
			if (_evaluatorLanguage is not null && !string.Equals(_evaluatorLanguage, "C#", StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(_evaluatorLanguage, "Visual Basic", StringComparison.OrdinalIgnoreCase))
				return new DebugEvaluateResult(false, null, null, 0, "Unsupported evaluator language: " + _evaluatorLanguage);
			return EvaluateForFrame(handle, expression, _evaluatorLanguage ?? "C#");
		});

	public Task<DebugEvaluateResult> EvaluateInLanguageAsync(int frameId, string expression, string language, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (!_frames.TryGetValue(frameId, out var handle))
				return new DebugEvaluateResult(false, null, null, 0, "Stack frame is no longer available.");
			return EvaluateForFrame(handle, expression, language);
		});

	public Task<bool> SetVariableAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) =>
		SetVariableWithResultAsync(variablesReference, name, value, cancellationToken).ContinueWith(t => t.Result.Success, TaskScheduler.Default);

	public Task<DebugSetVariableResult> SetVariableWithResultAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (!_variableReferences.TryGetValue(variablesReference, out _))
				return new DebugSetVariableResult(false, Error: "Variables reference is no longer valid.");
			// Resolve the variable name against the frame locals/arguments captured by the reference.
			if (!TryFindVariableValue(variablesReference, name, out var target, out string? error))
				return new DebugSetVariableResult(false, Error: error ?? "Variable not found.");
			if (!TrySetValueFromText(target!, value, out string? setError))
				return new DebugSetVariableResult(false, Error: setError);
			var formatted = FormatValueDescriptor(target!);
			return new DebugSetVariableResult(true, formatted.Value, formatted.Type);
		});

	public Task<DebugSetVariableResult> SetExpressionAsync(int frameId, string expression, string value, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (!_frames.TryGetValue(frameId, out var handle))
				return new DebugSetVariableResult(false, Error: "Stack frame is no longer available.");
			string trimmed = (expression ?? "").Trim();
			int equalsIndex = FindAssignmentEquals(trimmed);
			if (equalsIndex <= 0)
				return new DebugSetVariableResult(false, Error: "Expression is not assignable.");
			string targetName = trimmed[..equalsIndex].Trim();
			string rhs = trimmed[(equalsIndex + 1)..].Trim();
			var eval = EvaluateForFrame(handle, rhs, _evaluatorLanguage ?? "C#");
			if (!eval.Success)
				return new DebugSetVariableResult(false, Error: eval.Error);
			var target = ResolveAssignableValue(handle, targetName);
			if (target is null)
				return new DebugSetVariableResult(false, Error: "Expression is not an assignable variable or field.");
			if (TryApplyExpressionValue(target, rhs, eval, out string? error))
			{
				var formatted = FormatValueDescriptor(target);
				return new DebugSetVariableResult(true, formatted.Value, formatted.Type);
			}
			return new DebugSetVariableResult(false, Error: error ?? "Assignment failed.");
		});

	private static int FindAssignmentEquals(string text)
	{
		int depth = 0;
		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];
			if (c is '(' or '[' or '{') depth++;
			else if (c is ')' or ']' or '}') depth--;
			else if (c == '=' && depth == 0)
			{
				char prev = i > 0 ? text[i - 1] : '\0';
				char next = i + 1 < text.Length ? text[i + 1] : '\0';
				if (prev is '=' or '!' or '<' or '>' || next == '=')
					continue;
				return i;
			}
		}
		return -1;
	}

	// Placeholders implemented in CorDebugValueFormatter.cs partial.
	private partial DebugEvaluateResult EvaluateForFrame(FrameHandle? frame, string expression, string language);
	private partial List<DebugVariableInfo> BuildVariableList(FrameHandle frame);
	private partial List<DebugVariableInfo> BuildLocalsList(FrameHandle frame);
	private partial List<DebugVariableInfo> BuildArgumentsList(FrameHandle frame);
	private partial IReadOnlyList<DebugVariableInfo> BuildChildren(CorDebugValue value);
	private partial DebugVariableInfo CreateVariableInfo(string name, CorDebugValue? value);
	private partial (string Value, string Type) FormatValueDescriptor(CorDebugValue value);
	private partial bool TrySetValueFromText(CorDebugValue target, string value, out string? error);
	private partial bool TryFindVariableValue(int variablesReference, string name, out CorDebugValue? target, out string? error);
	private partial CorDebugValue? ResolveAssignableValue(FrameHandle frame, string text);
	private partial bool TryApplyExpressionValue(CorDebugValue target, string expression, DebugEvaluateResult eval, out string? error);
	private partial bool IsTruthy(DebugEvaluateResult eval);
	private partial string FormatTracepointMessage(string template, CorDebugThread? thread);
	private partial void CompletePendingFuncEval(string? error);

	// -----------------------------------------------------------------
	// Memory / disassembly / modules / SetNextStatement / EnC
	// -----------------------------------------------------------------
	public Task<DebugMemoryReadResult> ReadMemoryAsync(ulong address, int count, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (count < 0)
				return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, "Negative read size.");
			if (_process is null)
				return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, "No active debug session.");
			var buffer = Marshal.AllocHGlobal(count);
			try
			{
				var hr = _process.TryReadMemory(address, count, buffer, out int read);
				if (hr == HRESULT.S_OK)
				{
					var bytes = new byte[Math.Max(0, read)];
					if (read > 0)
						Marshal.Copy(buffer, bytes, 0, read);
					return new DebugMemoryReadResult(true, bytes, address, Source: "ICorDebug ReadMemory");
				}
			}
			catch
			{
			}
			finally
			{
				Marshal.FreeHGlobal(buffer);
			}
			int pid = TryGetProcessId(_process);
			var fallback = ProcessMemoryAccess.Read(pid, address, count);
			if (fallback.Success)
				return fallback;
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, fallback.Error ?? "Memory read failed.", Source: fallback.Source);
		});

	public Task<DebugMemoryWriteResult> WriteMemoryAsync(ulong address, byte[] bytes, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (bytes is null)
				return new DebugMemoryWriteResult(false, address, 0, "No bytes to write.");
			if (bytes.Length == 0)
				return new DebugMemoryWriteResult(true, address, 0, Source: "ICorDebug WriteMemory");
			if (_process is null)
				return new DebugMemoryWriteResult(false, address, 0, "No active debug session.");
			var buffer = Marshal.AllocHGlobal(bytes.Length);
			try
			{
				Marshal.Copy(bytes, 0, buffer, bytes.Length);
				var hr = _process.TryWriteMemory(address, bytes.Length, buffer, out int written);
				if (hr == HRESULT.S_OK)
					return new DebugMemoryWriteResult(true, address, written, Source: "ICorDebug WriteMemory");
			}
			catch
			{
			}
			finally
			{
				Marshal.FreeHGlobal(buffer);
			}
			int pid = TryGetProcessId(_process);
			var fallback = ProcessMemoryAccess.Write(pid, address, bytes);
			if (fallback.Success)
				return fallback;
			return new DebugMemoryWriteResult(false, address, 0, fallback.Error ?? "Memory write failed.", Source: fallback.Source);
		});

	public Task<DebugDisassemblyResult> DisassembleAsync(ulong address, int instructionCount = 32, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (_process is null)
				return new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(), "No active debug session.", Source: "Iced.Intel (ICorDebug memory)");
			int byteCount = Math.Clamp(instructionCount, 1, 256) * 16;
			var buffer = Marshal.AllocHGlobal(byteCount);
			try
			{
				var hr = _process.TryReadMemory(address, byteCount, buffer, out int read);
				if (hr != HRESULT.S_OK || read <= 0)
					return new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(), "ICorDebug could not read code memory.", Source: "Iced.Intel (ICorDebug memory)");
				var bytes = new byte[read];
				Marshal.Copy(buffer, bytes, 0, read);
				bool is64 = true;
				try
				{
					// PROCESSOR_ARCHITECTURE / machine type is read from the process handle when available.
					is64 = !IsWow64Process(_processHandle, out bool wow64) || !wow64;
				}
				catch
				{
				}
				return NativeDisassembler.Disassemble(bytes, address, Math.Clamp(instructionCount, 1, 256), is64, "Iced.Intel (ICorDebug memory)");
			}
			finally
			{
				Marshal.FreeHGlobal(buffer);
			}
		});

	public Task<DebugInstructionPointerResult> ResolveInstructionPointerAsync(int threadId, int frameIndex, DebugStackFrameInfo frame, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (frame.InstructionPointer is { } ip)
				return new DebugInstructionPointerResult(true, ip, "ICorDebug frame");
			if (!string.IsNullOrWhiteSpace(frame.InstructionPointerReference))
			{
				string text = frame.InstructionPointerReference!.Trim();
				if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
					text = text[2..];
				if (ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong value))
					return new DebugInstructionPointerResult(true, value, "ICorDebug frame");
			}
			var thread = GetThreadById(threadId) ?? _process?.Threads.FirstOrDefault();
			if (thread is not null)
			{
				try
				{
					var active = thread.ActiveFrame;
					if (active is not null)
					{
						var address = GetFrameInstructionPointer(active);
						if (address is { } value)
							return new DebugInstructionPointerResult(true, value, "ICorDebug frame");
					}
				}
				catch
				{
				}
			}
			return new DebugInstructionPointerResult(false, Error: "Instruction pointer is not available for this frame.");
		});

	public Task<DebugModuleRangesResult> GetModuleRangesAsync(CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			var ranges = new List<DebugModuleRangeInfo>();
			lock (_gate)
			{
				foreach (var module in _moduleInfos)
				{
					if (module.Address is { } address && module.Size is { } size && size > 0)
						ranges.Add(new DebugModuleRangeInfo(address, size, module.Path));
				}
			}
			return new DebugModuleRangesResult(true, ranges, null);
		});

	public Task<DebugGotoTargetsResult> GotoTargetsAsync(string filePath, int line, int? column = null, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			var targets = new List<DebugGotoTargetInfo>();
			string normalized = NormalizePath(filePath);
			int targetId = 1;
			foreach (var kv in _symbolsByModule)
			{
				if (!_modulesByPath.TryGetValue(kv.Key, out var module) || !kv.Value.HasSymbols)
					continue;
				var points = kv.Value.FindAllLineOffsets(normalized, line);
				foreach (var point in points)
				{
					targets.Add(new DebugGotoTargetInfo(targetId++, Path.GetFileName(kv.Key) + ":" + line, point.DocumentPath, line, column ?? 1));
				}
			}
			return new DebugGotoTargetsResult(targets.Count > 0, targets, targets.Count == 0 ? "No loaded module maps that source line." : null);
		});

	public Task<DebugSetNextStatementResult> SetNextStatementAsync(int threadId, string filePath, int line, int? column = null, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			var thread = GetThreadById(threadId) ?? _process?.Threads.FirstOrDefault();
			if (thread is null)
				return new DebugSetNextStatementResult(false, Error: "Thread is not available.");
			CorDebugFrame? activeFrame = null;
			try { activeFrame = thread.ActiveFrame; } catch { }
			if (activeFrame is not CorDebugILFrame ilFrame)
				return new DebugSetNextStatementResult(false, Error: "Active frame has no IL code.");
			int token;
			try { token = ilFrame.FunctionToken; } catch (Exception ex) { return new DebugSetNextStatementResult(false, Error: ex.Message); }
			CorDebugModule? module = null;
			try { module = ilFrame.Function.Module; } catch { }
			if (module is null)
				return new DebugSetNextStatementResult(false, Error: "Active frame module is unavailable.");
			string modulePath = NormalizePath(module.Name);
			if (!_symbolsByModule.TryGetValue(modulePath, out var symbols) || !symbols.HasSymbols)
				return new DebugSetNextStatementResult(false, Error: "No symbols are loaded for " + Path.GetFileName(modulePath) + ".");
			var offsets = symbols.FindLineOffsets(filePath, line);
			int? chosen = offsets.Where(o => o.MethodToken == token).Select(o => (int?)o.Offset).FirstOrDefault();
			if (chosen is null)
				return new DebugSetNextStatementResult(false, Error: "The requested line is not inside the active method; use Set Next Statement inside the same method.");
			try
			{
				ilFrame.SetIP(chosen.Value);
				ClearInspectionCaches();
				return new DebugSetNextStatementResult(true, TargetId: chosen, Moved: true);
			}
			catch (Exception ex)
			{
				return new DebugSetNextStatementResult(false, Error: ex.Message);
			}
		});

	public Task<DebugEngineOperationResult> UnwindToFrameAsync(int threadId, int frameId, CancellationToken cancellationToken = default) =>
		Task.FromResult(new DebugEngineOperationResult(false, false, "ICorDebug does not expose unwinding to an arbitrary frame."));

	private void RemapActiveFramesForModule(string normalizedModulePath, int methodToken)
	{
		try
		{
			foreach (var thread in EnumerateThreadsSafe())
			{
				CorDebugFrame? active = null;
				try { active = thread.ActiveFrame; } catch { }
				if (active is not CorDebugILFrame ilFrame)
					continue;
				try
				{
					var module = ilFrame.Function.Module;
					if (!string.Equals(NormalizePath(module.Name), normalizedModulePath, StringComparison.OrdinalIgnoreCase))
						continue;
					if (methodToken != 0 && ilFrame.Function.Token != methodToken)
						continue;
					int offset = ilFrame.IP.pnOffset;
					ilFrame.RemapFunction(offset);
				}
				catch
				{
					// A frame not currently at a remappable sequence point is remapped by the runtime's
					// FunctionRemapOpportunity callback when execution reaches the next sequence point.
				}
			}
		}
		catch
		{
		}
	}

	public Task<DebugEngineOperationResult> ReloadAllMethodBodiesAsync(string? modulePath = null, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (_process is null || _processExited)
				return new DebugEngineOperationResult(false, true, "No active debug session.");
			int refreshed = 0;
			foreach (var kv in _symbolsByModule.ToList())
			{
				if (!string.IsNullOrWhiteSpace(modulePath) &&
					!string.Equals(NormalizePath(kv.Key), NormalizePath(modulePath), StringComparison.OrdinalIgnoreCase))
					continue;
				var symbols = CorDebugModuleSymbols.Load(_modulesByPath[kv.Key]);
				_symbolsByModule[kv.Key] = symbols;
				refreshed++;
			}
			if (refreshed == 0)
				return new DebugEngineOperationResult(false, true, "No loaded module matched for Reload All Method Bodies.");
			ClearInspectionCaches();
			foreach (var state in _sourceBreakpoints)
			{
				foreach (var bp in state.Bound)
				{
					try { bp.Activate(false); } catch { }
					_activeBreakpoints.Remove(bp);
				}
				if (!state.Spec.Enabled)
					continue;
				state.Bound.Clear();
				state.Verified = false;
				state.Message = null;
			}
			foreach (var state in _functionBreakpoints)
			{
				foreach (var bp in state.Bound)
				{
					try { bp.Activate(false); } catch { }
					_activeBreakpoints.Remove(bp);
				}
				if (!state.Spec.Enabled)
					continue;
				state.Bound.Clear();
				state.Verified = false;
				state.Message = null;
			}
			_breakpointBindings.Clear();
			foreach (var module in _modulesByPath.Values)
				BindBreakpointsForModule(module);
			return new DebugEngineOperationResult(true, true, null);
		});

	public Task<DebugEngineOperationResult> ApplyEditAndContinueAsync(IReadOnlyList<DebugManagedEdit> edits, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			if (edits is null || edits.Count == 0)
				return new DebugEngineOperationResult(false, false, "No edits were provided.");
			int applied = 0;
			foreach (var edit in edits)
			{
				if (string.IsNullOrWhiteSpace(edit.Module) || edit.MetadataDelta is null || edit.IlDelta is null)
					return new DebugEngineOperationResult(false, false, "Edit-and-Continue requires module metadata and IL deltas.");
				string path = NormalizePath(edit.Module!);
				if (!_modulesByPath.TryGetValue(path, out var module))
					return new DebugEngineOperationResult(false, false, "Module is not loaded: " + edit.Module);
				nint metadataPtr = 0;
				nint ilPtr = 0;
				try
				{
					metadataPtr = Marshal.AllocHGlobal(edit.MetadataDelta.Length);
					ilPtr = Marshal.AllocHGlobal(edit.IlDelta.Length);
					Marshal.Copy(edit.MetadataDelta, 0, metadataPtr, edit.MetadataDelta.Length);
					Marshal.Copy(edit.IlDelta, 0, ilPtr, edit.IlDelta.Length);
					var hr = module.TryApplyChanges(edit.MetadataDelta.Length, metadataPtr, edit.IlDelta.Length, ilPtr);
					if (hr != HRESULT.S_OK)
						return new DebugEngineOperationResult(false, true, "ICorDebugModule2::ApplyChanges failed: " + hr);
					if (_symbolsByModule.TryGetValue(path, out var symbols))
						symbols.ApplyDelta(edit.PdbDelta, edit.LineUpdates);
					ClearInspectionCaches();
					RemapActiveFramesForModule(path, edit.MethodToken);
					applied++;
				}
				catch (Exception ex)
				{
					return new DebugEngineOperationResult(false, true, ex.Message);
				}
				finally
				{
					if (metadataPtr != 0) Marshal.FreeHGlobal(metadataPtr);
					if (ilPtr != 0) Marshal.FreeHGlobal(ilPtr);
				}
			}
			return new DebugEngineOperationResult(applied > 0, true, null);
		});

	public Task<DebugThreadFreezeResult> FreezeThreadAsync(int threadId, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			var thread = GetThreadById(threadId);
			if (thread is null)
				return DebugThreadFreezeResult.Failed("Thread is not available.");
			try
			{
				thread.DebugState = CorDebugThreadState.THREAD_SUSPEND;
				return DebugThreadFreezeResult.Ok();
			}
			catch (Exception ex)
			{
				return DebugThreadFreezeResult.Failed(ex.Message);
			}
		});

	public Task<DebugThreadFreezeResult> ThawThreadAsync(int threadId, CancellationToken cancellationToken = default) =>
		EngineAsync(() =>
		{
			var thread = GetThreadById(threadId);
			if (thread is null)
				return DebugThreadFreezeResult.Failed("Thread is not available.");
			try
			{
				thread.DebugState = CorDebugThreadState.THREAD_RUN;
				return DebugThreadFreezeResult.Ok();
			}
			catch (Exception ex)
			{
				return DebugThreadFreezeResult.Failed(ex.Message);
			}
		});

	// Helper methods used by other partial file live in CorDebugValueFormatter.cs.

	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;
		_hub?.Unregister(this);
		try
		{
			_dispatcher.Post(() =>
			{
				TerminateProcessIfAlive();
				closeOutputPumps();
				try { _callback = null; } catch { }
				try { _corDebug?.Terminate(); } catch { }
				_corDebug = null;
			});
		}
		catch
		{
		}
		_pumpStop.Set();
		_continueSignal.Set();
		_dispatcher.Dispose();
		try { _pumpThread?.Join(TimeSpan.FromSeconds(2)); } catch { }
	}

	// -----------------------------------------------------------------
	// State classes and small helpers
	// -----------------------------------------------------------------
	private abstract class BreakpointState
	{
		public int Id;
		public DapBreakpointSpec Spec = new(0);
		public bool Verified;
		public string? Message;
		public int HitCount;
		public string? LastConditionResult;
		public readonly List<CorDebugFunctionBreakpoint> Bound = new();
		public abstract string DisplayName { get; }
		public abstract DebugBreakpointInfo ToInfo();
		public abstract DebugBreakpointInfo ToFunctionInfo();
	}

	private sealed class SourceBreakpointState : BreakpointState
	{
		public string FilePath = "";
		public int Line;
		public override string DisplayName => Path.GetFileName(FilePath) + ":" + Line;
		public override DebugBreakpointInfo ToInfo() => new(Id, FilePath, Line, Verified, Message);
		public override DebugBreakpointInfo ToFunctionInfo() => ToInfo();
	}

	private sealed class FunctionBreakpointState : BreakpointState
	{
		public string FunctionName = "";
		public override string DisplayName => FunctionName;
		public override DebugBreakpointInfo ToInfo() => new(Id, "", 0, Verified, Message);
		public override DebugBreakpointInfo ToFunctionInfo() => ToInfo();
	}

	private sealed class BreakpointBinding
	{
		public BreakpointState State { get; }
		public string ModulePath { get; }
		public int Token { get; }
		public int Offset { get; }
		public bool FromFunction { get; }

		public BreakpointBinding(BreakpointState state, string modulePath, int token, int offset, bool FromFunction)
		{
			State = state;
			ModulePath = modulePath;
			Token = token;
			Offset = offset;
			this.FromFunction = FromFunction;
		}
	}

	private sealed partial class FrameHandle
	{
		public int ThreadId;
		public CorDebugThread? Thread;
		public CorDebugFrame? Frame;
		public CorDebugILFrame? ILFrame;
		public string? SourcePath;
		public int Line;
		public int Column;
		public int ModuleToken;
		public string? ModulePath;
	}

	private string BreakpointKeyForDisplay(string modulePath, int token, int offset) => BreakpointKey(modulePath, token, offset);


	private List<int> FindMethodsByFunctionName(MetaDataImport metaData, string functionName)
	{
		var results = new List<int>();
		string typePart = "";
		string methodPart = functionName.Trim();
		int separator = methodPart.LastIndexOf("::", StringComparison.Ordinal);
		if (separator >= 0)
		{
			typePart = methodPart[..separator].Trim();
			methodPart = methodPart[(separator + 2)..].Trim();
		}
		else
		{
			int dot = methodPart.LastIndexOf('.');
			if (dot > 0)
			{
				typePart = methodPart[..dot].Trim();
				methodPart = methodPart[(dot + 1)..].Trim();
			}
		}
		int paren = methodPart.IndexOf('(');
		if (paren >= 0)
			methodPart = methodPart[..paren].Trim();
		nint typeEnum = 0;
		var typeBuffer = new mdTypeDef[128];
		while (true)
		{
			int typeCount;
			try { typeCount = metaData.EnumTypeDefs(ref typeEnum, typeBuffer); } catch { break; }
			for (int i = 0; i < typeCount; i++)
			{
				string typeName = "";
				try { typeName = metaData.GetTypeDefProps(typeBuffer[i]).szTypeDef; } catch { }
				if (!string.IsNullOrEmpty(typePart))
				{
					string simpleType = typePart;
					int dot = simpleType.LastIndexOf('.');
					if (dot >= 0) simpleType = simpleType[(dot + 1)..];
					if (!string.Equals(typeName, typePart, StringComparison.Ordinal) &&
						!string.Equals(typeName, simpleType, StringComparison.Ordinal) &&
						!typeName.EndsWith("." + typePart, StringComparison.Ordinal))
						continue;
				}
				nint methodEnum = 0;
				var methodBuffer = new mdMethodDef[128];
				while (true)
				{
					int methodCount;
					try { methodCount = metaData.EnumMethods(ref methodEnum, typeBuffer[i], methodBuffer); } catch { break; }
					for (int j = 0; j < methodCount; j++)
					{
						try
						{
							var props = metaData.GetMethodProps(methodBuffer[j]);
							if (string.Equals(props.szMethod, methodPart, StringComparison.Ordinal))
								results.Add((int)methodBuffer[j]);
						}
						catch
						{
						}
					}
					if (methodCount < methodBuffer.Length)
						break;
				}
			}
			if (typeCount < typeBuffer.Length)
				break;
		}
		return results;
	}

	private static bool HitConditionMatches(string hitCondition, int hitCount, out string? error)
	{
		error = null;
		string text = hitCondition.Trim();
		if (text.Length == 0)
			return true;
		try
		{
			if (text.StartsWith("%", StringComparison.Ordinal))
			{
				int mod = int.Parse(text[1..].Trim(), CultureInfo.InvariantCulture);
				return mod > 0 && hitCount % mod == 0;
			}
			if (text.StartsWith(">=", StringComparison.Ordinal))
				return hitCount >= int.Parse(text[2..].Trim(), CultureInfo.InvariantCulture);
			if (text.StartsWith("<=", StringComparison.Ordinal))
				return hitCount <= int.Parse(text[2..].Trim(), CultureInfo.InvariantCulture);
			if (text.StartsWith("==", StringComparison.Ordinal))
				return hitCount == int.Parse(text[2..].Trim(), CultureInfo.InvariantCulture);
			if (text.StartsWith("=", StringComparison.Ordinal))
				return hitCount == int.Parse(text[1..].Trim(), CultureInfo.InvariantCulture);
			if (text.StartsWith(">", StringComparison.Ordinal))
				return hitCount > int.Parse(text[1..].Trim(), CultureInfo.InvariantCulture);
			if (text.StartsWith("<", StringComparison.Ordinal))
				return hitCount < int.Parse(text[1..].Trim(), CultureInfo.InvariantCulture);
			return hitCount == int.Parse(text, CultureInfo.InvariantCulture);
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	private static string QuoteArgument(string argument)
	{
		if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
			return argument;
		var sb = new StringBuilder("\"");
		int backslashes = 0;
		foreach (char c in argument)
		{
			if (c == '\\')
			{
				backslashes++;
				continue;
			}
			if (c == '"')
			{
				sb.Append('\\', backslashes * 2 + 1);
				sb.Append('"');
				backslashes = 0;
				continue;
			}
			if (backslashes > 0)
			{
				sb.Append('\\', backslashes);
				backslashes = 0;
			}
			sb.Append(c);
		}
		if (backslashes > 0)
			sb.Append('\\', backslashes * 2);
		sb.Append('"');
		return sb.ToString();
	}

	private static string BuildEnvironmentBlock(IReadOnlyDictionary<string, string> overrides)
	{
		var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
		{
			if (entry.Key is string key && entry.Value is string value && !string.IsNullOrEmpty(key))
				variables[key] = value;
		}
		foreach (var pair in overrides)
		{
			if (string.IsNullOrEmpty(pair.Key))
				continue;
			variables[pair.Key] = pair.Value ?? "";
		}
		var sb = new StringBuilder();
		foreach (var pair in variables)
			sb.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
		sb.Append('\0');
		return sb.ToString();
	}

	private static bool TryCreateRedirectedPipes(ref STARTUPINFOW startupInfo, out nint stdoutRead, out nint stderrRead, out nint stdinRead, out nint stdinWrite,
		out IntPtr stdoutWrite, out IntPtr stderrWrite)
	{
		stdoutRead = stderrRead = stdinRead = stdinWrite = 0;
		stdoutWrite = stderrWrite = IntPtr.Zero;
		if (!CreatePipeSafe(out stdoutRead, out stdoutWrite) || !CreatePipeSafe(out stderrRead, out stderrWrite) ||
			!CreatePipeSafe(out stdinRead, out stdinWrite))
		{
			CloseHandle(stdoutRead);
			CloseHandle(stderrRead);
			CloseHandle(stdoutWrite);
			CloseHandle(stderrWrite);
			CloseHandle(stdinRead);
			CloseHandle(stdinWrite);
			return false;
		}
		SetHandleInformation(stdoutRead, HANDLE_FLAG_INHERIT, 0);
		SetHandleInformation(stderrRead, HANDLE_FLAG_INHERIT, 0);
		SetHandleInformation(stdinWrite, HANDLE_FLAG_INHERIT, 0);
		SetHandleInformation(stdoutWrite, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT);
		SetHandleInformation(stderrWrite, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT);
		SetHandleInformation(stdinRead, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT);
		startupInfo.dwFlags = STARTF.STARTF_USESTDHANDLES;
		startupInfo.hStdInput = stdinRead;
		startupInfo.hStdOutput = stdoutWrite;
		startupInfo.hStdError = stderrWrite;
		return true;
	}

	private Task StartOutputPump(Stream stream, DebugOutputCategory category) =>
		Task.Run(async () =>
		{
			var buffer = new byte[4096];
			var decoder = Encoding.UTF8.GetDecoder();
			var chars = new char[4096 + 4];
			try
			{
				while (true)
				{
					int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
					if (read <= 0)
						break;
					int charCount = decoder.GetChars(buffer, 0, read, chars, 0);
					if (charCount > 0)
						EmitOutput(new string(chars, 0, charCount), category);
				}
			}
			catch
			{
			}
		});

	// -----------------------------------------------------------------
	// ICorDebug query helpers
	// -----------------------------------------------------------------
	private IEnumerable<CorDebugThread> EnumerateThreadsSafe()
	{
		if (_process is null)
			yield break;
		CorDebugThread[] threads;
		try { threads = _process.Threads; } catch { yield break; }
		foreach (var thread in threads)
		{
			if (thread is not null)
				yield return thread;
		}
	}

	private CorDebugThread? GetThreadById(int threadId)
	{
		if (_process is null)
			return null;
		try
		{
			foreach (var thread in _process.Threads)
			{
				try
				{
					if (thread.Id == threadId)
						return thread;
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

	private static CorDebugAppDomain? TryFirstAppDomain(CorDebugProcess process)
	{
		try { return process.AppDomains.FirstOrDefault(); } catch { return null; }
	}

	private static int TryGetProcessId(CorDebugProcess? process)
	{
		if (process is null)
			return 0;
		try { return process.Id; } catch { return 0; }
	}

	private string TryGetProcessName()
	{
		try
		{
			int pid = TryGetProcessId(_process);
			if (pid > 0)
			{
				using var proc = Process.GetProcessById(pid);
				return proc.ProcessName;
			}
		}
		catch
		{
		}
		string? path = CurrentSession?.FilePath;
		if (!string.IsNullOrWhiteSpace(path))
			return Path.GetFileNameWithoutExtension(path);
		return "";
	}

	private static string? TryGetAppDomainName(CorDebugAppDomain? appDomain)
	{
		if (appDomain is null)
			return null;
		try { return appDomain.Name; } catch { return null; }
	}

	private string ResolveThreadName(CorDebugThread thread)
	{
		int id = 0;
		try { id = thread.Id; } catch { }
		if (_threadNames.TryGetValue(id, out var cached))
			return cached;
		string? managedName = TryGetManagedThreadName(thread);
		string name = string.IsNullOrWhiteSpace(managedName) ? "Thread " + id : managedName!;
		_threadNames[id] = name;
		return name;
	}

	private string ResolveThreadCategory(CorDebugThread thread, string name, int id)
	{
		try
		{
			var state = thread.UserState;
			if (state.HasFlag(CorDebugUserState.USER_THREADPOOL))
				return "ThreadPool";
			if (state.HasFlag(CorDebugUserState.USER_BACKGROUND))
				return "Background";
		}
		catch
		{
		}
		if (name.Contains("Main", StringComparison.OrdinalIgnoreCase))
			return "Main";
		if (name.Contains("Finalizer", StringComparison.OrdinalIgnoreCase))
			return "Finalizer";
		if (name.Contains("GC", StringComparison.OrdinalIgnoreCase))
			return "GC";
		if (id == _stoppedThreadId && !_stopped)
			return "Main";
		return "Worker";
	}

	private string ResolveThreadState(CorDebugThread thread)
	{
		try
		{
			var state = thread.UserState;
			if (state.HasFlag(CorDebugUserState.USER_UNSTARTED))
				return "Unstarted";
			if (state.HasFlag(CorDebugUserState.USER_SUSPENDED) || state.HasFlag(CorDebugUserState.USER_SUSPEND_REQUESTED))
				return "Suspended";
			if (state.HasFlag(CorDebugUserState.USER_WAIT_SLEEP_JOIN))
				return "WaitSleepJoin";
			if (state.HasFlag(CorDebugUserState.USER_STOPPED) || state.HasFlag(CorDebugUserState.USER_STOP_REQUESTED))
				return "Stopped";
			return "Running";
		}
		catch
		{
			return "Unknown";
		}
	}

	private int? TryGetManagedThreadId(CorDebugThread thread)
	{
		try
		{
			// System.Threading.Thread.ManagedThreadId reads the internal field; look it up through metadata.
			var obj = thread.Object;
			if (obj is CorDebugReferenceValue reference)
			{
				if (reference.IsNull)
					return null;
				var deref = reference.Dereference();
				if (deref is CorDebugObjectValue objectValue)
				{
					var classInfo = objectValue.Class;
					var metaData = classInfo.Module.GetMetaDataInterface().MetaDataImport;
					var field = FindFieldInHierarchy(metaData, classInfo.Token, "ManagedThreadId");
					if (field is null)
						field = FindFieldInHierarchy(metaData, classInfo.Token, "_managedThreadId");
					if (field is { } f)
					{
						var value = objectValue.GetFieldValue(classInfo.Raw, f.FieldDef);
						if (TryReadInteger(value, out long number))
							return (int)number;
					}
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private string? TryGetManagedThreadName(CorDebugThread thread)
	{
		try
		{
			var obj = thread.Object;
			if (obj is CorDebugReferenceValue reference && !reference.IsNull)
			{
				var deref = reference.Dereference();
				if (deref is CorDebugObjectValue objectValue)
				{
					var classInfo = objectValue.Class;
					var metaData = classInfo.Module.GetMetaDataInterface().MetaDataImport;
					var field = FindFieldInHierarchy(metaData, classInfo.Token, "_name");
					if (field is { } f)
					{
						var value = objectValue.GetFieldValue(classInfo.Raw, f.FieldDef);
						if (value is CorDebugReferenceValue stringRef && !stringRef.IsNull)
						{
							var stringValue = stringRef.Dereference() as CorDebugStringValue;
							if (stringValue is not null)
								return stringValue.GetString(stringValue.Length);
						}
					}
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private (int Field, mdFieldDef FieldDef)? FindFieldInHierarchy(MetaDataImport metaData, mdTypeDef typeToken, string name)
	{
		return FindFieldInHierarchyCore(metaData, typeToken, name, 0);
	}

	private (int Field, mdFieldDef FieldDef)? FindFieldInHierarchyCore(MetaDataImport metaData, mdTypeDef typeToken, string name, int depth)
	{
		if (depth > 32)
			return null;
		mdFieldDef[] fields;
		try
		{
			nint enumHandle = 0;
			var list = new List<mdFieldDef>();
			var buffer = new mdFieldDef[128];
			while (true)
			{
				int count = metaData.EnumFields(ref enumHandle, typeToken, buffer);
				for (int i = 0; i < count; i++)
					list.Add(buffer[i]);
				if (count < buffer.Length)
					break;
			}
			fields = list.ToArray();
		}
		catch
		{
			return null;
		}
		foreach (var field in fields)
		{
			try
			{
				var props = metaData.GetFieldProps(field);
				if (string.Equals(props.szField, name, StringComparison.Ordinal))
					return (field, field);
			}
			catch
			{
			}
		}
		try
		{
			var typeProps = metaData.GetTypeDefProps(typeToken);
			if (typeProps.ptkExtends.Value != 0)
			{
				// Base types from another module are not resolvable via this module's import; stop at the module boundary.
				if (typeProps.ptkExtends.Type == CorTokenType.mdtTypeDef)
					return FindFieldInHierarchyCore(metaData, new mdTypeDef(typeProps.ptkExtends.Value), name, depth + 1);
			}
		}
		catch
		{
		}
		return null;
	}

	private bool TryDescribeCurrentException(CorDebugThread? thread, out string? typeName, out string? message)
	{
		typeName = null;
		message = null;
		if (thread is null)
			return false;
		try
		{
			var exception = thread.CurrentException;
			if (exception is null)
				return false;
			var formatted = FormatValueDescriptor(exception);
			typeName = formatted.Type;
			message = formatted.Value;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private MetaDataImport? GetMetaDataForModule(string normalizedModulePath)
	{
		if (_metaDataByPath.TryGetValue(normalizedModulePath, out var metaData))
			return metaData;
		if (_modulesByPath.TryGetValue(normalizedModulePath, out var module))
		{
			try
			{
				metaData = module.GetMetaDataInterface().MetaDataImport;
				_metaDataByPath[normalizedModulePath] = metaData;
				return metaData;
			}
			catch
			{
			}
		}
		return null;
	}

	private string? DescribeFrameLocation(CorDebugFrame? frame)
	{
		if (frame is null)
			return null;
		try
		{
			string moduleName = "";
			int token = 0;
			try
			{
				var fn = frame.Function;
				moduleName = fn.Module.Name;
				token = fn.Token;
			}
			catch
			{
			}
			string? file = null;
			int line = 0;
			int column = 0;
			if (frame is CorDebugILFrame ilFrame)
			{
				try
				{
					var ip = ilFrame.IP;
					int offset = ip.pnOffset;
					if (_symbolsByModule.TryGetValue(NormalizePath(moduleName), out var symbols) &&
						symbols.TryGetSourceLocation(token, offset, out var doc, out line, out column))
						file = doc;
				}
				catch
				{
				}
			}
			string functionName = GetFunctionDisplayName(frame);
			if (!string.IsNullOrWhiteSpace(file))
				return Path.GetFileName(file!) + ":" + line + " " + functionName;
			return functionName;
		}
		catch
		{
			return null;
		}
	}

	private string GetFunctionDisplayName(CorDebugFrame frame)
	{
		try
		{
			var fn = frame.Function;
			var metaData = GetMetaDataForModule(NormalizePath(fn.Module.Name));
			if (metaData is not null)
			{
				var props = metaData.GetMethodProps(fn.Token);
				string typeName = TryGetTypeName(metaData, props.pClass);
				return string.IsNullOrEmpty(typeName) ? props.szMethod : typeName + "." + props.szMethod;
			}
		}
		catch
		{
		}
		return "0x" + ((int)frame.FunctionToken).ToString("X8", CultureInfo.InvariantCulture);
	}

	private string TryGetTypeName(MetaDataImport metaData, mdTypeDef token)
	{
		try
		{
			var props = metaData.GetTypeDefProps(token);
			return props.szTypeDef;
		}
		catch
		{
			return "";
		}
	}

	private DebugStackFrameInfo? BuildFrameInfo(CorDebugFrame frame, out FrameHandle handle)
	{
		handle = new FrameHandle { Frame = frame };
		try
		{
			var fn = frame.Function;
			int token = fn.Token;
			var module = fn.Module;
			string modulePath = module.Name;
			handle.ModulePath = NormalizePath(modulePath);
			handle.ModuleToken = token;
			string functionName = GetFunctionDisplayName(frame);
			string? sourcePath = null;
			int line = 0;
			int column = 0;
			int? ilOffset = null;
			if (frame is CorDebugILFrame ilFrame)
			{
				handle.ILFrame = ilFrame;
				ilOffset = ilFrame.IP.pnOffset;
				if (_symbolsByModule.TryGetValue(handle.ModulePath!, out var symbols) &&
					symbols.TryGetSourceLocation(token, ilOffset.Value, out var doc, out line, out column))
				{
					sourcePath = doc;
					handle.SourcePath = doc;
					handle.Line = line;
					handle.Column = column;
				}
			}
			ulong? instructionPointer = GetFrameInstructionPointer(frame);
			int? functionOffset = ilOffset;
			if (frame is CorDebugNativeFrame nativeFrame)
			{
				try { functionOffset = nativeFrame.IP; } catch { }
			}
			int id = _nextFrameId++;
			string moduleFileName = Path.GetFileName(modulePath);
			var info = new DebugStackFrameInfo(id, functionName, sourcePath, line, column, moduleFileName, IsOptimized: false,
				InstructionPointerReference: instructionPointer is { } ip ? "0x" + ip.ToString("X", CultureInfo.InvariantCulture) : null,
				ModuleId: "cordebug:" + modulePath, FunctionOffset: functionOffset, InstructionPointer: instructionPointer);
			return info;
		}
		catch
		{
			return null;
		}
	}

	private ulong? GetFrameInstructionPointer(CorDebugFrame frame)
	{
		try
		{
			if (frame is CorDebugNativeFrame nativeFrame)
			{
				var code = nativeFrame.Code;
				if (code is not null)
					return (ulong)code.Address + (ulong)nativeFrame.IP;
			}
			if (frame is CorDebugILFrame ilFrame)
			{
				var code = ilFrame.Code;
				if (code is not null)
				{
					try
					{
						var native = ilFrame.Function.NativeCode;
						if (native is not null)
							return (ulong)native.Address;
					}
					catch
					{
					}
					try { return (ulong)code.Address; } catch { }
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private CorDebugFrame? TryGetTopFrame(CorDebugThread? thread)
	{
		if (thread is null)
			return null;
		try
		{
			return thread.ActiveFrame;
		}
		catch
		{
			return null;
		}
	}

	private readonly record struct VariableDescriptor(string Value, string Type);

	private static string NormalizePath(string path) => CorDebugModuleSymbols.NormalizePath(path);

	// -----------------------------------------------------------------
	// Native process / pipe helpers
	// -----------------------------------------------------------------
	private const uint HANDLE_FLAG_INHERIT = 1;

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, IntPtr lpPipeAttributes, int nSize);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool CloseHandle(IntPtr hObject);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool IsWow64Process(IntPtr hProcess, out bool Wow64Process);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

	private static bool CreatePipeSafe(out nint readHandle, out IntPtr writeHandle)
	{
		if (CreatePipe(out IntPtr read, out IntPtr write, IntPtr.Zero, 0))
		{
			readHandle = read;
			writeHandle = write;
			return true;
		}
		readHandle = 0;
		writeHandle = IntPtr.Zero;
		return false;
	}

}
#endif
