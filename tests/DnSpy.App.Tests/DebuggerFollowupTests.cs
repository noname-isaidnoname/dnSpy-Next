using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using dnlib.DotNet;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class DebuggerFollowupTests
{
	private sealed class FollowupFakeService : IAdvancedDapDebuggerService, IDapExtendedDebuggerService, IDapThreadFreezeService
	{
		public event EventHandler<DebugStopEvent>? Stopped;
#pragma warning disable CS0067 // Events required by the debugger contracts; this fake does not raise them.
		public event EventHandler? Continued;
		public event EventHandler<string>? OutputReceived;
		public event EventHandler<DebugOutputEvent>? OutputEntryReceived;
#pragma warning restore CS0067
		public event EventHandler<DebugSessionInfo>? SessionChanged;
#pragma warning disable CS0067 // Events required by the debugger contracts; this fake does not raise them.
		public event EventHandler? Terminated;
#pragma warning restore CS0067

		public DebugSessionInfo? CurrentSession { get; private set; }
		public bool IsStopped { get; private set; }
		public DebuggerAdapterCapabilities AdapterCapabilities { get; set; } = new(
			SupportsConditionalBreakpoints: true,
			SupportsExceptionFilterOptions: true,
			SupportsFunctionBreakpoints: true,
			SupportsSetVariable: true)
		{
			SupportsReadMemoryRequest = true,
			SupportsFreezeThread = true,
			SupportsThawThread = true,
		};
		public List<DebugStackFrameInfo> Frames { get; } = new();
		public List<DebugVariableInfo> Locals { get; } = new();
		public List<int> FrozenThreads { get; } = new();
		public List<int> ThawedThreads { get; } = new();
		public bool StopOnLaunch { get; set; } = true;

		public string? FindNetCoreDbgPath() => "/fake/netcoredbg";

		public Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default) =>
			LaunchAsync(new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry), cancellationToken);

		public Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default)
		{
			CurrentSession = new DebugSessionInfo("followup", 4242, request.ProgramPath, "Running", DateTimeOffset.UtcNow);
			IsStopped = false;
			if (StopOnLaunch)
				EmitStopped(new DebugStopEvent("breakpoint", 7, null));
			return Task.FromResult(CurrentSession);
		}

		public void EmitStopped(DebugStopEvent stop)
		{
			IsStopped = true;
			if (CurrentSession is not null)
			{
				CurrentSession = CurrentSession with { State = "Stopped" };
				SessionChanged?.Invoke(this, CurrentSession);
			}
			Stopped?.Invoke(this, stop);
		}

		public Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default) =>
			Task.FromResult(CurrentSession = new DebugSessionInfo("attached", processId, "process:" + processId, "Running", DateTimeOffset.UtcNow));

		public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugBreakpointInfo>>(Array.Empty<DebugBreakpointInfo>());

		public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugBreakpointInfo>>(Array.Empty<DebugBreakpointInfo>());

		public Task SetExceptionBreakpointsAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task DetachAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

		public Task<DebugSetVariableResult> SetVariableWithResultAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugSetVariableResult(true, value, "int", null));

		public Task<bool> SetVariableAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) => Task.FromResult(true);
		public Task ContinueAsync(CancellationToken cancellationToken = default) { IsStopped = false; return Task.CompletedTask; }
		public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task StepOverAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task StepIntoAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task StepOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugThreadInfo>>(new[] { new DebugThreadInfo(7, "Main") });
		public Task<IReadOnlyList<DebugStackFrameInfo>> GetStackTraceAsync(int threadId, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugStackFrameInfo>>(Frames.ToArray());
		public Task<IReadOnlyList<DebugScopeInfo>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugScopeInfo>>(new[] { new DebugScopeInfo("Locals", 100, false) });
		public Task<IReadOnlyList<DebugVariableInfo>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugVariableInfo>>(variablesReference == 100 ? Locals.ToArray() : Array.Empty<DebugVariableInfo>());
		public Task<DebugEvaluateResult> EvaluateAsync(int frameId, string expression, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugEvaluateResult(false, null, null, 0, "not evaluated in fake"));
		public Task<DebugMemoryReadResult> ReadMemoryAsync(ulong address, int count, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugMemoryReadResult(true, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, address, null, false, "fake"));
		public Task<DebugThreadFreezeResult> FreezeThreadAsync(int threadId, CancellationToken cancellationToken = default)
		{
			FrozenThreads.Add(threadId);
			return Task.FromResult(DebugThreadFreezeResult.Ok());
		}
		public Task<DebugThreadFreezeResult> ThawThreadAsync(int threadId, CancellationToken cancellationToken = default)
		{
			ThawedThreads.Add(threadId);
			return Task.FromResult(DebugThreadFreezeResult.Ok());
		}
		public Task<DebugDisassemblyResult> DisassembleAsync(ulong address, int instructionCount = 32, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(), "unsupported", true));
		public Task<DebugInstructionPointerResult> ResolveInstructionPointerAsync(int threadId, int frameIndex, DebugStackFrameInfo frame, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugInstructionPointerResult(false, 0, null, "unsupported"));
		public Task<DebugModuleRangesResult> GetModuleRangesAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugModuleRangesResult(false, Array.Empty<DebugModuleRangeInfo>(), "unsupported"));
		public Task<DebugGotoTargetsResult> GotoTargetsAsync(string filePath, int line, int? column = null, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugGotoTargetsResult(false, Array.Empty<DebugGotoTargetInfo>(), "unsupported", true));
		public Task<DebugSetNextStatementResult> SetNextStatementAsync(int threadId, string filePath, int line, int? column = null, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugSetNextStatementResult(false, null, "unsupported", true));
		public Task<DebugEngineOperationResult> UnwindToFrameAsync(int threadId, int frameId, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugEngineOperationResult(false, true, "unsupported"));
		public Task<DebugEngineOperationResult> ApplyEditAndContinueAsync(IReadOnlyList<DebugManagedEdit> edits, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DebugEngineOperationResult(false, true, "unsupported"));
		public Task TerminateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public void Dispose() { }
	}

	private sealed class Session : IDisposable
	{
		public Session()
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-followup-" + Guid.NewGuid().ToString("N"));
			Settings = new SettingsService(ProfileDirectory);
			Vm = new MainWindowViewModel(Settings, new HeadlessDialogService());
			Vm.ApplyTheme(ThemeKind.Dark);
		}

		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public MainWindowViewModel Vm { get; }

		public void Dispose()
		{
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

	[AvaloniaFact]
	public async Task StackFrame_IntrinsicAttribute_PopulatesIntrinsicKeywordsFromResolvedMethodDef()
	{
		using var session = new Session();
		string libraryPath = typeof(DnSpy.SampleLibrary.IntrinsicSample).Assembly.Location;
		Assert.True(await session.Vm.OpenAssemblyAsync(libraryPath, showErrors: false));
		Dispatcher.UIThread.RunJobs();

		// Direct metadata mapping test with the sample method carrying [Intrinsic].
		using (var module = ModuleDefMD.Load(libraryPath))
		{
			var type = module.Types.FirstOrDefault(t => t.FullName == "DnSpy.SampleLibrary.IntrinsicSample");
			Assert.NotNull(type);
			var method = type!.Methods.FirstOrDefault(m => m.Name == "IntrinsicAdd");
			Assert.NotNull(method);
			string keywords = DebuggerIntrinsicMetadata.GetIntrinsicKeywords(method);
			Assert.Contains("Intrinsic", keywords, StringComparison.OrdinalIgnoreCase);
		}

		var fake = new FollowupFakeService();
		fake.Frames.Add(new DebugStackFrameInfo(1,
			"DnSpy.SampleLibrary.IntrinsicSample.IntrinsicAdd(int, int)",
			Path.Combine(Path.GetDirectoryName(libraryPath)!, "IntrinsicSample.cs"), 17, 1, "DnSpy.SampleLibrary.dll"));
		var vm = new DebuggerWindowViewModel(session.Vm, null, null, fake);
		try
		{
			Assert.True(await vm.LaunchRequestAsync(new DapLaunchRequest(libraryPath)));
			Assert.True(await vm.WaitForStoppedAsync());
			var frame = Assert.Single(vm.StackFrames);
			Assert.NotEqual(0, frame.Token);
			Assert.Contains("Intrinsic", frame.IntrinsicKeywords, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("Intrinsic", frame.IntrinsicKeyword, StringComparison.OrdinalIgnoreCase);
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task FreezeThaw_AndShowInMemory_UseCapabilitiesAndServicePassthrough()
	{
		using var session = new Session();
		var fake = new FollowupFakeService();
		fake.Frames.Add(new DebugStackFrameInfo(1, "FakeApp.Main()", "Program.cs", 13, 1, "FakeApp"));
		fake.Locals.Add(new DebugVariableInfo("ptr", "0x1000", "System.IntPtr", 0, false, "0x1000"));
		var vm = new DebuggerWindowViewModel(session.Vm, null, null, fake);
		try
		{
			Assert.True(await vm.LaunchRequestAsync(new DapLaunchRequest(typeof(DebuggerFollowupTests).Assembly.Location)));
			Assert.True(await vm.WaitForStoppedAsync());
			Assert.True(vm.CanFreezeThreads);
			Assert.True(vm.CanThawThreads);
			Assert.True(vm.CanShowInMemoryCore);

			var thread = Assert.Single(vm.Threads);
			Assert.True(await vm.FreezeThreadAsync(thread));
			Assert.True(thread.IsFrozen);
			Assert.Equal(new[] { 7 }, fake.FrozenThreads);
			Assert.True(await vm.ThawThreadAsync(thread));
			Assert.False(thread.IsFrozen);
			Assert.Equal(new[] { 7 }, fake.ThawedThreads);

			var node = vm.RootVariables.SelectMany(s => s.Children).Single(n => n.Name == "ptr");
			Assert.Equal("0x1000", node.MemoryReference);
			Assert.True(node.CanShowInMemory);
			var read = await vm.ShowInMemoryCoreAsync(node);
			Assert.NotNull(read);
			Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, read!.Bytes);
			Assert.Contains("DE AD BE EF", vm.LastMemoryText);
		}
		finally
		{
			vm.Dispose();
		}
	}
}
