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
	public async Task NetCoreDbg_SetNextStatementWorksLive_UnwindAndEnCReportUnsupported()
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

			// Unwind to Frame and EnC remain engine/adapter-blocked with exact honest errors.
			var unwind = await service.UnwindToFrameAsync(stop.ThreadId, moved[0].Id);
			Assert.False(unwind.Success);
			Assert.False(unwind.Supported);
			Assert.Equal("Unwind to Frame is not supported by the netcoredbg adapter (DAP has no unwind-to-frame request)", unwind.Error);
			Assert.Equal(DapDebuggerService.UnwindToFrameUnsupportedMessage, unwind.Error);

			var enc = await service.ApplyEditAndContinueAsync(new[] { new DebugManagedEdit(0x06000001, new byte[] { 0x2A }) });
			Assert.False(enc.Success);
			Assert.False(enc.Supported);
			Assert.Equal("Edit and Continue is not supported by the netcoredbg adapter (requires engine ApplyChanges; DAP has no edit-and-continue request)", enc.Error);
			Assert.Equal(DapDebuggerService.EditAndContinueUnsupportedMessage, enc.Error);

			// Continuing from line 13 skips "int sum = a + b;" (line 12), so sum is still 0.
			await service.ContinueAsync();
			await exited.Task.WaitAsync(TimeSpan.FromSeconds(15));
			string allOutput = string.Join("\n", output);
			Assert.Contains("sum=0", allOutput, StringComparison.Ordinal);
			Assert.Contains("total=6", allOutput, StringComparison.Ordinal);
		}
		finally
		{
			try { await service.TerminateAsync(); } catch { }
		}
	}
}
