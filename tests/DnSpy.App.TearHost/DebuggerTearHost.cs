using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Extensions;

namespace DnSpy.App.TearHost;

/// <summary>Debugger session/breakpoint/memory state host for the Tear debugger model.</summary>
internal static class DebuggerTearHost
{
	private static DebuggerWindowViewModel? _vm;
	private static MainWindowViewModel? _main;
	private static string? _profile;
	private static FakeDebuggerExtension? _extension;
	private static string _exportedXml = "";

	public static JsonObject Handle(JsonObject request)
	{
		string op = request["op"]?.GetValue<string>() ?? "";
		switch (op)
		{
			case "dbgReset":
				Reset();
				return new JsonObject { ["ok"] = true };
			case "dbgLaunch":
				Launch();
				return Snapshot();
			case "dbgReadMemory":
				ReadMemory((ulong)request["address"]!.GetValue<long>(), request["count"]!.GetValue<int>());
				return Snapshot();
			case "dbgShowMemory":
				ShowMemory(request["index"]!.GetValue<int>(), (ulong)request["address"]!.GetValue<long>(), request["count"]!.GetValue<int>());
				return Snapshot();
			case "dbgSelectMemory":
				Ensure();
				_vm!.ActiveMemoryIndex = Math.Clamp(request["index"]!.GetValue<int>(), 0, Math.Max(0, _vm.MemoryWindows.Count - 1));
				Pump();
				return Snapshot();
			case "dbgEditMemory": {
				if (_vm!.MemoryDocument is null)
				{
					var empty = Snapshot();
					empty["changed"] = false;
					return empty;
				}
				int before = ActiveService().Writes.Count;
				bool changed = _vm.MemoryDocument.SetByte(request["offset"]!.GetValue<long>(), (byte)request["value"]!.GetValue<int>());
				if (changed)
					WaitUntil(() => ActiveService().Writes.Count > before || _vm.MemoryIsLocalOnly);
				var snap = Snapshot();
				snap["changed"] = changed;
				snap["writesBefore"] = before;
				return snap;
			}
			case "dbgAddBreakpoint":
				AddBreakpoint(request["file"]!.GetValue<string>(), request["line"]!.GetValue<int>());
				return Snapshot();
			case "dbgSetSearch":
				Ensure();
				_vm!.BreakpointSearchText = request["text"]?.GetValue<string>() ?? "";
				Pump();
				return Snapshot();
			case "dbgToggleMatching":
				WaitTask(_vm!.ToggleMatchingBreakpointsAsync());
				return Snapshot();
			case "dbgRemoveMatching":
				WaitTask(_vm!.RemoveMatchingBreakpointsAsync());
				return Snapshot();
			case "dbgSelectBreakpoint": {
				Ensure();
				string file = request["file"]!.GetValue<string>();
				int line = request["line"]!.GetValue<int>();
				var bp = _vm!.FindBreakpoint(file, line);
				_vm.SelectedBreakpoint = bp;
				_vm.SetSelectedBreakpoints(bp is null ? Array.Empty<BreakpointItemViewModel>() : new[] { bp });
				Pump();
				return Snapshot();
			}
			case "dbgExportSelected":
				Ensure();
				_exportedXml = _vm!.ExportSelectedBreakpointsXml();
				return Snapshot();
			case "dbgReimportSelected": {
				if (!string.IsNullOrWhiteSpace(_exportedXml))
				{
					var result = WaitTask(_vm!.ImportBreakpointsXmlAsync(_exportedXml));
					var imported = Snapshot();
					imported["importedCount"] = result.ImportedCount;
					return imported;
				}
				return Snapshot();
			}
			case "dbgSelectProcess":
				Ensure();
				int index = request["index"]!.GetValue<int>();
				if (_vm!.Processes.Count > 0)
					_vm.ActiveProcess = _vm.Processes[Math.Clamp(index, 0, _vm.Processes.Count - 1)];
				Pump();
				return Snapshot();
			case "dbgSnapshot":
				return Snapshot();
			default:
				return new JsonObject { ["ok"] = false, ["error"] = "unknown debugger op " + op };
		}
	}

