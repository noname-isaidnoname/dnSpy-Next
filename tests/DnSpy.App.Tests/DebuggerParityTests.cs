using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class DebuggerParityTests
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

	private static string SampleSourcePath => Path.Combine(FindRepoRoot(), "samples", "DnSpy.SampleConsole", "Program.cs");
	private static string ValidProgramPath => typeof(DebuggerParityTests).Assembly.Location;
	private static string ValidWorkingDirectory => FindRepoRoot();

	private sealed class TestSession : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow? Window { get; }

		public TestSession(bool createWindow = true)
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-debugger-parity-profile-" + Guid.NewGuid().ToString("N"));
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

	private sealed class FakeDapDebuggerService : IAdvancedDapDebuggerService
	{
		private int _sessionSequence;
		private int _breakpointSequence;

		public event EventHandler<DebugStopEvent>? Stopped;
		public event EventHandler? Continued;
		public void RaiseContinued() => Continued?.Invoke(this, EventArgs.Empty);
		public event EventHandler<string>? OutputReceived;
		public event EventHandler<DebugOutputEvent>? OutputEntryReceived;
		public event EventHandler<DebugSessionInfo>? SessionChanged;
		public event EventHandler? Terminated;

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
		public bool RaiseStoppedOnPause { get; set; } = true;
		public bool RaiseStoppedOnStep { get; set; } = true;
		public string StopReasonOnLaunch { get; set; } = "entry";

		public List<DapLaunchRequest> LaunchRequests { get; } = new();
		public List<DapBreakpointSpec[]> BreakpointSpecRequests { get; } = new();
		public List<DapExceptionSettings> ExceptionRequests { get; } = new();
		public List<string> Evaluations { get; } = new();
		public List<(int Reference, string Name, string Value)> SetVariableRequests { get; } = new();
		public List<int> AttachRequests { get; } = new();
		public int DetachCount { get; private set; }
		public int TerminateCount { get; private set; }
		public int ContinueCount { get; private set; }
		public int PauseCount { get; private set; }
		public int StepOverCount { get; private set; }
		public int StepIntoCount { get; private set; }
		public int StepOutCount { get; private set; }
		public int DisposeCount { get; private set; }

		public List<DebugThreadInfo> Threads { get; } = new() { new DebugThreadInfo(7, "Main") };
		public List<DebugStackFrameInfo> Frames { get; } = new()
		{
			new DebugStackFrameInfo(1, "FakeApp.Main()", SampleSourcePath, 13, 1, "FakeApp"),
		};
		public List<DebugScopeInfo> Scopes { get; } = new()
		{
			new DebugScopeInfo("Locals", 100, false),
			new DebugScopeInfo("Globals", 200, true),
		};
		public Dictionary<int, List<DebugVariableInfo>> VariablesByReference { get; } = new();
		public Dictionary<string, DebugEvaluateResult> EvaluateResults { get; } = new(StringComparer.Ordinal);
		public HashSet<string> FailSetVariables { get; } = new(StringComparer.Ordinal);

		public string? FindNetCoreDbgPath() => "/fake/netcoredbg";

		public Task<DebugSessionInfo> LaunchAsync(string programPath, string? arguments = null, string? workingDirectory = null, bool stopAtEntry = false, CancellationToken cancellationToken = default) =>
			LaunchAsync(new DapLaunchRequest(programPath, arguments, workingDirectory, null, stopAtEntry), cancellationToken);

		public Task<DebugSessionInfo> LaunchAsync(DapLaunchRequest request, CancellationToken cancellationToken = default)
		{
			LaunchRequests.Add(request);
			_sessionSequence++;
			var session = new DebugSessionInfo(
				"fake-" + _sessionSequence.ToString(CultureInfo.InvariantCulture),
				1000 + _sessionSequence,
				request.ProgramPath,
				"Running",
				DateTimeOffset.UtcNow);
			CurrentSession = session;
			IsStopped = false;
			if (StopOnLaunch)
				EmitStopped(new DebugStopEvent(StopReasonOnLaunch, Threads[0].Id, null));
			return Task.FromResult(CurrentSession ?? session);
		}

		public Task<DebugSessionInfo> AttachAsync(int processId, CancellationToken cancellationToken = default)
		{
			AttachRequests.Add(processId);
			_sessionSequence++;
			CurrentSession = new DebugSessionInfo(
				"fake-attach-" + _sessionSequence.ToString(CultureInfo.InvariantCulture),
				processId,
				"process:" + processId.ToString(CultureInfo.InvariantCulture),
				"Running",
				DateTimeOffset.UtcNow);
			IsStopped = false;
			return Task.FromResult(CurrentSession);
		}

		public Task<IReadOnlyList<DebugBreakpointInfo>> SetBreakpointsAsync(string filePath, IReadOnlyList<int> lines, CancellationToken cancellationToken = default) =>
			SetBreakpointSpecsAsync(filePath, lines.Select(line => new DapBreakpointSpec(line)).ToList(), cancellationToken);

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
			DetachCount++;
			IsStopped = false;
			if (CurrentSession is not null)
				CurrentSession = CurrentSession with { State = "Exited" };
			return Task.CompletedTask;
		}

		public Task<DebugSetVariableResult> SetVariableWithResultAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default)
		{
			SetVariableRequests.Add((variablesReference, name, value));
			if (FailSetVariables.Contains(name))
				return Task.FromResult(new DebugSetVariableResult(false, null, null, "Cannot set '" + name + "'."));
			if (!VariablesByReference.TryGetValue(variablesReference, out var list))
				return Task.FromResult(new DebugSetVariableResult(false, null, null, "The variable '" + name + "' does not exist."));
			for (int i = 0; i < list.Count; i++)
			{
				if (!string.Equals(list[i].Name, name, StringComparison.Ordinal))
					continue;
				var existing = list[i];
				list[i] = existing with { Value = value };
				return Task.FromResult(new DebugSetVariableResult(true, value, existing.Type, null));
			}
			return Task.FromResult(new DebugSetVariableResult(false, null, null, "The variable '" + name + "' does not exist."));
		}

		public Task<bool> SetVariableAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) =>
			SetVariableWithResultAsync(variablesReference, name, value, cancellationToken).ContinueWith(t => t.Result.Success);

		public Task ContinueAsync(CancellationToken cancellationToken = default)
		{
			ContinueCount++;
			IsStopped = false;
			if (CurrentSession is not null && CurrentSession.State != "Exited")
				CurrentSession = CurrentSession with { State = "Running" };
			return Task.CompletedTask;
		}

		public Task PauseAsync(CancellationToken cancellationToken = default)
		{
			PauseCount++;
			if (RaiseStoppedOnPause)
				EmitStopped(new DebugStopEvent("pause", Threads[0].Id, null));
			return Task.CompletedTask;
		}

		public Task StepOverAsync(CancellationToken cancellationToken = default)
		{
			StepOverCount++;
			if (RaiseStoppedOnStep)
				EmitStopped(new DebugStopEvent("step", Threads[0].Id, null));
			return Task.CompletedTask;
		}

		public Task StepIntoAsync(CancellationToken cancellationToken = default)
		{
			StepIntoCount++;
			if (RaiseStoppedOnStep)
				EmitStopped(new DebugStopEvent("step", Threads[0].Id, null));
			return Task.CompletedTask;
		}

		public Task StepOutAsync(CancellationToken cancellationToken = default)
		{
			StepOutCount++;
			if (RaiseStoppedOnStep)
				EmitStopped(new DebugStopEvent("step", Threads[0].Id, null));
			return Task.CompletedTask;
		}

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
			Evaluations.Add(expression);
			if (EvaluateResults.TryGetValue(expression, out var result))
				return Task.FromResult(result);
			return Task.FromResult(new DebugEvaluateResult(false, null, null, 0, "Evaluation failed."));
		}

		public Task TerminateAsync(CancellationToken cancellationToken = default)
		{
			TerminateCount++;
			IsStopped = false;
			if (CurrentSession is not null)
				CurrentSession = CurrentSession with { State = "Exited" };
			return Task.CompletedTask;
		}

		public void EmitStopped(DebugStopEvent stop)
		{
			IsStopped = true;
			if (CurrentSession is not null)
				CurrentSession = CurrentSession with { State = "Stopped" };
			SessionChanged?.Invoke(this, CurrentSession ?? new DebugSessionInfo("fake", 1000, "fake", "Stopped", DateTimeOffset.UtcNow));
			Stopped?.Invoke(this, stop);
		}

		public void CompleteExit(int exitCode)
		{
			IsStopped = false;
			if (CurrentSession is not null)
				CurrentSession = CurrentSession with { State = "Exited", ExitCode = exitCode };
			if (CurrentSession is not null)
				SessionChanged?.Invoke(this, CurrentSession);
			Terminated?.Invoke(this, EventArgs.Empty);
		}

		public void EmitOutput(DebugOutputEvent entry)
		{
			OutputEntryReceived?.Invoke(this, entry);
			OutputReceived?.Invoke(this, entry.Text);
		}

		public void Dispose()
		{
			DisposeCount++;
		}
	}

	private sealed class FakeDebuggerExtension : IExtendedDebuggerExtension
	{
		private readonly List<DebugSessionInfo> _sessions = new();
		private readonly System.Text.StringBuilder _output = new();
		private int _sequence;

		public event EventHandler<string>? SessionOutputReceived;
		public event EventHandler<DebugProcessOutputEvent>? ProcessOutputReceived;
		public event EventHandler<DebugSessionInfo>? SessionChanged;

		public string Id => "Fake.Debugger";
		public string Name => "Fake Debugger";
		public string Version => "1.0";
		public string Category => "Debugging";
		public string Description => "Fake debugger extension for tests.";
		public IDapDebuggerService Debugging { get; } = new FakeDapDebuggerService();

		public IReadOnlyList<ProcessSummary> ProcessSummaries { get; set; } = Array.Empty<ProcessSummary>();
		public List<DebugProcessLaunchRequest> ProcessLaunchRequests { get; } = new();
		public int StopCount { get; private set; }
		public string? LastStoppedSessionId { get; private set; }
		public DebugSessionInfo? LastSession => _sessions.LastOrDefault();

		public void Initialize(IExtensionHost host)
		{
		}

		public IReadOnlyList<ProcessSummary> GetProcesses() => ProcessSummaries;

		public IReadOnlyList<DebugSessionInfo> Sessions => _sessions.ToArray();

		public Task<DebugSessionInfo> LaunchAsync(DebugLaunchOptions options, CancellationToken cancellationToken = default) =>
			LaunchProcessAsync(new DebugProcessLaunchRequest(options.FilePath, options.Arguments, options.WorkingDirectory, null), cancellationToken);

		public Task<DebugSessionInfo> LaunchProcessAsync(DebugProcessLaunchRequest request, CancellationToken cancellationToken = default)
		{
			ProcessLaunchRequests.Add(request);
			_sequence++;
			var info = new DebugSessionInfo(
				"nodebug-" + _sequence.ToString(CultureInfo.InvariantCulture),
				5000 + _sequence,
				request.FilePath,
				"Running",
				DateTimeOffset.UtcNow);
			_sessions.Add(info);
			SessionChanged?.Invoke(this, info);
			return Task.FromResult(info);
		}

		public Task StopAsync(string sessionId, CancellationToken cancellationToken = default)
		{
			StopCount++;
			LastStoppedSessionId = sessionId;
			for (int i = 0; i < _sessions.Count; i++)
			{
				if (!string.Equals(_sessions[i].Id, sessionId, StringComparison.Ordinal))
					continue;
				var updated = _sessions[i] with { State = "Exited" };
				_sessions[i] = updated;
				SessionChanged?.Invoke(this, updated);
				break;
			}
			return Task.CompletedTask;
		}

		public Task<string?> GetOutputAsync(string sessionId, bool clear = false)
		{
			string text = _output.ToString();
			if (clear)
				_output.Clear();
			return Task.FromResult<string?>(text);
		}

		public string? GetLastError(string sessionId) => null;

		public Task<DiagnosticsSnapshot> CaptureSnapshotAsync(int processId, CancellationToken cancellationToken = default) =>
			Task.FromResult(new DiagnosticsSnapshot(processId, true, "11.0", "x64", "Linux", Array.Empty<string>(), null));

		public void EmitProcessOutput(string text, DebugOutputCategory category)
		{
			_output.Append(text);
			ProcessOutputReceived?.Invoke(this, new DebugProcessOutputEvent(text, category));
			SessionOutputReceived?.Invoke(this, text);
		}

		public void CompleteProcess(int exitCode)
		{
			if (_sessions.Count == 0)
				return;
			var updated = _sessions[^1] with { State = "Exited", ExitCode = exitCode };
			_sessions[^1] = updated;
			SessionChanged?.Invoke(this, updated);
		}
	}

	// ---------------------------------------------------------------------
	// Helpers
	// ---------------------------------------------------------------------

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

	private static async Task<bool> WaitForVariableChildAsync(VariableNodeViewModel node, string childName, int timeoutMs = 5000)
	{
		return await WaitUntilAsync(() => node.Children.Any(c => !c.IsPlaceholder && c.Name == childName), timeoutMs);
	}

	// ---------------------------------------------------------------------
	// Tests
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public void BreakpointSettingsDialog_ValidationEditNewAndRendering()
	{
		using var session = new TestSession(createWindow: false);
		var spec = new DapBreakpointSpec(13, "a > 0", ">= 2", "trace {a}", Enabled: true);
		var vm = BreakpointSettingsViewModel.ForEdit(SampleSourcePath, 13, spec);
		Assert.True(vm.IsEdit);
		Assert.Equal("Program.cs:13", vm.LocationText);
		Assert.True(vm.Enabled);
		Assert.True(vm.ConditionEnabled);
		Assert.Equal("a > 0", vm.ConditionText);
		Assert.True(vm.HitCountEnabled);
		Assert.Equal((int)DapHitCountKind.GreaterOrEqual, vm.HitCountKindIndex);
		Assert.Equal("2", vm.HitCountText);
		Assert.True(vm.TraceEnabled);
		Assert.Equal("trace {a}", vm.TraceText);
		Assert.False(vm.HasError);
		Assert.True(vm.CanAccept);

		var dialog = new BreakpointSettingsDialog(vm);
		dialog.Show();
		try
		{
			ForceRender(dialog);
			CapturePng(dialog, "debugger-breakpoint-settings-edit");

			// Empty condition while enabled is invalid.
			vm.ConditionText = "";
			Assert.True(vm.HasError);
			Assert.Contains("condition", vm.ErrorText!, StringComparison.OrdinalIgnoreCase);
			Assert.False(vm.CanAccept);
			Assert.False(dialog.TryAccept());
			Assert.False(dialog.Accepted);

			// Invalid hit count.
			vm.ConditionText = "a > 0";
			vm.HitCountText = "0";
			Assert.True(vm.HasError);
			Assert.False(dialog.TryAccept());
			vm.HitCountText = "2";
			vm.HitCountKindIndex = (int)DapHitCountKind.MultipleOf;

			// Empty tracepoint message is invalid.
			vm.TraceText = "";
			Assert.True(vm.HasError);
			Assert.False(dialog.TryAccept());
			vm.TraceText = "trace {a}";
			vm.Enabled = false;

			Assert.True(dialog.TryAccept());
			Assert.True(dialog.Accepted);
			Assert.NotNull(dialog.ResultSpec);
			Assert.Equal(13, dialog.ResultSpec!.Line);
			Assert.Equal("a > 0", dialog.ResultSpec.Condition);
			Assert.Equal("% 2", dialog.ResultSpec.HitCondition);
			Assert.Equal("trace {a}", dialog.ResultSpec.LogMessage);
			Assert.False(dialog.ResultSpec.Enabled);
		}
		finally
		{
			dialog.Close();
		}

		// New-breakpoint mode validation and location fields.
		var newVm = BreakpointSettingsViewModel.ForNew("", null);
		Assert.True(newVm.IsNew);
		Assert.True(newVm.HasError);
		Assert.Contains("file", newVm.ErrorText!, StringComparison.OrdinalIgnoreCase);
		var newDialog = new BreakpointSettingsDialog(newVm);
		newDialog.Show();
		try
		{
			newVm.FilePath = SampleSourcePath;
			newVm.LineText = "0";
			Assert.True(newVm.HasError);
			newVm.LineText = "13";
			newVm.ConditionEnabled = true;
			newVm.ConditionText = "b == 3";
			Assert.False(newVm.HasError);
			ForceRender(newDialog);
			CapturePng(newDialog, "debugger-breakpoint-settings-new");
			Assert.True(newDialog.TryAccept());
			Assert.Equal(13, newDialog.ResultLine);
			Assert.Equal(SampleSourcePath, newDialog.ResultFilePath);
			Assert.Equal("b == 3", newDialog.ResultSpec!.Condition);
			Assert.True(newDialog.Accepted);
		}
		finally
		{
			newDialog.Close();
		}
	}

	[AvaloniaFact]
	public async Task BreakpointOptionsFlow_AddEditToggleRemoveLaunch_WithFakeService()
	{
		using var session = new TestSession();
		var fake = new FakeDapDebuggerService();
		var window = new DebuggerWindow(session.Vm, null, options: null, debuggingService: fake);
		window.Show(session.Window!);
		try
		{
			ForceRender(window);
			Assert.True(await window.SetBreakpointsAsync(SampleSourcePath, new[] { 13 }));
			var pending = Assert.Single(window.ViewModel.Breakpoints);
			Assert.Equal(13, pending.Line);
			Assert.True(pending.IsPending);
			Assert.True(pending.Enabled);
			Assert.False(pending.HasOptions);
			Assert.Single(fake.BreakpointSpecRequests);
			Assert.Equal(13, fake.BreakpointSpecRequests[^1].Single().Line);

			// Add breakpoint with full options at the same line replaces/updates it.
			var options = new DapBreakpointSpec(13, "a == 2", ">= 2", "trace {a}", Enabled: true);
			Assert.True(await window.AddBreakpointAsync(SampleSourcePath, 13, options));
			var configured = Assert.Single(window.ViewModel.Breakpoints);
			Assert.Equal("a == 2", configured.Condition);
			Assert.Equal(">= 2", configured.HitCondition);
			Assert.Equal("trace {a}", configured.LogMessage);
			Assert.True(configured.HasCondition);
			Assert.True(configured.HasHitCondition);
			Assert.True(configured.HasLogMessage);
			Assert.True(configured.IsTracepoint);
			Assert.True(configured.HasOptions);
			Assert.Contains("Condition: a == 2", configured.OptionsText);
			Assert.Contains("Hit count: >= 2", configured.OptionsText);
			Assert.Contains("Log: trace {a}", configured.OptionsText);
			var sent = fake.BreakpointSpecRequests[^1].Single();
			Assert.Equal("a == 2", sent.Condition);
			Assert.Equal(">= 2", sent.HitCondition);
			Assert.Equal("trace {a}", sent.LogMessage);
			Assert.True(sent.Enabled);

			// Launch preserves pending options and binds the breakpoint.
			Assert.True(await window.LaunchAsync(ValidProgramPath, null, stopAtEntry: false));
			Assert.Single(fake.LaunchRequests);
			var bound = Assert.Single(window.ViewModel.Breakpoints);
			Assert.False(bound.IsPending);
			Assert.True(bound.Verified);
			Assert.Equal("Verified", bound.StatusText);
			Assert.Contains("Condition: a == 2", bound.OptionsText);
			Assert.Contains("Hit count: >= 2", bound.OptionsText);
			Assert.Contains("Log: trace {a}", bound.OptionsText);
			Assert.Contains(fake.BreakpointSpecRequests, request =>
				request.Any(s => s.Line == 13 && s.Condition == "a == 2" && s.HitCondition == ">= 2" && s.LogMessage == "trace {a}"));

			// Editing through the view model keeps options and resends them.
			var updated = new DapBreakpointSpec(13, "b > 0", null, null, Enabled: true);
			Assert.True(await window.UpdateBreakpointOptionsAsync(bound, updated));
			var edited = Assert.Single(window.ViewModel.Breakpoints);
			Assert.Equal("b > 0", edited.Condition);
			Assert.Null(edited.HitCondition);
			Assert.Null(edited.LogMessage);
			Assert.False(edited.IsTracepoint);
			Assert.Equal("b > 0", fake.BreakpointSpecRequests[^1].Single().Condition);

			// Disabling keeps the item in the list, shows Disabled and sends Enabled=false.
			Assert.True(await window.ViewModel.SetBreakpointEnabledAsync(edited, false));
			var disabled = Assert.Single(window.ViewModel.Breakpoints);
			Assert.True(disabled.IsDisabled);
			Assert.Equal("Disabled", disabled.StatusText);
			Assert.Contains("Disabled", disabled.DetailText);
			Assert.False(disabled.IsVerified);
			Assert.True(disabled.HasCondition);
			Assert.False(fake.BreakpointSpecRequests[^1].Single().Enabled);
			Assert.True(disabled.Verified == false);

			ForceRender(window);
			CapturePng(window, "debugger-breakpoint-options");

			// Re-enable, then remove and clear.
			Assert.True(await window.ViewModel.SetBreakpointEnabledAsync(disabled, true));
			var enabled = Assert.Single(window.ViewModel.Breakpoints);
			Assert.True(enabled.Enabled);
			Assert.True(await window.ViewModel.RemoveBreakpointAsync(enabled));
			Assert.Empty(window.ViewModel.Breakpoints);
			Assert.True(window.ViewModel.IsBreakpointsEmpty);
			Assert.Empty(fake.BreakpointSpecRequests[^1]);
			Assert.True(await window.ViewModel.ClearBreakpointsAsync());
			Assert.Empty(window.ViewModel.Breakpoints);

			// Code-view toggle API + change notification.
			int changedCount = 0;
			window.ViewModel.BreakpointsChanged += (_, _) => changedCount++;
			Assert.True(await window.ToggleBreakpointAsync(SampleSourcePath, 14));
			Assert.True(window.ViewModel.HasBreakpointAt(SampleSourcePath, 14));
			Assert.Single(window.ViewModel.GetBreakpointsForFile(SampleSourcePath));
			Assert.True(await window.ToggleBreakpointAsync(SampleSourcePath, 14));
			Assert.False(window.ViewModel.HasBreakpointAt(SampleSourcePath, 14));
			Assert.Empty(window.ViewModel.Breakpoints);
			Assert.True(changedCount > 0);
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task ExceptionSettings_DefaultsAddRemoveRestorePushToService_AndRender()
	{
		using var session = new TestSession(createWindow: false);
		var fake = new FakeDapDebuggerService();
		var vm = new DebuggerWindowViewModel(session.Vm, null, null, fake);
		try
		{
			var settings = vm.ExceptionSettings;
			Assert.Equal(DebuggerDefaultExceptionTypes.All.Count, settings.TotalCount);
			Assert.Equal(0, settings.EnabledCount);
			Assert.True(settings.SomethingMatched);
			Assert.Contains(settings.Items, item => item.Name == "System.ArgumentOutOfRangeException");
			Assert.True(await WaitUntilAsync(() => fake.ExceptionRequests.Count > 0));
			var initial = fake.ExceptionRequests[^1];
			Assert.Empty(initial.Filters);
			Assert.True(initial.FilterOptions is null or { Count: 0 });

			// Toggle one exception type -> filterOptions with filterId "all" + exact full name.
			var argumentItem = settings.Items.Single(item => item.Name == "System.ArgumentOutOfRangeException");
			argumentItem.BreakWhenThrown = true;
			Assert.Equal(1, settings.EnabledCount);
			Assert.True(await WaitUntilAsync(() => fake.ExceptionRequests.Any(r =>
				r.FilterOptions is { Count: 1 } &&
				r.FilterOptions[0].FilterId == "all" &&
				r.FilterOptions[0].Condition == "System.ArgumentOutOfRangeException")));
			var perType = fake.ExceptionRequests[^1];
			Assert.Empty(perType.Filters);

			// Break on all exceptions adds the DAP "all" filter while keeping per-type filters.
			settings.BreakOnAllExceptions = true;
			Assert.True(await WaitUntilAsync(() => fake.ExceptionRequests.Any(r => r.Filters.Contains("all"))));
			Assert.Contains("all", fake.ExceptionRequests[^1].Filters);
			int allRequestCount = fake.ExceptionRequests.Count;
			settings.BreakOnAllExceptions = false;
			Assert.True(await WaitUntilAsync(() => fake.ExceptionRequests.Count > allRequestCount &&
				!fake.ExceptionRequests[^1].Filters.Contains("all")));

			// Add custom exception type with validation.
			Assert.False(settings.AddException(""));
			Assert.True(settings.HasAddError);
			Assert.False(settings.AddException("Bad Name"));
			Assert.True(settings.HasAddError);
			Assert.False(settings.AddException("System.ArgumentOutOfRangeException"));
			Assert.Contains("already", settings.AddErrorText!, StringComparison.OrdinalIgnoreCase);
			Assert.True(settings.AddException("My.Custom.Exception"));
			Assert.False(settings.HasAddError);
			Assert.Equal(1, settings.Items.Count(item => item.Name == "My.Custom.Exception" && item.Category == ExceptionSettingsViewModel.CustomCategory && item.BreakWhenThrown));
			Assert.Equal(2, settings.EnabledCount);
			Assert.True(await WaitUntilAsync(() => fake.ExceptionRequests.Any(r =>
				r.FilterOptions?.Any(o => o.Condition == "My.Custom.Exception") == true)));

			// Filter search and show only enabled.
			settings.FilterText = "ArgumentOutOfRange";
			Assert.True(settings.VisibleCount >= 1);
			Assert.Contains(settings.Items, item => item.Name == "System.ArgumentOutOfRangeException");
			Assert.DoesNotContain(settings.Items, item => item.Name == "My.Custom.Exception");
			settings.FilterText = "";
			settings.ShowOnlyEnabled = true;
			Assert.Equal(2, settings.VisibleCount);
			settings.ShowOnlyEnabled = false;
			settings.FilterText = "Custom";
			Assert.Single(settings.Items);
			settings.SelectedItem = settings.Items[0];
			Assert.True(settings.RemoveSelected());
			Assert.Equal(1, settings.EnabledCount);
			Assert.True(await WaitUntilAsync(() =>
				fake.ExceptionRequests.Count > 0 &&
				(fake.ExceptionRequests[^1].FilterOptions is null ||
				 fake.ExceptionRequests[^1].FilterOptions!.All(o => o.Condition != "My.Custom.Exception"))));
			settings.FilterText = "System.ArgumentOutOfRangeException";

			// Adapter capabilities note reflects filterOptions support.
			settings.ApplyCapabilities(fake.AdapterCapabilities);
			Assert.Contains("filterOptions", settings.AdapterNote);
			Assert.Contains("all", settings.AdapterNote);

			// Render the dialog with filter + checked row.
			var dialog = new ExceptionSettingsDialog(settings);
			dialog.Show();
			try
			{
				ForceRender(dialog);
				CapturePng(dialog, "debugger-exception-settings");
				Assert.Equal(settings, dialog.ViewModel);
				Assert.Contains(dialog.GetVisualDescendants().OfType<CheckBox>(), cb => cb.Name == "BreakOnAllCheck");
				Assert.Contains(dialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "AddExceptionButton");
			}
			finally
			{
				dialog.Close();
			}

			// Restore defaults clears enabled state and restores the full default list.
			settings.RestoreDefaults();
			Assert.Equal(DebuggerDefaultExceptionTypes.All.Count, settings.TotalCount);
			Assert.Equal(0, settings.EnabledCount);
			Assert.False(settings.BreakOnAllExceptions);
			Assert.True(await WaitUntilAsync(() =>
				fake.ExceptionRequests.Count > 0 &&
				fake.ExceptionRequests[^1].Filters.Count == 0 &&
				(fake.ExceptionRequests[^1].FilterOptions is null || fake.ExceptionRequests[^1].FilterOptions!.Count == 0)));
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task AttachToProcessDialog_PopulatesFiltersRefreshesSelects_AndAttachFlowWorks()
	{
		using var themeSession = new TestSession(createWindow: false);
		var processes = new List<ProcessSummary>
		{
			new(1234, "dotnet", "/usr/bin/dotnet app.dll", true, "11.0.1"),
			new(4321, "bash", "-bash", false, null),
			new(777, "MyWorker.dll", "/home/user/MyWorker", true, "9.0.0"),
		};
		var vm = new AttachToProcessDialogViewModel(() => processes.ToArray());
		Assert.Equal(3, vm.TotalCount);
		Assert.Equal(3, vm.VisibleCount);
		var dotnet = vm.Items.Single(p => p.Id == 1234);
		Assert.Equal("dotnet", dotnet.Name);
		Assert.Equal("1234", dotnet.IdText);
		Assert.Equal("Managed (.NET)", dotnet.TypeText);
		Assert.Equal("11.0.1", dotnet.RuntimeText);
		Assert.Equal("/usr/bin/dotnet app.dll", dotnet.CommandLineText);
		var bash = vm.Items.Single(p => p.Id == 4321);
		Assert.Equal("Native", bash.TypeText);
		Assert.Equal("—", bash.RuntimeText);
		Assert.Equal("9.0.0", vm.Items.Single(p => p.Id == 777).RuntimeText);

		var dialog = new AttachToProcessDialog(vm);
		dialog.Show();
		try
		{
			ForceRender(dialog);
			Assert.False(vm.CanAttach);
			Assert.False(dialog.TryAccept());

			vm.FilterText = "dotnet";
			Assert.Single(vm.Items);
			Assert.Equal(1234, vm.Items[0].Id);
			vm.FilterText = "11.0";
			Assert.Single(vm.Items);
			vm.FilterText = "4321";
			Assert.Single(vm.Items);
			Assert.Equal(4321, vm.Items[0].Id);
			vm.FilterText = "managed";
			Assert.Equal(2, vm.Items.Count);
			vm.FilterText = "";
			Assert.Equal(3, vm.Items.Count);

			vm.SelectedItem = vm.Items.Single(p => p.Id == 4321);
			Assert.True(vm.CanAttach);
			Assert.Equal(4321, vm.SelectedProcessId);

			// Refresh re-enumerates and keeps the selection when the process is still present.
			processes.Add(new ProcessSummary(555, "newproc", "/tmp/newproc", true, "11.0.2"));
			Assert.Equal(1, vm.RefreshCount);
			vm.RefreshCommand.Execute(null);
			Assert.Equal(2, vm.RefreshCount);
			Assert.Equal(4, vm.TotalCount);
			Assert.Equal(4321, vm.SelectedProcessId);

			ForceRender(dialog);
			CapturePng(dialog, "debugger-attach-to-process");

			Assert.True(dialog.TryAccept());
			Assert.True(dialog.Accepted);
			Assert.Equal(4321, dialog.ResultProcessId);
		}
		finally
		{
			dialog.Close();
		}

		// Wire attach flow through the debugger window/view model (PID box and selected PID).
		using var session = new TestSession();
		var fake = new FakeDapDebuggerService();
		var window = new DebuggerWindow(session.Vm, null, null, fake);
		window.Show(session.Window!);
		try
		{
			ForceRender(window);
			Assert.False(await window.ViewModel.AttachFromUiAsync());
			Assert.True(window.ViewModel.StatusIsError);
			window.ViewModel.AttachPidText = "4321";
			Assert.True(await window.ViewModel.AttachFromUiAsync());
			Assert.Equal(new[] { 4321 }, fake.AttachRequests);
			Assert.Contains("4321", window.ViewModel.ProcessInfoText);
			Assert.Equal(4321, window.ViewModel.Debugging?.CurrentSession?.ProcessId);
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task StartDebuggingDialog_EnvironmentValidationLaunchRestart_AndStartWithoutDebugging()
	{
		using var session = new TestSession();
		var fake = new FakeDapDebuggerService();
		var fakeExt = new FakeDebuggerExtension();
		var vm = new DebuggerWindowViewModel(session.Vm, null, null, fake, fakeExt);
		try
		{
			// Environment editor view model validation.
			var env = new EnvironmentVariablesViewModel();
			var row = env.Add();
			row.Key = "DNSPY_A";
			row.Value = "1";
			Assert.False(env.HasError);
			Assert.True(env.TryGetVariables(out var vars, out _));
			Assert.Equal("1", vars["DNSPY_A"]);

			var badKey = env.Add();
			badKey.Key = "";
			Assert.True(env.HasError);
			Assert.False(env.TryGetVariables(out _, out string? envError));
			Assert.Contains("empty", envError!, StringComparison.OrdinalIgnoreCase);
			badKey.Key = "A=B";
			Assert.True(env.HasError);
			badKey.Key = "DNSPY_A";
			Assert.True(env.HasError);
			Assert.Contains("Duplicate", env.ErrorText!, StringComparison.OrdinalIgnoreCase);
			Assert.True(env.Remove(badKey));
			Assert.False(env.HasError);

			// Edit Environment dialog edits a clone and returns the result on accept.
			var envDialog = new EditEnvironmentDialog(env);
			envDialog.Show();
			try
			{
				Assert.Single(envDialog.ViewModel.Items);
				var added = envDialog.ViewModel.Add();
				added.Key = "DNSPY_B";
				added.Value = "2";
				Assert.Equal(2, envDialog.ViewModel.Count);
				Assert.Single(env.Items);
				ForceRender(envDialog);
				CapturePng(envDialog, "debugger-edit-environment");
				Assert.True(envDialog.TryAccept());
				Assert.True(envDialog.Accepted);
				Assert.NotNull(envDialog.Result);
				Assert.True(envDialog.Result!.TryGetVariables(out var resultVars, out _));
				Assert.Equal("2", resultVars["DNSPY_B"]);
			}
			finally
			{
				envDialog.Close();
			}

			// Debug Program dialog validation and rendering.
			var dialogVm = new DebugProgramDialogViewModel(
				"",
				"arg1 arg2",
				"",
				stopAtEntry: true,
				environmentVariables: new Dictionary<string, string> { ["DNSPY_DLG"] = "yes" },
				recentPrograms: new[] { ValidProgramPath });
			Assert.True(dialogVm.HasRecentPrograms);
			Assert.True(dialogVm.HasError);
			Assert.False(dialogVm.CanStart);
			var programDialog = new DebugProgramDialog(dialogVm);
			programDialog.Show();
			try
			{
				dialogVm.SelectedRecentProgram = ValidProgramPath;
				Assert.Equal(ValidProgramPath, dialogVm.ProgramPath);
				dialogVm.WorkingDirectory = ValidWorkingDirectory;
				Assert.False(dialogVm.HasError);
				Assert.True(dialogVm.CanStart);
				Assert.Contains("DNSPY_DLG", dialogVm.Environment.Items[0].Key);
				ForceRender(programDialog);
				CapturePng(programDialog, "debugger-start-program");
				Assert.True(programDialog.TryAccept());
				Assert.True(programDialog.Accepted);
				Assert.NotNull(programDialog.ResultRequest);
				Assert.Equal("arg1 arg2", programDialog.ResultRequest!.Arguments);
				Assert.Equal(Path.GetFullPath(ValidWorkingDirectory), programDialog.ResultRequest.WorkingDirectory);
				Assert.True(programDialog.ResultRequest.StopAtEntry);
				Assert.Equal("yes", programDialog.ResultRequest.EnvironmentVariables!["DNSPY_DLG"]);
			}
			finally
			{
				programDialog.Close();
			}

			// Invalid paths and environment reported by dialog view model.
			dialogVm.ProgramPath = Path.Combine(ArtifactDirectory, "does-not-exist-" + Guid.NewGuid().ToString("N") + ".dll");
			Assert.True(dialogVm.HasError);
			Assert.Contains("not found", dialogVm.ErrorText!, StringComparison.OrdinalIgnoreCase);
			dialogVm.ProgramPath = ValidWorkingDirectory; // directory
			Assert.True(dialogVm.HasError);
			Assert.Contains("directory", dialogVm.ErrorText!, StringComparison.OrdinalIgnoreCase);
			dialogVm.ProgramPath = ValidProgramPath;
			dialogVm.WorkingDirectory = Path.Combine(ArtifactDirectory, "missing-dir-" + Guid.NewGuid().ToString("N"));
			Assert.True(dialogVm.HasError);
			Assert.Contains("Working directory", dialogVm.ErrorText!, StringComparison.OrdinalIgnoreCase);
			dialogVm.WorkingDirectory = "";

			// Launch from the dialog request: env/cwd/args/stopAtEntry flow to the DAP request.
			var request = new DapLaunchRequest(
				ValidProgramPath,
				"hello",
				ValidWorkingDirectory,
				new Dictionary<string, string> { ["DNSPY_ENV"] = "value" },
				StopAtEntry: true);
			Assert.True(await vm.LaunchRequestAsync(request));
			Assert.Single(fake.LaunchRequests);
			var launched = fake.LaunchRequests[^1];
			Assert.Equal(Path.GetFullPath(ValidProgramPath), launched.ProgramPath);
			Assert.Equal("hello", launched.Arguments);
			Assert.Equal(Path.GetFullPath(ValidWorkingDirectory), launched.WorkingDirectory);
			Assert.True(launched.StopAtEntry);
			Assert.Equal("value", launched.EnvironmentVariables!["DNSPY_ENV"]);
			Assert.True(vm.StopAtEntry);
			Assert.Contains(Path.GetFullPath(ValidProgramPath), vm.RecentPrograms);
			Assert.True(vm.HasRecentPrograms);
			Assert.Equal("1 env var", vm.EnvironmentSummaryText);
			Assert.True(vm.CanRestart);

			// Restart terminates and relaunches with identical launch parameters.
			int beforeTerminate = fake.TerminateCount;
			int beforeLaunch = fake.LaunchRequests.Count;
			Assert.True(await vm.RestartAsync());
			Assert.Equal(beforeTerminate + 1, fake.TerminateCount);
			Assert.Equal(beforeLaunch + 1, fake.LaunchRequests.Count);
			var relaunched = fake.LaunchRequests[^1];
			Assert.Equal(launched.ProgramPath, relaunched.ProgramPath);
			Assert.Equal(launched.Arguments, relaunched.Arguments);
			Assert.Equal(launched.WorkingDirectory, relaunched.WorkingDirectory);
			Assert.Equal(launched.StopAtEntry, relaunched.StopAtEntry);
			Assert.Equal("value", relaunched.EnvironmentVariables!["DNSPY_ENV"]);
			Assert.True(vm.IsRunning);

			Assert.True(await vm.StopAsync());
			Assert.Equal(DebuggerViewState.Exited, vm.ViewState);

			// Start Without Debugging uses the extended process-launcher foundation.
			Assert.True(await vm.StartWithoutDebuggingAsync(
				ValidProgramPath,
				"nodebug-arg",
				ValidWorkingDirectory,
				new Dictionary<string, string> { ["DNSPY_NODEBUG"] = "yes" }));
			Assert.Equal(DebuggerViewState.Running, vm.ViewState);
			Assert.False(vm.CanPause);
			Assert.False(vm.CanDetach);
			Assert.True(vm.CanStop);
			var processRequest = Assert.Single(fakeExt.ProcessLaunchRequests);
			Assert.Equal(Path.GetFullPath(ValidProgramPath), processRequest.FilePath);
			Assert.Equal("nodebug-arg", processRequest.Arguments);
			Assert.Equal(Path.GetFullPath(ValidWorkingDirectory), processRequest.WorkingDirectory);
			Assert.Equal("yes", processRequest.EnvironmentVariables!["DNSPY_NODEBUG"]);
			Assert.Contains("Running without debugging", vm.CurrentStatus);
			Assert.Contains("PID 5001", vm.ProcessInfoText);

			// Categorized output from the non-debug process and category toggles.
			fakeExt.EmitProcessOutput("nodebug-stdout\n", DebugOutputCategory.ProgramStdout);
			fakeExt.EmitProcessOutput("[stderr] nodebug-stderr\n", DebugOutputCategory.ProgramStderr);
			Assert.Contains("nodebug-stdout", vm.OutputText);
			Assert.Contains("nodebug-stderr", vm.OutputText);
			vm.ShowProgramStdout = false;
			Assert.DoesNotContain("nodebug-stdout", vm.OutputText);
			Assert.Contains("nodebug-stderr", vm.OutputText);
			vm.ShowProgramStdout = true;
			vm.ShowProgramStderr = false;
			Assert.Contains("nodebug-stdout", vm.OutputText);
			Assert.DoesNotContain("nodebug-stderr", vm.OutputText);
			vm.ShowProgramStderr = true;

			Assert.True(await vm.StopAsync());
			Assert.Equal(1, fakeExt.StopCount);
			Assert.Equal(DebuggerViewState.Exited, vm.ViewState);
			Assert.Equal("Process stopped.", vm.CurrentStatus);
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public void OutputCategories_TogglesClearCopy_AndOptionsDefaults()
	{
		using var session = new TestSession(createWindow: false);
		var options = new DebuggerWindowOptions(true, new DebuggerOutputCategoryOptions(
			ShowProgramStdout: true,
			ShowProgramStderr: false,
			ShowDebuggerMessages: true,
			ShowModuleEvents: false,
			ShowThreadEvents: true,
			ShowProcessEvents: true,
			ShowExceptionEvents: true));
		var vm = new DebuggerWindowViewModel(session.Vm, null, options, new FakeDapDebuggerService());
		try
		{
			Assert.True(vm.Options.StopAtEntryDefault);
			Assert.True(vm.StopAtEntry);
			Assert.True(vm.ShowProgramStdout);
			Assert.False(vm.ShowProgramStderr);
			Assert.True(vm.ShowDebuggerMessages);
			Assert.False(vm.ShowModuleEvents);
			Assert.True(vm.ShowThreadEvents);
			Assert.True(vm.ShowProcessEvents);
			Assert.True(vm.ShowExceptionEvents);
		}
		finally
		{
			vm.Dispose();
		}

		var fake = new FakeDapDebuggerService();
		var outputVm = new DebuggerWindowViewModel(session.Vm, null, null, fake);
		var copied = new List<string>();
		outputVm.CopyTextRequested += (_, text) => copied.Add(text);
		try
		{
			fake.EmitOutput(new DebugOutputEvent("stdout-line\n", DebugOutputCategory.ProgramStdout));
			fake.EmitOutput(new DebugOutputEvent("[stderr] stderr-line\n", DebugOutputCategory.ProgramStderr));
			fake.EmitOutput(new DebugOutputEvent("[debug] debugger-line\n", DebugOutputCategory.Debugger));
			fake.EmitOutput(new DebugOutputEvent("Module loaded: Foo.dll\n", DebugOutputCategory.Module));
			fake.EmitOutput(new DebugOutputEvent("Thread 7 exited.\n", DebugOutputCategory.Thread));
			fake.EmitOutput(new DebugOutputEvent("Process exited with code 0.\n", DebugOutputCategory.Process));
			fake.EmitOutput(new DebugOutputEvent("Exception thrown: System.Exception\n", DebugOutputCategory.Exception));
			Assert.Contains("stdout-line", outputVm.OutputText);
			Assert.Contains("stderr-line", outputVm.OutputText);
			Assert.Contains("debugger-line", outputVm.OutputText);
			Assert.Contains("Module loaded", outputVm.OutputText);
			Assert.Contains("Thread 7 exited", outputVm.OutputText);
			Assert.Contains("Process exited", outputVm.OutputText);
			Assert.Contains("Exception thrown", outputVm.OutputText);

			outputVm.ShowProgramStdout = false;
			Assert.DoesNotContain("stdout-line", outputVm.OutputText);
			Assert.Contains("stderr-line", outputVm.OutputText);
			outputVm.ShowProgramStderr = false;
			outputVm.ShowDebuggerMessages = false;
			Assert.DoesNotContain("stderr-line", outputVm.OutputText);
			Assert.DoesNotContain("debugger-line", outputVm.OutputText);
			Assert.Contains("Module loaded", outputVm.OutputText);
			outputVm.ShowModuleEvents = false;
			Assert.DoesNotContain("Module loaded", outputVm.OutputText);
			Assert.Contains("Thread 7 exited", outputVm.OutputText);
			outputVm.ShowThreadEvents = false;
			Assert.DoesNotContain("Thread 7 exited", outputVm.OutputText);
			outputVm.ShowProcessEvents = false;
			Assert.DoesNotContain("Process exited", outputVm.OutputText);
			outputVm.ShowExceptionEvents = false;
			Assert.Equal("", outputVm.OutputText);
			Assert.False(outputVm.HasOutput);

			// Re-enable one category and test Copy + Clear.
			outputVm.ShowProgramStdout = true;
			Assert.Equal("stdout-line\n", outputVm.OutputText);
			Assert.True(outputVm.CopyOutputCommand.CanExecute(null));
			outputVm.CopyOutputCommand.Execute(null);
			Assert.Equal("stdout-line\n", Assert.Single(copied));
			Assert.True(outputVm.ClearOutputCommand.CanExecute(null));
			outputVm.ClearOutputCommand.Execute(null);
			Assert.Equal("", outputVm.OutputText);
			Assert.Empty(outputVm.OutputText);
			Assert.False(outputVm.CopyOutputCommand.CanExecute(null));
		}
		finally
		{
			outputVm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task VariableTreeActions_CopyAddWatchEditExpand_AndWatchReevaluation()
	{
		using var session = new TestSession();
		var fake = new FakeDapDebuggerService { StopOnLaunch = true, StopReasonOnLaunch = "breakpoint" };
		fake.VariablesByReference[100] = new List<DebugVariableInfo>
		{
			new("a", "2", "int", 0, false),
			new("b", "3", "int", 0, false),
			new("obj", "{FakePerson}", "FakePerson", 101, true),
		};
		fake.VariablesByReference[200] = new List<DebugVariableInfo>
		{
			new("g", "9", "int", 0, false),
		};
		fake.VariablesByReference[101] = new List<DebugVariableInfo>
		{
			new("name", "Ada", "string", 0, false),
			new("age", "30", "int", 0, false),
		};
		fake.EvaluateResults["a"] = new DebugEvaluateResult(true, "2", "int", 0, null);
		fake.EvaluateResults["b"] = new DebugEvaluateResult(true, "3", "int", 0, null);
		fake.EvaluateResults["a + b"] = new DebugEvaluateResult(true, "5", "int", 0, null);
		fake.EvaluateResults["obj"] = new DebugEvaluateResult(true, "{FakePerson}", "FakePerson", 101, null);
		fake.EvaluateResults["obj.name"] = new DebugEvaluateResult(true, "Ada", "string", 0, null);

		var vm = new DebuggerWindowViewModel(session.Vm, null, null, fake);
		try
		{
			Assert.True(await vm.LaunchRequestAsync(new DapLaunchRequest(ValidProgramPath)));
			Assert.True(await vm.WaitForStoppedAsync());
			Assert.Equal(DebuggerViewState.Paused, vm.ViewState);

			var nodes = Flatten(vm.RootVariables).ToList();
			var locals = nodes.Single(n => n.IsScope && n.Name == "Locals");
			var a = nodes.Single(n => n.IsValueNode && n.Name == "a");
			var b = nodes.Single(n => n.IsValueNode && n.Name == "b");
			var obj = nodes.Single(n => n.IsValueNode && n.Name == "obj");
			Assert.Equal("2", a.Value);
			Assert.Equal("int", a.Type);
			Assert.Equal("a", a.ExpressionPath);
			Assert.Equal(100, a.ParentVariablesReference);
			Assert.True(a.IsEditable);
			Assert.True(obj.HasChildren);
			Assert.Equal("obj", obj.ExpressionPath);

			// Expand loads child variables with parent reference and expression path.
			vm.ExpandVariable(obj);
			Assert.True(obj.IsExpanded);
			Assert.True(await WaitForVariableChildAsync(obj, "name"));
			var nameNode = obj.Children.Single(c => c.Name == "name");
			Assert.Equal("Ada", nameNode.Value);
			Assert.Equal("obj.name", nameNode.ExpressionPath);
			Assert.Equal(101, nameNode.ParentVariablesReference);
			Assert.True(nameNode.IsEditable);
			vm.CollapseVariable(obj);
			Assert.False(obj.IsExpanded);
			vm.ExpandVariable(obj);
			Assert.True(obj.IsExpanded);

			// Copy Value / Copy Name / Copy Watch Value events.
			var copied = new List<string>();
			vm.CopyTextRequested += (_, text) => copied.Add(text);
			vm.CopyVariableValue(a);
			vm.CopyVariableName(a);
			vm.CopyVariableValue(nameNode);
			vm.CopyVariableName(nameNode);
			Assert.Equal(new[] { "2", "a", "Ada", "name" }, copied);
			vm.CopyVariableValue(locals);
			Assert.Equal(4, copied.Count);

			// Add to Watch evaluates the variable expression and adds to the watch list.
			Assert.True(await vm.AddVariableToWatchAsync(a));
			Assert.Contains("a", fake.Evaluations);
			var watchA = Assert.Single(vm.Watches);
			Assert.Equal("a", watchA.Expression);
			Assert.Equal("2 : int", watchA.ResultText);
			Assert.True(await vm.AddVariableToWatchAsync(nameNode));
			Assert.Contains("obj.name", fake.Evaluations);
			Assert.Equal(2, vm.Watches.Count);
			var watchName = vm.Watches.Single(w => w.Expression == "obj.name");
			Assert.Equal("Ada : string", watchName.ResultText);
			Assert.True(vm.HasWatches);
			Assert.False(await vm.AddVariableToWatchAsync(locals));
			Assert.False(await vm.AddVariableToWatchAsync(null));

			// Edit local value through DAP setVariable (uses parent variablesReference).
			Assert.True(await vm.EditVariableAsync(a, "42"));
			Assert.Contains((100, "a", "42"), fake.SetVariableRequests);
			Assert.Equal("42", a.Value);
			Assert.Contains("Set a = 42", vm.CurrentStatus);
			Assert.Equal("42", fake.VariablesByReference[100].Single(v => v.Name == "a").Value);
			// Edit nested child uses the child's parent container reference.
			Assert.True(await vm.EditVariableAsync(nameNode, "Grace"));
			Assert.Contains((101, "name", "Grace"), fake.SetVariableRequests);
			Assert.Equal("Grace", nameNode.Value);
			// Failure returns false and reports error.
			fake.FailSetVariables.Add("b");
			Assert.False(await vm.EditVariableAsync(b, "10"));
			Assert.True(vm.StatusIsError);
			Assert.Contains("Cannot set 'b'", vm.CurrentStatus);
			// Non-editable nodes are rejected.
			Assert.False(await vm.EditVariableAsync(locals, "1"));

			// Watch remove / edit / reevaluate-all.
			Assert.True(vm.RemoveWatch(watchName));
			Assert.Single(vm.Watches);
			fake.EvaluateResults["a"] = new DebugEvaluateResult(true, "99", "int", 0, null);
			Assert.True(await vm.ReevaluateAllWatchesAsync());
			Assert.Equal("99 : int", watchA.ResultText);
			Assert.True(await vm.EditWatchAsync(watchA, "obj.name"));
			Assert.Equal("obj.name", watchA.Expression);
			Assert.Equal("Ada : string", watchA.ResultText);
			Assert.True(await vm.EditWatchAsync(watchA, "   ") == false);
			Assert.True(vm.RemoveWatch(watchA));
			Assert.Empty(vm.Watches);

			// Watches re-evaluate automatically when execution stops again.
			vm.EvaluateExpression = "a + b";
			Assert.NotNull(await vm.EvaluateAsync("a + b"));
			var autoWatch = Assert.Single(vm.Watches);
			Assert.Equal("5 : int", autoWatch.ResultText);
			Assert.True(await vm.ContinueAsync());
			fake.EvaluateResults["a + b"] = new DebugEvaluateResult(true, "7", "int", 0, null);
			fake.EmitStopped(new DebugStopEvent("step", 7, null));
			Assert.True(await vm.WaitForStoppedAsync());
			Assert.Equal("7 : int", autoWatch.ResultText);

			// Render the debugger window with options and watches attached.
			var window = new DebuggerWindow(session.Vm, null, null, fake);
			window.Show(session.Window!);
			try
			{
				ForceRender(window);
				CapturePng(window, "debugger-parity-window");
			}
			finally
			{
				window.CloseWindow();
				Dispatcher.UIThread.RunJobs();
			}
		}
		finally
		{
			vm.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task DetachRestartKeyboardShortcuts_WithFakeService()
	{
		using var session = new TestSession();
		var fake = new FakeDapDebuggerService();
		var window = new DebuggerWindow(session.Vm, null, null, fake);
		window.Show(session.Window!);
		try
		{
			ForceRender(window);
			Assert.False(window.ViewModel.CanDetach);
			Assert.True(await window.LaunchAsync(new DapLaunchRequest(ValidProgramPath, "args", ValidWorkingDirectory)));
			Assert.Equal(DebuggerViewState.Running, window.ViewModel.ViewState);
			Assert.True(window.ViewModel.CanDetach);
			Assert.True(window.ViewModel.CanPause);
			Assert.True(window.ViewModel.CanRestart);

			// Ctrl+Alt+Pause (Break) pauses a running debuggee and raises stopped state.
			window.KeyPress(Key.Pause, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.None, null);
			Assert.Equal(1, fake.PauseCount);
			Assert.True(await window.ViewModel.WaitForStoppedAsync());
			Assert.Equal(DebuggerViewState.Paused, window.ViewModel.ViewState);

			// F10 / F11 / Shift+F11 step commands when paused.
			window.KeyPress(Key.F10, RawInputModifiers.None, PhysicalKey.None, null);
			Assert.Equal(1, fake.StepOverCount);
			Assert.Equal(DebuggerViewState.Paused, window.ViewModel.ViewState);
			window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.None, null);
			Assert.Equal(1, fake.StepIntoCount);
			window.KeyPress(Key.F11, RawInputModifiers.Shift, PhysicalKey.None, null);
			Assert.Equal(1, fake.StepOutCount);

			// F5 continues when paused.
			window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.None, null);
			Assert.Equal(1, fake.ContinueCount);
			Assert.Equal(DebuggerViewState.Running, window.ViewModel.ViewState);

			// Detach leaves the fake session exited and reports it in status.
			Assert.True(await window.DetachAsync());
			Assert.Equal(1, fake.DetachCount);
			Assert.Equal(DebuggerViewState.Exited, window.ViewModel.ViewState);
			Assert.Contains("Detached", window.ViewModel.CurrentStatus);
			Assert.False(window.ViewModel.CanDetach);

			// Restart relaunches the same request; Shift+F5 stops via Terminate.
			Assert.True(await window.RestartAsync());
			Assert.Equal(2, fake.LaunchRequests.Count);
			Assert.Equal(DebuggerViewState.Running, window.ViewModel.ViewState);
			window.KeyPress(Key.F5, RawInputModifiers.Shift, PhysicalKey.None, null);
			Assert.True(await WaitUntilAsync(() => window.ViewModel.ViewState == DebuggerViewState.Exited && fake.TerminateCount >= 1));
			Assert.True(fake.TerminateCount >= 1);
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}
}
