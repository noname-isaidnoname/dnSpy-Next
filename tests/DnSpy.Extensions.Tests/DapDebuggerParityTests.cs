using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class DapDebuggerParityTests
{
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private static readonly object ProbeGate = new();
	private static string? _probeAssembly;
	private static string? _probeSource;

	private static string SampleAssemblyPath => typeof(DnSpy.SampleConsole.Program).Assembly.Location;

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
		for (int i = lines.Length - 1; i >= 0; i--)
		{
			if (lines[i].Contains(marker, StringComparison.Ordinal))
				return i + 1;
		}
		throw new InvalidOperationException($"Marker '{marker}' was not found in '{sourcePath}'.");
	}

	private static (string AssemblyPath, string SourcePath) EnsureParityProbe()
	{
		lock (ProbeGate)
		{
			if (_probeAssembly is not null && _probeSource is not null &&
				File.Exists(_probeAssembly) && File.Exists(_probeSource))
				return (_probeAssembly, _probeSource);
			string directory = Path.Combine(ArtifactDirectory, "extensions-parity-probe");
			Directory.CreateDirectory(directory);
			string csproj = Path.Combine(directory, "ParityProbe.csproj");
			string source = Path.Combine(directory, "Program.cs");
			string assembly = Path.Combine(directory, "bin", "Debug", "net11.0", "ParityProbe.dll");
			File.WriteAllText(csproj, """
				<Project Sdk="Microsoft.NET.Sdk">
				  <PropertyGroup>
				    <OutputType>Exe</OutputType>
				    <TargetFramework>net11.0</TargetFramework>
				    <Nullable>enable</Nullable>
				    <ImplicitUsings>enable</ImplicitUsings>
				    <AssemblyName>ParityProbe</AssemblyName>
				    <RootNamespace>ParityProbe</RootNamespace>
				  </PropertyGroup>
				</Project>
				""");
			File.WriteAllText(source, """
				using System;
				using System.IO;
				using System.Threading;

				namespace ParityProbe;

				public static class Program
				{
					public static void ThrowArgument()
					{
						throw new ArgumentOutOfRangeException("value", "parity probe out of range");
					}

					public static void ThrowInvalid()
					{
						throw new InvalidOperationException("parity probe invalid op");
					}

					public static int Main(string[] args)
					{
						Console.WriteLine($"env={Environment.GetEnvironmentVariable("DNSPY_PARITY_ENV") ?? "<null>"}");
						Console.WriteLine($"cwd={Directory.GetCurrentDirectory()}");
						Console.WriteLine($"args={string.Join("|", args)}");
						string mode = args.Length > 0 ? args[0] : "caught";
						if (mode == "caught")
						{
							try
							{
								ThrowArgument();
							}
							catch (ArgumentOutOfRangeException)
							{
								Console.WriteLine("caught argument");
							}
							Console.WriteLine("done");
							return 0;
						}
						if (mode == "unhandled")
						{
							ThrowInvalid();
							return 0;
						}
						if (mode == "sleep")
						{
							Console.WriteLine("sleeping");
							Thread.Sleep(60000);
							return 0;
						}
						if (mode == "stderr")
						{
							Console.Error.WriteLine("parity-stderr");
							Console.WriteLine("parity-stdout");
							return 0;
						}
						return 0;
					}
				}
				""");
			if (!File.Exists(assembly))
			{
				var psi = new ProcessStartInfo("dotnet", $"build \"{csproj}\" -c Debug --nologo -v q")
				{
					RedirectStandardOutput = true,
					RedirectStandardError = true,
					UseShellExecute = false,
					WorkingDirectory = directory,
				};
				using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start 'dotnet build' for the parity probe.");
				string stdout = process.StandardOutput.ReadToEnd();
				string stderr = process.StandardError.ReadToEnd();
				if (!process.WaitForExit(120_000))
				{
					try { process.Kill(entireProcessTree: true); } catch { }
					throw new InvalidOperationException("Timed out building the parity probe.");
				}
				if (!File.Exists(assembly))
					throw new InvalidOperationException($"Parity probe did not build to '{assembly}'.{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}");
			}
			_probeAssembly = assembly;
			_probeSource = source;
			return (assembly, source);
		}
	}

	private static async Task<DebugStopEvent> WaitForStoppedAsync(
		IDapDebuggerService service,
		Func<Task> action,
		int timeoutSeconds = 20)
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

	private static async Task WaitForTerminatedAsync(IDapDebuggerService service, Func<Task> action, int timeoutSeconds = 20)
	{
		var terminated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		EventHandler handler = (_, _) => terminated.TrySetResult();
		service.Terminated += handler;
		try
		{
			await action();
			await terminated.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
		}
		finally
		{
			service.Terminated -= handler;
		}
	}

	private static async Task<DebugSessionInfo> WaitForSessionStateAsync(
		IDapDebuggerService service,
		Func<DebugSessionInfo, bool> predicate,
		int timeoutSeconds = 15)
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

	private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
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
	public void HitCondition_FormatParseAndSatisfaction()
	{
		Assert.Equal("3", DapHitCount.Format(DapHitCountKind.Equal, 3));
		Assert.Equal(">= 4", DapHitCount.Format(DapHitCountKind.GreaterOrEqual, 4));
		Assert.Equal("% 5", DapHitCount.Format(DapHitCountKind.MultipleOf, 5));
		Assert.True(DapHitCount.TryParse(">= 4", out var kind, out int count));
		Assert.Equal(DapHitCountKind.GreaterOrEqual, kind);
		Assert.Equal(4, count);
		Assert.True(DapHitCount.TryParse("% 5", out kind, out count));
		Assert.Equal(DapHitCountKind.MultipleOf, kind);
		Assert.Equal(5, count);
		Assert.False(DapHitCount.TryParse("abc", out _, out _));
		Assert.False(DapHitCount.TryParse("0", out _, out _));
		Assert.False(DapHitCount.IsSatisfied("2", 1));
		Assert.True(DapHitCount.IsSatisfied("2", 2));
		Assert.False(DapHitCount.IsSatisfied("2", 3));
		Assert.False(DapHitCount.IsSatisfied(">= 2", 1));
		Assert.True(DapHitCount.IsSatisfied(">= 2", 2));
		Assert.True(DapHitCount.IsSatisfied(">= 2", 5));
		Assert.False(DapHitCount.IsSatisfied("% 3", 2));
		Assert.True(DapHitCount.IsSatisfied("% 3", 3));
		Assert.True(DapHitCount.IsSatisfied("% 3", 6));
	}

	[Fact]
	public async Task BreakpointOptions_Condition_Disabled_AndCapabilities()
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
			// Disabled breakpoints are omitted from DAP requests (empty result) and do not stop.
			var disabled = await service.SetBreakpointSpecsAsync(sourcePath, new[]
			{
				new DapBreakpointSpec(addLine, Condition: "a == 2", Enabled: false),
			});
			Assert.Empty(disabled);

			bool stoppedOnDisabled = false;
			EventHandler<DebugStopEvent> disabledHandler = (_, _) => stoppedOnDisabled = true;
			service.Stopped += disabledHandler;
			try
			{
				await WaitForTerminatedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
					sampleAssembly, WorkingDirectory: sampleDirectory)));
			}
			finally
			{
				service.Stopped -= disabledHandler;
			}
			Assert.False(stoppedOnDisabled);
			var exited = await WaitForSessionStateAsync(service, s => s.State == "Exited" && s.ExitCode is not null);
			Assert.Equal(0, exited.ExitCode);

			// Capabilities from initialize: conditions and exception filter options yes, log points no.
			var capabilities = service.AdapterCapabilities;
			Assert.True(capabilities.SupportsConditionalBreakpoints);
			Assert.True(capabilities.SupportsExceptionFilterOptions);
			Assert.False(capabilities.SupportsLogPoints);
			Assert.Contains(capabilities.ExceptionFilters, f => f.Filter == "all");
			Assert.Contains(capabilities.ExceptionFilters, f => f.Filter == "user-unhandled");

			// A condition that is false never stops; the program exits normally.
			var specs = await service.SetBreakpointSpecsAsync(sourcePath, new[]
			{
				new DapBreakpointSpec(addLine, Condition: "a == 99"),
			});
			Assert.Single(specs);
			Assert.True(specs[0].Verified);
			bool stoppedOnFalseCondition = false;
			EventHandler<DebugStopEvent> falseHandler = (_, _) => stoppedOnFalseCondition = true;
			service.Stopped += falseHandler;
			try
			{
				await WaitForTerminatedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
					sampleAssembly, WorkingDirectory: sampleDirectory)));
			}
			finally
			{
				service.Stopped -= falseHandler;
			}
			Assert.False(stoppedOnFalseCondition);

			// A true condition stops at the breakpoint line.
			await service.SetBreakpointSpecsAsync(sourcePath, new[]
			{
				new DapBreakpointSpec(addLine, Condition: "a == 2"),
			});
			var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
				sampleAssembly, WorkingDirectory: sampleDirectory)));
			Assert.Equal("breakpoint", stop.Reason);
			Assert.Contains(stop.HitBreakpoints ?? Array.Empty<DebugBreakpointInfo>(), bp => bp.Line == addLine);
			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.NotEmpty(frames);
			Assert.Equal(addLine, frames[0].Line);
			await service.TerminateAsync();
		}
		finally
		{
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task HitCondition_IsAppliedClientSide_WhenAdapterIgnoresIt()
	{
		if (!OperatingSystem.IsLinux())
			return;

		string sampleAssembly = SampleAssemblyPath;
		string sampleDirectory = Path.GetDirectoryName(sampleAssembly)!;
		string sourcePath = FindSampleSource();
		int loopLine = FindSourceLine(sourcePath, "total += i;");

		using var service = new DapDebuggerService();
		try
		{
			await service.SetBreakpointSpecsAsync(sourcePath, new[]
			{
				new DapBreakpointSpec(loopLine, HitCondition: DapHitCount.Format(DapHitCountKind.Equal, 2)),
			});
			var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
				sampleAssembly, WorkingDirectory: sampleDirectory)));
			Assert.Equal("breakpoint", stop.Reason);
			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.NotEmpty(frames);
			Assert.Contains("Main", frames[0].FunctionName);
			Assert.Equal(loopLine, frames[0].Line);
			var i = await service.EvaluateAsync(frames[0].Id, "i");
			Assert.True(i.Success, i.Error);
			Assert.Equal("2", i.Result);

			// Hit count "=" only stops on hit #2; hit #3 is suppressed and the program exits.
			await WaitForTerminatedAsync(service, () => service.ContinueAsync());
			var exited = await WaitForSessionStateAsync(service, s => s.State == "Exited" && s.ExitCode is not null);
			Assert.Equal(0, exited.ExitCode);
		}
		finally
		{
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task Tracepoint_LogsInterpolatedMessageAndContinues()
	{
		if (!OperatingSystem.IsLinux())
			return;

		string sampleAssembly = SampleAssemblyPath;
		string sampleDirectory = Path.GetDirectoryName(sampleAssembly)!;
		string sourcePath = FindSampleSource();
		int addLine = DnSpy.SampleConsole.Program.AddBreakpointLine;

		using var service = new DapDebuggerService();
		var entries = new ConcurrentQueue<DebugOutputEvent>();
		service.OutputEntryReceived += (_, entry) => entries.Enqueue(entry);
		bool stoppedRaised = false;
		EventHandler<DebugStopEvent> handler = (_, _) => stoppedRaised = true;
		service.Stopped += handler;
		try
		{
			await service.SetBreakpointSpecsAsync(sourcePath, new[]
			{
				new DapBreakpointSpec(addLine, LogMessage: "trace a={a} b={b}"),
			});
			await WaitForTerminatedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
				sampleAssembly, WorkingDirectory: sampleDirectory)));
			await WaitForSessionStateAsync(service, s => s.State == "Exited" && s.ExitCode is not null);
			Assert.False(stoppedRaised, "Tracepoint must log and continue without raising a stopped event.");
			Assert.True(await WaitUntilAsync(() => entries.Any(e =>
				e.Category == DebugOutputCategory.Debugger &&
				e.Text.Contains("trace a=2 b=3", StringComparison.Ordinal))),
				"Tracepoint message was not emitted: " + string.Join("", entries.Select(e => e.Text)));
			Assert.True(await WaitUntilAsync(() =>
			{
				var text = string.Concat(entries.Select(e => e.Text));
				return text.Contains("sum=5", StringComparison.Ordinal) &&
					text.Contains("total=6", StringComparison.Ordinal);
			}), "Program output was not emitted: " + string.Join("", entries.Select(e => e.Text)));
			var concatenated = string.Concat(entries.Select(e => e.Text));
			Assert.Contains("sum=5", concatenated);
			Assert.Contains("total=6", concatenated);
		}
		finally
		{
			service.Stopped -= handler;
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task ExceptionBreakpoints_PerTypeFilter_StopsOnCaughtException_AndMismatchDoesNot()
	{
		if (!OperatingSystem.IsLinux())
			return;

		var (probeAssembly, _) = EnsureParityProbe();
		string probeDirectory = Path.GetDirectoryName(probeAssembly)!;

		using var service = new DapDebuggerService();
		var entries = new ConcurrentQueue<DebugOutputEvent>();
		service.OutputEntryReceived += (_, entry) => entries.Enqueue(entry);
		try
		{
			// Per-type filter through DAP filterOptions (filterId "all" + exact full type name).
			await service.SetExceptionBreakpointsAsync(new DapExceptionSettings(
				Array.Empty<string>(),
				new[] { new DapExceptionFilterOption("all", "System.ArgumentOutOfRangeException") }));
			var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
				probeAssembly, Arguments: "caught", WorkingDirectory: probeDirectory)));
			Assert.Equal("exception", stop.Reason);
			Assert.Contains("ArgumentOutOfRangeException", stop.Text ?? string.Empty);
			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.NotEmpty(frames);
			Assert.Contains("ThrowArgument", frames[0].FunctionName);
			await WaitForTerminatedAsync(service, () => service.ContinueAsync());
			var exited = await WaitForSessionStateAsync(service, s => s.State == "Exited" && s.ExitCode is not null);
			Assert.Equal(0, exited.ExitCode);
			Assert.True(await WaitUntilAsync(() =>
				entries.Any(e => e.Category == DebugOutputCategory.Exception &&
					e.Text.Contains("ArgumentOutOfRangeException", StringComparison.Ordinal)) &&
				entries.Any(e => e.Category == DebugOutputCategory.ProgramStdout &&
					e.Text.Contains("caught argument", StringComparison.Ordinal))),
				"Missing exception/stdout output: " + string.Join(" | ", entries.Select(e => $"{e.Category}:{e.Text.Trim()}")));
			Assert.Contains(entries, e => e.Category == DebugOutputCategory.Exception &&
				e.Text.Contains("ArgumentOutOfRangeException", StringComparison.Ordinal));
			Assert.Contains(entries, e => e.Category == DebugOutputCategory.ProgramStdout &&
				e.Text.Contains("caught argument", StringComparison.Ordinal));

			// A non-matching type filter lets the caught exception pass without stopping.
			await service.SetExceptionBreakpointsAsync(new DapExceptionSettings(
				Array.Empty<string>(),
				new[] { new DapExceptionFilterOption("all", "System.InvalidOperationException") }));
			bool stoppedOnMismatch = false;
			EventHandler<DebugStopEvent> mismatchHandler = (_, _) => stoppedOnMismatch = true;
			service.Stopped += mismatchHandler;
			try
			{
				await WaitForTerminatedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
					probeAssembly, Arguments: "caught", WorkingDirectory: probeDirectory)));
			}
			finally
			{
				service.Stopped -= mismatchHandler;
			}
			Assert.False(stoppedOnMismatch);

			// The "all" filter stops on every exception thrown, including caught ones.
			await service.SetExceptionBreakpointsAsync(new DapExceptionSettings(new[] { "all" }, null));
			var allStop = await WaitForStoppedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
				probeAssembly, Arguments: "caught", WorkingDirectory: probeDirectory)));
			Assert.Equal("exception", allStop.Reason);
			Assert.Contains("ArgumentOutOfRangeException", allStop.Text ?? string.Empty);
			await service.TerminateAsync();
		}
		finally
		{
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task Launch_WithEnvironment_WorkingDirectory_Arguments_AndStopAtEntry()
	{
		if (!OperatingSystem.IsLinux())
			return;

		var (probeAssembly, _) = EnsureParityProbe();
		string probeDirectory = Path.GetDirectoryName(probeAssembly)!;
		string workingDirectory = Path.Combine(ArtifactDirectory, "extensions-parity-cwd-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(workingDirectory);
		using var service = new DapDebuggerService();
		var output = new ConcurrentQueue<string>();
		service.OutputEntryReceived += (_, entry) =>
		{
			if (entry.Category is DebugOutputCategory.ProgramStdout or DebugOutputCategory.ProgramStderr)
				output.Enqueue(entry.Text);
		};
		try
		{
			var request = new DapLaunchRequest(
				probeAssembly,
				Arguments: "caught",
				WorkingDirectory: workingDirectory,
				EnvironmentVariables: new Dictionary<string, string> { ["DNSPY_PARITY_ENV"] = "parity-env-value" },
				StopAtEntry: true);
			var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(request));
			Assert.Equal("entry", stop.Reason);
			await WaitForTerminatedAsync(service, () => service.ContinueAsync());
			await WaitForSessionStateAsync(service, s => s.State == "Exited" && s.ExitCode is not null);
			Assert.True(await WaitUntilAsync(() =>
			{
				string text = string.Concat(output);
				return text.Contains("env=parity-env-value", StringComparison.Ordinal) &&
					text.Contains("args=caught", StringComparison.Ordinal) &&
					text.Contains("caught argument", StringComparison.Ordinal);
			}), "Launch environment/args output missing: " + string.Concat(output));
			string captured = string.Concat(output);
			Assert.Contains($"cwd={Path.GetFullPath(workingDirectory)}", captured);
		}
		finally
		{
			await service.TerminateAsync();
			try { Directory.Delete(workingDirectory, recursive: true); } catch { }
		}
	}

	[Fact]
	public async Task OutputCategories_IncludeStdoutStderrModulesAndProcess()
	{
		if (!OperatingSystem.IsLinux())
			return;

		var (probeAssembly, _) = EnsureParityProbe();
		string probeDirectory = Path.GetDirectoryName(probeAssembly)!;
		using var service = new DapDebuggerService();
		var entries = new ConcurrentQueue<DebugOutputEvent>();
		service.OutputEntryReceived += (_, entry) => entries.Enqueue(entry);
		try
		{
			await WaitForTerminatedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
				probeAssembly, Arguments: "stderr", WorkingDirectory: probeDirectory)));
			Assert.True(await WaitUntilAsync(() =>
				entries.Any(e => e.Category == DebugOutputCategory.ProcessExit &&
					e.Text.Contains("Process exited with code 0", StringComparison.Ordinal)) &&
				entries.Any(e => e.Category == DebugOutputCategory.ProgramStdout &&
					e.Text.Contains("parity-stdout", StringComparison.Ordinal)) &&
				entries.Any(e => e.Category == DebugOutputCategory.ProgramStderr &&
					e.Text.Contains("[stderr] parity-stderr", StringComparison.Ordinal)) &&
				entries.Any(e => e.Category == DebugOutputCategory.ModuleLoad &&
					e.Text.Contains("Module loaded:", StringComparison.Ordinal))),
				"Missing categorized output: " + string.Join(" | ", entries.Select(e => $"{e.Category}:{e.Text.Trim()}")));
			Assert.Contains(entries, e => e.Category == DebugOutputCategory.ProgramStdout &&
				e.Text.Contains("parity-stdout", StringComparison.Ordinal));
			Assert.Contains(entries, e => e.Category == DebugOutputCategory.ProgramStderr &&
				e.Text.Contains("[stderr] parity-stderr", StringComparison.Ordinal));
			Assert.Contains(entries, e => e.Category == DebugOutputCategory.ModuleLoad &&
				e.Text.Contains("Module loaded:", StringComparison.Ordinal));
			Assert.Contains(entries, e => e.Category == DebugOutputCategory.ProcessExit &&
				e.Text.Contains("Process exited with code 0", StringComparison.Ordinal));
		}
		finally
		{
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task SetVariableWithResult_ReturnsUpdatedValueAndErrorForInvalidVariable()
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
			await service.SetBreakpointSpecsAsync(sourcePath, new[] { new DapBreakpointSpec(addLine) });
			var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
				sampleAssembly, WorkingDirectory: sampleDirectory)));
			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.NotEmpty(frames);
			var scopes = await service.GetScopesAsync(frames[0].Id);
			var locals = Assert.Single(scopes, s => s.Name == "Locals");
			var updated = await service.SetVariableWithResultAsync(locals.VariablesReference, "a", "40");
			Assert.True(updated.Success, updated.Error);
			Assert.Equal("40", updated.Value);
			// netcoredbg's setVariable response may omit the type; the UI keeps the existing type in that case.
			Assert.True(updated.Type is null or "int");
			var eval = await service.EvaluateAsync(frames[0].Id, "a + b");
			Assert.True(eval.Success, eval.Error);
			Assert.Equal("43", eval.Result);

			var invalid = await service.SetVariableWithResultAsync(locals.VariablesReference, "noSuchLocal", "1");
			Assert.False(invalid.Success);
			Assert.False(string.IsNullOrWhiteSpace(invalid.Error));
		}
		finally
		{
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task Detach_LeavesDebuggeeRunning_AndEndsSession()
	{
		if (!OperatingSystem.IsLinux())
			return;

		var (probeAssembly, _) = EnsureParityProbe();
		string probeDirectory = Path.GetDirectoryName(probeAssembly)!;
		using var service = new DapDebuggerService();
		int processId = 0;
		try
		{
			var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
				probeAssembly, Arguments: "sleep", WorkingDirectory: probeDirectory, StopAtEntry: true)));
			Assert.Equal("entry", stop.Reason);
			processId = service.CurrentSession?.ProcessId ?? 0;
			Assert.True(processId > 0);

			await service.DetachAsync();
			Assert.Equal("Exited", service.CurrentSession?.State);
			// Observe briefly that detach did not kill the debuggee (poll, then assert alive).
			var observeUntil = Environment.TickCount64 + 100;
			while (Environment.TickCount64 < observeUntil)
			{
				using (var process = Process.GetProcessById(processId))
					Assert.False(process.HasExited, "Detach must leave the debuggee process running.");
				await Task.Delay(10);
			}
		}
		finally
		{
			if (processId > 0)
			{
				try
				{
					using var process = Process.GetProcessById(processId);
					if (!process.HasExited)
						process.Kill(entireProcessTree: true);
				}
				catch
				{
				}
			}
			await service.TerminateAsync();
		}
		if (processId > 0)
			Assert.True(await WaitForProcessGoneAsync(processId));
	}

	[Fact]
	public async Task ExtendedDebuggerExtension_StartWithoutDebugging_PassesEnvironmentAndCapturesCategories()
	{
		if (!OperatingSystem.IsLinux())
			return;

		var (probeAssembly, _) = EnsureParityProbe();
		string probeDirectory = Path.GetDirectoryName(probeAssembly)!;
		string workingDirectory = Path.Combine(ArtifactDirectory, "extensions-parity-nodebug-cwd-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(workingDirectory);
		var extension = new DebuggerExtension();
		IExtendedDebuggerExtension extended = extension;
		var output = new StringBuilder();
		var categories = new ConcurrentQueue<DebugOutputCategory>();
		extended.ProcessOutputReceived += (_, entry) =>
		{
			lock (output)
				output.Append(entry.Text);
			categories.Enqueue(entry.Category);
		};
		var exited = new TaskCompletionSource<DebugSessionInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
		extension.SessionChanged += (_, session) =>
		{
			if (string.Equals(session.State, "Exited", StringComparison.OrdinalIgnoreCase))
				exited.TrySetResult(session);
		};
		try
		{
			var session = await extended.LaunchProcessAsync(new DebugProcessLaunchRequest(
				probeAssembly,
				"stderr",
				workingDirectory,
				new Dictionary<string, string> { ["DNSPY_PARITY_ENV"] = "nodebug-env-value" }));
			Assert.True(session.ProcessId > 0);
			var finalSession = await exited.Task.WaitAsync(TimeSpan.FromSeconds(20));
			Assert.Equal(0, finalSession.ExitCode);
			Assert.True(await WaitUntilAsync(() =>
			{
				lock (output)
					return output.ToString().Contains("env=nodebug-env-value", StringComparison.Ordinal);
			}), "Start Without Debugging did not pass environment variables.");
			string text;
			lock (output)
				text = output.ToString();
			Assert.Contains("parity-stdout", text);
			Assert.Contains("[stderr] parity-stderr", text);
			Assert.Contains($"cwd={Path.GetFullPath(workingDirectory)}", text);
			Assert.Contains(DebugOutputCategory.ProgramStdout, categories);
			Assert.Contains(DebugOutputCategory.ProgramStderr, categories);
		}
		finally
		{
			try { Directory.Delete(workingDirectory, recursive: true); } catch { }
		}
	}
}
