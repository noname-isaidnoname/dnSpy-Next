using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class DebuggerParity2Tests
{
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private static string FindRepoRoot()
	{
		var current = new DirectoryInfo(AppContext.BaseDirectory);
		while (current is not null)
		{
			if (File.Exists(Path.Combine(current.FullName, "samples", "DnSpy.SampleConsole", "Program.cs")) &&
				Directory.Exists(Path.Combine(current.FullName, "tools", "netcoredbg")))
				return current.FullName;
			current = current.Parent;
		}
		throw new InvalidOperationException($"Could not locate the dnSpy repository root from '{AppContext.BaseDirectory}'.");
	}

	private static string ValidProgramPath => typeof(DebuggerParity2Tests).Assembly.Location;
	private static string ValidWorkingDirectory => FindRepoRoot();

	private sealed class TestSession : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow? Window { get; }

		public TestSession(bool createWindow = false)
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-debugger-parity2-profile-" + Guid.NewGuid().ToString("N"));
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

	private sealed class FakeDapService : IAdvancedDapDebuggerService, IDapModuleDebuggerService
	{
		private int _sessionSequence;
		private int _breakpointSequence;
		private readonly List<DebuggerModuleInfo> _modules = new();

		public event EventHandler<DebugStopEvent>? Stopped;
		public event EventHandler? Continued;
		public event EventHandler<string>? OutputReceived;
		public event EventHandler<DebugOutputEvent>? OutputEntryReceived;
		public event EventHandler<DebugSessionInfo>? SessionChanged;
		public event EventHandler? Terminated;
		public event EventHandler? ModulesChanged;

		public DebugSessionInfo? CurrentSession { get; private set; }
		public bool IsStopped { get; private set; }
		public DebuggerAdapterCapabilities AdapterCapabilities { get; set; } = new(
			SupportsConditionalBreakpoints: true,
			SupportsExceptionFilterOptions: true,
			SupportsLogPoints: false,
			SupportsFunctionBreakpoints: false,
			SupportsSetVariable: true,
			ExceptionFilters: new[]
			{
				new DebuggerExceptionFilter("user-unhandled", "user-unhandled"),
				new DebuggerExceptionFilter("all", "all"),
			});
		public bool StopOnLaunch { get; set; }
		public string StopReasonOnLaunch { get; set; } = "breakpoint";
		public List<DapLaunchRequest> LaunchRequests { get; } = new();
		public List<DapBreakpointSpec[]> BreakpointSpecRequests { get; } = new();
		public List<DapExceptionSettings> ExceptionRequests { get; } = new();
		public List<DebugThreadInfo> Threads { get; } = new() { new DebugThreadInfo(7, "Main") };
		public List<DebugStackFrameInfo> Frames { get; } = new()
		{
			new DebugStackFrameInfo(1, "FakeApp.Main()", "Program.cs", 13, 1, "FakeApp"),
		};
		public List<DebugScopeInfo> Scopes { get; } = new()
		{
			new DebugScopeInfo("Locals", 100, false),
			new DebugScopeInfo("Globals", 200, true),
		};
		public Dictionary<int, List<DebugVariableInfo>> VariablesByReference { get; } = new();
		public Dictionary<string, DebugEvaluateResult> EvaluateResults { get; } = new(StringComparer.Ordinal);

		public IReadOnlyList<DebuggerModuleInfo> Modules
		{
			get
			{
				lock (_modules)
					return _modules.ToArray();
			}
		}

		public void SetModules(IEnumerable<DebuggerModuleInfo> modules)
		{
			lock (_modules)
			{
				_modules.Clear();
				_modules.AddRange(modules);
			}
			ModulesChanged?.Invoke(this, EventArgs.Empty);
		}

		public string? FindNetCoreDbgPath() => "/fake/netcoredbg";

		public Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default) =>
			LaunchAsync(new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry), cancellationToken);

		public Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default)
		{
			LaunchRequests.Add(request);
			_sessionSequence++;
			CurrentSession = new DebugSessionInfo(
				"fake2-" + _sessionSequence.ToString(CultureInfo.InvariantCulture),
				1000 + _sessionSequence,
				request.ProgramPath,
				"Running",
				DateTimeOffset.UtcNow);
			IsStopped = false;
			if (StopOnLaunch)
				EmitStopped(new DebugStopEvent(StopReasonOnLaunch, Threads[0].Id, null));
			return Task.FromResult(CurrentSession);
		}

		public Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default)
		{
			_sessionSequence++;
			CurrentSession = new DebugSessionInfo(
				"fake2-attach-" + _sessionSequence.ToString(CultureInfo.InvariantCulture),
				processId,
				"process:" + processId.ToString(CultureInfo.InvariantCulture),
				"Running",
				DateTimeOffset.UtcNow);
			IsStopped = false;
			return Task.FromResult(CurrentSession);
		}

		public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines, CancellationToken cancellationToken = default) =>
			SetBreakpointSpecsAsync(filePath, lines.Select(l => new DapBreakpointSpec(l)).ToList(), cancellationToken);

		public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointSpecsAsync(string filePath, IReadOnlyList<DapBreakpointSpec> breakpoints, CancellationToken cancellationToken = default)
		{
			var copy = breakpoints.ToArray();
			BreakpointSpecRequests.Add(copy);
			var result = new List<DebugBreakpointInfo>();
			foreach (var spec in copy)
			{
				if (!spec.Enabled)
					continue;
				_breakpointSequence++;
				result.Add(new DebugBreakpointInfo(_breakpointSequence, filePath, spec.Line, true, null));
			}
			return Task.FromResult<IReadOnlyList<DebugBreakpointInfo>>(result);
		}

		public Task SetExceptionBreakpointsAsync(DapExceptionSettings settings, CancellationToken cancellationToken = default)
		{
			var copy = new DapExceptionSettings(
				(settings.Filters ?? Array.Empty<string>()).ToArray(),
				settings.FilterOptions?.Select(o => o with { }).ToArray());
			ExceptionRequests.Add(copy);
			return Task.CompletedTask;
		}

		public Task DetachAsync(CancellationToken cancellationToken = default)
		{
			IsStopped = false;
			if (CurrentSession is not null)
				CurrentSession = CurrentSession with { State = "Exited" };
			return Task.CompletedTask;
		}

		public Task<DebugSetVariableResult> SetVariableWithResultAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default)
		{
			if (VariablesByReference.TryGetValue(variablesReference, out var list))
			{
				for (int i = 0; i < list.Count; i++)
				{
					if (string.Equals(list[i].Name, name, StringComparison.Ordinal))
					{
						var existing = list[i];
						list[i] = existing with { Value = value };
						return Task.FromResult(new DebugSetVariableResult(true, value, existing.Type, null));
					}
				}
			}
			return Task.FromResult(new DebugSetVariableResult(false, null, null, "missing"));
		}

		public Task<bool> SetVariableAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) =>
			SetVariableWithResultAsync(variablesReference, name, value, cancellationToken).ContinueWith(t => t.Result.Success);

		public Task ContinueAsync(CancellationToken cancellationToken = default)
		{
			IsStopped = false;
			if (CurrentSession is not null && CurrentSession.State != "Exited")
				CurrentSession = CurrentSession with { State = "Running" };
			return Task.CompletedTask;
		}

		public Task PauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task StepOverAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task StepIntoAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task StepOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
		public Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugThreadInfo>>(Threads.ToArray());
		public Task<IReadOnlyList<DebugStackFrameInfo>> GetStackTraceAsync(int threadId, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugStackFrameInfo>>(Frames.ToArray());
		public Task<IReadOnlyList<DebugScopeInfo>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugScopeInfo>>(Scopes.ToArray());
		public Task<IReadOnlyList<DebugVariableInfo>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default) =>
			Task.FromResult<IReadOnlyList<DebugVariableInfo>>(
				VariablesByReference.TryGetValue(variablesReference, out var list) ? list.ToArray() : Array.Empty<DebugVariableInfo>());

		public Task<DebugEvaluateResult> EvaluateAsync(int frameId, string expression, CancellationToken cancellationToken = default)
		{
			if (EvaluateResults.TryGetValue(expression, out var result))
				return Task.FromResult(result);
			return Task.FromResult(new DebugEvaluateResult(false, null, null, 0, "Evaluation failed."));
		}

		public Task TerminateAsync(CancellationToken cancellationToken = default)
		{
			IsStopped = false;
			if (CurrentSession is not null)
				CurrentSession = CurrentSession with { State = "Exited" };
			return Task.CompletedTask;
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

		public void Dispose()
		{
			_ = Continued;
			_ = Terminated;
			_ = OutputReceived;
			_ = OutputEntryReceived;
		}
	}

	private sealed class FakeModuleService : IDapModuleDebuggerService
	{
		private readonly List<DebuggerModuleInfo> _modules = new();
		public event EventHandler? ModulesChanged;
		public int SubscriberCount => ModulesChanged?.GetInvocationList().Length ?? 0;

		public IReadOnlyList<DebuggerModuleInfo> Modules
		{
			get
			{
				lock (_modules)
					return _modules.ToArray();
			}
		}

		public void SetModules(IEnumerable<DebuggerModuleInfo> modules)
		{
			lock (_modules)
			{
				_modules.Clear();
				_modules.AddRange(modules);
			}
			ModulesChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	private static byte[] CapturePng(Window window, string name)
	{
		ForceRender(window);
		var frame = window.CaptureRenderedFrame();
		Assert.NotNull(frame);
		Directory.CreateDirectory(ArtifactDirectory);
		string path = Path.Combine(ArtifactDirectory, name + ".png");
		frame!.Save(path, PngBitmapEncoderOptions.Default);
		byte[] bytes = File.ReadAllBytes(path);
		Assert.True(bytes.Length > 10_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
		return bytes;
	}

	private static IEnumerable<VariableNodeViewModel> Flatten(IEnumerable<VariableNodeViewModel> nodes)
	{
		foreach (var node in nodes)
		{
			yield return node;
			foreach (var child in Flatten(node.Children))
				yield return child;
		}
	}

	private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
	{
		var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
		while (DateTime.UtcNow < deadline)
		{
			if (condition())
				return true;
			await Task.Delay(5);
		}
		return condition();
	}

	[AvaloniaFact]
	public void BreakpointSettingsDialog_ParityFieldsFilterHelpAndMapping()
	{
		using var session = new TestSession(createWindow: false);
		Assert.Equal(new[] { "=", "Is a multiple of", ">=" }, BreakpointSettingsViewModel.HitCountKinds);
		Assert.Equal(new[] { "Is true", "When changed" }, BreakpointSettingsViewModel.ConditionKinds);
		Assert.Contains("ProcessId", BreakpointSettingsViewModel.FilterHelpText);
		Assert.Contains("MachineName", BreakpointSettingsViewModel.FilterHelpText);
		Assert.Contains("$ADDRESS", BreakpointSettingsViewModel.TracepointHelpText);
		Assert.Contains("$CALLSTACK", BreakpointSettingsViewModel.TracepointHelpText);
		Assert.Contains("$FUNCTION", BreakpointSettingsViewModel.TracepointHelpText);
		Assert.Contains("$PID", BreakpointSettingsViewModel.TracepointHelpText);
		Assert.Contains("$TID", BreakpointSettingsViewModel.TracepointHelpText);
		Assert.Contains("Escape sequences", BreakpointSettingsViewModel.TracepointHelpText);

		var spec = new DapBreakpointSpec(13, "a > 0", ">= 2", "trace {a}", true, "ProcessId > 0", DapBreakpointConditionKind.WhenChanged, false);
		var vm = BreakpointSettingsViewModel.ForEdit(ValidProgramPath, 13, spec);
		Assert.True(vm.ConditionEnabled);
		Assert.Equal(1, vm.ConditionKindIndex);
		Assert.Equal(DapBreakpointConditionKind.WhenChanged, vm.ConditionKind);
		Assert.True(vm.FilterEnabled);
		Assert.Equal("ProcessId > 0", vm.FilterText);
		Assert.False(vm.TraceContinue);
		Assert.Equal(2, vm.HitCountKindOptionIndex);
		Assert.Equal((int)DapHitCountKind.GreaterOrEqual, vm.HitCountKindIndex);
		Assert.False(vm.HasError);

		var dialog = new BreakpointSettingsDialog(vm);
		dialog.Show();
		try
		{
			Assert.Equal("Breakpoint Settings", dialog.Title);
			ForceRender(dialog);
			Assert.Equal(3, dialog.FindControl<ComboBox>("HitCountKindCombo")!.ItemCount);
			Assert.Equal(2, dialog.FindControl<ComboBox>("ConditionKindCombo")!.ItemCount);
			CapturePng(dialog, "debugger-breakpoint-settings-p2");

			vm.FilterText = "ProcessId ==";
			Assert.True(vm.HasFilterExpressionError);
			Assert.NotNull(vm.FilterExpressionError);
			Assert.True(vm.HasError);
			Assert.False(vm.CanAccept);
			Assert.False(dialog.TryAccept());

			vm.FilterText = "ProcessId == 0x1234 && ThreadName == \"Main Thread\"";
			Assert.False(vm.HasFilterExpressionError);
			Assert.False(vm.HasError);
			Assert.True(vm.CanAccept);

			// Combo option mapping: "=" -> Equal, "Is a multiple of" -> MultipleOf, ">=" -> GreaterOrEqual.
			vm.HitCountKindOptionIndex = 1;
			Assert.Equal(DapHitCountKind.MultipleOf, vm.HitCountKind);
			Assert.Equal((int)DapHitCountKind.MultipleOf, vm.HitCountKindIndex);
			Assert.True(vm.TryGetSpec(out var mappedSpec, out _, out _));
			Assert.Equal("% 2", mappedSpec.HitCondition);
			vm.HitCountKindOptionIndex = 2;
			Assert.Equal(DapHitCountKind.GreaterOrEqual, vm.HitCountKind);

			Assert.True(dialog.TryAccept());
			Assert.True(dialog.Accepted);
			Assert.NotNull(dialog.ResultSpec);
			Assert.Equal("ProcessId == 0x1234 && ThreadName == \"Main Thread\"", dialog.ResultSpec!.Filter);
			Assert.Equal(DapBreakpointConditionKind.WhenChanged, dialog.ResultSpec.ConditionKind);
			Assert.False(dialog.ResultSpec.ContinueOnHit);
			Assert.Equal("trace {a}", dialog.ResultSpec.LogMessage);
			Assert.Equal(">= 2", dialog.ResultSpec.HitCondition);
		}
		finally
		{
			dialog.Close();
		}

		var newVm = BreakpointSettingsViewModel.ForNew(ValidProgramPath, 13);
		Assert.True(newVm.TraceContinue);
		Assert.False(newVm.ConditionEnabled);
		Assert.False(newVm.FilterEnabled);
		newVm.FilterEnabled = true;
		newVm.FilterText = "ThreadId > 0";
		Assert.False(newVm.HasError);
		Assert.True(newVm.TryGetSpec(out var newSpec, out int newLine, out _));
		Assert.Equal(13, newLine);
		Assert.Equal("ThreadId > 0", newSpec.Filter);
		Assert.True(newSpec.ContinueOnHit);
	}

	[AvaloniaFact]
	public async Task DebugProgramDialog_ParityEnginesRuntimeBreakAtHostCacheAndRendering()
	{
		using var session = new TestSession(createWindow: false);
		var cache = new DebugProgramOptionsCache();
		var env = new Dictionary<string, string> { ["DNSPY_P2"] = "1" };
		var vm = new DebugProgramDialogViewModel(
			"",
			"--arg",
			"",
			stopAtEntry: false,
			environmentVariables: env,
			recentPrograms: new[] { ValidProgramPath },
			runtimeVersions: new[] { "11.0.1", "10.0.0" },
			optionsCache: cache);
		Assert.Equal(4, vm.Engines.Count);
		Assert.Contains(vm.Engines, e => e.DisplayName == ".NET Framework" && e.IsAvailable && e.ComboLabel == ".NET Framework");
		Assert.Contains(vm.Engines, e => e.DisplayName == ".NET" && e.IsAvailable);
		Assert.Contains(vm.Engines, e => e.DisplayName == "Unity" && e.IsAvailable);
		Assert.Contains(vm.Engines, e => e.DisplayName == "Unity Connect" && e.IsAvailable);
		Assert.Equal(".NET", vm.SelectedEngineName);
		Assert.True(vm.IsNetEnginePage);
		Assert.Equal(new[] { "Don't Break", "CreateProcess", "Entry Point", "Module .cctor or Entry Point" }, DebugProgramDialogViewModel.BreakAtKinds);
		Assert.Equal(0, vm.BreakAtKindIndex);
		Assert.False(vm.StopAtEntry);
		Assert.Equal("Autodetect", vm.RuntimeVersions[0]);
		Assert.Contains("11.0.1", vm.RuntimeVersions);
		Assert.Equal("Missing filename", vm.ProgramPathError);
		Assert.True(vm.HasProgramPathError);
		Assert.True(vm.HasError);

		vm.ProgramPath = ValidProgramPath;
		Assert.Null(vm.ProgramPathError);
		Assert.Equal(Path.GetDirectoryName(ValidProgramPath), vm.WorkingDirectory);
		vm.WorkingDirectory = ValidWorkingDirectory;
		vm.BreakAtKindIndex = 2;
		Assert.Equal(DapBreakAtKind.EntryPoint, vm.BreakAtKind);
		Assert.True(vm.StopAtEntry);
		vm.BreakAtKindIndex = 1;
		Assert.Equal(DapBreakAtKind.CreateProcess, vm.BreakAtKind);
		Assert.False(vm.HasError);
		vm.BreakAtKindIndex = 2;
		vm.RuntimeVersionIndex = 1;
		Assert.Equal("11.0.1", vm.SelectedRuntimeVersion);
		vm.UseHost = true;
		vm.HostPath = ValidProgramPath;
		Assert.Null(vm.HostPathError);
		vm.HostArguments = "exec";
		vm.ConnectionTimeoutText = "5";
		Assert.False(vm.HasError);
		Assert.True(vm.CanStart);
		Assert.Contains("DNSPY_P2=1;", vm.EnvironmentText);

		var dialog = new DebugProgramDialog(vm);
		dialog.Show();
		try
		{
			Assert.Equal("Debug Program", dialog.Title);
			ForceRender(dialog);
			CapturePng(dialog, "debugger-debug-program-p2");
			Assert.Equal("OK", dialog.FindControl<Button>("StartButton")!.Content);
			Assert.NotNull(dialog.FindControl<ComboBox>("RuntimeVersionCombo"));
			Assert.NotNull(dialog.FindControl<ComboBox>("BreakAtCombo"));
			Assert.NotNull(dialog.FindControl<CheckBox>("UseHostCheckBox"));

			// All baseline engines are available and expose their engine-specific fields.
			vm.SelectedEngineIndex = 0; // .NET Framework
			Assert.False(vm.IsUnavailableEngine);
			Assert.False(vm.IsNetEnginePage);
			Assert.True(vm.IsFrameworkEnginePage);
			Assert.True(vm.IsMonoEnginePage);
			Assert.Contains(".NET Framework", vm.EngineNote);
			Assert.False(vm.HasError);
			Assert.True(vm.CanStart);
			vm.SelectedEngineIndex = 2; // Unity
			Assert.True(vm.IsUnityEnginePage);
			Assert.Contains("DNSPY_UNITY_DBG", vm.EngineNote);
			Assert.False(vm.HasError);
			vm.SelectedEngineIndex = 3; // Unity Connect
			Assert.True(vm.IsUnityConnectEnginePage);
			Assert.Equal("55555", vm.ConnectionPortText);
			Assert.False(vm.HasError);
			vm.SelectedEngineIndex = 1; // .NET
			Assert.True(vm.IsNetEnginePage);
			Assert.False(vm.HasError);

			Assert.True(dialog.TryAccept());
			Assert.True(dialog.Accepted);
			Assert.NotNull(dialog.ResultRequest);
			var request = dialog.ResultRequest!;
			Assert.Equal(Path.GetFullPath(ValidProgramPath), request.ProgramPath);
			Assert.Equal("--arg", request.Arguments);
			Assert.Equal(Path.GetFullPath(ValidWorkingDirectory), request.WorkingDirectory);
			Assert.Equal(".NET", request.DebugEngine);
			Assert.Equal("11.0.1", request.RuntimeVersion);
			Assert.Equal(DapBreakAtKind.EntryPoint, request.BreakAt);
			Assert.True(request.StopAtEntry);
			Assert.True(request.UseHost);
			Assert.Equal(Path.GetFullPath(ValidProgramPath), request.HostPath);
			Assert.Equal("exec", request.HostArguments);
			Assert.Equal(5, request.ConnectionTimeoutSeconds);
			Assert.Equal("1", request.EnvironmentVariables!["DNSPY_P2"]);
			Assert.Equal(".NET", cache.LastEngineId);
		}
		finally
		{
			dialog.Close();
		}

		// Per-file options are restored when the same program is chosen again.
		var restored = new DebugProgramDialogViewModel(ValidProgramPath, optionsCache: cache, runtimeVersions: new[] { "11.0.1" });
		Assert.Equal("--arg", restored.Arguments);
		Assert.Equal(ValidWorkingDirectory, restored.WorkingDirectory);
		Assert.Equal(DapBreakAtKind.EntryPoint, restored.BreakAtKind);
		Assert.Equal("11.0.1", restored.SelectedRuntimeVersion);
		Assert.True(restored.UseHost);
		Assert.Equal(ValidProgramPath, restored.HostPath);
		Assert.Equal("5", restored.ConnectionTimeoutText);
		Assert.Equal("1", restored.Environment.EnvironmentString.Contains("DNSPY_P2=1") ? "1" : "0");

		// Validation errors: nonexistent file, host path, timeout.
		var invalid = new DebugProgramDialogViewModel(ValidProgramPath, optionsCache: new DebugProgramOptionsCache(), runtimeVersions: Array.Empty<string>());
		invalid.ProgramPath = Path.Combine(ArtifactDirectory, "missing-" + Guid.NewGuid().ToString("N") + ".dll");
		Assert.Equal("The file doesn't exist", invalid.ProgramPathError);
		Assert.True(invalid.HasProgramPathError);
		Assert.Contains("not found", invalid.ErrorText!, StringComparison.OrdinalIgnoreCase);
		invalid.ProgramPath = ValidProgramPath;
		invalid.WorkingDirectory = "";
		invalid.UseHost = true;
		invalid.HostPath = Path.Combine(ArtifactDirectory, "missing-host-" + Guid.NewGuid().ToString("N"));
		Assert.Equal("The file doesn't exist", invalid.HostPathError);
		Assert.Contains("Host", invalid.ErrorText!, StringComparison.OrdinalIgnoreCase);
		invalid.UseHost = false;
		invalid.ConnectionTimeoutText = "-1";
		Assert.True(invalid.HasError);
		Assert.Contains("Timeout", invalid.ErrorText!, StringComparison.OrdinalIgnoreCase);
	}

	[AvaloniaFact]
	public void AttachToProcessDialog_ColumnsColumnSearchHelpInfoAndRendering()
	{
		using var session = new TestSession(createWindow: false);
		var details = new List<DebuggerProcessDetails>
		{
			new(new ProcessSummary(1234, "dotnet", "/usr/bin/dotnet app.dll", true, "11.0.1"), Title: "My App", Architecture: "x64", FileName: "/usr/bin/dotnet"),
			new(new ProcessSummary(4321, "bash", "-bash", false, null), Title: null, Architecture: "x86", FileName: "/bin/bash"),
			new(new ProcessSummary(777, "Worker", "/opt/worker --serve", true, "9.0.0"), Title: "Worker Window", Architecture: "arm64", FileName: "/opt/worker"),
		};
		var vm = new AttachToProcessDialogViewModel(() => details.ToArray());
		Assert.Equal("Attach to Process", vm.Title);
		Assert.Equal(3, vm.TotalCount);
		var dotnet = vm.Items.Single(p => p.Id == 1234);
		Assert.Equal("My App", dotnet.TitleText);
		Assert.Equal("x64", dotnet.ArchitectureText);
		Assert.Equal("/usr/bin/dotnet", dotnet.FilenameText);
		Assert.Equal("—", vm.Items.Single(p => p.Id == 4321).TitleText);
		Assert.Equal("x86", vm.Items.Single(p => p.Id == 4321).ArchitectureText);
		Assert.Equal("arm64", vm.Items.Single(p => p.Id == 777).ArchitectureText);
		Assert.Contains("32-bit", vm.MessageText);
		Assert.Equal("Making an Image Easier to Debug", vm.InfoLinkToolTip);
		Assert.True(vm.HasInfoLink);
		Assert.Contains("-p", vm.GetSearchHelpText());
		Assert.Contains("-c", vm.GetSearchHelpText());
		Assert.Contains("-f", vm.GetSearchHelpText());
		Assert.Contains("Title", vm.GetSearchHelpText());
		Assert.Contains("-p", vm.HelpText);
		Assert.False(vm.CanAttach);

		int infoRequests = 0;
		int helpRequests = 0;
		vm.InfoLinkRequested += (_, _) => infoRequests++;
		vm.SearchHelpRequested += (_, _) => helpRequests++;
		vm.InfoLinkCommand.Execute(null);
		vm.SearchHelpCommand.Execute(null);
		Assert.Equal(1, infoRequests);
		Assert.Equal(1, helpRequests);

		// Column syntax and prefix aliases.
		vm.FilterText = "-p dotnet";
		Assert.Single(vm.Items);
		Assert.Equal(1234, vm.Items[0].Id);
		vm.FilterText = "-i 4321";
		Assert.Single(vm.Items);
		Assert.Equal(4321, vm.Items[0].Id);
		vm.FilterText = "-t \"My App\"";
		Assert.Single(vm.Items);
		Assert.Equal(1234, vm.Items[0].Id);
		vm.FilterText = "-T managed";
		Assert.Equal(2, vm.Items.Count);
		vm.FilterText = "-a arm64";
		Assert.Single(vm.Items);
		Assert.Equal(777, vm.Items[0].Id);
		vm.FilterText = "-f /bin/bash";
		Assert.Single(vm.Items);
		Assert.Equal(4321, vm.Items[0].Id);
		vm.FilterText = "-c app.dll";
		Assert.Single(vm.Items);
		Assert.Equal(1234, vm.Items[0].Id);
		vm.FilterText = "-p! dotnet";
		Assert.Equal(2, vm.Items.Count);
		Assert.DoesNotContain(vm.Items, p => p.Id == 1234);
		vm.FilterText = "p:Worker";
		Assert.Single(vm.Items);
		Assert.Equal(777, vm.Items[0].Id);
		vm.FilterText = "managed";
		Assert.Equal(2, vm.Items.Count);
		vm.FilterText = "11.0";
		Assert.Single(vm.Items);
		Assert.Equal(1234, vm.Items[0].Id);
		vm.FilterText = "";

		vm.SelectedItem = vm.Items.Single(p => p.Id == 1234);
		var dialog = new AttachToProcessDialog(vm);
		dialog.Show();
		try
		{
			ForceRender(dialog);
			CapturePng(dialog, "debugger-attach-process-p2");
			Assert.NotNull(dialog.FindControl<Button>("RefreshButton"));
			Assert.NotNull(dialog.FindControl<Button>("InfoLinkButton"));
			Assert.NotNull(dialog.FindControl<Button>("SearchHelpButton"));
			var headerTexts = dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
			Assert.Contains("Title", headerTexts);
			Assert.Contains("Architecture", headerTexts);
			Assert.Contains("Filename", headerTexts);
			Assert.Contains("Command Line", headerTexts);
			Assert.True(dialog.TryAccept());
			Assert.True(dialog.Accepted);
			Assert.Equal(1234, dialog.ResultProcessId);
		}
		finally
		{
			dialog.Close();
		}

		// Existing ProcessSummary-only constructor still works with fallback columns.
		var legacy = new AttachToProcessDialogViewModel(() => new[] { new ProcessSummary(9, "legacy", "/legacy", false) });
		var legacyItem = Assert.Single(legacy.Items);
		Assert.Equal("—", legacyItem.TitleText);
		Assert.Equal("—", legacyItem.ArchitectureText);
		Assert.Equal("—", legacyItem.FilenameText);
		Assert.Equal(1, legacy.RefreshCount);
	}

	[AvaloniaFact]
	public async Task ExceptionSettings_CategoriesConditionsCodesSearchAndRendering()
	{
		using var session = new TestSession(createWindow: false);
		var vm = new ExceptionSettingsViewModel();
		Assert.Contains(ExceptionSettingsViewModel.AllCategories, vm.Categories);
		Assert.Contains(ExceptionSettingsViewModel.DotNetCategory, vm.Categories);
		Assert.Contains(ExceptionSettingsViewModel.ComHResultCategory, vm.Categories);
		Assert.Contains(ExceptionSettingsViewModel.CustomCategory, vm.Categories);
		Assert.Equal(ExceptionSettingsViewModel.AllCategories, vm.SelectedCategory);
		Assert.Equal(DebuggerDefaultExceptionTypes.All.Count, vm.TotalCount);

		vm.SelectedCategory = ExceptionSettingsViewModel.DotNetCategory;
		Assert.Equal(vm.TotalCount, vm.VisibleCount);
		vm.SelectedCategory = ExceptionSettingsViewModel.ComHResultCategory;
		Assert.Equal(0, vm.VisibleCount);
		Assert.True(vm.NothingMatched);
		vm.SelectedCategory = ExceptionSettingsViewModel.AllCategories;

		// Add COM/HRESULT codes by hex and decimal; resolved description and DAP condition.
		vm.SelectedAddCategory = ExceptionSettingsViewModel.ComHResultCategory;
		Assert.True(vm.AddCategoryAcceptsCode);
		Assert.Contains("0x", vm.AddNamePlaceholder);
		Assert.True(vm.AddExceptionInCategory("0x80004005", ExceptionSettingsViewModel.ComHResultCategory));
		var comItem = vm.Items.Single(i => i.Name == "0x80004005");
		Assert.Equal(ExceptionSettingsViewModel.ComHResultCategory, comItem.Category);
		Assert.True(comItem.BreakWhenThrown);
		Assert.Equal(unchecked((int)0x80004005), comItem.Code);
		Assert.Contains("E_FAIL", comItem.Description);
		Assert.Equal("System.Runtime.InteropServices.COMException", comItem.DapCondition);
		Assert.True(vm.AddExceptionInCategory("-2147024891", ExceptionSettingsViewModel.ComHResultCategory)); // 0x80070005 E_ACCESSDENIED
		var accessItem = vm.Items.Single(i => i.Name == "0x80070005");
		Assert.Contains("E_ACCESSDENIED", accessItem.Description);
		Assert.False(vm.AddExceptionInCategory("not-a-code", ExceptionSettingsViewModel.ComHResultCategory));
		// Force code parsing for a category that accepts code: any non-numeric falls through as a type name,
		// so use a malformed hex code instead.
		vm.SelectedAddCategory = ExceptionSettingsViewModel.ComHResultCategory;
		vm.AddNameText = "0x";
		vm.AddExceptionCommand.Execute(null);
		Assert.True(vm.HasAddError);

		// Type names in the .NET category and legacy AddException custom category.
		Assert.True(vm.AddExceptionInCategory("My.New.Exception", ExceptionSettingsViewModel.DotNetCategory));
		Assert.Equal(ExceptionSettingsViewModel.DotNetCategory, vm.Items.Single(i => i.Name == "My.New.Exception").Category);
		Assert.True(vm.AddException("My.Custom.Exception"));
		var customItem = vm.Items.Single(i => i.Name == "My.Custom.Exception");
		Assert.Equal(ExceptionSettingsViewModel.CustomCategory, customItem.Category);
		Assert.False(vm.AddException("My.Custom.Exception"));
		Assert.Contains("already", vm.AddErrorText!, StringComparison.OrdinalIgnoreCase);

		var settings = vm.BuildSettings();
		Assert.Contains(settings.FilterOptions!, o => o.Condition == "System.Runtime.InteropServices.COMException");
		Assert.Contains(settings.FilterOptions!, o => o.Condition == "My.New.Exception");
		Assert.Contains(settings.FilterOptions!, o => o.Condition == "My.Custom.Exception");
		Assert.Equal(1, settings.FilterOptions!.Count(o => o.Condition == "System.Runtime.InteropServices.COMException"));

		// Conditions column/dialog model.
		vm.SelectedItem = customItem;
		int conditionRequests = 0;
		ExceptionSettingItemViewModel? requestedItem = null;
		vm.EditConditionsRequested += (_, item) => { conditionRequests++; requestedItem = item; };
		vm.EditConditionsCommand.Execute(null);
		Assert.Equal(1, conditionRequests);
		Assert.Same(customItem, requestedItem);
		vm.SetConditions(customItem, new[]
		{
			new DebuggerExceptionCondition(DebuggerExceptionConditionKind.ModuleNameEquals, "My.dll"),
			new DebuggerExceptionCondition(DebuggerExceptionConditionKind.ModuleNameNotEquals, "Other.dll"),
		});
		Assert.True(customItem.HasConditions);
		Assert.Equal("Module name equals 'My.dll' And Module name not equals 'Other.dll'", customItem.ConditionsText);
		Assert.Contains("active debug engine", customItem.ConditionsToolTip);

		var editVm = new EditExceptionConditionsViewModel(customItem.Conditions);
		Assert.Equal(2, editVm.Conditions.Count);
		Assert.False(editVm.Conditions[0].IsNotFirst);
		Assert.True(editVm.Conditions[1].IsNotFirst);
		var addedCondition = editVm.AddCondition();
		addedCondition.ConditionText = "Extra.dll";
		addedCondition.SelectedConditionType = ExceptionConditionItemViewModel.ConditionTypes[0];
		Assert.Equal(3, editVm.Conditions.Count);
		editVm.Conditions[2].RemoveCommand.Execute(null);
		Assert.Equal(2, editVm.GetConditions().Count);
		var editDialog = new EditExceptionConditionsDialog(customItem.Conditions);
		editDialog.Show();
		try
		{
			ForceRender(editDialog);
			CapturePng(editDialog, "debugger-edit-conditions-p2");
			editDialog.ViewModel.Conditions[0].ConditionText = "Renamed.dll";
			Assert.True(editDialog.TryAccept());
			Assert.NotNull(editDialog.ResultConditions);
			Assert.Equal("Renamed.dll", editDialog.ResultConditions![0].ModuleName);
		}
		finally
		{
			editDialog.Close();
		}
		vm.SetConditions(customItem, editDialog.ResultConditions!);
		Assert.Contains("Renamed.dll", customItem.ConditionsText);

		// Category and column search syntax.
		vm.FilterText = "-n ArgumentOutOfRange";
		Assert.Contains(vm.Items, i => i.Name == "System.ArgumentOutOfRangeException");
		vm.FilterText = "-cat Custom";
		Assert.Contains(vm.Items, i => i.Name == "My.Custom.Exception");
		Assert.DoesNotContain(vm.Items, i => i.Name == "System.ArgumentOutOfRangeException");
		vm.FilterText = "-c Module";
		Assert.DoesNotContain(vm.Items, i => i.Name == "System.ArgumentOutOfRangeException");
		vm.FilterText = "Custom";
		Assert.Contains(vm.Items, i => i.Name == "My.Custom.Exception");
		vm.FilterText = "";
		vm.SelectedCategory = ExceptionSettingsViewModel.CustomCategory;
		Assert.Single(vm.Items);
		vm.ResetSearchCommand.Execute(null);
		Assert.Equal("", vm.FilterText);
		Assert.False(vm.ShowOnlyEnabled);
		Assert.Equal(ExceptionSettingsViewModel.AllCategories, vm.SelectedCategory);

		// Enable/disable visible and toggle matching.
		vm.FilterText = "ArgumentOutOfRangeException";
		var target = vm.Items.Single(i => i.Name == "System.ArgumentOutOfRangeException");
		vm.SetAllVisible(true);
		Assert.True(target.BreakWhenThrown);
		vm.ToggleMatchingCommand.Execute(null);
		Assert.False(target.BreakWhenThrown);
		vm.ToggleMatchingCommand.Execute(null);
		Assert.True(target.BreakWhenThrown);
		vm.SetAllVisible(false);
		Assert.False(target.BreakWhenThrown);

		// Render settings window with filter + conditions row selected.
		vm.FilterText = "";
		vm.SelectedCategory = ExceptionSettingsViewModel.AllCategories;
		vm.SelectedItem = customItem;
		var dialog = new ExceptionSettingsDialog(vm);
		dialog.Show();
		try
		{
			ForceRender(dialog);
			CapturePng(dialog, "debugger-exception-settings-p2");
			Assert.NotNull(dialog.FindControl<ComboBox>("CategoryCombo"));
			Assert.NotNull(dialog.FindControl<ComboBox>("AddCategoryCombo"));
			Assert.NotNull(dialog.FindControl<Button>("EditConditionsButton"));
			Assert.NotNull(dialog.FindControl<Button>("AddExceptionButton"));
			Assert.NotNull(dialog.FindControl<CheckBox>("BreakOnAllCheck"));
			Assert.NotNull(dialog.FindControl<Button>("ToggleMatchingButton"));
		}
		finally
		{
			dialog.Close();
		}

		vm.RestoreDefaults();
		Assert.Equal(DebuggerDefaultExceptionTypes.All.Count, vm.TotalCount);
		Assert.Equal(0, vm.EnabledCount);
	}

	[AvaloniaFact]
	public void ModulesDialog_EventFeedFilterAndRendering()
	{
		using var session = new TestSession(createWindow: false);
		var service = new FakeModuleService();
		service.SetModules(new[]
		{
			new DebuggerModuleInfo("m2", "DnSpy.SampleConsole.dll", "/tmp/app/DnSpy.SampleConsole.dll", "Symbols loaded.", false, true, "1.0.0.0"),
			new DebuggerModuleInfo("m1", "System.Private.CoreLib.dll", "/usr/share/dotnet/System.Private.CoreLib.dll", "Symbols not found.", true, false, null),
		});
		var vm = new ModulesDialogViewModel(service);
		Assert.True(vm.HasService);
		Assert.Equal(2, vm.TotalCount);
		Assert.Equal(2, vm.VisibleCount);
		Assert.Equal("2 modules", vm.CountText);
		Assert.Equal("DnSpy.SampleConsole.dll", vm.Items[0].Name);
		Assert.Equal("Symbols loaded.", vm.Items[0].SymbolStatusText);
		Assert.Equal("No", vm.Items[0].OptimizedText);
		Assert.Equal("Yes", vm.Items[0].UserCodeText);
		Assert.Equal("1.0.0.0", vm.Items[0].VersionText);
		Assert.Contains("Modules are collected from the active debug engine", vm.SourceNote);
		Assert.Contains("module", vm.SourceNote, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("-n", vm.SearchHelpText);

		vm.FilterText = "-n Sample";
		Assert.Single(vm.Items);
		vm.FilterText = "-p /usr/share";
		Assert.Single(vm.Items);
		Assert.Equal("System.Private.CoreLib.dll", vm.Items[0].Name);
		vm.FilterText = "-s loaded";
		Assert.Single(vm.Items);
		vm.FilterText = "-v 1.0.0.0";
		Assert.Single(vm.Items);
		vm.FilterText = "no-match-value";
		Assert.True(vm.IsEmpty);
		Assert.Equal("0 of 2 modules", vm.CountText);
		vm.FilterText = "";

		// Module events refresh the list live.
		service.SetModules(new[]
		{
			new DebuggerModuleInfo("m3", "NewModule.dll", "/tmp/NewModule.dll", "Symbols loaded."),
		});
		Assert.Equal(1, vm.TotalCount);
		Assert.Equal("NewModule.dll", vm.Items[0].Name);

		var dialog = new ModulesDialog(vm);
		dialog.Show();
		try
		{
			ForceRender(dialog);
			CapturePng(dialog, "debugger-modules-p2");
			Assert.NotNull(dialog.FindControl<Button>("RefreshButton"));
			Assert.NotNull(dialog.FindControl<TextBox>("FilterBox"));
		}
		finally
		{
			dialog.Close();
		}

		var unavailable = new ModulesDialogViewModel(null, subscribe: false);
		Assert.False(unavailable.HasService);
		Assert.True(unavailable.IsEmpty);
		Assert.Contains("DAP module events", unavailable.SourceNote);

		var fake = new FakeModuleService();
		var disposable = new ModulesDialogViewModel(fake);
		Assert.Equal(1, fake.SubscriberCount);
		disposable.Dispose();
		Assert.Equal(0, fake.SubscriberCount);
	}

	[AvaloniaFact]
	public async Task DebuggerWindow_Settings_ValueFormatting_FilteringSortingHighlightAndModules()
	{
		using var session = new TestSession(createWindow: false);
		var fake = new FakeDapService { StopOnLaunch = true, StopReasonOnLaunch = "breakpoint" };
		fake.VariablesByReference[100] = new List<DebugVariableInfo>
		{
			new("z", "1", "int", 0, false),
			new("a", "2", "int", 0, false),
			new("<generated>5__1", "9", "int", 0, false),
		};
		fake.VariablesByReference[200] = new List<DebugVariableInfo>
		{
			new("g", "9", "int", 0, false),
		};
		fake.EvaluateResults["a + b"] = new DebugEvaluateResult(true, "5", "int", 0, null);
		fake.SetModules(new[] { new DebuggerModuleInfo("m1", "Sample.dll", "/tmp/Sample.dll", "Symbols loaded.") });

		var settings = new DebuggerSettingsOptions
		{
			UseHexadecimal = true,
			UseDigitSeparators = true,
			SortLocals = true,
			ShowCompilerGeneratedVariables = false,
			HighlightChangedVariables = true,
		};
		var window = new DebuggerWindow(session.Vm, null, null, fake, null, settings);
		window.Show();
		try
		{
			Assert.True(window.ViewModel.IsSettingsBehaviorActive);
			Assert.Same(fake, window.ViewModel.ModuleDebugging);
			ForceRender(window);
			Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "ModulesButton");

			Assert.True(await window.LaunchAsync(ValidProgramPath));
			Assert.True(await window.WaitForStoppedAsync());
			var nodes = Flatten(window.ViewModel.RootVariables).ToList();
			var locals = nodes.Single(n => n.IsScope && n.Name == "Locals");
			var localChildren = locals.Children.Where(c => c.IsValueNode && !c.IsPlaceholder).ToList();
			Assert.Equal(new[] { "a", "z" }, localChildren.Select(c => c.Name).ToArray());
			var a = localChildren.Single(n => n.Name == "a");
			var z = localChildren.Single(n => n.Name == "z");
			Assert.Equal("2", a.Value);
			Assert.Equal("a = 0x0000_0002 : int", a.DisplayText);
			Assert.Equal("z = 0x0000_0001 : int", z.DisplayText);
			Assert.False(a.IsChanged);
			Assert.False(z.IsChanged);

			var copied = new List<string>();
			window.ViewModel.CopyTextRequested += (_, text) => copied.Add(text);
			window.ViewModel.CopyVariableValue(a);
			Assert.Equal(new[] { "0x0000_0002" }, copied);

			var eval = await window.EvaluateAsync("a + b");
			Assert.NotNull(eval);
			Assert.Equal("5", eval!.Result);
			Assert.Equal("0x0000_0005 : int", window.ViewModel.EvaluateResultText);
			var watch = Assert.Single(window.ViewModel.Watches);
			Assert.Equal("0x0000_0005 : int", watch.ResultText);

			// Changed variables highlight across stops.
			Assert.True(await window.ContinueAsync());
			fake.VariablesByReference[100] = new List<DebugVariableInfo>
			{
				new("z", "1", "int", 0, false),
				new("a", "7", "int", 0, false),
				new("<generated>5__1", "9", "int", 0, false),
			};
			fake.EmitStopped(new DebugStopEvent("step", 7, null));
			Assert.True(await window.WaitForStoppedAsync());
			nodes = Flatten(window.ViewModel.RootVariables).ToList();
			a = nodes.Single(n => n.IsValueNode && !n.IsPlaceholder && n.Name == "a");
			z = nodes.Single(n => n.IsValueNode && !n.IsPlaceholder && n.Name == "z");
			Assert.True(a.IsChanged);
			Assert.False(z.IsChanged);
			Assert.Equal("a = 0x0000_0007 : int", a.DisplayText);
			ForceRender(window);
			CapturePng(window, "debugger-window-settings-p2");
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}

		// ShowCompilerGeneratedVariables=true keeps generated locals; legacy options keep decimal formatting.
		using var legacySession = new TestSession(createWindow: false);
		var legacyFake = new FakeDapService { StopOnLaunch = true };
		legacyFake.VariablesByReference[100] = new List<DebugVariableInfo>
		{
			new("z", "1", "int", 0, false),
			new("a", "2", "int", 0, false),
			new("<generated>5__1", "9", "int", 0, false),
		};
		legacyFake.VariablesByReference[200] = new List<DebugVariableInfo> { new("g", "9", "int", 0, false) };
		var legacyVm = new DebuggerWindowViewModel(legacySession.Vm, null, null, legacyFake);
		try
		{
			Assert.False(legacyVm.IsSettingsBehaviorActive);
			Assert.True(await legacyVm.LaunchRequestAsync(new DapLaunchRequest(ValidProgramPath)));
			Assert.True(await legacyVm.WaitForStoppedAsync());
			var legacyNodes = Flatten(legacyVm.RootVariables).ToList();
			var legacyLocals = legacyNodes.Single(n => n.IsScope && n.Name == "Locals");
			Assert.Equal(new[] { "z", "a", "<generated>5__1" },
				legacyLocals.Children.Where(n => n.IsValueNode && !n.IsPlaceholder).Select(n => n.Name).ToArray());
			var legacyA = legacyNodes.Single(n => n.IsValueNode && !n.IsPlaceholder && n.Name == "a");
			Assert.Equal("a = 2 : int", legacyA.DisplayText);
		}
		finally
		{
			legacyVm.Dispose();
		}

		using var showGenSession = new TestSession(createWindow: false);
		var showGenFake = new FakeDapService { StopOnLaunch = true };
		showGenFake.VariablesByReference[100] = new List<DebugVariableInfo>
		{
			new("<generated>5__1", "9", "int", 0, false),
		};
		showGenFake.VariablesByReference[200] = new List<DebugVariableInfo>();
		var showGenVm = new DebuggerWindowViewModel(showGenSession.Vm, null, new DebuggerWindowOptions(new DebuggerSettingsOptions
		{
			ShowCompilerGeneratedVariables = true,
			UseHexadecimal = false,
		}), showGenFake);
		try
		{
			Assert.True(showGenVm.IsSettingsBehaviorActive);
			Assert.True(await showGenVm.LaunchRequestAsync(new DapLaunchRequest(ValidProgramPath)));
			Assert.True(await showGenVm.WaitForStoppedAsync());
			var generated = Flatten(showGenVm.RootVariables).Single(n => n.IsValueNode && !n.IsPlaceholder && n.Name == "<generated>5__1");
			Assert.Equal("<generated>5__1 = 9 : int", generated.DisplayText);
		}
		finally
		{
			showGenVm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task BreakpointOptions_NewFieldsFlow_AndLaunchRequestFieldsPreserved()
	{
		using var session = new TestSession(createWindow: false);
		var fake = new FakeDapService();
		var vm = new DebuggerWindowViewModel(session.Vm, null, null, fake);
		try
		{
			var spec = new DapBreakpointSpec(
				13,
				"a > 0",
				"% 2",
				"log {a}",
				Enabled: true,
				Filter: "ProcessId > 0",
				ConditionKind: DapBreakpointConditionKind.WhenChanged,
				ContinueOnHit: false);
			Assert.True(await vm.AddBreakpointAsync(ValidProgramPath, 13, spec));
			var item = Assert.Single(vm.Breakpoints);
			Assert.Equal("ProcessId > 0", item.Filter);
			Assert.True(item.HasFilter);
			Assert.Equal(DapBreakpointConditionKind.WhenChanged, item.ConditionKind);
			Assert.False(item.ContinueOnHit);
			Assert.Contains("Condition (when changed): a > 0", item.OptionsText);
			Assert.Contains("Filter: ProcessId > 0", item.OptionsText);
			Assert.Contains("Log (break): log {a}", item.OptionsText);
			Assert.True(item.HasOptions);
			var roundTrip = item.ToSpec();
			Assert.Equal("ProcessId > 0", roundTrip.Filter);
			Assert.Equal(DapBreakpointConditionKind.WhenChanged, roundTrip.ConditionKind);
			Assert.False(roundTrip.ContinueOnHit);
			var sent = fake.BreakpointSpecRequests[^1].Single();
			Assert.Equal("ProcessId > 0", sent.Filter);
			Assert.Equal(DapBreakpointConditionKind.WhenChanged, sent.ConditionKind);
			Assert.False(sent.ContinueOnHit);

			var updated = spec with { Filter = "ThreadId > 0", ContinueOnHit = true };
			Assert.True(await vm.UpdateBreakpointOptionsAsync(item, updated));
			item = Assert.Single(vm.Breakpoints);
			Assert.Equal("ThreadId > 0", item.Filter);
			Assert.True(item.ContinueOnHit);
			Assert.Contains("Log: log {a}", item.OptionsText);

			var launchRequest = new DapLaunchRequest(
				ValidProgramPath,
				"--x",
				ValidWorkingDirectory,
				new Dictionary<string, string> { ["A"] = "1" },
				StopAtEntry: false,
				DebugEngine: ".NET",
				RuntimeVersion: "11.0.1",
				BreakAt: DapBreakAtKind.EntryPoint,
				UseHost: true,
				HostPath: ValidProgramPath,
				HostArguments: "exec",
				ConnectionTimeoutSeconds: 4);
			Assert.True(await vm.LaunchRequestAsync(launchRequest));
			var launched = fake.LaunchRequests[^1];
			Assert.Equal(".NET", launched.DebugEngine);
			Assert.Equal("11.0.1", launched.RuntimeVersion);
			Assert.Equal(DapBreakAtKind.EntryPoint, launched.BreakAt);
			Assert.True(launched.UseHost);
			Assert.Equal(Path.GetFullPath(ValidProgramPath), launched.HostPath);
			Assert.Equal("exec", launched.HostArguments);
			Assert.Equal(4, launched.ConnectionTimeoutSeconds);
			Assert.True(launched.EffectiveStopAtEntry);
			// EnableJustMyCodeDebugging is mapped to the DAP launch justMyCode flag when settings are active.
			var jmcFake = new FakeDapService();
			using var jmcSession = new TestSession(createWindow: false);
			var jmcVm = new DebuggerWindowViewModel(jmcSession.Vm, null, new DebuggerWindowOptions(new DebuggerSettingsOptions
			{
				EnableJustMyCodeDebugging = true,
			}), jmcFake);
			try
			{
				Assert.True(await jmcVm.LaunchRequestAsync(new DapLaunchRequest(ValidProgramPath)));
				Assert.True(jmcFake.LaunchRequests[^1].JustMyCode);
			}
			finally
			{
				jmcVm.Dispose();
			}
		}
		finally
		{
			vm.Dispose();
		}
	}
}