	private static void Reset()
	{
		try { _vm?.Dispose(); } catch { }
		_vm = null;
		_main = null;
		_extension = null;
		_exportedXml = "";
		_profile = Path.Combine(Path.GetTempPath(), "dnspy-tear-debugger-" + Environment.ProcessId);
		try { if (Directory.Exists(_profile)) Directory.Delete(_profile, true); } catch { }
		Directory.CreateDirectory(_profile);
		var settings = new SettingsService(_profile);
		settings.Load();
		_main = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
		_extension = new FakeDebuggerExtension();
		_vm = new DebuggerWindowViewModel(_main, null, new DebuggerWindowOptions(_main.BuildDebuggerSettingsOptions()), null, _extension);
		Pump();
	}

	private static void Ensure()
	{
		if (_vm is null)
			throw new InvalidOperationException("dbgReset first");
	}

	private static void Launch()
	{
		Ensure();
		string sample = Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll");
		WaitTask(_vm!.LaunchAsync(sample, null, true));
		WaitTask(_vm.WaitForStoppedAsync(3000));
		Pump();
	}

	private static void ReadMemory(ulong address, int count)
	{
		Ensure();
		WaitTask(_vm!.ReadMemoryAsync(address, count));
		Pump();
	}

	private static void ShowMemory(int index, ulong address, int count)
	{
		Ensure();
		WaitTask(_vm!.ShowMemoryWindowAsync(index, address, count, "Tear memory"));
		Pump();
	}

	private static void AddBreakpoint(string file, int line)
	{
		Ensure();
		WaitTask(_vm!.AddBreakpointAsync(file, line));
		Pump();
	}

	private static FakeEngineService ActiveService()
	{
		if (_vm?.ActiveProcess?.Service is FakeEngineService active)
			return active;
		if (_vm is not null && _vm.ActiveProcess is not null && _extension is not null)
		{
			foreach (var created in _extension.Created)
			{
				if (string.Equals(created.CurrentSession?.Id, _vm.ActiveProcess.Id, StringComparison.Ordinal))
					return created;
			}
			if (_extension.Initial.CurrentSession?.Id == _vm.ActiveProcess.Id)
				return _extension.Initial;
		}
		return _extension!.Initial;
	}

	private static JsonObject Snapshot()
	{
		Ensure();
		var vm = _vm!;
		var active = ActiveService();
		var breakpoints = new JsonArray();
		foreach (var bp in vm.Breakpoints)
		{
			breakpoints.Add(new JsonObject {
				["file"] = bp.FilePath,
				["line"] = bp.Line,
				["enabled"] = bp.Enabled,
				["verified"] = bp.Verified,
			});
		}
		var processes = new JsonArray();
		for (int i = 0; i < vm.Processes.Count; i++)
			processes.Add("p" + i);
		int activeIndex = vm.ActiveProcess is null ? -1 : vm.Processes.IndexOf(vm.ActiveProcess);
		return new JsonObject {
			["ok"] = true,
			["processCount"] = vm.Processes.Count,
			["processes"] = processes,
			["activeProcess"] = activeIndex >= 0 ? "p" + activeIndex : null,
			["stopped"] = vm.IsPaused,
			["memoryIndex"] = vm.ActiveMemoryIndex,
			["memoryBytes"] = vm.MemoryDocument is null ? "" : Convert.ToHexString(vm.MemoryDocument.Bytes),
			["memoryStatus"] = vm.MemoryStatusText ?? "",
			["memoryLocalOnly"] = vm.MemoryIsLocalOnly,
			["memoryCount"] = vm.MemoryWindows.Count,
			["writeCount"] = active.Writes.Count,
			["breakpointCount"] = vm.Breakpoints.Count,
			["breakpoints"] = breakpoints,
			["search"] = vm.BreakpointSearchText ?? "",
			["exported"] = _exportedXml,
			["visibleBreakpointCount"] = vm.VisibleBreakpoints.Count,
			["visibleBreakpointLines"] = new JsonArray(vm.VisibleBreakpoints.Select(b => (JsonNode?)JsonValue.Create(b.Line)).ToArray()),
			["selectedLines"] = new JsonArray(vm.SelectedBreakpoints.Select(b => (JsonNode?)JsonValue.Create(b.Line)).ToArray()),
		};
	}

