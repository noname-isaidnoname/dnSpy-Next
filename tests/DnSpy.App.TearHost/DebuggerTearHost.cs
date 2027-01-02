using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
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
			case "dbgUpdateSettings":
				UpdateSettings(request);
				Pump();
				return Snapshot();
			case "dbgSetEvaluatorLanguage":
				Ensure();
				_vm!.SelectedEvaluatorLanguage = request["language"]?.GetValue<string>() ?? "C#";
				Pump();
				return Snapshot();
			case "dbgStoreProgramOptions":
				StoreProgramOptions(request);
				Pump();
				return Snapshot();
			case "dbgDisassemble":
				Ensure();
				WaitTask(_vm!.DisassembleAtAsync((ulong)request["address"]!.GetValue<long>(), request["count"]?.GetValue<int>() ?? 4, "tear"));
				Pump();
				return Snapshot();
			case "dbgUpdateDisassembler":
				UpdateDisassemblerSettings(request);
				Pump();
				return Snapshot();
			case "dbgShowFrameDisassembly":
				Ensure();
				WaitTask(_vm!.ShowDisassemblyForCurrentFrameAsync());
				Pump();
				return Snapshot();
			case "dbgToggleModules":
				Ensure();
				_vm!.ShowModulesPane = request["value"]?.GetValue<bool>() ?? true;
				Pump();
				return Snapshot();
			case "dbgAddModule":
				AddModule(request);
				Pump();
				return Snapshot();
			case "dbgAddModuleBreakpoint":
				AddModuleBreakpoint(request);
				Pump();
				return Snapshot();
			case "dbgEditModuleBreakpoint":
				EditModuleBreakpoint(request);
				Pump();
				return Snapshot();
			case "dbgAttachRequest":
				AttachRequest(request);
				return Snapshot();
			case "dbgReloadAllMethodBodies": {
				Ensure();
				WaitTask(_vm!.ReloadAllMethodBodiesAsync(request["module"]?.GetValue<string>()));
				Pump();
				return Snapshot();
			}
			case "dbgMakeObjectId":
				MakeObjectId(request["name"]?.GetValue<string>() ?? "obj");
				return Snapshot();
			case "dbgDeleteObjectId":
				DeleteObjectId();
				return Snapshot();
			case "dbgEvaluate":
				Evaluate(request["expression"]?.GetValue<string>() ?? "$1");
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
		DisassemblerSettingsStore.Reset();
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

	private static void UpdateSettings(JsonObject request)
	{
		Ensure();
		var current = _main!.SettingsService!.Current;
		var changed = current.Clone();
		if (request["useHex"] is { } useHex) changed.DebuggerUseHexadecimal = useHex.GetValue<bool>();
		if (request["digitSeparators"] is { } sep) changed.DebuggerUseDigitSeparators = sep.GetValue<bool>();
		if (request["syntaxHighlight"] is { } syntax) changed.DebuggerSyntaxHighlight = syntax.GetValue<bool>();
		if (request["hideDeprecatedError"] is { } hide) changed.DebuggerHideDeprecatedError = hide.GetValue<bool>();
		if (request["callStackShowModuleNames"] is { } csm) changed.DebuggerCallStackShowModuleNames = csm.GetValue<bool>();
		if (request["callStackShowFunctionOffset"] is { } cso) changed.DebuggerCallStackShowFunctionOffset = cso.GetValue<bool>();
		if (request["outputStdout"] is { } stdout) changed.DebuggerOutputShowProgramStdout = stdout.GetValue<bool>();
		if (request["stopAtEntryDefault"] is { } stop) changed.DebuggerStopAtEntryDefault = stop.GetValue<bool>();
		if (request["runtime"] is { } runtime) changed.DebuggerRuntimeSelection = runtime.GetValue<string>();
		if (request["language"] is { } language)
		{
			string lang = language.GetValue<string>();
			string runtimeKey = string.IsNullOrWhiteSpace(changed.DebuggerRuntimeSelection) ? ".NET" : changed.DebuggerRuntimeSelection;
			changed.DebuggerRuntimeLanguages[runtimeKey] = lang;
			changed.DebuggerEvaluatorLanguage = lang;
		}
		_main.ApplySettings(changed);
	}

	private static void MakeObjectId(string name)
	{
		Ensure();
		var node = FlattenVariables(_vm!.RootVariables).FirstOrDefault(n => n.Name == name)
			?? FlattenVariables(_vm.RootVariables).FirstOrDefault(n => n.IsValueNode && !n.IsPlaceholder);
		if (node is null)
			return;
		_vm.SelectedVariable = node;
		WaitTask(_vm.MakeObjectIdAsync(node));
		Pump();
	}

	private static void DeleteObjectId()
	{
		Ensure();
		var node = FlattenVariables(_vm!.RootVariables).FirstOrDefault(n => n.ObjectId is not null)
			?? _vm.SelectedVariable;
		if (node is null)
			return;
		WaitTask(_vm.DeleteObjectIdAsync(node));
		Pump();
	}

	private static void Evaluate(string expression)
	{
		Ensure();
		WaitTask(_vm!.EvaluateAsync(expression));
		Pump();
	}

	private static void StoreProgramOptions(JsonObject request)
	{
		Ensure();
		string path = request["path"]?.GetValue<string>() ?? "/tear/UnityPlayer.exe";
		_main!.DebuggerProgramOptionsCache.Store(path, new DebugProgramCachedOptions(
			"--tear", "/tear", null, DapBreakAtKind.EntryPoint, "11.0.1",
			request["engine"]?.GetValue<string>() ?? DebugProgramEngines.UnityConnect,
			false, null, null, 7)
		{
			ConnectionAddress = request["address"]?.GetValue<string>() ?? "127.0.0.1",
			ConnectionPort = request["port"]?.GetValue<int>() ?? 55555,
			ProcessIsSuspended = request["suspended"]?.GetValue<bool>() ?? true,
			MonoExecutablePath = request["mono"]?.GetValue<string>() ?? "/usr/bin/mono",
		});
		_main.SaveSettings();
	}

	private static void UpdateDisassemblerSettings(JsonObject request)
	{
		var settings = DisassemblerSettingsStore.Current;
		if (request["syntax"] is { } syntax && Enum.TryParse<DisassemblySyntaxStyle>(syntax.GetValue<string>(), true, out var style))
			settings.SyntaxStyle = style;
		if (request["showAddress"] is { } showAddress) settings.ShowInstructionAddress = showAddress.GetValue<bool>();
		if (request["showBytes"] is { } showBytes) settings.ShowInstructionBytes = showBytes.GetValue<bool>();
		if (request["addLabels"] is { } labels) settings.AddLabels = labels.GetValue<bool>();
		if (request["blankLines"] is { } blanks) settings.EmptyLineBetweenBasicBlocks = blanks.GetValue<bool>();
		if (request["showILCode"] is { } il) settings.ShowILCode = il.GetValue<bool>();
		DisassemblerSettingsStore.Update(settings);
	}

	private static void AddModule(JsonObject request)
	{
		if (_extension is null)
			return;
		var service = ActiveService();
		string name = request["name"]?.GetValue<string>() ?? "TearSample.dll";
		string path = request["path"]?.GetValue<string>() ?? "/tear/" + name;
		service.ModuleItems.Add(new DebuggerModuleInfo(
			request["id"]?.GetValue<string>() ?? name,
			name,
			path,
			"Symbols loaded.",
			false,
			true,
			"1.0",
			Address: (ulong)(request["address"]?.GetValue<long>() ?? 0x1000),
			Size: (ulong)(request["size"]?.GetValue<long>() ?? 0x1000),
			IsDynamic: false,
			AppDomainName: request["domain"]?.GetValue<string>() ?? "Default",
			ProcessName: request["process"]?.GetValue<string>() ?? "app",
			LoadOrder: request["order"]?.GetValue<int>() ?? 1));
		service.RaiseModulesChanged();
	}

	private static void AddModuleBreakpoint(JsonObject request)
	{
		Ensure();
		var row = _vm!.ModuleBreakpoints.Add();
		row.NamePattern = request["name"]?.GetValue<string>() ?? "*.dll";
		row.ProcessName = request["process"]?.GetValue<string>() ?? "";
		row.AppDomainName = request["domain"]?.GetValue<string>() ?? "";
		row.Order = request["order"]?.GetValue<int>() ?? 0;
	}

	private static void EditModuleBreakpoint(JsonObject request)
	{
		Ensure();
		int index = Math.Clamp(request["index"]?.GetValue<int>() ?? 0, 0, Math.Max(0, _vm!.ModuleBreakpoints.Items.Count - 1));
		if (_vm.ModuleBreakpoints.Items.Count == 0)
			return;
		var row = _vm.ModuleBreakpoints.Items[index];
		if (request["name"] is { } name) row.NamePattern = name.GetValue<string>();
		if (request["process"] is { } process) row.ProcessName = process.GetValue<string>();
		if (request["domain"] is { } domain) row.AppDomainName = domain.GetValue<string>();
	}

	private static void AttachRequest(JsonObject request)
	{
		Ensure();
		var attach = new DebuggerAttachRequest(
			request["pid"]?.GetValue<int>() ?? 4321,
			request["engine"]?.GetValue<string>() ?? DebugProgramEngines.UnityConnect,
			request["address"]?.GetValue<string>() ?? "127.0.0.1",
			request["port"]?.GetValue<int>() ?? 55555,
			request["suspended"]?.GetValue<bool>() ?? true,
			request["mono"]?.GetValue<string>() ?? "/usr/bin/mono");
		WaitTask(_vm!.AttachAsync(attach));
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
			["useHex"] = _main!.SettingsService!.Current.DebuggerUseHexadecimal,
			["digitSeparators"] = _main.SettingsService.Current.DebuggerUseDigitSeparators,
			["syntaxHighlight"] = vm.SyntaxHighlight,
			["hideDeprecatedError"] = vm.HideDeprecatedError,
			["callStackShowModuleNames"] = vm.CallStackShowModuleNames,
			["showProgramStdout"] = vm.ShowProgramStdout,
			["selectedLanguage"] = vm.SelectedEvaluatorLanguage,
			["runtimeSelection"] = _main.SettingsService.Current.DebuggerRuntimeSelection,
			["runtimeLanguages"] = new JsonObject(_main.SettingsService.Current.DebuggerRuntimeLanguages.Select(p => new KeyValuePair<string, JsonNode?>(p.Key, JsonValue.Create(p.Value))).ToArray()),
			["stopAtEntry"] = vm.StopAtEntry,
			["variableTexts"] = new JsonArray(FlattenVariables(vm.RootVariables).Where(n => n.IsValueNode && !n.IsPlaceholder).Select(n => (JsonNode?)JsonValue.Create(n.DisplayText)).ToArray()),
			["stackCount"] = vm.StackFrames.Count,
			["stackTexts"] = new JsonArray(vm.StackFrames.Select(f => (JsonNode?)JsonValue.Create(f.DisplayText)).ToArray()),
			["cacheAddress"] = _main.SettingsService.Current.DebuggerProgramOptions.LastOrDefault()?.ConnectionAddress,
			["cachePort"] = _main.SettingsService.Current.DebuggerProgramOptions.LastOrDefault()?.ConnectionPort,
			["cacheSuspended"] = _main.SettingsService.Current.DebuggerProgramOptions.LastOrDefault()?.ProcessIsSuspended ?? false,
			["cacheMono"] = _main.SettingsService.Current.DebuggerProgramOptions.LastOrDefault()?.MonoExecutablePath,
			["cacheEngine"] = _main.SettingsService.Current.DebuggerProgramOptions.LastOrDefault()?.EngineId,
			["disassemblyShowAddress"] = vm.DisassemblyShowAddressColumn,
			["disassemblyShowBytes"] = vm.DisassemblyShowBytesColumn,
			["disassemblerShowAddress"] = DisassemblerSettingsStore.Current.ShowInstructionAddress,
			["disassemblerShowBytes"] = DisassemblerSettingsStore.Current.ShowInstructionBytes,
			["disassemblerAddLabels"] = DisassemblerSettingsStore.Current.AddLabels,
			["disassemblerBlankLines"] = DisassemblerSettingsStore.Current.EmptyLineBetweenBasicBlocks,
			["disassemblerShowILCode"] = DisassemblerSettingsStore.Current.ShowILCode,
			["disassemblerSyntax"] = DisassemblerSettingsStore.Current.SyntaxStyle.ToString(),
			["disassemblyStatus"] = vm.DisassemblyStatusText,
			["disassemblyManagedIL"] = vm.DisassemblyIsManagedIL,
			["disassemblyCount"] = vm.DisassemblyLines.Count,
			["disassemblyRows"] = new JsonArray(vm.DisassemblyLines.Select(l => (JsonNode?)new JsonObject {
				["kind"] = l.Kind.ToString(),
				["address"] = l.AddressText,
				["bytes"] = l.BytesText,
				["instruction"] = l.InstructionText,
				["symbol"] = l.SymbolText,
				["display"] = l.DisplayText,
			}).ToArray()),
			["modulesPane"] = vm.ShowModulesPane,
			["modulesVmPresent"] = vm.ModulesViewModel is not null,
			["moduleCount"] = vm.ModulesViewModel?.Items.Count ?? 0,
			["moduleNames"] = new JsonArray((vm.ModulesViewModel is { } modulesVmSnapshot ? modulesVmSnapshot.Items : (IEnumerable<ModuleRowViewModel>)Array.Empty<ModuleRowViewModel>()).Select(m => (JsonNode?)JsonValue.Create(m.Name)).ToArray()),
			["moduleBreakpoints"] = new JsonArray((vm.ModulesViewModel is { } modulesVmBp ? modulesVmBp.ModuleBreakpoints.Items : vm.ModuleBreakpoints.Items).Select(b => (JsonNode?)new JsonObject {
				["name"] = b.NamePattern,
				["process"] = b.ProcessName,
				["domain"] = b.AppDomainName,
				["enabled"] = b.Enabled,
			}).ToArray()),
			["lastAttachPid"] = active.LastAttachRequest?.ProcessId,
			["lastAttachEngine"] = active.LastAttachRequest?.EngineId,
			["lastAttachAddress"] = active.LastAttachRequest?.ConnectionAddress,
			["lastAttachPort"] = active.LastAttachRequest?.ConnectionPort,
			["lastAttachSuspended"] = active.LastAttachRequest?.ProcessIsSuspended,
			["lastAttachMono"] = active.LastAttachRequest?.MonoExecutablePath,
			["reloadAllCalls"] = new JsonArray(active.ReloadAllCalls.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
			["canReloadAll"] = vm.CanReloadAllMethodBodies,
			["objectIds"] = new JsonArray(FlattenVariables(vm.RootVariables).Where(n => n.ObjectId is not null).Select(n => (JsonNode?)new JsonObject {
				["id"] = n.ObjectId!.Value,
				["name"] = n.Name,
				["display"] = n.DisplayText,
			}).ToArray()),
			["objectIdCount"] = vm.ObjectIdCount,
			["evaluateSuccess"] = vm.HasEvaluateResult && !vm.IsEvaluateError,
			["evaluateResult"] = vm.EvaluateResultText,
			["evaluateIsError"] = vm.IsEvaluateError,
		};
	}

	private static IEnumerable<VariableNodeViewModel> FlattenVariables(IEnumerable<VariableNodeViewModel> nodes)
	{
		foreach (var node in nodes)
		{
			yield return node;
			foreach (var child in FlattenVariables(node.Children))
				yield return child;
		}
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

	private sealed class FakeEngineService : IAdvancedDapDebuggerService, IDapExtendedDebuggerService, IDapMemoryWriteService,
		IDapAttachRequestService, IDapReloadAllMethodBodiesService, IDapModuleDebuggerService
	{
		private int _sessionSequence;
		private int _breakpointSequence;
		public event EventHandler? ModulesChanged;
		public List<DebuggerModuleInfo> ModuleItems { get; } = new();
		public IReadOnlyList<DebuggerModuleInfo> Modules => ModuleItems;
		public void RaiseModulesChanged() => ModulesChanged?.Invoke(this, EventArgs.Empty);
		public DebuggerAttachRequest? LastAttachRequest { get; private set; }
		public List<string?> ReloadAllCalls { get; } = new();
		public List<DebugDisassemblyInstruction> DisassemblyInstructions { get; } = new();
		public List<DebugVariableInfo> Locals { get; } = new()
		{
			new("obj", "Tear.Obj", "Tear.Obj", 101, true),
			new("num", "1", "int", 0, false),
		};
		public event EventHandler<DebugStopEvent>? Stopped;
#pragma warning disable CS0067 // Test double events satisfy the debugger service interfaces; this host does not raise them.
		public event EventHandler? Continued;
		public event EventHandler<string>? OutputReceived;
		public event EventHandler<DebugOutputEvent>? OutputEntryReceived;
		public event EventHandler<DebugSessionInfo>? SessionChanged;
		public event EventHandler? Terminated;
#pragma warning restore CS0067
		public DebugSessionInfo? CurrentSession { get; private set; }
		public bool IsStopped { get; private set; }
		public DebuggerAdapterCapabilities AdapterCapabilities { get; } = new(
			SupportsConditionalBreakpoints: true, SupportsExceptionFilterOptions: true, SupportsLogPoints: true,
			SupportsFunctionBreakpoints: true, SupportsSetVariable: true)
		{
			SupportsReadMemoryRequest = true,
			SupportsWriteMemoryRequest = true,
			SupportsReloadAllMethodBodies = true,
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
		public Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default) => AttachAsync(new DebuggerAttachRequest(processId), cancellationToken);
		public Task<DebugSessionInfo> AttachAsync(DebuggerAttachRequest request, CancellationToken cancellationToken = default)
		{
			LastAttachRequest = request;
			CurrentSession = new DebugSessionInfo("tear-attach", request.ProcessId, "process:" + request.ProcessId, "Running", DateTimeOffset.UtcNow);
			return Task.FromResult(CurrentSession);
		}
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
		public Task<IReadOnlyList<DebugScopeInfo>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DebugScopeInfo>>(new[] { new DebugScopeInfo("Locals", 100, false) });
		public Task<IReadOnlyList<DebugVariableInfo>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugVariableInfo>>(variablesReference == 100 ? Locals.ToArray() : Array.Empty<DebugVariableInfo>());
		public Task<DebugEvaluateResult> EvaluateAsync(int frameId, string expression, CancellationToken cancellationToken = default) => Task.FromResult(new DebugEvaluateResult(true, "1", "int", 0, null));
		public Task TerminateAsync(CancellationToken cancellationToken = default) { IsStopped = false; CurrentSession = CurrentSession! with { State = "Exited" }; return Task.CompletedTask; }
		public Task<DebugMemoryReadResult> ReadMemoryAsync(ulong address, int count, CancellationToken cancellationToken = default)
		{
			if (address >= MemoryBase)
			{
				long offset = (long)(address - MemoryBase);
				if (offset < MemoryBytes.Length)
				{
					int available = (int)Math.Min(Math.Max(1, count), MemoryBytes.Length - offset);
					var bytes = new byte[available];
					Buffer.BlockCopy(MemoryBytes, (int)offset, bytes, 0, available);
					return Task.FromResult(new DebugMemoryReadResult(true, bytes, address, null, false, "Fake memory"));
				}
			}
			return Task.FromResult(new DebugMemoryReadResult(false, Array.Empty<byte>(), address, "Unmapped fake address", false, "Fake memory"));
		}
		public Task<DebugDisassemblyResult> DisassembleAsync(ulong address, int instructionCount = 32, CancellationToken cancellationToken = default)
		{
			var source = DisassemblyInstructions.Count > 0
				? DisassemblyInstructions
				: new List<DebugDisassemblyInstruction>
				{
					new(address, "ret", new byte[] { 0xC3 }),
					new(address + 1, "mov eax, 1", new byte[] { 0xB8, 0x01, 0x00, 0x00, 0x00 }),
				};
			var result = source.Take(Math.Max(1, instructionCount)).ToList();
			return Task.FromResult(new DebugDisassemblyResult(true, result, Source: "Tear disassembler"));
		}
		public Task<DebugInstructionPointerResult> ResolveInstructionPointerAsync(int threadId, int frameIndex, DebugStackFrameInfo frame, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugInstructionPointerResult(false, 0, null, "no native instruction pointer"));
		public Task<DebugModuleRangesResult> GetModuleRangesAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugModuleRangesResult(true, ModuleItems.Where(m => m.Address is not null && m.Size is not null)
				.Select(m => new DebugModuleRangeInfo(m.Address!.Value, m.Size!.Value, m.Path)).ToList()));
		public Task<DebugGotoTargetsResult> GotoTargetsAsync(string filePath, int line, int? column = null, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), "unsupported", true));
		public Task<DebugSetNextStatementResult> SetNextStatementAsync(int threadId, string filePath, int line, int? column = null, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugSetNextStatementResult(false, null, "unsupported", true));
		public Task<DebugEngineOperationResult> UnwindToFrameAsync(int threadId, int frameId, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugEngineOperationResult(false, false, "unsupported"));
		public Task<DebugEngineOperationResult> ApplyEditAndContinueAsync(IReadOnlyList<DebugManagedEdit> edits, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugEngineOperationResult(false, false, "unsupported"));
		public Task<DebugEngineOperationResult> ReloadAllMethodBodiesAsync(string? modulePath = null, CancellationToken cancellationToken = default)
		{
			ReloadAllCalls.Add(modulePath);
			return Task.FromResult(new DebugEngineOperationResult(true, true));
		}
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
#pragma warning disable CS0067 // Test double events satisfy the debugger extension interfaces; this host does not raise them.
		public event EventHandler<string>? SessionOutputReceived;
		public event EventHandler<DebugProcessOutputEvent>? ProcessOutputReceived;
		public event EventHandler<DebugSessionInfo>? SessionChanged;
#pragma warning restore CS0067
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
