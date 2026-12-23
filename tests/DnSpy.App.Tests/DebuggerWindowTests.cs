using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class DebuggerWindowTests
{
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	static DebuggerWindowTests()
	{
		try
		{
			var candidate = Path.Combine(FindRepoRoot(), "tools", OperatingSystem.IsWindows() ? "netcoredbg-win64" : "netcoredbg", OperatingSystem.IsWindows() ? "netcoredbg.exe" : "netcoredbg");
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NETCOREDBG_PATH")) && File.Exists(candidate))
				Environment.SetEnvironmentVariable("NETCOREDBG_PATH", candidate);
		}
		catch
		{
			// Path discovery failures surface in the individual tests with a clearer message.
		}
	}

	private sealed class TestSession : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public TestSession(double width = 1280, double height = 820)
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-debugger-profile-" + Guid.NewGuid().ToString("N"));
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow
			{
				DataContext = Vm,
				Width = width,
				Height = height,
			};
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public void Dispose()
		{
			try
			{
				Window.Close();
			}
			catch
			{
				// The headless test host may already have torn the window down.
			}
			Dispatcher.UIThread.RunJobs();
			try
			{
				if (Directory.Exists(ProfileDirectory))
					Directory.Delete(ProfileDirectory, recursive: true);
			}
			catch
			{
				// best effort
			}
		}
	}

	// ---------------------------------------------------------------------
	// Helpers
	// ---------------------------------------------------------------------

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

	private static string SampleProjectDirectory => Path.Combine(FindRepoRoot(), "samples", "DnSpy.SampleConsole");

	private static string SampleSourcePath => Path.Combine(SampleProjectDirectory, "Program.cs");

	private static string EnsureSampleConsole()
	{
		string dll = Path.Combine(SampleProjectDirectory, "bin", "Debug", "net11.0", "DnSpy.SampleConsole.dll");
		if (File.Exists(dll))
			return dll;

		string csproj = Path.Combine(SampleProjectDirectory, "DnSpy.SampleConsole.csproj");
		var psi = new ProcessStartInfo("dotnet", $"build \"{csproj}\" -c Debug --nologo -v q")
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			WorkingDirectory = FindRepoRoot(),
		};
		using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start 'dotnet build' for DnSpy.SampleConsole.");
		string stdout = process.StandardOutput.ReadToEnd();
		string stderr = process.StandardError.ReadToEnd();
		if (!process.WaitForExit(120_000))
		{
			try { process.Kill(entireProcessTree: true); } catch { }
			throw new InvalidOperationException("Timed out building DnSpy.SampleConsole.");
		}
		if (!File.Exists(dll))
			throw new InvalidOperationException($"DnSpy.SampleConsole did not build to '{dll}'.{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}");
		return dll;
	}

	private static int FindSourceLine(string sourcePath, string marker)
	{
		string[] lines = File.ReadAllLines(sourcePath);
		for (int i = 0; i < lines.Length; i++)
		{
			if (lines[i].TrimStart().StartsWith(marker, StringComparison.Ordinal))
				return i + 1;
		}
		for (int i = 0; i < lines.Length; i++)
		{
			if (lines[i].Contains(marker, StringComparison.Ordinal))
				return i + 1;
		}
		throw new InvalidOperationException($"Marker '{marker}' was not found in '{sourcePath}'.");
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
		var path = Path.Combine(ArtifactDirectory, name + ".png");
		frame!.Save(path, PngBitmapEncoderOptions.Default);
		var bytes = File.ReadAllBytes(path);
		Assert.True(bytes.Length > 10_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
		return bytes;
	}

	private static Button FindButton(Window window, string content)
	{
		var button = window.GetVisualDescendants().OfType<Button>()
			.FirstOrDefault(b => string.Equals(b.Content as string, content, StringComparison.Ordinal));
		Assert.NotNull(button);
		return button!;
	}

	private static void InvokeButton(Button button)
	{
		if (button.Command is not null)
		{
			Assert.True(button.Command.CanExecute(button.CommandParameter), $"Button '{button.Content}' command cannot execute.");
			button.Command.Execute(button.CommandParameter);
		}
		else
		{
			button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
		}
		Dispatcher.UIThread.RunJobs();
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

	private static void AssertDebuggerServiceAvailable(MainWindowViewModel vm)
	{
		var debugging = vm.Extensions.Get<IFullDebuggerExtension>()?.Debugging;
		Assert.NotNull(debugging);
		Assert.NotNull(debugging!.FindNetCoreDbgPath());
		Assert.True(File.Exists(debugging.FindNetCoreDbgPath()!), "netcoredbg executable not found.");
	}

	// ---------------------------------------------------------------------
	// Tests
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public async Task Breakpoint_Launch_Inspect_Evaluate_Continue_And_Capture()
	{
		if (!OperatingSystem.IsLinux())
			return;

		using var session = new TestSession();
		AssertDebuggerServiceAvailable(session.Vm);
		string sample = EnsureSampleConsole();
		int breakpointLine = FindSourceLine(SampleSourcePath, "return sum;");
		string breakpointLocation = $"Program.cs:{breakpointLine}";

		var window = new DebuggerWindow(session.Vm);
		window.Show(session.Window);
		try
		{
			ForceRender(window);

			// Window contract.
			Assert.Equal("Debugger — dnSpy Next", window.Title);
			Assert.Equal(1280, window.Width);
			Assert.Equal(820, window.Height);
			Assert.Equal(920, window.MinWidth);
			Assert.Equal(600, window.MinHeight);
			Assert.False(window.ShowInTaskbar);
			Assert.Equal(WindowStartupLocation.CenterOwner, window.WindowStartupLocation);
			Assert.Same(window.ViewModel, window.DataContext);
			Assert.True(window.InitializationTask.IsCompleted);
			Assert.Equal(TaskStatus.RanToCompletion, window.InitializationTask.Status);
			Assert.True(window.ViewModel.IsServiceAvailable);
			Assert.True(window.ViewModel.IsNotDebugging);
			Assert.Equal("Not debugging", window.ViewModel.StateText);

			// Queue a breakpoint before launch.
			Assert.True(await window.SetBreakpointsAsync(SampleSourcePath, new[] { breakpointLine }));
			var pending = Assert.Single(window.ViewModel.Breakpoints);
			Assert.Equal(breakpointLine, pending.Line);
			Assert.True(pending.IsPending);
			Assert.Equal("Pending", pending.StatusText);
			Assert.True(pending.Verified);
			Assert.Equal(breakpointLocation, pending.LocationText);
			ForceRender(window);

			// Launch (breakpoints are applied before the debuggee starts).
			Assert.True(await window.LaunchAsync(sample, null, stopAtEntry: false));
			Assert.True(await window.WaitForStoppedAsync(20_000),
				$"Debugger did not stop at the breakpoint. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}{Environment.NewLine}{window.ViewModel.OutputText}");
			ForceRender(window);

			Assert.Equal(DebuggerViewState.Paused, window.ViewModel.ViewState);
			Assert.True(window.ViewModel.IsPaused);
			Assert.Equal("Paused at breakpoint", window.ViewModel.StateText);
			Assert.Contains("Paused (breakpoint)", window.ViewModel.CurrentStatus);
			Assert.Contains(breakpointLocation, window.ViewModel.CurrentStatus);
			Assert.Equal("Paused at breakpoint", window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "StateTextBlock").Text);

			// Breakpoint is now bound/verified.
			var bound = Assert.Single(window.ViewModel.Breakpoints);
			Assert.True(bound.Verified);
			Assert.False(bound.IsPending);
			Assert.Equal("Verified", bound.StatusText);
			Assert.Equal("Bound", bound.DetailText);

			// Threads and call stack.
			Assert.NotEmpty(window.ViewModel.Threads);
			Assert.NotNull(window.ViewModel.SelectedThread);
			Assert.Contains(window.ViewModel.Threads, t => t.Id == window.ViewModel.SelectedThread!.Id);
			Assert.NotEmpty(window.ViewModel.StackFrames);
			var top = window.ViewModel.StackFrames[0];
			Assert.Same(top, window.ViewModel.SelectedFrame);
			Assert.Contains("Add", top.FunctionName);
			Assert.Equal(breakpointLine, top.Line);
			Assert.EndsWith("Program.cs", top.SourcePath ?? string.Empty, StringComparison.Ordinal);
			Assert.Contains("DnSpy.SampleConsole", top.ModuleName);
			Assert.Contains("Add", top.DisplayText);
			Assert.Contains(breakpointLocation, top.DisplayText);
			Assert.Contains("DnSpy.SampleConsole", top.DisplayText);
			Assert.True(window.ViewModel.CanContinue);
			Assert.True(window.ViewModel.CanStep);

			// Scopes and variables.
			Assert.NotEmpty(window.ViewModel.Scopes);
			Assert.Contains(window.ViewModel.Scopes, s => s.Name == "Locals");
			Assert.NotEmpty(window.ViewModel.RootVariables);
			Assert.True(window.ViewModel.HasVariables);
			var allNodes = Flatten(window.ViewModel.RootVariables).ToList();
			Assert.Contains(allNodes, n => n.IsScope && n.Name == "Locals");
			var a = allNodes.Single(n => n.IsValueNode && !n.IsPlaceholder && n.Name == "a");
			var b = allNodes.Single(n => n.IsValueNode && !n.IsPlaceholder && n.Name == "b");
			var sum = allNodes.Single(n => n.IsValueNode && !n.IsPlaceholder && n.Name == "sum");
			Assert.Equal("2", a.Value);
			Assert.Equal("3", b.Value);
			Assert.Equal("5", sum.Value);
			Assert.Equal("int", sum.Type);
			Assert.Equal("sum = 5 : int", sum.DisplayText);
			// Locals values are not expandable and carry no placeholder.
			Assert.False(sum.HasChildren);
			ForceRender(window);

			// Expression evaluation.
			var evaluation = await window.EvaluateAsync("a + b");
			Assert.NotNull(evaluation);
			Assert.True(evaluation!.Success, evaluation.Error);
			Assert.Equal("5", evaluation.Result);
			Assert.Equal("int", evaluation.Type);
			Assert.Equal("5 : int", window.ViewModel.EvaluateResultText);
			Assert.False(window.ViewModel.IsEvaluateError);
			Assert.True(window.ViewModel.HasEvaluateResult);
			Assert.Single(window.ViewModel.Watches);
			Assert.Equal("a + b", window.ViewModel.Watches[0].Expression);
			Assert.Equal("5 : int", window.ViewModel.Watches[0].ResultText);
			Assert.True(window.ViewModel.Watches[0].IsSuccess);

			// Failed evaluation reports an error without throwing.
			var failed = await window.EvaluateAsync("thisNameDoesNotExist");
			Assert.NotNull(failed);
			Assert.False(failed!.Success);
			Assert.True(window.ViewModel.IsEvaluateError);
			Assert.Equal(2, window.ViewModel.Watches.Count);
			Assert.Equal("thisNameDoesNotExist", window.ViewModel.Watches[0].Expression);
			Assert.True(window.ViewModel.Watches[0].IsError);

			// Re-evaluating an existing watch updates it in place.
			var watch = window.ViewModel.Watches.Single(w => w.Expression == "a + b");
			Assert.True(await window.ViewModel.EvaluateWatchAsync(watch));
			Assert.Equal("5 : int", watch.ResultText);

			// Evaluate through the UI command: type into the box and invoke the Evaluate button.
			window.ViewModel.EvaluateExpression = "sum * 2";
			var evaluateButton = FindButton(window, "Evaluate");
			Assert.True(evaluateButton.IsEnabled);
			InvokeButton(evaluateButton);
			Assert.True(await WaitUntilAsync(() => window.ViewModel.Watches.Any(w => w.Expression == "sum * 2" && !w.IsError), 5000));
			Assert.Equal("10 : int", window.ViewModel.Watches.Single(w => w.Expression == "sum * 2").ResultText);

			// Capture the paused frame.
			var png = CapturePng(window, "debugger-paused");
			Assert.Equal(0x89, png[0]);
			Assert.Equal((byte)'P', png[1]);
			Assert.True(png.Length > 10_000);

			// Continue to process exit.
			Assert.True(await window.ContinueAsync());
			Assert.True(await window.WaitForExitAsync(20_000),
				$"Debugger did not exit. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}{Environment.NewLine}{window.ViewModel.OutputText}");
			Assert.Equal(DebuggerViewState.Exited, window.ViewModel.ViewState);
			Assert.True(window.ViewModel.IsExited);
			Assert.Equal("Exited (code 0)", window.ViewModel.StateText);
			Assert.False(window.ViewModel.CanStep);
			Assert.False(window.ViewModel.CanContinue);
			Assert.Empty(window.ViewModel.Threads);
			Assert.Empty(window.ViewModel.StackFrames);
			Assert.Empty(window.ViewModel.RootVariables);

			Assert.True(await WaitUntilAsync(() =>
				window.ViewModel.OutputText.Contains("sum=5", StringComparison.Ordinal) &&
				window.ViewModel.OutputText.Contains("total=6", StringComparison.Ordinal), 5000),
				$"Program output was not captured.{Environment.NewLine}{window.ViewModel.OutputText}");
			Assert.Contains("sum=5", window.ViewModel.OutputText);
			Assert.Contains("total=6", window.ViewModel.OutputText);
			Assert.Contains("[debug]", window.ViewModel.OutputText);
			Assert.True(File.Exists(Path.Combine(ArtifactDirectory, "debugger-paused.png")));
			ForceRender(window);
			CapturePng(window, "debugger-exited");
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task StopAtEntry_StepOver_StepInto_StepOut_And_Terminate()
	{
		if (!OperatingSystem.IsLinux())
			return;

		using var session = new TestSession();
		string sample = EnsureSampleConsole();
		var window = new DebuggerWindow(session.Vm);
		window.Show(session.Window);
		try
		{
			ForceRender(window);
			Assert.True(await window.LaunchAsync(sample, null, stopAtEntry: true));
			Assert.True(await window.WaitForStoppedAsync(20_000),
				$"Debugger did not stop at entry. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}{Environment.NewLine}{window.ViewModel.OutputText}");
			ForceRender(window);

			Assert.True(window.ViewModel.IsPaused);
			Assert.Equal("Paused at entry", window.ViewModel.StateText);
			Assert.NotEmpty(window.ViewModel.StackFrames);
			Assert.Contains("Main", window.ViewModel.StackFrames[0].FunctionName);
			int entryLine = window.ViewModel.StackFrames[0].Line;
			Assert.NotEmpty(window.ViewModel.Threads);
			// At the entry stop the debugger may not expose any locals yet; stepping into user
			// code below must populate them.

			// Step over via the window helper.
			Assert.True(await window.StepOverAsync());
			Assert.True(await window.WaitForStoppedAsync(15_000),
				$"Step over did not stop. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}");
			ForceRender(window);
			Assert.True(window.ViewModel.IsPaused);
			Assert.Equal("Paused (step)", window.ViewModel.StateText);
			Assert.NotEmpty(window.ViewModel.StackFrames);
			Assert.Contains("Main", window.ViewModel.StackFrames[0].FunctionName);
			Assert.NotEqual(entryLine, window.ViewModel.StackFrames[0].Line);

			// Step into via the toolbar command.
			var stepIntoButton = FindButton(window, "Step Into");
			Assert.Same(window.ViewModel.StepIntoCommand, stepIntoButton.Command);
			Assert.True(stepIntoButton.IsEnabled);
			InvokeButton(stepIntoButton);
			Assert.True(await window.WaitForStoppedAsync(15_000),
				$"Step into did not stop. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}");
			ForceRender(window);
			Assert.True(window.ViewModel.IsPaused);
			Assert.NotEmpty(window.ViewModel.StackFrames);
			Assert.Contains("Add", window.ViewModel.StackFrames[0].FunctionName);
			Assert.NotEmpty(window.ViewModel.RootVariables);
			// A fresh stop at the top of Add exposes the parameters.
			var afterStepInto = Flatten(window.ViewModel.RootVariables).ToList();
			Assert.Contains(afterStepInto, n => n.IsValueNode && !n.IsPlaceholder && n.Name == "a");
			Assert.Contains(afterStepInto, n => n.IsValueNode && !n.IsPlaceholder && n.Name == "b");

			// Step out back to Main.
			Assert.True(await window.StepOutAsync());
			Assert.True(await window.WaitForStoppedAsync(15_000),
				$"Step out did not stop. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}");
			ForceRender(window);
			Assert.True(window.ViewModel.IsPaused);
			Assert.NotEmpty(window.ViewModel.StackFrames);
			Assert.Contains("Main", window.ViewModel.StackFrames[0].FunctionName);

			// Terminate the session.
			Assert.True(await window.ViewModel.StopAsync());
			Assert.True(await window.WaitForExitAsync(15_000),
				$"Terminate did not finish. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}");
			ForceRender(window);
			Assert.Equal(DebuggerViewState.Exited, window.ViewModel.ViewState);
			Assert.True(window.ViewModel.IsExited);
			Assert.False(window.ViewModel.IsPaused);
			Assert.False(window.ViewModel.CanStep);
			Assert.Empty(window.ViewModel.StackFrames);
			Assert.Empty(window.ViewModel.Threads);
			Assert.StartsWith("Exited", window.ViewModel.StateText);
			CapturePng(window, "debugger-terminated");
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task InvalidProgramPath_ReportsError_AndWindowRemainsUsable()
	{
		using var session = new TestSession();
		var window = new DebuggerWindow(session.Vm);
		window.Show(session.Window);
		try
		{
			ForceRender(window);
			string missing = Path.Combine(Path.GetTempPath(), "dnspy-debugger-window-tests", Guid.NewGuid().ToString("N"), "missing.dll");
			Assert.False(await window.LaunchAsync(missing));
			Assert.Equal(DebuggerViewState.NotDebugging, window.ViewModel.ViewState);
			Assert.True(window.ViewModel.IsNotDebugging);
			Assert.True(window.ViewModel.StatusIsError);
			Assert.Contains("Program not found", window.ViewModel.CurrentStatus);
			Assert.Contains("Program not found", window.ViewModel.OutputText);
			Assert.Null(window.ViewModel.Debugging?.CurrentSession);
			ForceRender(window);
			CapturePng(window, "debugger-invalid-path");

			// Blank path is also rejected gracefully.
			Assert.False(await window.LaunchAsync("   "));
			Assert.True(window.ViewModel.IsNotDebugging);
			Assert.True(window.ViewModel.StatusIsError);

			// A directory path is rejected without throwing.
			Assert.False(await window.LaunchAsync(Path.GetTempPath()));
			Assert.True(window.ViewModel.IsNotDebugging);
			Assert.Contains("directory", window.ViewModel.CurrentStatus, StringComparison.OrdinalIgnoreCase);

			if (!OperatingSystem.IsLinux())
				return;

			// The window is still usable after the failures: launch a valid program.
			string sample = EnsureSampleConsole();
			Assert.True(await window.LaunchAsync(sample, null, stopAtEntry: true));
			Assert.True(await window.WaitForStoppedAsync(20_000),
				$"Debugger did not stop at entry after a failed launch. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}");
			ForceRender(window);
			Assert.True(window.ViewModel.IsPaused);
			Assert.False(window.ViewModel.StatusIsError);
			Assert.Contains("Paused (entry)", window.ViewModel.CurrentStatus);

			Assert.True(await window.ViewModel.StopAsync());
			Assert.True(await window.WaitForExitAsync(15_000));
			Assert.Equal(DebuggerViewState.Exited, window.ViewModel.ViewState);
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task Breakpoints_QueuedBeforeLaunch_AreBoundAfterLaunch()
	{
		if (!OperatingSystem.IsLinux())
			return;

		using var session = new TestSession();
		string sample = EnsureSampleConsole();
		var window = new DebuggerWindow(session.Vm);
		window.Show(session.Window);
		try
		{
			ForceRender(window);
			int totalLine = FindSourceLine(SampleSourcePath, "total={total}");

			// Queue via the helper before any session exists.
			Assert.True(await window.SetBreakpointsAsync(SampleSourcePath, new[] { totalLine }));
			var pending = Assert.Single(window.ViewModel.Breakpoints);
			Assert.Equal(totalLine, pending.Line);
			Assert.True(pending.IsPending);
			Assert.True(pending.Verified);
			Assert.Equal("Pending", pending.StatusText);
			Assert.Contains("Pending", pending.DetailText);

			// Queue via the UI controls (source file + lines + Set button).
			window.ViewModel.SourceFilePath = SampleSourcePath;
			window.ViewModel.BreakpointLinesText = totalLine.ToString(CultureInfo.InvariantCulture);
			var setButton = FindButton(window, "Set");
			Assert.Same(window.ViewModel.ApplyBreakpointInputCommand, setButton.Command);
			InvokeButton(setButton);
			Assert.True(await WaitUntilAsync(() =>
				window.ViewModel.CurrentStatus.StartsWith("Breakpoints queued", StringComparison.Ordinal) &&
				window.ViewModel.Breakpoints.Count == 1, 5000),
				$"Setting breakpoints from the UI did not complete. Status={window.ViewModel.CurrentStatus}");
			Assert.Single(window.ViewModel.Breakpoints);
			Assert.True(window.ViewModel.Breakpoints[0].IsPending);
			Assert.Equal(new[] { 13, 14 }, DebuggerWindowViewModel.ParseBreakpointLines("13; 14; 13"));
			Assert.Empty(DebuggerWindowViewModel.ParseBreakpointLines("abc"));
			Assert.Empty(DebuggerWindowViewModel.ParseBreakpointLines("0"));
			ForceRender(window);

			// Launch without stopAtEntry: the queued breakpoint binds and is hit.
			Assert.True(await window.LaunchAsync(sample, null, stopAtEntry: false));
			Assert.True(await window.WaitForStoppedAsync(20_000),
				$"Queued breakpoint was not hit. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}{Environment.NewLine}{window.ViewModel.OutputText}");
			ForceRender(window);
			Assert.True(window.ViewModel.IsPaused);
			Assert.Equal("Paused at breakpoint", window.ViewModel.StateText);

			var bound = Assert.Single(window.ViewModel.Breakpoints);
			Assert.True(bound.Verified);
			Assert.False(bound.IsPending);
			Assert.Equal("Verified", bound.StatusText);
			Assert.Equal(totalLine, bound.Line);
			Assert.NotEmpty(window.ViewModel.StackFrames);
			Assert.Contains("Main", window.ViewModel.StackFrames[0].FunctionName);
			Assert.Equal(totalLine, window.ViewModel.StackFrames[0].Line);
			ForceRender(window);
			CapturePng(window, "debugger-breakpoint-bound");

			// Add a second breakpoint while paused (live setBreakpoints) and remove the first.
			int addLine = FindSourceLine(SampleSourcePath, "return sum;");
			Assert.True(await window.ViewModel.SetBreakpointsAsync(SampleSourcePath, new[] { totalLine, addLine }));
			Assert.Equal(2, window.ViewModel.Breakpoints.Count);
			Assert.All(window.ViewModel.Breakpoints, bp => Assert.True(bp.Verified));
			Assert.All(window.ViewModel.Breakpoints, bp => Assert.False(bp.IsPending));
			var atTotal = window.ViewModel.Breakpoints.Single(bp => bp.Line == totalLine);
			Assert.True(await window.ViewModel.RemoveBreakpointAsync(atTotal));
			var remaining = Assert.Single(window.ViewModel.Breakpoints);
			Assert.Equal(addLine, remaining.Line);
			Assert.True(remaining.Verified);

			// Clear all while paused.
			Assert.True(await window.ViewModel.ClearBreakpointsAsync());
			Assert.Empty(window.ViewModel.Breakpoints);
			Assert.True(window.ViewModel.IsBreakpointsEmpty);

			Assert.True(await window.ViewModel.StopAsync());
			Assert.True(await window.WaitForExitAsync(15_000));
			Assert.Equal(DebuggerViewState.Exited, window.ViewModel.ViewState);
		}
		finally
		{
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task ThemeSwitch_WhilePaused_RendersDarkLightAndBlue()
	{
		if (!OperatingSystem.IsLinux())
			return;

		using var session = new TestSession();
		string sample = EnsureSampleConsole();
		var window = new DebuggerWindow(session.Vm);
		window.Show(session.Window);
		try
		{
			ForceRender(window);
			int breakpointLine = FindSourceLine(SampleSourcePath, "return sum;");
			Assert.True(await window.SetBreakpointsAsync(SampleSourcePath, new[] { breakpointLine }));
			Assert.True(await window.LaunchAsync(sample, null, stopAtEntry: false));
			Assert.True(await window.WaitForStoppedAsync(20_000),
				$"Debugger did not stop at the breakpoint. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}");
			ForceRender(window);

			var dark = CapturePng(window, "debugger-paused-dark");
			session.Vm.ApplyTheme(ThemeKind.Light);
			ForceRender(window);
			var light = CapturePng(window, "debugger-paused-light");
			session.Vm.ApplyTheme(ThemeKind.Blue);
			ForceRender(window);
			var blue = CapturePng(window, "debugger-paused-blue");

			Assert.True(dark.Length > 10_000);
			Assert.True(light.Length > 10_000);
			Assert.True(blue.Length > 10_000);
			Assert.False(dark.AsSpan().SequenceEqual(light), "Light theme frame should differ from the dark frame.");

			// The window stays functional after switching themes.
			Assert.True(window.ViewModel.IsPaused);
			Assert.True(window.ViewModel.CanStep);
			var eval = await window.EvaluateAsync("a + b");
			Assert.NotNull(eval);
			Assert.True(eval!.Success, eval.Error);
			Assert.Equal("5", eval.Result);

			Assert.True(await window.ViewModel.StopAsync());
			Assert.True(await window.WaitForExitAsync(15_000));
		}
		finally
		{
			session.Vm.ApplyTheme(ThemeKind.Dark);
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
	}
}
