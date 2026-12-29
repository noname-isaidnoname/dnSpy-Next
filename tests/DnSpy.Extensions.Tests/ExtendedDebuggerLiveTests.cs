using System.Diagnostics;
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

/// <summary>
/// Live netcoredbg checks for the real memory/disassembly fallbacks and the honest
/// capability-gated errors for Set Next Statement, Unwind to Frame and Edit and Continue.
/// </summary>
public sealed class ExtendedDebuggerLiveTests
{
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
		for (int i = 0; i < lines.Length; i++)
		{
			if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal))
				continue;
			if (lines[i].Contains(marker, StringComparison.Ordinal))
				return i + 1;
		}
		throw new InvalidOperationException($"Marker '{marker}' was not found in '{sourcePath}'.");
	}

	[Fact]
	public async Task NetCoreDbg_ReadMemoryAndDisassemble_FallBackToClrMdAndIced_WithRealBytes()
	{
		if (!OperatingSystem.IsLinux())
			return;
		string assembly = SampleAssemblyPath;
		string source = FindSampleSource();
		int line = DnSpy.SampleConsole.Program.AddBreakpointLine;
		using var service = new DapDebuggerService();
		var stopped = new TaskCompletionSource<DebugStopEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
		service.Stopped += (_, stop) => stopped.TrySetResult(stop);
		try
		{
			await service.SetBreakpointsAsync(source, new[] { line });
			await service.LaunchAsync(assembly, null, Path.GetDirectoryName(assembly), stopAtEntry: false);
			var stop = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(15));
			Assert.Equal("breakpoint", stop.Reason);

			// The vendored netcoredbg 3.2.0-1092 does not advertise or implement these requests.
			var caps = service.AdapterCapabilities;
			Assert.False(caps.SupportsReadMemoryRequest);
			Assert.False(caps.SupportsDisassembleRequest);
			// The vendored 3.2.0-1092 build carries the local DAP gotoTargets/goto patch.
			Assert.True(caps.SupportsGotoTargetsRequest);

			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			var top = frames.First(f => f.SourcePath == source && f.Line == line);
			var ip = await service.ResolveInstructionPointerAsync(stop.ThreadId, 0, top);
			Assert.True(ip.Success, ip.Error);
			Assert.True(ip.Address != 0);
			Assert.Equal("ClrMD stack walk", ip.Source);

			var memory = await service.ReadMemoryAsync(ip.Address, 32);
			Assert.True(memory.Success, memory.Error);
			Assert.Equal(32, memory.Bytes.Length);
			Assert.Equal("ClrMD", memory.Source);
			Assert.Equal("Failed command 'readMemory' : 0x80004001", memory.AdapterError);

			var disassembly = await service.DisassembleAsync(ip.Address, 8);
			Assert.True(disassembly.Success, disassembly.Error);
			Assert.NotEmpty(disassembly.Instructions);
			Assert.Contains("Iced.Intel", disassembly.Source, StringComparison.OrdinalIgnoreCase);
			Assert.Equal("Failed command 'disassemble' : 0x80004001", disassembly.AdapterError);
			Assert.All(disassembly.Instructions, ins =>
			{
				Assert.True(ins.Address != 0);
				Assert.NotEmpty(ins.Bytes);
				Assert.False(string.IsNullOrWhiteSpace(ins.Instruction));
			});

			var modules = await service.GetModuleRangesAsync();
			Assert.True(modules.Success, modules.Error);
			Assert.NotEmpty(modules.Modules);
			Assert.Contains(modules.Modules, m => m.FileName.EndsWith("DnSpy.SampleConsole.dll", StringComparison.OrdinalIgnoreCase));
		}
		finally
		{
			try { await service.TerminateAsync(); } catch { }
		}
	}

	[Fact]
	public async Task NetCoreDbg_SetNextStatementWorksLive_UnwindReportsUnsupported()
	{
		if (!OperatingSystem.IsLinux())
			return;
		string assembly = SampleAssemblyPath;
		string source = FindSampleSource();
		int startLine = FindSourceLine(source, "int sum = a + b;");
		int targetLine = FindSourceLine(source, "return sum;");
		int mainLine = FindSourceLine(source, "int result = Add(2, 3);");
		using var service = new DapDebuggerService();
		var stopped = new TaskCompletionSource<DebugStopEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
		var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var output = new System.Collections.Concurrent.ConcurrentQueue<string>();
		service.Stopped += (_, stop) => stopped.TrySetResult(stop);
		service.Terminated += (_, _) => exited.TrySetResult();
		service.OutputReceived += (_, text) => output.Enqueue(text);
		try
		{
			await service.SetBreakpointsAsync(source, new[] { startLine });
			await service.LaunchAsync(assembly, null, Path.GetDirectoryName(assembly), stopAtEntry: false);
			var stop = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(15));
			Assert.Equal("breakpoint", stop.Reason);
			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.Equal(startLine, frames[0].Line);

			var targets = await service.GotoTargetsAsync(source, targetLine);
			Assert.True(targets.Success, targets.Error);
			Assert.False(targets.Unsupported);
			Assert.Null(targets.AdapterError);
			Assert.Contains(targets.Targets, t => t.Line == targetLine);

			// Cross-method goto is rejected by ICorDebug and leaves the IP untouched.
			var cross = await service.SetNextStatementAsync(stop.ThreadId, source, mainLine);
			Assert.False(cross.Success);
			Assert.False(cross.Moved);
			Assert.True(cross.Error is not null || cross.AdapterError is not null);
			var unchanged = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.Equal(startLine, unchanged[0].Line);

			var next = await service.SetNextStatementAsync(stop.ThreadId, source, targetLine);
			Assert.True(next.Success, next.Error ?? next.AdapterError);
			Assert.False(next.Unsupported);
			Assert.True(next.Moved);
			Assert.NotNull(next.TargetId);
			var moved = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.Equal(targetLine, moved[0].Line);

			// Unwind to Frame remains engine-blocked with its exact honest error.
			var unwind = await service.UnwindToFrameAsync(stop.ThreadId, moved[0].Id);
			Assert.False(unwind.Success);
			Assert.False(unwind.Supported);
			Assert.Equal("Unwind to Frame is not supported by the netcoredbg adapter (DAP has no unwind-to-frame request)", unwind.Error);
			Assert.Equal(DapDebuggerService.UnwindToFrameUnsupportedMessage, unwind.Error);

			// Continuing from line 13 skips "int sum = a + b;" (line 12), so sum is still 0.
			await service.ContinueAsync();
			await exited.Task.WaitAsync(TimeSpan.FromSeconds(15));
			await WaitForOutputAsync(output, "sum=0", "total=6");
			string allOutput = string.Join("\n", output);
			Assert.Contains("sum=0", allOutput, StringComparison.Ordinal);
			Assert.Contains("total=6", allOutput, StringComparison.Ordinal);
		}
		finally
		{
			try { await service.TerminateAsync(); } catch { }
		}
	}
	[Fact]
	public async Task NetCoreDbg_EditAndContinueWorksLive()
	{
		if (!OperatingSystem.IsLinux())
			return;
		string assembly = SampleAssemblyPath;
		string source = FindSampleSource();
		int startLine = FindSourceLine(source, "int sum = a + b;");
		string original = File.ReadAllText(source);
		string edited = original.Replace("\t\treturn sum;", "\t\treturn sum + 100;", StringComparison.Ordinal);
		Assert.NotEqual(original, edited);

		var delta = RoslynEnCDeltaBuilder.BuildDelta(new RoslynEncSourceEditRequest(
			ModulePath: assembly,
			OriginalSource: original,
			EditedSource: edited,
			SourcePath: source,
			ModuleFileName: Path.GetFileName(assembly)));
		Assert.True(delta.Success, delta.Error);
		Assert.NotNull(delta.Edit);
		Assert.NotNull(delta.Edit!.MetadataDelta);
		Assert.NotNull(delta.Edit.IlDelta);
		Assert.NotNull(delta.Edit.PdbDelta);
		Assert.NotEmpty(delta.Edit.MetadataDelta!);
		Assert.NotEmpty(delta.Edit.IlDelta!);
		Assert.NotEmpty(delta.Edit.PdbDelta!);

		using var service = new DapDebuggerService();
		var stopped = new TaskCompletionSource<DebugStopEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
		var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var output = new System.Collections.Concurrent.ConcurrentQueue<string>();
		service.Stopped += (_, stop) => stopped.TrySetResult(stop);
		service.Terminated += (_, _) => exited.TrySetResult();
		service.OutputReceived += (_, text) => output.Enqueue(text);
		try
		{
			await service.SetBreakpointsAsync(source, new[] { startLine });
			await service.LaunchAsync(assembly, null, Path.GetDirectoryName(assembly), stopAtEntry: false);
			var stop = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(15));
			Assert.Equal("breakpoint", stop.Reason);
			Assert.True(service.AdapterCapabilities.SupportsEditAndContinue);
			var frames = await service.GetStackTraceAsync(stop.ThreadId);
			Assert.Equal(startLine, frames[0].Line);
			Assert.Contains("Add", frames[0].FunctionName, StringComparison.Ordinal);

			var applied = await service.ApplyEditAndContinueAsync(new[] { delta.Edit! });
			Assert.True(applied.Success, applied.Error);
			Assert.True(applied.Supported);

			await service.ContinueAsync();
			await exited.Task.WaitAsync(TimeSpan.FromSeconds(15));
			// Stopped in Add itself; FunctionRemapOpportunity remaps the active frame to the new
			// method version, so the updated Add returns sum + 100 (2 + 3 + 100 = 105).
			await WaitForOutputAsync(output, "sum=105", "total=6", "Process exited with code 0");
			string allOutput = string.Join("\n", output);
			Assert.Contains("sum=105", allOutput, StringComparison.Ordinal);
			Assert.Contains("total=6", allOutput, StringComparison.Ordinal);
			Assert.Contains("Process exited with code 0", allOutput, StringComparison.Ordinal);
		}
		finally
		{
			try { await service.TerminateAsync(); } catch { }
		}
	}

	private static async Task WaitForOutputAsync(
		System.Collections.Concurrent.ConcurrentQueue<string> output,
		params string[] expected)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
		while (DateTime.UtcNow < deadline)
		{
			var text = string.Join("\n", output);
			if (expected.All(e => text.Contains(e, StringComparison.Ordinal)))
				return;
			await Task.Delay(10);
		}
		Assert.Fail("Timed out waiting for debuggee output: " + string.Join("\n", output));
	}

	private static async Task<DebugStopEvent> WaitForNextStopAsync(DapDebuggerService service, Func<Task> action, int timeoutSeconds = 15)
	{
		var tcs = new TaskCompletionSource<DebugStopEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
		EventHandler<DebugStopEvent> handler = (_, stop) => tcs.TrySetResult(stop);
		service.Stopped += handler;
		try
		{
			await action();
			return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
		}
		finally
		{
			service.Stopped -= handler;
		}
	}

	[Fact]
	public async Task NetCoreDbg_FreezeAndThawThreadWorksLive()
	{
		if (!OperatingSystem.IsLinux())
			return;
		string assembly = SampleAssemblyPath;
		string source = FindSampleSource();
		int beforeLine = FindSourceLine(source, "int before = System.Threading.Volatile.Read(ref freezeCounter);");
		int printLine = FindSourceLine(source, "Console.WriteLine($\"freeze-before={before} after={after}\");");
		using var service = new DapDebuggerService();
		var output = new System.Collections.Concurrent.ConcurrentQueue<string>();
		var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		service.OutputReceived += (_, text) => output.Enqueue(text);
		service.Terminated += (_, _) => exited.TrySetResult();
		try
		{
			await service.SetBreakpointsAsync(source, new[] { beforeLine });
			var firstStop = await WaitForNextStopAsync(service, () => service.LaunchAsync(
				assembly, arguments: "--freeze-test", workingDirectory: Path.GetDirectoryName(assembly), stopAtEntry: false));
			Assert.Equal("breakpoint", firstStop.Reason);
			Assert.Equal(beforeLine, (await service.GetStackTraceAsync(firstStop.ThreadId))[0].Line);
			Assert.True(service.AdapterCapabilities.SupportsFreezeThread);
			Assert.True(service.AdapterCapabilities.SupportsThawThread);

			int workerThreadId = 0;
			var threads = await service.GetThreadsAsync();
			foreach (var thread in threads)
			{
				if (thread.Id == firstStop.ThreadId)
					continue;
				if (thread.Name.Contains("freeze-worker", StringComparison.OrdinalIgnoreCase))
				{
					workerThreadId = thread.Id;
					break;
				}
				try
				{
					var workerFrames = await service.GetStackTraceAsync(thread.Id);
					if (workerFrames.Any(f => f.FunctionName.Contains("FreezeWorker", StringComparison.OrdinalIgnoreCase)))
					{
						workerThreadId = thread.Id;
						break;
					}
				}
				catch
				{
					// Some runtime threads may not expose a managed stack; try the next thread.
				}
			}
			Assert.True(workerThreadId > 0, "Could not find the FreezeWorker thread. Threads: " + string.Join(", ", threads.Select(t => $"{t.Id}:{t.Name}")));

			var freeze = await service.FreezeThreadAsync(workerThreadId);
			Assert.True(freeze.Success, freeze.Error);

			// Let Main sleep 250ms and stop after computing 'after'; the frozen worker must not advance.
			await service.SetBreakpointsAsync(source, new[] { printLine });
			var secondStop = await WaitForNextStopAsync(service, () => service.ContinueAsync());
			var secondFrames = await service.GetStackTraceAsync(secondStop.ThreadId);
			Assert.Equal(printLine, secondFrames[0].Line);
			var delta = await service.EvaluateAsync(secondFrames[0].Id, "after - before");
			Assert.True(delta.Success, delta.Error);
			Assert.Equal("0", (delta.Result ?? "").Trim());

			var thaw = await service.ThawThreadAsync(workerThreadId);
			Assert.True(thaw.Success, thaw.Error);
			await service.ContinueAsync();
			await exited.Task.WaitAsync(TimeSpan.FromSeconds(15));
			await WaitForOutputAsync(output, "freeze-before=", "freeze-resumed=True", "Process exited with code 0");
			string allOutput = string.Join("\n", output);
			Assert.Contains("freeze-before=", allOutput, StringComparison.Ordinal);
			Assert.Contains("freeze-resumed=True", allOutput, StringComparison.Ordinal);
			Assert.Contains("Process exited with code 0", allOutput, StringComparison.Ordinal);
		}
		finally
		{
			try { await service.TerminateAsync(); } catch { }
		}
	}
}
