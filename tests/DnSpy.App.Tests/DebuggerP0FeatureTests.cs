using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class DebuggerP0FeatureTests
{
	private sealed class TestSession : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow? Window { get; }

		public TestSession(bool createWindow = false)
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-debugger-p0-profile-" + Guid.NewGuid().ToString("N"));
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			if (createWindow)
			{
				Window = new MainWindow { DataContext = Vm, Width = 1280, Height = 820 };
				Window.Show();
				Dispatcher.UIThread.RunJobs();
			}
		}

		public void Dispose()
		{
			try { Window?.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try
			{
				if (Directory.Exists(ProfileDirectory))
					Directory.Delete(ProfileDirectory, recursive: true);
			}
			catch
			{
			}
		}
	}

	private sealed class FakeEngineService : IAdvancedDapDebuggerService, IDapExtendedDebuggerService, IDapMemoryWriteService,
		IDapEvaluatorLanguageService, IDapModuleDebuggerService, IDapFunctionBreakpointService, IDapModuleLoadEventService,
		IDapThreadFreezeService
	{
		private int _sessionSequence;
		private int _breakpointSequence;
		public event EventHandler<DebugStopEvent>? Stopped;
#pragma warning disable CS0067 // Test double events satisfy the debugger service interfaces; these tests do not raise them.
		public event EventHandler? Continued;
		public event EventHandler<string>? OutputReceived;
		public event EventHandler<DebugOutputEvent>? OutputEntryReceived;
		public event EventHandler<DebugSessionInfo>? SessionChanged;
		public event EventHandler? Terminated;
		public event EventHandler? ModulesChanged;
		public event EventHandler<DebuggerModuleInfo>? ModuleLoaded;
#pragma warning restore CS0067

		public DebugSessionInfo? CurrentSession { get; private set; }
		public bool IsStopped { get; private set; }
		public IReadOnlyList<string> EvaluatorLanguages => new[] { "C#", "Visual Basic" };
		public IReadOnlyList<DebuggerModuleInfo> Modules => ModuleItems;
		public DebuggerAdapterCapabilities AdapterCapabilities { get; set; } = new(
			SupportsConditionalBreakpoints: true,
			SupportsExceptionFilterOptions: true,
			SupportsLogPoints: true,
			SupportsFunctionBreakpoints: true,
			SupportsSetVariable: true)
		{
			SupportsReadMemoryRequest = true,
			SupportsWriteMemoryRequest = true,
		};
		public bool StopOnLaunch { get; set; } = true;
		public bool RaiseStoppedOnStep { get; set; } = true;
		public bool WriteSucceeds { get; set; } = true;
		public byte[] MemoryBytes { get; set; } = { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0xFF, 0xFE, 0xFD, 0xFC };
		public List<DebugThreadInfo> Threads { get; } = new() { new DebugThreadInfo(7, "Main Thread", 42, "Main", "Running", "Program.cs:13 Main", "P0App", 4321, "Default", 0, 0xFFUL, 0, "Main") };
		public List<DebugStackFrameInfo> Frames { get; } = new()
		{
			new DebugStackFrameInfo(1, "Ns.Type.Add(int a, int b)", "/tmp/P0/Program.cs", 13, 1, "P0App", false, "0x1234", "m", 12, 0x1234),
		};
		public List<DebugScopeInfo> Scopes { get; } = new() { new DebugScopeInfo("Locals", 100, false) };
		public Dictionary<int, List<DebugVariableInfo>> VariablesByReference { get; } = new()
		{
			[100] = new List<DebugVariableInfo>
			{
				new("a", "2", "int", 0, false),
				new("b", "3", "int", 0, false),
				new("this", "Ns.Type { }", "Ns.Type", 0, false, "0x2000"),
			},
		};
		public List<DapLaunchRequest> LaunchRequests { get; } = new();
		public List<DebugBreakpointInfo> BreakpointRequests { get; } = new();
		public List<DapFunctionBreakpointSpec> FunctionRequests { get; } = new();
		public List<DebuggerModuleInfo> ModuleItems { get; set; } = new();
		public List<DebugMemoryWriteResult> Writes { get; } = new();
		public List<(ulong Address, int Count)> Reads { get; } = new();
		public List<string> LanguageEvaluations { get; } = new();
		public List<DebugModuleRangeInfo> ModuleRanges { get; set; } = new();
		public int ContinueCount { get; private set; }
		public int PauseCount { get; private set; }
		public int StepOverCount { get; private set; }
		public int StepIntoCount { get; private set; }
		public int StepOutCount { get; private set; }
		public int DetachCount { get; private set; }
		public int TerminateCount { get; private set; }
		public List<int> AttachRequests { get; } = new();
		public int DisposeCount { get; private set; }
		public string? EngineId { get; set; }
		public TaskCompletionSource WriteSignal { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public TaskCompletionSource ReadSignal { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public void ResetSignals()
		{
			WriteSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
			ReadSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
		}

		public string? FindNetCoreDbgPath() => "/fake/netcoredbg";
		public Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default) =>
			LaunchAsync(new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry), cancellationToken);
		public Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default)
		{
			LaunchRequests.Add(request);
			_sessionSequence++;
			CurrentSession = new DebugSessionInfo("p0-" + _sessionSequence, 4000 + _sessionSequence, request.ProgramPath, "Running", DateTimeOffset.UtcNow);
			IsStopped = false;
			RaiseSession();
			if (StopOnLaunch)
			{
				IsStopped = true;
				CurrentSession = CurrentSession with { State = "Stopped" };
				RaiseSession();
				Stopped?.Invoke(this, new DebugStopEvent("entry", Threads[0].Id, "Stopped at entry"));
			}
			return Task.FromResult(CurrentSession!);
		}
		public Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default)
		{
			AttachRequests.Add(processId);
			_sessionSequence++;
			CurrentSession = new DebugSessionInfo("p0-attach-" + _sessionSequence, processId, "process:" + processId, "Running", DateTimeOffset.UtcNow);
			return Task.FromResult(CurrentSession);
		}
		public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines, CancellationToken cancellationToken = default) =>
			SetBreakpointSpecsAsync(filePath, lines.Select(l => new DapBreakpointSpec(l)).ToList(), cancellationToken);
		public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
		{
			var result = new List<DebugBreakpointInfo>();
			foreach (var bp in breakpoints)
			{
				if (!bp.Enabled)
					continue;
				_breakpointSequence++;
				var info = new DebugBreakpointInfo(_breakpointSequence, filePath, bp.Line, true, null);
				BreakpointRequests.Add(info);
				result.Add(info);
			}
			return Task.FromResult<IReadOnlyList<DebugBreakpointInfo>>(result);
		}
		public Task<IReadOnlyList<DebugBreakpointInfo>> SetFunctionBreakpointsAsync(IReadOnlyList<DapFunctionBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
		{
			FunctionRequests.Clear();
			FunctionRequests.AddRange(breakpoints);
			return Task.FromResult<IReadOnlyList<DebugBreakpointInfo>>(breakpoints.Select((b, i) => new DebugBreakpointInfo(5000 + i, "", 0, b.Enabled, null)).ToList());
		}
		public Task SetExceptionBreakpointsAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task DetachAsync(CancellationToken cancellationToken = default) { DetachCount++; IsStopped = false; if (CurrentSession is not null) CurrentSession = CurrentSession with { State = "Exited" }; return Task.CompletedTask; }
		public Task<DebugSetVariableResult> SetVariableWithResultAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) => Task.FromResult(new DebugSetVariableResult(true, value, "int"));
		public Task<bool> SetVariableAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) => Task.FromResult(true);
		public Task ContinueAsync(CancellationToken cancellationToken = default) { ContinueCount++; IsStopped = false; if (CurrentSession is not null) CurrentSession = CurrentSession with { State = "Running" }; return Task.CompletedTask; }
		public Task PauseAsync(CancellationToken cancellationToken = default) { PauseCount++; EmitStop("pause"); return Task.CompletedTask; }
		public Task StepOverAsync(CancellationToken cancellationToken = default) { StepOverCount++; if (RaiseStoppedOnStep) EmitStop("step"); return Task.CompletedTask; }
		public Task StepIntoAsync(CancellationToken cancellationToken = default) { StepIntoCount++; if (RaiseStoppedOnStep) EmitStop("step"); return Task.CompletedTask; }
		public Task StepOutAsync(CancellationToken cancellationToken = default) { StepOutCount++; if (RaiseStoppedOnStep) EmitStop("step"); return Task.CompletedTask; }
		public Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DebugThreadInfo>>(Threads.ToArray());
		public Task<IReadOnlyList<DebugStackFrameInfo>> GetStackTraceAsync(int threadId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DebugStackFrameInfo>>(Frames.ToArray());
		public Task<IReadOnlyList<DebugScopeInfo>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DebugScopeInfo>>(Scopes.ToArray());
		public Task<IReadOnlyList<DebugVariableInfo>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugVariableInfo>>(VariablesByReference.TryGetValue(variablesReference, out var list) ? list.ToArray() : Array.Empty<DebugVariableInfo>());
		public Task<DebugEvaluateResult> EvaluateAsync(int frameId, string expression, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugEvaluateResult(true, "7", "int", 0, null));
		public Task<DebugEvaluateResult> EvaluateInLanguageAsync(int frameId, string expression, string language, CancellationToken cancellationToken = default)
		{
			LanguageEvaluations.Add(language + ":" + expression);
			if (string.Equals(language, "Visual Basic", StringComparison.OrdinalIgnoreCase) && expression.Contains("AndAlso", StringComparison.Ordinal))
				return Task.FromResult(new DebugEvaluateResult(false, null, null, 0, "VB translation check"));
			return Task.FromResult(new DebugEvaluateResult(true, "VB:" + expression, "string", 0, null));
		}
		public Task TerminateAsync(CancellationToken cancellationToken = default) { TerminateCount++; IsStopped = false; if (CurrentSession is not null) CurrentSession = CurrentSession with { State = "Exited" }; return Task.CompletedTask; }
		public Task<DebugMemoryReadResult> ReadMemoryAsync(ulong address, int count, CancellationToken cancellationToken = default)
		{
			Reads.Add((address, count));
			ReadSignal.TrySetResult();
			var data = new byte[Math.Max(0, Math.Min(count, MemoryBytes.Length))];
			Array.Copy(MemoryBytes, data, data.Length);
			return Task.FromResult(new DebugMemoryReadResult(true, data, address, Source: "Fake memory"));
		}
		public Task<DebugMemoryWriteResult> WriteMemoryAsync(ulong address, byte[] bytes, CancellationToken cancellationToken = default)
		{
			var result = WriteSucceeds
				? new DebugMemoryWriteResult(true, address, bytes.Length, null, Source: "Fake memory")
				: new DebugMemoryWriteResult(false, address, 0, "write denied", Source: "Fake memory");
			Writes.Add(result);
			if (WriteSucceeds)
			{
				long baseOffset = address >= 0x1000 ? (long)(address - 0x1000) : 0;
				for (int i = 0; i < bytes.Length && baseOffset + i < MemoryBytes.Length; i++)
				{
					if (baseOffset + i >= 0)
						MemoryBytes[baseOffset + i] = bytes[i];
				}
			}
			WriteSignal.TrySetResult();
			return Task.FromResult(result);
		}
		public Task<DebugDisassemblyResult> DisassembleAsync(ulong address, int instructionCount = 32, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugDisassemblyResult(true, new[] { new DebugDisassemblyInstruction(address, "nop", new byte[] { 0x90 }) }, Source: "Fake"));
		public Task<DebugInstructionPointerResult> ResolveInstructionPointerAsync(int threadId, int frameIndex, DebugStackFrameInfo frame, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugInstructionPointerResult(true, 0x1234, "Fake", null));
		public Task<DebugModuleRangesResult> GetModuleRangesAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugModuleRangesResult(true, ModuleRanges.ToList(), null));
		public Task<DebugGotoTargetsResult> GotoTargetsAsync(string filePath, int line, int? column = null, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), "unsupported", Unsupported: true));
		public Task<DebugSetNextStatementResult> SetNextStatementAsync(int threadId, string filePath, int line, int? column = null, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugSetNextStatementResult(false, null, "unsupported", Unsupported: true));
		public Task<DebugEngineOperationResult> UnwindToFrameAsync(int threadId, int frameId, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugEngineOperationResult(false, false, "unsupported"));
		public Task<DebugEngineOperationResult> ApplyEditAndContinueAsync(IReadOnlyList<DebugManagedEdit> edits, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugEngineOperationResult(false, false, "unsupported"));
		public Task<DebugThreadFreezeResult> FreezeThreadAsync(int threadId, CancellationToken cancellationToken = default) => Task.FromResult(DebugThreadFreezeResult.Unsupported("unsupported"));
		public Task<DebugThreadFreezeResult> ThawThreadAsync(int threadId, CancellationToken cancellationToken = default) => Task.FromResult(DebugThreadFreezeResult.Unsupported("unsupported"));
		public void EmitStop(string reason)
		{
			IsStopped = true;
			if (CurrentSession is not null) CurrentSession = CurrentSession with { State = "Stopped" };
			RaiseSession();
			Stopped?.Invoke(this, new DebugStopEvent(reason, Threads[0].Id, reason));
		}
		public void EmitOutput(string text, DebugOutputCategory category)
		{
			OutputEntryReceived?.Invoke(this, new DebugOutputEvent(text, category));
			OutputReceived?.Invoke(this, text);
		}
		private void RaiseSession() { if (CurrentSession is not null) SessionChanged?.Invoke(this, CurrentSession); }
		public void RaiseModulesChanged() => ModulesChanged?.Invoke(this, EventArgs.Empty);
		public void Dispose() { DisposeCount++; }
	}

	private sealed class FakeMultiExtension : IExtendedDebuggerExtension, IMultiProcessDebuggerExtension
	{
		private readonly List<DebugSessionInfo> _sessions = new();
		public FakeEngineService Initial { get; } = new();
		public List<FakeEngineService> Created { get; } = new();
		public string Id => "P0.Fake.Debugger";
		public string Name => "P0 Fake Debugger";
		public string Version => "1.0";
		public string Category => "Debugging";
		public string Description => "Fake multi-session debugger for P0 tests.";
		public IDapDebuggerService Debugging => Initial;
#pragma warning disable CS0067 // Test double events satisfy the debugger extension interfaces; these tests do not raise them.
		public event EventHandler<string>? SessionOutputReceived;
		public event EventHandler<DebugProcessOutputEvent>? ProcessOutputReceived;
		public event EventHandler<DebugSessionInfo>? SessionChanged;
#pragma warning restore CS0067
		public void Initialize(IExtensionHost host) { }
		public IReadOnlyList<ProcessSummary> GetProcesses() => Array.Empty<ProcessSummary>();
		public IReadOnlyList<DebugSessionInfo> Sessions => _sessions;
		public Task<DebugSessionInfo> LaunchAsync(DebugLaunchOptions options, CancellationToken cancellationToken = default) => Task.FromResult(new DebugSessionInfo("fake", 1, options.FilePath, "Running", DateTimeOffset.UtcNow));
		public Task<DebugSessionInfo> LaunchProcessAsync(DebugProcessLaunchRequest request, CancellationToken cancellationToken = default) => Task.FromResult(new DebugSessionInfo("fake", 1, request.FilePath, "Running", DateTimeOffset.UtcNow));
		public Task StopAsync(string sessionId, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task<string?> GetOutputAsync(string sessionId, bool clear = false) => Task.FromResult<string?>(null);
		public string? GetLastError(string sessionId) => null;
		public Task<DiagnosticsSnapshot> CaptureSnapshotAsync(int processId, CancellationToken cancellationToken = default) => Task.FromResult(new DiagnosticsSnapshot(processId, true, "fake", "fake", "fake", Array.Empty<string>()));
		public IDapDebuggerService CreateDebugSession()
		{
			var s = new FakeEngineService();
			Created.Add(s);
			return s;
		}
		public IDapDebuggerService CreateDebugSession(string engineId)
		{
			var s = new FakeEngineService { EngineId = engineId };
			Created.Add(s);
			return s;
		}
	}

	private static string SampleProgramPath => typeof(DebuggerP0FeatureTests).Assembly.Location;

	[AvaloniaFact]
	public async Task MemoryWindows_EditWriteBackLocalFallbackFindSaveAndSettings()
	{
		using var session = new TestSession();
		var settings = session.Settings.Current;
		settings.DebuggerMemoryBytesPerRow = 32;
		settings.DebuggerMemoryShowAscii = false;
		settings.DebuggerMemoryLowerCaseHex = true;
		settings.DebuggerMemoryFontSize = 16;
		settings.DebuggerMemoryFontFamily = "TestMono";
		settings.DebuggerMemoryGroupSize = 8;
		session.Vm.ApplySettings(settings);
		var service = new FakeEngineService();
		var options = new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions());
		var vm = new DebuggerWindowViewModel(session.Vm, null, options, service);
		try
		{
			Assert.Equal(4, vm.MemoryWindows.Count);
			Assert.Equal(32, vm.MemoryBytesPerRow);
			Assert.False(vm.MemoryShowAscii);
			Assert.True(vm.MemoryLowerCaseHex);
			Assert.Equal(16, vm.MemoryFontSize);
			Assert.Equal("TestMono", vm.MemoryFontFamily);
			Assert.Equal(8, vm.MemoryGroupSize);

			Assert.True(await vm.LaunchAsync(SampleProgramPath, null, true));
			await vm.WaitForStoppedAsync(3000);
			Assert.True(await vm.ReadMemoryAsync(0x1000, 16));
			Assert.NotNull(vm.MemoryDocument);
			Assert.Equal((byte)0x4D, vm.MemoryDocument!.ReadByte(0));
			Assert.Equal("Fake memory", vm.MemorySourceText);
			Assert.Contains("Read 16 byte", vm.MemoryStatusText);

			// Editable hex buffer writes back to the debuggee when the engine supports it.
			Assert.True(vm.MemoryDocument.SetByte(1, 0xAB));
			await service.WriteSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
			Assert.Single(service.Writes);
			Assert.True(service.Writes[0].Success);
			Assert.Equal(0x1001UL, service.Writes[0].Address);
			Assert.Equal((byte)0xAB, service.MemoryBytes[1]);
			Assert.False(vm.MemoryIsLocalOnly);
			Assert.Contains("Wrote 1 byte", vm.MemoryStatusText);

			// When writing fails, the edited buffer stays as a local snapshot.
			service.WriteSucceeds = false;
			service.ResetSignals();
			Assert.True(vm.MemoryDocument.SetByte(2, 0x77));
			await service.WriteSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
			Assert.True(vm.MemoryIsLocalOnly);
			Assert.Equal((byte)0x77, vm.MemoryDocument.ReadByte(2));
			Assert.Contains("local buffer", vm.MemoryStatusText);

			// Multiple memory windows keep independent buffers.
			vm.ActiveMemoryIndex = 2;
			Assert.Equal("Memory 3", vm.ActiveMemoryTitle);
			Assert.Null(vm.MemoryDocument);
			service.ReadSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
			Assert.True(await vm.ShowMemoryWindowAsync(2, 0x2000, 8, "ModuleTest"));
			await service.ReadSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
			Assert.NotNull(vm.MemoryDocument);
			Assert.Equal(0x2000UL, service.Reads[^1].Address);
			Assert.Equal(8, service.Reads[^1].Count);
			vm.ActiveMemoryIndex = 0;
			Assert.NotNull(vm.MemoryDocument);
			Assert.Equal((byte)0x77, vm.MemoryDocument!.ReadByte(2));

			// Find (hex bytes and text), save to file.
			vm.MemoryFindText = "4D AB";
			long found = vm.FindMemoryNext();
			Assert.Equal(0, found);
			Assert.Contains("Found at offset 0x0", vm.MemorySearchStatus);
			Assert.Equal(2, vm.MemorySearchMatchLength);
			vm.MemoryFindText = "no-such-pattern";
			Assert.Equal(-1, vm.FindMemoryNext());
			string savePath = Path.Combine(session.ProfileDirectory, "mem.bin");
			Assert.True(await vm.SaveMemoryToFileAsync(savePath));
			Assert.Equal(vm.MemoryDocument.Bytes, await File.ReadAllBytesAsync(savePath));
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task MemoryBuffers_ArePerProcess_AndRestoreOnProcessSwitch()
	{
		using var session = new TestSession();
		var extension = new FakeMultiExtension();
		var options = new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions());
		var vm = new DebuggerWindowViewModel(session.Vm, null, options, null, extension);
		try
		{
			// Start with the initial process entry (uses extension.Debugging).
			Assert.True(await vm.LaunchAsync(SampleProgramPath, null, true));
			await vm.WaitForStoppedAsync(3000);
			Assert.True(await vm.ReadMemoryAsync(0x1000, 8));
			vm.ActiveMemoryIndex = 1;
			Assert.True(await vm.ShowMemoryWindowAsync(1, 0x1800, 8, "First"));
			Assert.NotNull(vm.MemoryDocument);
			var firstProcess = vm.ActiveProcess!;
			// Launch a second target -> independent debugger session/process.
			Assert.True(await vm.LaunchAsync(SampleProgramPath, null, true));
			await vm.WaitForStoppedAsync(3000);
			Assert.True(vm.Processes.Count >= 2);
			var secondProcess = vm.ActiveProcess!;
			Assert.NotSame(firstProcess, secondProcess);
			Assert.True(await vm.ReadMemoryAsync(0x3000, 4));
			Assert.True(extension.Created.Count >= 1);
			Assert.Equal(0x3000UL, extension.Created[^1].Reads[^1].Address);
			Assert.Equal(0, vm.ActiveMemoryIndex);
			// Switch back to first process: its Memory 2 buffer (0x1800) is restored.
			vm.ActiveProcess = firstProcess;
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(1, vm.ActiveMemoryIndex);
			Assert.NotNull(vm.MemoryDocument);
			Assert.Equal(0x1800UL, extension.Initial.Reads.Last().Address);
			Assert.Single(extension.Created[^1].Reads);
			// Switch to second process: Memory 1 buffer (0x3000) is restored without re-reading.
			vm.ActiveProcess = secondProcess;
			Dispatcher.UIThread.RunJobs();
			Assert.NotNull(vm.MemoryDocument);
			Assert.Equal(0, vm.ActiveMemoryIndex);
			Assert.Single(extension.Created[^1].Reads);
			Assert.Equal(0x3000UL, extension.Created[^1].Reads[^1].Address);
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task BreakpointsXml_ImportExportSelectedMatchingRemoveToggle()
	{
		using var session = new TestSession();
		var service = new FakeEngineService { StopOnLaunch = false };
		var vm = new DebuggerWindowViewModel(session.Vm, null, new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions()), service);
		try
		{
			string file = Path.Combine(session.ProfileDirectory, "Program.cs");
			File.WriteAllText(file, string.Join("\n", Enumerable.Range(1, 40).Select(i => "// " + i)));
			Assert.True(await vm.AddBreakpointAsync(file, 10, new DapBreakpointSpec(10, "a > 0", "% 2", "log {a}", Labels: "one")));
			Assert.True(await vm.AddBreakpointAsync(file, 20, new DapBreakpointSpec(20, "b > 0", null, null)));
			Assert.True(await vm.AddBreakpointAsync(file, 30, new DapBreakpointSpec(30)));
			var bp10 = vm.FindBreakpoint(file, 10)!;
			var bp20 = vm.FindBreakpoint(file, 20)!;
			var bp30 = vm.FindBreakpoint(file, 30)!;
			vm.SelectedBreakpoint = bp20;
			vm.SetSelectedBreakpoints(new[] { bp20 });
			string selectedXml = vm.ExportSelectedBreakpointsXml();
			Assert.Contains("Line=\"20\"", selectedXml);
			Assert.DoesNotContain("Line=\"10\"", selectedXml);
			File.WriteAllText(Path.Combine(session.ProfileDirectory, "selected.xml"), selectedXml);

			vm.BreakpointSearchText = "Program.cs:10";
			Dispatcher.UIThread.RunJobs();
			Assert.Single(vm.VisibleBreakpoints);
			string matchingXml = vm.ExportMatchingBreakpointsXml();
			Assert.Contains("Line=\"10\"", matchingXml);
			Assert.Contains("log {a}", matchingXml);
			Assert.Contains("a &gt; 0", matchingXml);
			Assert.True(await vm.ExportBreakpointsXmlToAsync(Path.Combine(session.ProfileDirectory, "matching.xml"), selectedOnly: false));
			Assert.True(File.Exists(Path.Combine(session.ProfileDirectory, "matching.xml")));

			// Toggle matching (currently line 10 enabled) -> disables it.
			Assert.True(await vm.ToggleMatchingBreakpointsAsync());
			var bp10AfterToggle = vm.FindBreakpoint(file, 10)!;
			Assert.False(bp10AfterToggle.Enabled);
			// Remove matching (line 10) -> only lines 20 and 30 remain.
			string visBefore = string.Join(",", vm.VisibleBreakpoints.Select(b => b.NameText + ":" + b.Line)); Assert.True(vm.VisibleBreakpoints.Count == 1, "vis=" + visBefore);
			Assert.True(await vm.RemoveMatchingBreakpointsAsync());
			Assert.True(vm.FindBreakpoint(file, 10) is null, "visible before remove: " + visBefore);
			Assert.Equal(2, vm.Breakpoints.Count);
			vm.BreakpointSearchText = "";
			Dispatcher.UIThread.RunJobs();

			// Import XML with code and module breakpoints (including legacy baseline format).
			string importXml = DebugBreakpointXml.Serialize(
				new[]
				{
					new SavedDebugBreakpoint { FilePath = file, Line = 12, Enabled = true, Condition = "x == 1" },
					new SavedDebugBreakpoint { FunctionName = "Ns.Type::Method", Enabled = true, Labels = "fn" },
				},
				new[]
				{
					new SavedDebuggerModuleBreakpoint { NamePattern = "*.dll", PathPattern = "/tmp/*", Enabled = true, Order = 2, IsDynamic = false, IsInMemory = true, IsLoaded = true, ModuleLoadOrder = 5, AppDomainName = "Default", ProcessName = "app" },
				});
			var imported = await vm.ImportBreakpointsXmlAsync(importXml);
			Assert.Equal(2, imported.CodeBreakpoints.Count);
			Assert.Single(imported.ModuleBreakpoints);
			Assert.NotNull(vm.FindBreakpoint(file, 12));
			Assert.Contains(vm.Breakpoints, b => b.IsFunctionBreakpoint && b.FunctionName == "Ns.Type::Method");
			Assert.Single(vm.ModuleBreakpoints.Items);
			var moduleRow = vm.ModuleBreakpoints.Items[0];
			Assert.Equal("*.dll", moduleRow.NamePattern);
			Assert.False(moduleRow.IsDynamic);
			Assert.True(moduleRow.IsInMemory);
			Assert.True(moduleRow.IsLoaded);
			Assert.Equal(5, moduleRow.ModuleLoadOrder);
			Assert.Equal("Default", moduleRow.AppDomainName);
			Assert.Equal("app", moduleRow.ProcessName);
			var exportedModuleXml = DebugBreakpointXml.SerializeModuleBreakpoints(vm.ModuleBreakpoints.ExportSaved());
			Assert.Contains("IsInMemory=\"true\"", exportedModuleXml);
			Assert.Contains("LoadOrder=\"5\"", exportedModuleXml);
			Assert.Contains("AppDomainName=\"Default\"", exportedModuleXml);
			Assert.Contains("ProcessName=\"app\"", exportedModuleXml);
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task ThreadsCallStackProcessesOutputAndModules_NewParityFields()
	{
		using var session = new TestSession();
		var service = new FakeEngineService();
		var vm = new DebuggerWindowViewModel(session.Vm, null, new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions()), service);
		try
		{
			service.Threads.Add(new DebugThreadInfo(8, "Worker A", 43, "ThreadPool", "WaitSleepJoin", "Pool.cs:9", "P0App", 4321, "Default", 1, 0x3UL, 2, "ThreadPool"));
			service.Threads.Add(new DebugThreadInfo(9, "Finalizer", 44, "Finalizer", "WaitSleepJoin", "", "P0App", 4321, "Default", 0, 0x1UL, 0, "Finalizer"));
			Assert.True(await vm.LaunchAsync(SampleProgramPath, null, true));
			await vm.WaitForStoppedAsync(3000);

			// Threads: categories/fields/column search.
			Assert.Equal(3, vm.Threads.Count);
			var main = vm.Threads.First(t => t.Id == 7);
			Assert.Equal("Main", main.Category);
			Assert.Equal(42, main.ManagedThreadId);
			Assert.Equal("Running", main.State);
			Assert.Contains("Program.cs", main.Location);
			Assert.Equal("P0App (4321)", main.ProcessText);
			vm.ThreadSearchText = "-cat Finalizer";
			Assert.Single(vm.VisibleThreads);
			Assert.Equal(9, vm.VisibleThreads[0].Id);
			vm.ThreadSearchText = "-m 42";
			Assert.Single(vm.VisibleThreads);
			vm.ThreadSearchText = "-s WaitSleepJoin";
			Assert.Equal(2, vm.VisibleThreads.Count);
			vm.ThreadSearchText = "-cat! Main";
			Assert.Equal(2, vm.VisibleThreads.Count);
			vm.ThreadSearchText = "";
			Assert.Equal(3, vm.VisibleThreads.Count);

			// Call stack: IP offset, hex/digit toggle, language menu and VB type keywords.
			Assert.Single(vm.StackFrames);
			var frame = vm.StackFrames[0];
			Assert.Contains("IL=0xC", frame.DisplayText);
			Assert.Contains("Native=0x", frame.DisplayText);
			vm.UseHexDisplay = false;
			Assert.Contains("IL=12", vm.StackFrames[0].DisplayText);
			vm.UseDigitSeparatorsDisplay = true;
			vm.UseHexDisplay = true;
			vm.CallStackShowFunctionOffset = false;
			Assert.DoesNotContain("IL=", vm.StackFrames[0].DisplayText);
			vm.CallStackShowFunctionOffset = true;
			vm.CallStackLanguage = "Visual Basic";
			Assert.Contains("Integer", vm.StackFrames[0].DisplayText);
			Assert.True(vm.CallStackLanguageIsVisualBasic);
			vm.CallStackLanguage = "IL";
			Assert.Contains("Int32", vm.StackFrames[0].DisplayText);

			// Output categories split load/unload/step/MDA/process exit/thread exit.
			service.EmitOutput("Module load A\n", DebugOutputCategory.ModuleLoad);
			service.EmitOutput("Module unload B\n", DebugOutputCategory.ModuleUnload);
			service.EmitOutput("Step filtered X\n", DebugOutputCategory.StepFilter);
			service.EmitOutput("[MDA] trap\n", DebugOutputCategory.MDA);
			service.EmitOutput("Process exit 0\n", DebugOutputCategory.ProcessExit);
			service.EmitOutput("Thread 8 exited\n", DebugOutputCategory.ThreadExit);
			Dispatcher.UIThread.RunJobs();
			Assert.Contains("Module load A", vm.OutputText);
			Assert.Contains("Module unload B", vm.OutputText);
			Assert.Contains("Step filtered X", vm.OutputText);
			Assert.Contains("[MDA] trap", vm.OutputText);
			Assert.Contains("Process exit 0", vm.OutputText);
			Assert.Contains("Thread 8 exited", vm.OutputText);
			vm.ShowMdaMessages = false;
			Assert.DoesNotContain("[MDA] trap", vm.OutputText);
			Assert.Contains("Module load A", vm.OutputText);
			vm.ShowModuleLoadEvents = false;
			Assert.DoesNotContain("Module load A", vm.OutputText);
			vm.ShowModuleUnloadEvents = false;
			Assert.DoesNotContain("Module unload B", vm.OutputText);
			vm.ShowStepFilteringMessages = false;
			Assert.DoesNotContain("Step filtered X", vm.OutputText);
			vm.ShowProcessExitEvents = false;
			Assert.DoesNotContain("Process exit 0", vm.OutputText);
			vm.ShowThreadExitEvents = false;
			Assert.DoesNotContain("Thread 8 exited", vm.OutputText);

			// Autos are engine-backed variables from scopes, uncapped and not source-line heuristics.
			await vm.RefreshAutosAsync();
			Assert.Equal(3, vm.Autos.Count);
			Assert.Contains(vm.Autos, a => a.Expression == "a" && a.ResultText.Contains("2"));
			Assert.Contains(vm.Autos, a => a.Expression == "this" && a.ResultText.Contains("Ns.Type"));

			// Evaluate / watch use the selected language service (VB).
			vm.SelectedEvaluatorLanguage = "Visual Basic";
			vm.EvaluateExpression = "a + b";
			var eval = await vm.EvaluateAsync("a + b");
			Assert.NotNull(eval);
			Assert.True(eval!.Success);
			Assert.Contains("Visual Basic:a + b", service.LanguageEvaluations);

			// Modules: addresses/sizes, Show in Memory, Open from Memory, module breakpoint metadata.
			service.ModuleRanges = new List<DebugModuleRangeInfo> { new(0x7F000000, 0x10000, "/tmp/P0App.dll") };
			service.ModuleItems = new List<DebuggerModuleInfo>
			{
				new("m1", "P0App.dll", "/tmp/P0App.dll", "Symbols loaded", false, true, "1.0", LoadOrder: 1, ProcessName: "P0App", ProcessId: 4321),
			};
			var modulesVm = new ModulesDialogViewModel(service, subscribe: true, session.Vm);
			await modulesVm.RefreshAsync();
			var row = Assert.Single(modulesVm.Items);
			Assert.Equal("0x7F000000", row.AddressText);
			Assert.Equal("0x10000", row.SizeText);
			Assert.True(row.CanShowInMemory);
			modulesVm.SelectedItem = row;
			session.Vm.ActiveDebuggerWindowProvider = () => vm;
			string showStatus = await modulesVm.ShowInMemoryAsync(row, 1);
			Assert.Contains("Memory 2", showStatus);
			Assert.True(vm.ShowMemoryPane);
			Assert.Equal(1, vm.ActiveMemoryIndex);
			Assert.Equal((byte)0x4D, service.MemoryBytes[0]);
			Assert.Contains("0x7F000000", vm.MemoryAddressText);
			Assert.Contains("Module P0App.dll", vm.ActiveMemoryWindow.Description ?? "");
			modulesVm.Dispose();
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task PerProcessStepOverIntoOutAndDetach_WorkWhenStopped()
	{
		using var session = new TestSession();
		var extension = new FakeMultiExtension();
		var vm = new DebuggerWindowViewModel(session.Vm, null, new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions()), null, extension);
		try
		{
			Assert.True(await vm.LaunchAsync(SampleProgramPath, null, true));
			await vm.WaitForStoppedAsync(3000);
			var first = vm.ActiveProcess!;
			Assert.True(await vm.LaunchAsync(SampleProgramPath, null, true));
			await vm.WaitForStoppedAsync(3000);
			var second = vm.ActiveProcess!;
			Assert.NotSame(first, second);
			Assert.True(vm.Processes.Count >= 2);

			Assert.True(await vm.StepOverProcessAsync(first));
			await vm.WaitForStoppedAsync(3000);
			Assert.Equal(1, extension.Initial.StepOverCount);
			Assert.True(await vm.StepIntoProcessAsync(first));
			await vm.WaitForStoppedAsync(3000);
			Assert.Equal(1, extension.Initial.StepIntoCount);
			Assert.True(await vm.StepOutProcessAsync(first));
			await vm.WaitForStoppedAsync(3000);
			Assert.Equal(1, extension.Initial.StepOutCount);
			// Current-process wrappers step the active process only.
			var secondService = Assert.IsType<FakeEngineService>(second.Service);
			vm.ActiveProcess = second;
			Dispatcher.UIThread.RunJobs();
			Assert.True(await vm.StepOverCurrentProcessAsync());
			await vm.WaitForStoppedAsync(3000);
			Assert.Equal(1, secondService.StepOverCount);
			Assert.Equal(1, extension.Initial.StepOverCount);
			// Detach a non-active stopped process.
			Assert.True(await vm.DetachProcessAsync(first));
			Assert.Equal(1, extension.Initial.DetachCount);
			// Per-process Break/Continue/Terminate remain available.
			Assert.True(await vm.TerminateProcessAsync(second));
			Assert.Equal(1, secondService.TerminateCount);
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public void DebuggerSettings_RoundTripShowReturnValuesRuntimeLanguageAndMemoryOptions()
	{
		using var session = new TestSession();
		var s = session.Settings.Current;
		s.DebuggerShowReturnValues = false;
		s.DebuggerEvaluatorLanguage = "C#";
		s.DebuggerRuntimeSelection = ".NET";
		s.DebuggerRuntimeLanguages[".NET"] = "Visual Basic";
		s.DebuggerRuntimeLanguages[".NET Framework"] = "C#";
		s.DebuggerCallStackShowFunctionOffset = false;
		s.DebuggerCallStackLanguage = "Visual Basic";
		s.DebuggerOutputShowModuleLoadEvents = false;
		s.DebuggerOutputShowMdaMessages = false;
		s.DebuggerMemoryFontFamily = "MonoTest";
		s.DebuggerMemoryFontSize = 18;
		s.DebuggerMemoryGroupSize = 4;
		s.BackgroundImageApplyToHexViewer = false;
		var options = session.Vm.BuildDebuggerSettingsOptions();
		Assert.False(options.ShowReturnValues);
		Assert.Equal("Visual Basic", options.EvaluatorLanguage);
		Assert.Equal(".NET", options.RuntimeLanguage);
		Assert.False(options.CallStackShowFunctionOffset);
		Assert.Equal("Visual Basic", options.CallStackLanguage);
		Assert.False(options.OutputCategories.ShowModuleLoadEvents);
		Assert.False(options.OutputCategories.ShowMdaMessages);
		session.Vm.ApplySettings(s);
		Assert.Equal("MonoTest", session.Vm.DebuggerMemoryFontFamily);
		Assert.Equal(18, session.Vm.DebuggerMemoryFontSize);
		Assert.Equal(4, session.Vm.DebuggerMemoryGroupSize);
		Assert.False(session.Vm.DebuggerMemoryShowAscii == false); // ensure properties exist and round-trip below
		var clone = s.Clone();
		Assert.Equal("Visual Basic", clone.DebuggerRuntimeLanguages[".NET"]);
		Assert.Equal("C#", clone.DebuggerRuntimeLanguages[".NET Framework"]);
		Assert.False(clone.BackgroundImageApplyToHexViewer);
	}

	[AvaloniaFact]
	public void SettingsDialog_DebuggerPage_RuntimeLanguageCombosAndMemoryPageAreWired()
	{
		using var session = new TestSession(createWindow: false);
		var dialog = new SettingsDialog(session.Vm);
		dialog.Show();
		try
		{
			Assert.True(dialog.SelectCategoryByKey("debugger.general"));
			ForceRender(dialog);
			var runtime = dialog.FindControl<ComboBox>("DebuggerRuntimeCombo")!;
			var language = dialog.FindControl<ComboBox>("DebuggerLanguageCombo")!;
			Assert.True(runtime.ItemCount >= 4);
			Assert.Equal(".NET", runtime.SelectedItem);
			Assert.Contains("C#", language.Items.Cast<object>().Select(i => i.ToString()));
			Assert.Contains("Visual Basic", language.Items.Cast<object>().Select(i => i.ToString()));
			runtime.SelectedItem = ".NET Framework";
			Dispatcher.UIThread.RunJobs();
			language.SelectedItem = "Visual Basic";
			Dispatcher.UIThread.RunJobs();
			Assert.Equal("Visual Basic", dialog.WorkingSettings.DebuggerRuntimeLanguages[".NET Framework"]);
			Assert.Equal(".NET Framework", dialog.WorkingSettings.DebuggerRuntimeSelection);
			Assert.True(dialog.SelectCategoryByKey("hexeditor.memory"));
			ForceRender(dialog);
			// Debugger Memory page exposes bytes per row, ASCII, lower-case, group size, font and background.
			var visibleTexts = dialog.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
			Assert.Contains(visibleTexts, t => t.Contains("Debugger Memory", StringComparison.Ordinal));
			var checks = dialog.GetVisualDescendants().OfType<CheckBox>().Where(c => c.IsEffectivelyVisible).Select(c => c.Content?.ToString() ?? "").ToList();
			Assert.Contains(checks, c => c.Contains("Show ASCII column"));
			Assert.Contains(checks, c => c.Contains("Use lower-case hexadecimal digits"));
			Assert.Contains(checks, c => c.Contains("background image", StringComparison.OrdinalIgnoreCase));
			CapturePng(dialog, "settings-p0-debugger-language");
		}
		finally
		{
			dialog.Close();
		}
	}

	[AvaloniaFact]
	public void DebugMenu_HasNewProcessCommands_AndRenderedDebuggerMemoryFrame()
	{
		using var session = new TestSession(createWindow: true);
		Assert.NotNull(session.Window);
		Dispatcher.UIThread.RunJobs();
		var menuHeaders = session.Window!.GetVisualDescendants().OfType<MenuItem>()
			.Select(m => m.Header?.ToString() ?? "")
			.ToList();
		// Top-level menus are logical children; include logical descendants too.
		menuHeaders.AddRange(session.Window.GetLogicalDescendants().OfType<MenuItem>().Select(m => m.Header?.ToString() ?? ""));
		Assert.Contains(menuHeaders, h => h.Contains("Detach All", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(menuHeaders, h => h.Contains("Terminate All", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(menuHeaders, h => h.Contains("Break All Processes", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(menuHeaders, h => h.Contains("Continue All", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(menuHeaders, h => h.Contains("Step Into Current Process", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(menuHeaders, h => h.Contains("Step Over Current Process", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(menuHeaders, h => h.Contains("Step Out Current Process", StringComparison.OrdinalIgnoreCase));

		var service = new FakeEngineService();
		var window = new DebuggerWindow(session.Vm, null, new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions()), service) { Width = 1280, Height = 1000 };
		window.Show();
		try
		{
			Assert.True(window.ViewModel.LaunchAsync(SampleProgramPath, null, true).GetAwaiter().GetResult());
			window.ViewModel.WaitForStoppedAsync(3000).GetAwaiter().GetResult();
			Assert.True(window.ViewModel.ShowMemoryWindowAsync(0, 0x1000, 16, "P0 sample").GetAwaiter().GetResult());
			window.ViewModel.MemoryFindText = "4D 5A";
			window.ViewModel.FindMemoryNext();
			ForceRender(window);
			CapturePng(window, "debugger-p0-memory");
			Assert.NotNull(window.FindControl<ComboBox>("MemoryWindowSelector"));
			Assert.NotNull(window.FindControl<TextBox>("MemoryFindBox"));
			Assert.NotNull(window.FindControl<Button>("MemorySaveButton"));
			Assert.NotNull(window.FindControl<CheckBox>("ShowMdaCheck"));
			Assert.NotNull(window.FindControl<CheckBox>("ShowModuleLoadCheck"));
		}
		finally
		{
			window.Close();
		}
	}

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		var size = new Size(Math.Max(800, window.Width), Math.Max(600, window.Height));
		window.Measure(size);
		window.Arrange(new Rect(size));
		window.UpdateLayout();
		Dispatcher.UIThread.RunJobs();
	}

	private static string ArtifactDirectory
	{
		get
		{
			string dir = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
			Directory.CreateDirectory(dir);
			return dir;
		}
	}

	private static void CapturePng(Window window, string name)
	{
		ForceRender(window);
		string path = Path.Combine(ArtifactDirectory, name + ".png");
		try
		{
			var pixelSize = new PixelSize(Math.Max(1, (int)window.Bounds.Width), Math.Max(1, (int)window.Bounds.Height));
			using var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
			bitmap.Render(window);
			bitmap.Save(path, PngBitmapEncoderOptions.Default);
		}
		catch
		{
			// Rendering capture is best effort in headless runs.
		}
	}
}