	private static void Pump()
	{
		Dispatcher.UIThread.RunJobs();
		for (int i = 0; i < 4; i++)
		{
			Thread.Sleep(1);
			Dispatcher.UIThread.RunJobs();
		}
	}

	private static T WaitTask<T>(Task<T> task, int timeoutMs = 10000)
	{
		WaitTaskCore(task, timeoutMs);
		return task.GetAwaiter().GetResult();
	}

	private static void WaitTask(Task task, int timeoutMs = 10000) => WaitTaskCore(task, timeoutMs);

	private static void WaitTaskCore(Task task, int timeoutMs)
	{
		var sw = Stopwatch.StartNew();
		while (!task.IsCompleted)
		{
			Dispatcher.UIThread.RunJobs();
			if (sw.ElapsedMilliseconds > timeoutMs)
				throw new TimeoutException("debugger tear task timed out");
			Thread.Sleep(2);
		}
		task.GetAwaiter().GetResult();
	}

	private static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
	{
		var sw = Stopwatch.StartNew();
		while (!condition())
		{
			Dispatcher.UIThread.RunJobs();
			if (sw.ElapsedMilliseconds > timeoutMs)
				throw new TimeoutException("debugger tear condition timed out");
			Thread.Sleep(2);
		}
	}

	private sealed class FakeEngineService : IAdvancedDapDebuggerService, IDapMemoryWriteService
	{
		private int _sessionSequence;
		private int _breakpointSequence;
		public event EventHandler<DebugStopEvent>? Stopped;
		public event EventHandler? Continued;
		public event EventHandler<string>? OutputReceived;
		public event EventHandler<DebugOutputEvent>? OutputEntryReceived;
		public event EventHandler<DebugSessionInfo>? SessionChanged;
		public event EventHandler? Terminated;
		public DebugSessionInfo? CurrentSession { get; private set; }
		public bool IsStopped { get; private set; }
		public DebuggerAdapterCapabilities AdapterCapabilities { get; } = new(
			SupportsConditionalBreakpoints: true, SupportsExceptionFilterOptions: true, SupportsLogPoints: true,
			SupportsFunctionBreakpoints: true, SupportsSetVariable: true)
		{
			SupportsReadMemoryRequest = true,
			SupportsWriteMemoryRequest = true,
		};
		public byte[] MemoryBytes { get; private set; } = { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0xFF, 0xFE, 0xFD, 0xFC };
		public List<DebugMemoryWriteResult> Writes { get; } = new();
		public ulong MemoryBase { get; set; } = 0x1000;

