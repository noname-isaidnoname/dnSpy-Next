using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using dnlib.DotNet;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.App.ViewModels;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class DebuggerFollowupTests
{
	private sealed class FollowupFakeService : IAdvancedDapDebuggerService, IDapExtendedDebuggerService, IDapThreadFreezeService,
		IDapAttachRequestService, IDapReloadAllMethodBodiesService, IDapModuleDebuggerService, IDapModuleBreakpointService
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
		public List<DebuggerModuleInfo> ModuleItems { get; } = new();
		public List<DapLaunchRequest> LaunchRequests { get; } = new();
		public DebuggerAttachRequest? LastAttachRequest { get; private set; }
		public List<string?> ReloadAllMethodBodiesCalls { get; } = new();
		public List<IReadOnlyList<DapModuleBreakpointSpec>> ModuleBreakpointSyncs { get; } = new();
		public event EventHandler? ModulesChanged;
		public IReadOnlyList<DebuggerModuleInfo> Modules => ModuleItems;
		public void RaiseModulesChanged() => ModulesChanged?.Invoke(this, EventArgs.Empty);
		public List<int> FrozenThreads { get; } = new();
		public List<int> ThawedThreads { get; } = new();
		public bool StopOnLaunch { get; set; } = true;

		public string? FindNetCoreDbgPath() => "/fake/netcoredbg";

		public Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default) =>
			LaunchAsync(new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry), cancellationToken);

		public Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default)
		{
			LaunchRequests.Add(request);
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

		public Task<DebugSessionInfo> AttachAsync(DebuggerAttachRequest request, CancellationToken cancellationToken = default)
		{
			LastAttachRequest = request;
			CurrentSession = new DebugSessionInfo("attached-request", request.ProcessId, "process:" + request.ProcessId, "Running", DateTimeOffset.UtcNow);
			return Task.FromResult(CurrentSession);
		}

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
		public Task<DebugDisassemblyResult> DisassembleAsync(ulong address, int instructionCount = 32, CancellationToken cancellationToken = default)
		{
			if (DisassemblyInstructions.Count == 0)
				return Task.FromResult(new DebugDisassemblyResult(false, Array.Empty<DebugDisassemblyInstruction>(), "unsupported", true));
			string text = DisassemblerSettingsStore.Current.SyntaxStyle switch
			{
				DisassemblySyntaxStyle.Nasm => "mov_nasm eax, 1",
				DisassemblySyntaxStyle.Gas => "movl $1, %eax",
				_ => "mov_masm eax, 1",
			};
			var instructions = DisassemblyInstructions
				.Select(i => i with { Instruction = i.Instruction.Length == 0 ? text : i.Instruction })
				.Take(Math.Max(1, instructionCount))
				.ToList();
			return Task.FromResult(new DebugDisassemblyResult(true, instructions, Source: "Fake disassembler"));
		}
		public List<DebugDisassemblyInstruction> DisassemblyInstructions { get; set; } = new();
		public Task<DebugEngineOperationResult> ReloadAllMethodBodiesAsync(string? modulePath = null, CancellationToken cancellationToken = default)
		{
			ReloadAllMethodBodiesCalls.Add(modulePath);
			return Task.FromResult(new DebugEngineOperationResult(true, true));
		}
		public Task SetModuleBreakpointsAsync(IReadOnlyList<DapModuleBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
		{
			ModuleBreakpointSyncs.Add(breakpoints.ToList());
			return Task.CompletedTask;
		}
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

	[AvaloniaFact]
	public async Task DebuggerWindow_AppliesLiveSettings_FormattingCallStackOutputLanguageAndLaunchFlags()
	{
		using var session = new Session();
		var fake = new FollowupFakeService();
		fake.Frames.Add(new DebugStackFrameInfo(1, "FakeApp.Main()", "/tmp/Program.cs", 13, 1, "FakeApp", FunctionOffset: 16, InstructionPointer: 0x1234));
		fake.Locals.Add(new DebugVariableInfo("value", "4660", "int", 0, false));
		var options = new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions());
		var vm = new DebuggerWindowViewModel(session.Vm, null, options, fake);
		try
		{
			Assert.True(await vm.LaunchRequestAsync(new DapLaunchRequest(typeof(DebuggerFollowupTests).Assembly.Location)));
			Assert.True(await vm.WaitForStoppedAsync());
			var value = vm.RootVariables.SelectMany(Flatten).Single(n => n.Name == "value");
			Assert.Contains("0x00001234", value.DisplayText);
			Assert.Contains("Native=0x1234", vm.StackFrames[0].DisplayText);
			Assert.True(vm.SyntaxHighlight);

			var changed = session.Settings.Current.Clone();
			changed.DebuggerUseHexadecimal = false;
			changed.DebuggerUseDigitSeparators = true;
			changed.DebuggerSyntaxHighlight = false;
			changed.DebuggerHideDeprecatedError = true;
			changed.DebuggerCallStackShowModuleNames = false;
			changed.DebuggerCallStackShowDeclaringType = false;
			changed.DebuggerCallStackShowReturnType = false;
			changed.DebuggerCallStackShowIntrinsicKeywords = false;
			changed.DebuggerCallStackShowTokens = false;
			changed.DebuggerCallStackShowFunctionOffset = true;
			changed.DebuggerCallStackLanguage = "Visual Basic";
			changed.DebuggerOutputShowProgramStdout = false;
			changed.DebuggerRuntimeSelection = ".NET Framework";
			changed.DebuggerRuntimeLanguages[".NET"] = "C#";
			changed.DebuggerRuntimeLanguages[".NET Framework"] = "Visual Basic";
			changed.DebuggerEvaluatorLanguage = "Visual Basic";
			changed.DebuggerStopAtEntryDefault = true;
			session.Vm.ApplySettings(changed);

			Assert.False(vm.Settings.UseHexadecimal);
			Assert.True(vm.Settings.UseDigitSeparators);
			Assert.False(vm.SyntaxHighlight);
			Assert.True(vm.HideDeprecatedError);
			Assert.Equal("Visual Basic", vm.SelectedEvaluatorLanguage);
			Assert.False(vm.CallStackShowModuleNames);
			Assert.False(vm.ShowProgramStdout);
			Assert.True(vm.StopAtEntry);
			Assert.Equal("value = 4_660 : int", value.DisplayText);
			var frameText = vm.StackFrames[0].DisplayText;
			Assert.DoesNotContain("[FakeApp]", frameText);
			Assert.Contains("Native=4_660", frameText);

			vm.SelectedEvaluatorLanguage = "C#";
			Assert.Equal("C#", session.Settings.Current.DebuggerRuntimeLanguages[".NET Framework"]);
			Assert.Equal("C#", session.Settings.Current.DebuggerRuntimeLanguages[".NET"]);

			changed = session.Settings.Current.Clone();
			changed.DebuggerEvaluatorLanguage = "C#";
			changed.DebuggerPropertyEvalAndFunctionCalls = false;
			changed.DebuggerUseStringConversionFunction = false;
			changed.DebuggerEnableManagedDebuggingAssistants = false;
			changed.DebuggerAsyncDebugging = false;
			changed.DebuggerUseMemoryModules = true;
			changed.DebuggerSuppressJITOptimizationProgramModules = false;
			changed.DebuggerSuppressJITOptimizationSystemModules = false;
			changed.DebuggerIgnoreBreakInstructions = true;
			changed.DebuggerPreventManagedDebuggerDetection = false;
			session.Vm.ApplySettings(changed);
			Assert.True(await vm.LaunchRequestAsync(new DapLaunchRequest(typeof(DebuggerFollowupTests).Assembly.Location)));
			var launched = fake.LaunchRequests[^1];
			Assert.False(launched.PropertyEvalAndFunctionCalls);
			Assert.False(launched.UseStringConversionFunction);
			Assert.False(launched.EnableManagedDebuggingAssistants);
			Assert.False(launched.AsyncDebugging);
			Assert.True(launched.UseMemoryModules);
			Assert.False(launched.SuppressJitOptimizationProgramModules);
			Assert.False(launched.SuppressJitOptimizationSystemModules);
			Assert.True(launched.IgnoreBreakInstructions);
			Assert.False(launched.PreventManagedDebuggerDetection);
		}
		finally
		{
			vm.Dispose();
		}
	}

	private static IEnumerable<VariableNodeViewModel> Flatten(VariableNodeViewModel node)
	{
		yield return node;
		foreach (var child in node.Children.SelectMany(Flatten))
			yield return child;
	}

	[AvaloniaFact]
	public void DebuggerProgramOptionsCache_RoundTripsConnectionAndMonoFields()
	{
		using var session = new Session();
		session.Vm.DebuggerProgramOptionsCache.Store("/tmp/UnityPlayer.exe", new DebugProgramCachedOptions(
			"--args", "/tmp/work", new Dictionary<string, string> { ["A"] = "1" }, DapBreakAtKind.EntryPoint,
			"11.0.1", DebugProgramEngines.UnityConnect, false, null, null, 7)
		{
			ConnectionAddress = "10.0.0.2",
			ConnectionPort = 55555,
			ProcessIsSuspended = true,
			MonoExecutablePath = "/usr/bin/mono",
		});
		var saved = Assert.Single(session.Settings.Current.DebuggerProgramOptions);
		Assert.Equal("10.0.0.2", saved.ConnectionAddress);
		Assert.Equal(55555, saved.ConnectionPort);
		Assert.True(saved.ProcessIsSuspended);
		Assert.Equal("/usr/bin/mono", saved.MonoExecutablePath);
		Assert.Equal(DebugProgramEngines.UnityConnect, saved.EngineId);
		session.Settings.Save();
		var reloaded = new SettingsService(session.ProfileDirectory);
		reloaded.Load();
		saved = Assert.Single(reloaded.Current.DebuggerProgramOptions);
		Assert.Equal("10.0.0.2", saved.ConnectionAddress);
		Assert.Equal(55555, saved.ConnectionPort);
		Assert.True(saved.ProcessIsSuspended);
		Assert.Equal("/usr/bin/mono", saved.MonoExecutablePath);
	}

	[AvaloniaFact]
	public async Task DebuggerWindow_DisassemblyPane_ConsumesDisassemblerDisplayOptions()
	{
		DisassemblerSettingsStore.Reset();
		try
		{
			using var session = new Session();
			var fake = new FollowupFakeService();
			fake.DisassemblyInstructions = new List<DebugDisassemblyInstruction>
			{
				new(0x1000, "ret", new byte[] { 0xC3 }),
				new(0x1001, "mov eax, 1", new byte[] { 0xB8, 0x01, 0x00, 0x00, 0x00 }),
			};
			var vm = new DebuggerWindowViewModel(session.Vm, null, new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions()), fake);
			try
			{
				Assert.True(await vm.LaunchRequestAsync(new DapLaunchRequest(typeof(DebuggerFollowupTests).Assembly.Location)));
				Assert.True(await vm.WaitForStoppedAsync());
				DisassemblerSettingsStore.Update(new DisassemblerSettings
				{
					SyntaxStyle = DisassemblySyntaxStyle.Masm,
					ShowInstructionAddress = true,
					ShowInstructionBytes = true,
					AddLabels = true,
					EmptyLineBetweenBasicBlocks = true,
					ShowILCode = true,
				});
				Assert.True(await vm.DisassembleAtAsync(0x1000, 2, "test"));
				Assert.True(vm.DisassemblyShowAddressColumn);
				Assert.True(vm.DisassemblyShowBytesColumn);
				Assert.Contains(vm.DisassemblyLines, l => l.Kind == DisassemblyRowKind.Label);
				Assert.Contains(vm.DisassemblyLines, l => l.Kind == DisassemblyRowKind.Blank);
				Assert.Contains(vm.DisassemblyLines, l => l.AddressText.Contains("0x1000"));
				Assert.Contains(vm.DisassemblyLines, l => l.BytesText.Contains("C3"));

				DisassemblerSettingsStore.Update(new DisassemblerSettings
				{
					SyntaxStyle = DisassemblySyntaxStyle.Gas,
					ShowInstructionAddress = false,
					ShowInstructionBytes = false,
					AddLabels = false,
					EmptyLineBetweenBasicBlocks = false,
					ShowILCode = false,
				});
				Dispatcher.UIThread.RunJobs();
				Assert.False(vm.DisassemblyShowAddressColumn);
				Assert.False(vm.DisassemblyShowBytesColumn);
				Assert.DoesNotContain(vm.DisassemblyLines, l => l.Kind == DisassemblyRowKind.Label);
				Assert.DoesNotContain(vm.DisassemblyLines, l => l.Kind == DisassemblyRowKind.Blank);
				Assert.All(vm.DisassemblyLines, l => Assert.True(string.IsNullOrEmpty(l.AddressText)));
				Assert.All(vm.DisassemblyLines, l => Assert.True(string.IsNullOrEmpty(l.BytesText)));

				fake.Frames.Add(new DebugStackFrameInfo(1, "FakeApp.Main()", "/tmp/Program.cs", 13, 1, "FakeApp"));
				fake.EmitStopped(new DebugStopEvent("breakpoint", 7, null));
				Assert.True(await vm.WaitForStoppedAsync());
				Assert.False(await vm.ShowDisassemblyForCurrentFrameAsync());
				Assert.Contains("Show IL code is off", vm.DisassemblyStatusText);
			}
			finally
			{
				vm.Dispose();
			}
		}
		finally
		{
			DisassemblerSettingsStore.Reset();
		}
	}

	[AvaloniaFact]
	public async Task DebuggerWindow_AttachRequest_CarriesEngineAndAgentMetadata()
	{
		using var session = new Session();
		var fake = new FollowupFakeService();
		var vm = new DebuggerWindowViewModel(session.Vm, null, new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions()), fake);
		try
		{
			var request = new DebuggerAttachRequest(1234, DebugProgramEngines.UnityConnect, "10.0.0.5", 55555, ProcessIsSuspended: true, MonoExecutablePath: "/usr/bin/mono");
			Assert.True(await vm.AttachAsync(request));
			Assert.Equal(request, fake.LastAttachRequest);
			Assert.Equal(1234, vm.ActiveProcess?.ProcessId);
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task DebuggerWindow_ObjectIds_MakeEvaluateDeleteAndRefresh()
	{
		using var session = new Session();
		var fake = new FollowupFakeService();
		fake.Frames.Add(new DebugStackFrameInfo(1, "FakeApp.Main()", "/tmp/Program.cs", 13, 1, "FakeApp"));
		fake.Locals.Add(new DebugVariableInfo("obj", "FakeApp.Obj", "FakeApp.Obj", 101, true));
		var vm = new DebuggerWindowViewModel(session.Vm, null, new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions()), fake);
		try
		{
			Assert.True(await vm.LaunchRequestAsync(new DapLaunchRequest(typeof(DebuggerFollowupTests).Assembly.Location)));
			Assert.True(await vm.WaitForStoppedAsync());
			var node = vm.RootVariables.SelectMany(Flatten).Single(n => n.Name == "obj");
			vm.SelectedVariable = node;
			Assert.True(vm.CanMakeObjectId(node));
			Assert.False(vm.CanDeleteObjectId(node));
			Assert.True(await vm.MakeObjectIdAsync(node));
			Assert.Equal(1u, node.ObjectId);
			Assert.EndsWith(" {$1}", node.DisplayText);
			Assert.Equal(1, vm.ObjectIdCount);
			Assert.True(vm.CanDeleteObjectId(node));

			Assert.True(await vm.RefreshInspectionAsync());
			var refreshed = vm.RootVariables.SelectMany(Flatten).Single(n => n.Name == "obj");
			Assert.Equal(1u, refreshed.ObjectId);
			var eval = await vm.EvaluateAsync("$1");
			Assert.NotNull(eval);
			Assert.True(eval!.Success);
			Assert.Equal("FakeApp.Obj", eval.Result);
			Assert.Equal("FakeApp.Obj", eval.Type);

			Assert.True(await vm.DeleteObjectIdAsync(refreshed));
			Assert.Null(refreshed.ObjectId);
			Assert.Equal(0, vm.ObjectIdCount);
			var missing = await vm.EvaluateAsync("$1");
			Assert.NotNull(missing);
			Assert.False(missing!.Success);
			Assert.Contains("Unknown object ID", missing.Error ?? "");
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task DebuggerWindow_ModulesPane_RenamePersistenceReloadAllAndMemoryBackgroundWiring()
	{
		using var session = new Session();
		var fake = new FollowupFakeService();
		fake.ModuleItems.Add(new DebuggerModuleInfo("m1", "Sample.dll", "/tmp/Sample.dll", "Symbols loaded.", false, true, "1.0",
			Address: 0x1000, Size: 0x100, IsDynamic: false, AppDomainName: "Default", ProcessName: "app", LoadOrder: 1));
		var window = new DebuggerWindow(session.Vm, null, new DebuggerWindowOptions(session.Vm.BuildDebuggerSettingsOptions()), fake);
		window.Show();
		try
		{
			await window.ShowModulesDialogAsync();
			Assert.True(window.ViewModel.ShowModulesPane);
			Assert.NotNull(window.ViewModel.ModulesViewModel);
			Assert.NotNull(window.FindControl<Control>("ModulesPane"));
			Assert.True(window.OpenDebuggerToolWindow("Modules"));
			Assert.True(window.FocusDebuggerPane("Modules"));
			var modulesVm = window.ViewModel.ModulesViewModel!;
			var moduleRow = Assert.Single(modulesVm.Items);
			Assert.Equal("Sample.dll", moduleRow.Name);
			Assert.Equal("0x1000", moduleRow.AddressText);
			var bp = modulesVm.ModuleBreakpoints.Add();
			bp.NamePattern = "Sample*.dll";
			bp.ProcessName = "app";
			bp.AppDomainName = "Default";
			bp.Order = 2;
			Dispatcher.UIThread.RunJobs();
			var saved = Assert.Single(session.Settings.Current.DebuggerModuleBreakpoints);
			Assert.Equal("Sample*.dll", saved.NamePattern);
			Assert.Equal("app", saved.ProcessName);
			Assert.Equal("Default", saved.AppDomainName);
			Assert.Contains(fake.ModuleBreakpointSyncs, sync => sync.Any(s => s.NamePattern == "Sample*.dll" && s.ProcessName == "app" && s.AppDomainName == "Default"));

			fake.AdapterCapabilities = fake.AdapterCapabilities with { SupportsReloadAllMethodBodies = true };
			int syncCountBeforeLaunch = fake.ModuleBreakpointSyncs.Count;
			Assert.True(await window.ViewModel.LaunchRequestAsync(new DapLaunchRequest(typeof(DebuggerFollowupTests).Assembly.Location)));
			Assert.True(await window.ViewModel.WaitForStoppedAsync());
			Assert.True(fake.ModuleBreakpointSyncs.Count > syncCountBeforeLaunch);
			Assert.True(window.ViewModel.CanReloadAllMethodBodies);
			Assert.True(await window.ViewModel.ReloadAllMethodBodiesAsync("/tmp/Sample.dll"));
			Assert.Equal(new string?[] { "/tmp/Sample.dll" }, fake.ReloadAllMethodBodiesCalls);

			var hex = window.FindControl<HexView>("MemoryHexView");
			Assert.NotNull(hex);
			Assert.True(hex!.IsDebuggerMemoryView);
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}
}
