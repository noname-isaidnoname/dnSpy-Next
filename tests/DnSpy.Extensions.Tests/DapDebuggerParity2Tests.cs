using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class DapDebuggerParity2Tests
{
	private static string FindSampleSource()
	{
		var assemblyPath = typeof(DnSpy.SampleConsole.Program).Assembly.Location;
		var current = new DirectoryInfo(Path.GetDirectoryName(assemblyPath)!);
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

	private static string SampleAssemblyPath => typeof(DnSpy.SampleConsole.Program).Assembly.Location;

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

	[Fact]
	public void BreakpointFilter_ValidateAndEvaluate()
	{
		Assert.Null(DapBreakpointFilter.Validate("ProcessId == 0x1234 && ThreadName == \"Main Thread\""));
		Assert.Null(DapBreakpointFilter.Validate("ProcessName.Contains(\"Sample\") && ThreadId > 5"));
		Assert.Null(DapBreakpointFilter.Validate("!(MachineName == \"x\") || ProcessId % 2 == 0"));
		Assert.Contains("Example", DapBreakpointFilter.HelpText);
		Assert.Contains("MachineName", DapBreakpointFilter.HelpText);
		Assert.Contains("ThreadName", DapBreakpointFilter.HelpText);

		Assert.NotNull(DapBreakpointFilter.Validate(""));
		Assert.NotNull(DapBreakpointFilter.Validate("UnknownVariable == 1"));
		Assert.Contains("UnknownVariable", DapBreakpointFilter.Validate("UnknownVariable == 1"));
		Assert.NotNull(DapBreakpointFilter.Validate("ProcessId =="));
		Assert.NotNull(DapBreakpointFilter.Validate("ProcessId = 1"));

		var context = new DapFilterContext("MachineA", 0x1234, "/tmp/Sample.dll", 42, "Main Thread");
		var result = DapBreakpointFilter.Evaluate("ProcessId == 0x1234 && ThreadName == \"Main Thread\"", context);
		Assert.True(result.Success, result.Error);
		Assert.True(result.Result);

		var falseResult = DapBreakpointFilter.Evaluate("ProcessId != 0x1234", context);
		Assert.True(falseResult.Success, falseResult.Error);
		Assert.False(falseResult.Result);

		var contains = DapBreakpointFilter.Evaluate("ProcessName.Contains(\"Sample\") && ProcessName.StartsWith(\"/tmp/\")", context);
		Assert.True(contains.Success, contains.Error);
		Assert.True(contains.Result);

		var length = DapBreakpointFilter.Evaluate("ThreadName.Length == 11 && ThreadId >= 42", context);
		Assert.True(length.Success, length.Error);
		Assert.True(length.Result);

		var machine = DapBreakpointFilter.Evaluate("MachineName == \"MachineA\" || ProcessId == 1", context);
		Assert.True(machine.Success, machine.Error);
		Assert.True(machine.Result);

		var error = DapBreakpointFilter.Evaluate("Missing == 1", context);
		Assert.False(error.Success);
		Assert.NotNull(error.Error);
	}

	[Fact]
	public void DebuggerSettings_DefaultsAndValueFormatting()
	{
		var defaults = DebuggerSettingsOptions.Default;
		Assert.True(defaults.UseHexadecimal);
		Assert.False(defaults.UseDigitSeparators);
		Assert.True(defaults.SyntaxHighlight);
		Assert.True(defaults.AutoOpenLocalsWindow);
		Assert.False(defaults.UseMemoryModules);
		Assert.True(defaults.PropertyEvalAndFunctionCalls);
		Assert.True(defaults.UseStringConversionFunction);
		Assert.True(defaults.PreventManagedDebuggerDetection);
		Assert.True(defaults.AntiIsDebuggerPresent);
		Assert.True(defaults.AntiCheckRemoteDebuggerPresent);
		Assert.False(defaults.AntiNtRaiseHardError);
		Assert.True(defaults.AntiCloseHandle);
		Assert.False(defaults.IgnoreBreakInstructions);
		Assert.True(defaults.BreakAllProcesses);
		Assert.True(defaults.EnableManagedDebuggingAssistants);
		Assert.False(defaults.EnableJustMyCodeDebugging);
		Assert.False(defaults.StepOverCodeInSystemModules);
		Assert.False(defaults.OnlyStepIntoCodeInPrimaryModule);
		Assert.True(defaults.HighlightChangedVariables);
		Assert.False(defaults.ShowRawStructureOfObjects);
		Assert.False(defaults.SortParameters);
		Assert.False(defaults.SortLocals);
		Assert.False(defaults.GroupParametersAndLocalsTogether);
		Assert.False(defaults.ShowCompilerGeneratedVariables);
		Assert.True(defaults.ShowDecompilerGeneratedVariables);
		Assert.True(defaults.HideCompilerGeneratedMembers);
		Assert.True(defaults.RespectHideMemberAttributes);
		Assert.False(defaults.HideDeprecatedError);
		Assert.True(defaults.SuppressJITOptimization_SystemModules);
		Assert.True(defaults.SuppressJITOptimization_ProgramModules);
		Assert.True(defaults.FocusActiveProcess);
		Assert.True(defaults.FocusDebuggerWhenProcessBreaks);
		Assert.True(defaults.ShowReturnValues);
		Assert.True(defaults.RedirectGuiConsoleOutput);
		Assert.False(defaults.ShowOnlyPublicMembers);
		Assert.False(defaults.ShowRawLocals);
		Assert.True(defaults.AsyncDebugging);
		Assert.True(defaults.StepOverPropertiesAndOperators);
		Assert.False(defaults.IgnoreUnhandledExceptions);
		Assert.False(defaults.FullString);
		Assert.True(defaults.OutputCategories.ShowProgramStdout);
		Assert.True(defaults.OutputCategories.ShowExceptionEvents);

		Assert.Equal("0x00000005", DebuggerValueFormatter.FormatValue("5", "int", defaults));
		Assert.Equal("0x0000_0005", DebuggerValueFormatter.FormatValue("5", "int", defaults with { UseDigitSeparators = true }));
		Assert.Equal("5", DebuggerValueFormatter.FormatValue("5", "int", defaults with { UseHexadecimal = false }));
		Assert.Equal("1_234_567", DebuggerValueFormatter.FormatValue("1234567", "int", defaults with { UseHexadecimal = false, UseDigitSeparators = true }));
		Assert.Equal("0x0000000000000005", DebuggerValueFormatter.FormatValue("5", "long", defaults));
		Assert.Equal("0x0000000F", DebuggerValueFormatter.FormatValue("15", "System.Int32", defaults));
		Assert.Equal("0xFFFFFFFF", DebuggerValueFormatter.FormatValue("-1", "int", defaults));
		Assert.Equal("Ada", DebuggerValueFormatter.FormatValue("Ada", "string", defaults));
		Assert.Equal("0x00000005", DebuggerValueFormatter.FormatValue("5", "int", defaults with { UseHexadecimal = true, UseDigitSeparators = false }));

		Assert.Equal("DebuggerUseHexadecimal", DebuggerSettingsKeys.UseHexadecimal);
		Assert.Equal("DebuggerHideCompilerGeneratedMembers", DebuggerSettingsKeys.HideCompilerGeneratedMembers);
	}

	[Fact]
	public void DebugProgramEngines_DefaultsAndPerFileOptionsCache()
	{
		var dotNet = DebugProgramEngines.Find(DebugProgramEngines.DotNet);
		Assert.True(dotNet.IsAvailable);
		Assert.Equal(DebugProgramEngines.DotNet, dotNet.Id);
		var framework = DebugProgramEngines.Find(DebugProgramEngines.DotNetFramework);
		Assert.True(framework.IsAvailable);
		Assert.Null(framework.UnavailableReason);
		Assert.Equal(".NET Framework", framework.ComboLabel);
		Assert.True(DebugProgramEngines.Find(DebugProgramEngines.Unity).IsAvailable);
		Assert.True(DebugProgramEngines.Find(DebugProgramEngines.UnityConnect).IsAvailable);
		Assert.True(DebugProgramEngines.IsKnown(DebugProgramEngines.Unity));
		Assert.True(DebugProgramEngines.IsMonoEngine(DebugProgramEngines.Unity));
		Assert.True(DebugProgramEngines.IsConnectEngine(DebugProgramEngines.UnityConnect));
		Assert.True(DebugProgramEngines.Find("does-not-exist").IsAvailable);
		Assert.Equal(DebugProgramEngines.DotNet, DebugProgramEngines.Find("does-not-exist").Id);

		var cache = new DebugProgramOptionsCache();
		Assert.False(cache.TryGet("/tmp/program.dll", out _));
		var options = new DebugProgramCachedOptions(
			"--arg",
			"/tmp",
			new Dictionary<string, string> { ["A"] = "1" },
			DapBreakAtKind.EntryPoint,
			"11.0.1",
			DebugProgramEngines.DotNet,
			UseHost: true,
			HostPath: "/usr/bin/dotnet",
			HostArguments: "exec",
			ConnectionTimeoutSeconds: 5);
		cache.Store("/tmp/program.dll", options);
		Assert.Equal(DebugProgramEngines.DotNet, cache.LastEngineId);
		Assert.True(cache.TryGet("/tmp/./program.dll", out var cached));
		Assert.Equal("--arg", cached.Arguments);
		Assert.Equal("/tmp", cached.WorkingDirectory);
		Assert.Equal("1", cached.EnvironmentVariables!["A"]);
		Assert.Equal(DapBreakAtKind.EntryPoint, cached.BreakAt);
		Assert.Equal("11.0.1", cached.RuntimeVersion);
		Assert.True(cached.UseHost);
		Assert.Equal("/usr/bin/dotnet", cached.HostPath);
		Assert.Equal("exec", cached.HostArguments);
		Assert.Equal(5, cached.ConnectionTimeoutSeconds);
		cache.Clear();
		Assert.False(cache.TryGet("/tmp/program.dll", out _));
		Assert.Null(cache.LastEngineId);
	}

	[Fact]
	public void ExceptionCategories_CodeParsingAndLookup()
	{
		var dotNet = DebuggerExceptionCategories.Find(DebuggerExceptionCategories.DotNet);
		Assert.NotNull(dotNet);
		Assert.Equal("Common Language Runtime Exceptions", dotNet!.DisplayName);
		Assert.Equal(".NET", dotNet.ShortDisplayName);
		Assert.False(dotNet.AcceptsCode);
		var com = DebuggerExceptionCategories.Find(DebuggerExceptionCategories.ComHResult);
		Assert.NotNull(com);
		Assert.True(com!.AcceptsCode);

		Assert.True(DebuggerComExceptionCodes.TryParseCode("0x80004005", out int code, out _));
		Assert.Equal(unchecked((int)0x80004005), code);
		Assert.True(DebuggerComExceptionCodes.TryParseCode("-2147467259", out int decimalCode, out _));
		Assert.Equal(code, decimalCode);
		Assert.True(DebuggerComExceptionCodes.TryParseCode("&H80070005", out int accessDenied, out _));
		Assert.Equal(unchecked((int)0x80070005), accessDenied);
		Assert.False(DebuggerComExceptionCodes.TryParseCode("not-a-code", out _, out string? error));
		Assert.NotNull(error);

		Assert.True(DebuggerComExceptionCodes.TryDescribe(code, out string name, out string description));
		Assert.Equal("E_FAIL", name);
		Assert.Contains("error", description, StringComparison.OrdinalIgnoreCase);
		Assert.False(DebuggerComExceptionCodes.TryDescribe(unchecked((int)0x81234567), out string unknownName, out _));
		Assert.Contains("0x81234567", unknownName);
	}

	[Fact]
	public async Task BreakpointFilter_TrueStops_FalseDoesNotStop_RealAdapter()
	{
		string source = FindSampleSource();
		int line = FindSourceLine(source, "return sum;");

		using (var service = new DapDebuggerService())
		{
			var stop = await WaitForStoppedAsync(service, async () =>
			{
				await service.SetBreakpointSpecsAsync(source, new[]
				{
					new DapBreakpointSpec(line, Filter: "ProcessId > 0 && ThreadName == \"Main Thread\""),
				});
				await service.LaunchAsync(new DapLaunchRequest(SampleAssemblyPath, WorkingDirectory: Path.GetDirectoryName(SampleAssemblyPath)));
			});
			Assert.Equal("breakpoint", stop.Reason);
			Assert.NotNull(stop.HitBreakpoints);
			Assert.Contains(stop.HitBreakpoints!, bp => bp.Line == line);
			await service.TerminateAsync();
		}

		using (var service = new DapDebuggerService())
		{
			int stopCount = 0;
			service.Stopped += (_, _) => Interlocked.Increment(ref stopCount);
			await WaitForTerminatedAsync(service, async () =>
			{
				await service.SetBreakpointSpecsAsync(source, new[]
				{
					new DapBreakpointSpec(line, Filter: "ProcessId < 0"),
				});
				await service.LaunchAsync(new DapLaunchRequest(SampleAssemblyPath, WorkingDirectory: Path.GetDirectoryName(SampleAssemblyPath)));
			});
			Assert.Equal(0, stopCount);
		}
	}

	[Fact]
	public async Task WhenChangedCondition_SkipsFirstHit_AndLogBreakStops_RealAdapter()
	{
		string source = FindSampleSource();
		int returnLine = FindSourceLine(source, "return sum;");
		int loopLine = FindSourceLine(source, "total += i");

		// Single hit: "When changed" has no previous value to compare, so execution continues to exit.
		using (var service = new DapDebuggerService())
		{
			int stopCount = 0;
			service.Stopped += (_, _) => Interlocked.Increment(ref stopCount);
			await WaitForTerminatedAsync(service, async () =>
			{
				await service.SetBreakpointSpecsAsync(source, new[]
				{
					new DapBreakpointSpec(returnLine, Condition: "sum", ConditionKind: DapBreakpointConditionKind.WhenChanged),
				});
				await service.LaunchAsync(new DapLaunchRequest(SampleAssemblyPath, WorkingDirectory: Path.GetDirectoryName(SampleAssemblyPath)));
			});
			Assert.Equal(0, stopCount);
		}

		// Loop line: second hit sees a different value and stops.
		using (var service = new DapDebuggerService())
		{
			var stop = await WaitForStoppedAsync(service, async () =>
			{
				await service.SetBreakpointSpecsAsync(source, new[]
				{
					new DapBreakpointSpec(loopLine, Condition: "total", ConditionKind: DapBreakpointConditionKind.WhenChanged),
				});
				await service.LaunchAsync(new DapLaunchRequest(SampleAssemblyPath, WorkingDirectory: Path.GetDirectoryName(SampleAssemblyPath)));
			});
			Assert.Equal("breakpoint", stop.Reason);
			Assert.NotNull(stop.HitBreakpoints);
			await service.TerminateAsync();
		}

		// Tracepoint with Continue execution unchecked logs the message and stops at the breakpoint.
		using (var service = new DapDebuggerService())
		{
			var output = new ConcurrentQueue<string>();
			service.OutputReceived += (_, text) => output.Enqueue(text);
			var stop = await WaitForStoppedAsync(service, async () =>
			{
				await service.SetBreakpointSpecsAsync(source, new[]
				{
					new DapBreakpointSpec(returnLine, LogMessage: "log-break {a}", ContinueOnHit: false),
				});
				await service.LaunchAsync(new DapLaunchRequest(SampleAssemblyPath, WorkingDirectory: Path.GetDirectoryName(SampleAssemblyPath)));
			});
			Assert.Equal("breakpoint", stop.Reason);
			Assert.NotNull(stop.HitBreakpoints);
			Assert.True(await WaitUntilAsync(() => output.Any(l => l.Contains("log-break 2", StringComparison.Ordinal))));
			await service.TerminateAsync();
		}
	}

	[Fact]
	public async Task ProcessDetails_EnumeratesCurrentProcess_WithArchitectureAndFileName()
	{
		var extension = new DebuggerExtension();
		var details = extension.GetProcessDetails();
		Assert.NotEmpty(details);
		Assert.Contains(details, d => d.Summary.Id == Environment.ProcessId);
		var self = details.FirstOrDefault(d => d.Summary.Id == Environment.ProcessId);
		Assert.NotNull(self);
		if (OperatingSystem.IsLinux())
		{
			Assert.False(string.IsNullOrWhiteSpace(self!.Architecture));
			Assert.False(string.IsNullOrWhiteSpace(self.FileName));
		}
		await Task.CompletedTask;
	}

	[Fact]
	public async Task Modules_TrackedFromDapModuleEvents_RealAdapter()
	{
		using var service = new DapDebuggerService();
		Assert.Empty(service.Modules);
		int changeCount = 0;
		service.ModulesChanged += (_, _) => Interlocked.Increment(ref changeCount);
		await service.LaunchAsync(new DapLaunchRequest(SampleAssemblyPath, WorkingDirectory: Path.GetDirectoryName(SampleAssemblyPath), StopAtEntry: true));
		Assert.True(await WaitUntilAsync(() => service.Modules.Any(m =>
			string.Equals(m.Name, "DnSpy.SampleConsole.dll", StringComparison.Ordinal))));
		var module = service.Modules.Single(m => string.Equals(m.Name, "DnSpy.SampleConsole.dll", StringComparison.Ordinal));
		Assert.Equal(SampleAssemblyPath, module.Path);
		Assert.Contains("Symbols", module.SymbolStatus ?? "", StringComparison.OrdinalIgnoreCase);
		Assert.True(changeCount > 0);
		Assert.Contains(service.Modules, m => m.Name.StartsWith("System.", StringComparison.Ordinal));
		await service.TerminateAsync();
		Assert.Empty(service.Modules);
	}

	[Fact]
	public async Task ModuleBreakpoint_PauseOnLoad_BreaksBeforeEntry_AndReloadAllMethodBodiesWorks()
	{
		if (!OperatingSystem.IsLinux())
			return;
		using var service = new DapDebuggerService();
		await service.SetModuleBreakpointsAsync(new[]
		{
			new DapModuleBreakpointSpec("DnSpy.SampleConsole.dll", Kind: DapModuleBreakpointKind.PauseOnLoad),
		});
		var stop = await WaitForStoppedAsync(service, () => service.LaunchAsync(new DapLaunchRequest(
			SampleAssemblyPath, WorkingDirectory: Path.GetDirectoryName(SampleAssemblyPath))));
		Assert.Equal("module load", stop.Reason);
		Assert.Contains("DnSpy.SampleConsole.dll", stop.Text ?? "", StringComparison.Ordinal);
		Assert.True(service.AdapterCapabilities.SupportsReloadAllMethodBodies);
		var reload = await service.ReloadAllMethodBodiesAsync();
		Assert.True(reload.Success, reload.Error);
		await service.TerminateAsync();
	}
}