		public string? FindNetCoreDbgPath() => "/fake/netcoredbg";
		public Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default) =>
			LaunchAsync(new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry), cancellationToken);
		public Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default)
		{
			_sessionSequence++;
			MemoryBytes = new byte[] { (byte)(0x40 + _sessionSequence), 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0xFF, 0xFE, 0xFD, 0xFC };
			MemoryBase = 0x1000UL * (ulong)_sessionSequence;
			CurrentSession = new DebugSessionInfo("tear-" + _sessionSequence, 5000 + _sessionSequence, request.ProgramPath, "Running", DateTimeOffset.UtcNow);
			IsStopped = false;
			SessionChanged?.Invoke(this, CurrentSession);
			IsStopped = true;
			CurrentSession = CurrentSession with { State = "Stopped" };
			SessionChanged?.Invoke(this, CurrentSession);
			Stopped?.Invoke(this, new DebugStopEvent("entry", 7, "Stopped at entry"));
			return Task.FromResult(CurrentSession!);
		}
		public Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugBreakpointInfo>>(lines.Select(line => MakeBreakpoint(filePath, line, true)).ToList());
		public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugBreakpointInfo>>(breakpoints.Where(b => b.Enabled).Select(b => MakeBreakpoint(filePath, b.Line, true)).ToList());
		private DebugBreakpointInfo MakeBreakpoint(string filePath, int line, bool enabled) => new(++_breakpointSequence, filePath, line, enabled, null);
		public Task SetExceptionBreakpointsAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task DetachAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task<DebugSetVariableResult> SetVariableWithResultAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) => Task.FromResult(new DebugSetVariableResult(false, Error: "unsupported"));
		public Task<bool> SetVariableAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) => Task.FromResult(false);
		public Task ContinueAsync(CancellationToken cancellationToken = default) { IsStopped = false; CurrentSession = CurrentSession! with { State = "Running" }; return Task.CompletedTask; }
		public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task StepOverAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task StepIntoAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task StepOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugThreadInfo>>(new[] { new DebugThreadInfo(7, "Main Thread", 1, "Main", "Running", "Tear.cs:1 Main", "Tear", CurrentSession?.ProcessId ?? 0) });
		public Task<IReadOnlyList<DebugStackFrameInfo>> GetStackTraceAsync(int threadId, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugStackFrameInfo>>(new[] { new DebugStackFrameInfo(1, "Tear.Program.Main()", "/tear/Tear.cs", 1, 1, "Tear", false, "0x1000", "m", 0, 0x1000) });
		public Task<IReadOnlyList<DebugScopeInfo>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DebugScopeInfo>>(Array.Empty<DebugScopeInfo>());
		public Task<IReadOnlyList<DebugVariableInfo>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DebugVariableInfo>>(Array.Empty<DebugVariableInfo>());
		public Task<DebugEvaluateResult> EvaluateAsync(int frameId, string expression, CancellationToken cancellationToken = default) => Task.FromResult(new DebugEvaluateResult(true, "1", "int", 0, null));
		public Task TerminateAsync(CancellationToken cancellationToken = default) { IsStopped = false; CurrentSession = CurrentSession! with { State = "Exited" }; return Task.CompletedTask; }
		public Task<DebugMemoryWriteResult> WriteMemoryAsync(ulong address, byte[] bytes, CancellationToken cancellationToken = default)
		{
			long offset = address >= MemoryBase ? (long)(address - MemoryBase) : 0;
			for (int i = 0; i < bytes.Length && offset + i < MemoryBytes.Length; i++)
			{
				if (offset + i >= 0)
					MemoryBytes[offset + i] = bytes[i];
			}
			var result = new DebugMemoryWriteResult(true, address, bytes.Length, null, Source: "Fake memory");
			Writes.Add(result);
			return Task.FromResult(result);
		}
		public void Dispose() { }
	}

	private sealed class FakeDebuggerExtension : IExtendedDebuggerExtension, IMultiProcessDebuggerExtension
	{
		private readonly List<DebugSessionInfo> _sessions = new();
		public FakeEngineService Initial { get; } = new();
		public List<FakeEngineService> Created { get; } = new();
		public string Id => "Tear.Fake.Debugger";
		public string Name => "Tear Fake Debugger";
		public string Version => "1.0";
		public string Category => "Debugging";
		public string Description => "Fake debugger extension for Tear tests.";
		public IDapDebuggerService Debugging => Initial;
		public event EventHandler<string>? SessionOutputReceived;
		public event EventHandler<DebugProcessOutputEvent>? ProcessOutputReceived;
		public event EventHandler<DebugSessionInfo>? SessionChanged;
		public IReadOnlyList<ProcessSummary> GetProcesses() => Array.Empty<ProcessSummary>();
		public IReadOnlyList<DebugSessionInfo> Sessions => _sessions;
		public void Initialize(IExtensionHost host) { }
		public Task<DebugSessionInfo> LaunchAsync(DebugLaunchOptions options, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task<DebugSessionInfo> LaunchProcessAsync(DebugProcessLaunchRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task StopAsync(string sessionId, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task<string?> GetOutputAsync(string sessionId, bool clear = false) => Task.FromResult<string?>(null);
		public string? GetLastError(string sessionId) => null;
		public Task<DiagnosticsSnapshot> CaptureSnapshotAsync(int processId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public IDapDebuggerService CreateDebugSession()
		{
			var service = new FakeEngineService();
			Created.Add(service);
			return service;
		}
		public IDapDebuggerService CreateDebugSession(string engineId) => CreateDebugSession();
	}
}
