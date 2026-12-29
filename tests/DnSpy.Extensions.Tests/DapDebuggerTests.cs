using System.Collections.Concurrent;
using System.Diagnostics;
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class DapDebuggerTests
{
	private static string SampleAssemblyPath =>
		typeof(DnSpy.SampleConsole.Program).Assembly.Location;

	private static string FindSampleSource()
	{
		var current = new DirectoryInfo(Path.GetDirectoryName(SampleAssemblyPath)!);
		while (current is not null)
		{
			string candidate = Path.Combine(current.FullName, "Program.cs");
			if (current.Name == "DnSpy.SampleConsole" && File.Exists(candidate))
				return candidate;
			current = current.Parent;
		}

		current = new DirectoryInfo(AppContext.BaseDirectory);
		while (current is not null)
		{
			string candidate = Path.Combine(current.FullName, "samples", "DnSpy.SampleConsole", "Program.cs");
			if (File.Exists(candidate))
				return candidate;
			current = current.Parent;
		}

		throw new InvalidOperationException("Could not locate DnSpy.SampleConsole/Program.cs.");
	}

	private static int FindSourceLine(string sourcePath, string marker)
	{
		string[] lines = File.ReadAllLines(sourcePath);
		for (int i = 0; i < lines.Length; i++)
		{
			if (lines[i].Contains(marker, StringComparison.Ordinal))
				return i + 1;
		}
		throw new InvalidOperationException($"Marker '{marker}' was not found in '{sourcePath}'.");
	}

	private static async Task WaitForOutputAsync(ConcurrentQueue<string> output, params string[] expected)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
		while (DateTime.UtcNow < deadline)
		{
			var text = string.Concat(output);
			if (expected.All(e => text.Contains(e, StringComparison.Ordinal)))
				return;
			await Task.Delay(10);
		}
		Assert.Fail("Timed out waiting for debuggee output: " + string.Concat(output));
	}

	private static async Task<DebugStopEvent> WaitForStoppedAsync(
		IDapDebuggerService service,
		Func<Task> action,
		int timeoutSeconds = 15)
	{
		var completion = new TaskCompletionSource<DebugStopEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
		EventHandler<DebugStopEvent> handler = (_, stop) => completion.TrySetResult(stop);
		service.Stopped += handler;
		try
		{
			await action();
			return await completion.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
		}
		finally
		{
			service.Stopped -= handler;
		}
	}

	private static async Task<DebugSessionInfo> WaitForSessionStateAsync(
		IDapDebuggerService service,
		Func<DebugSessionInfo, bool> predicate,
		int timeoutSeconds = 10)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
		DebugSessionInfo? current = null;
		while (DateTime.UtcNow < deadline)
		{
			current = service.CurrentSession;
			if (current is not null && predicate(current))
				return current;
			await Task.Delay(5);
		}
		Assert.Fail($"Session did not reach the expected state. Last state: {current?.State} exit={current?.ExitCode}");
		return current!;
	}

	private static async Task<bool> WaitForProcessGoneAsync(int processId, int timeoutSeconds = 5)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
		while (DateTime.UtcNow < deadline)
		{
			try
			{
				using var process = Process.GetProcessById(processId);
				if (process.HasExited)
					return true;
			}
			catch (ArgumentException)
			{
				return true;
			}
			await Task.Delay(10);
		}
		try
		{
			using var process = Process.GetProcessById(processId);
			return process.HasExited;
		}
		catch (ArgumentException)
		{
			return true;
		}
	}

	[Fact]
	public void FindNetCoreDbgPath_ReturnsExistingExecutable()
	{
		if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
			return;

		using var service = new DapDebuggerService();
		string? path = service.FindNetCoreDbgPath();

		Assert.NotNull(path);
		Assert.True(File.Exists(path), $"netcoredbg not found at '{path}'.");
		if (!OperatingSystem.IsWindows())
		{
			var mode = File.GetUnixFileMode(path!);
			Assert.NotEqual(0, (int)(mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)));
		}
	}

	[Fact]
	public async Task Launch_Breakpoint_Inspect_Evaluate_Step_Continue_And_Terminate()
	{
		if (!OperatingSystem.IsLinux())
			return;

		string sampleAssembly = SampleAssemblyPath;
		string sampleDirectory = Path.GetDirectoryName(sampleAssembly)!;
		string sourcePath = FindSampleSource();
		int addLine = DnSpy.SampleConsole.Program.AddBreakpointLine;
		Assert.Contains("return sum", File.ReadAllLines(sourcePath)[addLine - 1]);
		int totalLine = FindSourceLine(sourcePath, "total={total}");

		using var service = new DapDebuggerService();
		var output = new ConcurrentQueue<string>();
		var terminated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		service.OutputReceived += (_, text) => output.Enqueue(text);
		service.Terminated += (_, _) => terminated.TrySetResult();

		try
		{
			// Set breakpoints before launch: they are buffered and applied before the debuggee starts.
			var requested = await service.SetBreakpointsAsync(sourcePath, new[] { addLine });
			var requestedBreakpoint = Assert.Single(requested);
			Assert.True(requestedBreakpoint.Verified);
			Assert.Equal(addLine, requestedBreakpoint.Line);

			var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(
				sampleAssembly,
				arguments: null,
				workingDirectory: sampleDirectory,
				stopAtEntry: false));

			Assert.Equal("breakpoint", stop.Reason);
			Assert.True(stop.ThreadId > 0);
			Assert.NotNull(stop.HitBreakpoints);
			Assert.Contains(stop.HitBreakpoints!, bp => bp.Line == addLine && bp.Verified);

			var session = service.CurrentSession;
			Assert.NotNull(session);
			Assert.True(session!.ProcessId > 0);
			Assert.Equal("Stopped", session.State);
			Assert.True(service.IsStopped);

			var threads = await service.GetThreadsAsync();
			Assert.NotEmpty(threads);
			Assert.Contains(threads, t => t.Id == stop.ThreadId);

			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.NotEmpty(frames);
			var top = frames[0];
			Assert.Contains("Add", top.FunctionName);
			Assert.NotNull(top.SourcePath);
			Assert.EndsWith("Program.cs", top.SourcePath, StringComparison.Ordinal);
			Assert.Equal(addLine, top.Line);
			Assert.Contains("DnSpy.SampleConsole", top.ModuleName);

			var scopes = await service.GetScopesAsync(top.Id);
			var locals = Assert.Single(scopes, scope => scope.Name == "Locals");
			Assert.False(locals.Expensive);
			var variables = await service.GetVariablesAsync(locals.VariablesReference);
			Assert.Equal("2", Assert.Single(variables, v => v.Name == "a").Value);
			Assert.Equal("3", Assert.Single(variables, v => v.Name == "b").Value);
			Assert.Equal("5", Assert.Single(variables, v => v.Name == "sum").Value);

			var evaluation = await service.EvaluateAsync(top.Id, "a + b");
			Assert.True(evaluation.Success, evaluation.Error);
			Assert.Equal("5", evaluation.Result);
			Assert.Equal("int", evaluation.Type);

			var failedEvaluation = await service.EvaluateAsync(top.Id, "thisNameDoesNotExist");
			Assert.False(failedEvaluation.Success);
			Assert.False(string.IsNullOrWhiteSpace(failedEvaluation.Error));

			// Update breakpoints while stopped at Add: add a breakpoint later in Main.
			var updatedBreakpoints = await service.SetBreakpointsAsync(sourcePath, new[] { addLine, totalLine });
			Assert.Equal(2, updatedBreakpoints.Count);
			Assert.All(updatedBreakpoints, bp => Assert.True(bp.Verified));
			Assert.Contains(updatedBreakpoints, bp => bp.Line == totalLine);

			// Step over the "return sum;" line (line addLine -> next line returns into Main).
			var afterStep = await WaitForStoppedAsync(service, () => service.StepOverAsync());
			Assert.Equal("step", afterStep.Reason);
			Assert.True(afterStep.ThreadId > 0);

			// Continue to the second breakpoint in Main.
			var secondStop = await WaitForStoppedAsync(service, () => service.ContinueAsync());
			Assert.Equal("breakpoint", secondStop.Reason);
			var secondFrames = await service.GetStackTraceAsync(secondStop.ThreadId);
			Assert.NotEmpty(secondFrames);
			Assert.Contains("Main", secondFrames[0].FunctionName);
			Assert.Equal(totalLine, secondFrames[0].Line);
			Assert.EndsWith("Program.cs", secondFrames[0].SourcePath ?? string.Empty, StringComparison.Ordinal);

			// Continue to process exit.
			var continued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			EventHandler continuedHandler = (_, _) => continued.TrySetResult();
			service.Continued += continuedHandler;
			try
			{
				await service.ContinueAsync();
				await continued.Task.WaitAsync(TimeSpan.FromSeconds(5));
			}
			finally
			{
				service.Continued -= continuedHandler;
			}

			await terminated.Task.WaitAsync(TimeSpan.FromSeconds(15));
			var exited = await WaitForSessionStateAsync(service, s => s.State == "Exited" && s.ExitCode is not null);
			Assert.Equal(0, exited.ExitCode);
			await WaitForOutputAsync(output, "sum=5", "total=6");
			Assert.Contains("sum=5", string.Concat(output));
			Assert.Contains("total=6", string.Concat(output));
		}
		finally
		{
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task StepOver_StepInto_And_StepOut_ChangeInspectionLocation()
	{
		if (!OperatingSystem.IsLinux())
			return;

		string sampleAssembly = SampleAssemblyPath;
		string sampleDirectory = Path.GetDirectoryName(sampleAssembly)!;
		string sourcePath = FindSampleSource();

		using var service = new DapDebuggerService();
		try
		{
			var entryStop = await WaitForStoppedAsync(service, () => service.LaunchAsync(
				sampleAssembly,
				workingDirectory: sampleDirectory,
				stopAtEntry: true));
			Assert.Equal("entry", entryStop.Reason);
			Assert.True(entryStop.ThreadId > 0);
			Assert.True(service.IsStopped);

			var entryFrames = await service.GetStackTraceAsync(entryStop.ThreadId);
			Assert.NotEmpty(entryFrames);
			Assert.Contains("Main", entryFrames[0].FunctionName);
			Assert.Equal(sourcePath, entryFrames[0].SourcePath);

			// Step over the entry sequence point onto the Add(2, 3) call line.
			var afterStepOver = await WaitForStoppedAsync(service, () => service.StepOverAsync());
			Assert.Equal("step", afterStepOver.Reason);
			var framesAfterStepOver = await service.GetStackTraceAsync(afterStepOver.ThreadId);
			Assert.NotEmpty(framesAfterStepOver);
			Assert.Contains("Main", framesAfterStepOver[0].FunctionName);
			Assert.NotEqual(entryFrames[0].Line, framesAfterStepOver[0].Line);

			// Step into Add.
			var afterStepInto = await WaitForStoppedAsync(service, () => service.StepIntoAsync());
			Assert.Equal("step", afterStepInto.Reason);
			var framesInsideAdd = await service.GetStackTraceAsync(afterStepInto.ThreadId);
			Assert.NotEmpty(framesInsideAdd);
			Assert.Contains("Add", framesInsideAdd[0].FunctionName);
			Assert.Equal(sourcePath, framesInsideAdd[0].SourcePath);

			// Step out back to Main.
			var afterStepOut = await WaitForStoppedAsync(service, () => service.StepOutAsync());
			Assert.Equal("step", afterStepOut.Reason);
			var framesAfterStepOut = await service.GetStackTraceAsync(afterStepOut.ThreadId);
			Assert.NotEmpty(framesAfterStepOut);
			Assert.Contains("Main", framesAfterStepOut[0].FunctionName);
			Assert.NotEqual(framesInsideAdd[0].FunctionName, framesAfterStepOut[0].FunctionName);

			Assert.NotNull(service.CurrentSession);
			int processId = service.CurrentSession!.ProcessId;
			Assert.True(processId > 0);

			await service.TerminateAsync();
			var terminatedSession = await WaitForSessionStateAsync(service, s => s.State == "Exited");
			Assert.Equal("Exited", terminatedSession.State);
			Assert.True(await WaitForProcessGoneAsync(processId));
		}
		finally
		{
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task Evaluate_InvalidExpression_ReturnsFailureResult()
	{
		if (!OperatingSystem.IsLinux())
			return;

		string sampleAssembly = SampleAssemblyPath;
		string sampleDirectory = Path.GetDirectoryName(sampleAssembly)!;
		string sourcePath = FindSampleSource();
		int addLine = DnSpy.SampleConsole.Program.AddBreakpointLine;

		using var service = new DapDebuggerService();
		// Without a session, evaluation fails gracefully instead of throwing.
		var noSession = await service.EvaluateAsync(0, "1 + 1");
		Assert.False(noSession.Success);
		Assert.False(string.IsNullOrWhiteSpace(noSession.Error));

		try
		{
			await service.SetBreakpointsAsync(sourcePath, new[] { addLine });
			var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(
				sampleAssembly,
				workingDirectory: sampleDirectory,
				stopAtEntry: false));
			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.NotEmpty(frames);

			var error = await service.EvaluateAsync(frames[0].Id, "1 / 0");
			Assert.False(error.Success);
			Assert.False(string.IsNullOrWhiteSpace(error.Error));
			Assert.Null(error.Result);
		}
		finally
		{
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task SetVariable_UpdatesLocal_And_InvalidVariableReturnsFalse()
	{
		if (!OperatingSystem.IsLinux())
			return;

		string sampleAssembly = SampleAssemblyPath;
		string sampleDirectory = Path.GetDirectoryName(sampleAssembly)!;
		string sourcePath = FindSampleSource();
		int addLine = DnSpy.SampleConsole.Program.AddBreakpointLine;

		using var service = new DapDebuggerService();
		try
		{
			await service.SetBreakpointsAsync(sourcePath, new[] { addLine });
			var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(
				sampleAssembly,
				workingDirectory: sampleDirectory,
				stopAtEntry: false));
			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.NotEmpty(frames);
			int frameId = frames[0].Id;
			var scopes = await service.GetScopesAsync(frameId);
			var locals = Assert.Single(scopes, s => s.Name == "Locals");

			Assert.True(await service.SetVariableAsync(locals.VariablesReference, "a", "42"));
			var updated = await service.GetVariablesAsync(locals.VariablesReference);
			Assert.Equal("42", Assert.Single(updated, v => v.Name == "a").Value);

			var evaluation = await service.EvaluateAsync(frameId, "a + b");
			Assert.True(evaluation.Success, evaluation.Error);
			Assert.Equal("45", evaluation.Result);

			Assert.False(await service.SetVariableAsync(locals.VariablesReference, "noSuchLocal", "1"));
		}
		finally
		{
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task Launch_InvalidProgram_Throws_ThenValidLaunchWorks()
	{
		if (!OperatingSystem.IsLinux())
			return;

		string sampleAssembly = SampleAssemblyPath;
		string sampleDirectory = Path.GetDirectoryName(sampleAssembly)!;
		string missing = Path.Combine(Path.GetTempPath(), "dnspy-dap-tests", Guid.NewGuid().ToString("N"), "missing.dll");

		using var service = new DapDebuggerService();
		await Assert.ThrowsAsync<FileNotFoundException>(() => service.LaunchAsync(missing));
		Assert.Null(service.CurrentSession);
		Assert.False(service.IsStopped);

		// A subsequent valid launch starts from a clean state and works.
		try
		{
			var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(
				sampleAssembly,
				workingDirectory: sampleDirectory,
				stopAtEntry: true));
			Assert.Equal("entry", stop.Reason);
			Assert.NotNull(service.CurrentSession);
			Assert.True(service.CurrentSession!.ProcessId > 0);
			await service.TerminateAsync();
			Assert.Equal("Exited", (await WaitForSessionStateAsync(service, s => s.State == "Exited")).State);

			// Restart after termination: another launch succeeds with a new session.
			string firstSessionId = service.CurrentSession!.Id;
			var secondStop = await WaitForStoppedAsync(service, () => service.LaunchAsync(
				sampleAssembly,
				workingDirectory: sampleDirectory,
				stopAtEntry: true));
			Assert.Equal("entry", secondStop.Reason);
			Assert.NotNull(service.CurrentSession);
			Assert.NotEqual(firstSessionId, service.CurrentSession!.Id);
		}
		finally
		{
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task Dispose_CleansUpAdapterAndDebuggeeProcess()
	{
		if (!OperatingSystem.IsLinux())
			return;

		string sampleAssembly = SampleAssemblyPath;
		string sampleDirectory = Path.GetDirectoryName(sampleAssembly)!;
		var service = new DapDebuggerService();
		var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(
			sampleAssembly,
			workingDirectory: sampleDirectory,
			stopAtEntry: true));
		Assert.Equal("entry", stop.Reason);
		int processId = service.CurrentSession!.ProcessId;
		Assert.True(processId > 0);

		service.Dispose();

		Assert.True(await WaitForProcessGoneAsync(processId));
	}
}
